using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Modules.Benchmarks.Storage;

internal static partial class BenchmarkStore
{
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };
    private static readonly Regex NonSlugChars = new(@"[^a-z0-9._-]+", RegexOptions.Compiled);

    private static string Slug(string? raw, string fallback, int maxLen = 40)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var clean = raw.Trim().ToLowerInvariant()
            .Replace("á", "a").Replace("é", "e").Replace("í", "i").Replace("ó", "o").Replace("ú", "u").Replace("ñ", "n")
            .Replace(" ", "-");
        clean = NonSlugChars.Replace(clean, "-").Trim('-', '.', '_');
        if (string.IsNullOrWhiteSpace(clean)) return fallback;
        return clean.Length <= maxLen ? clean : clean[..maxLen].TrimEnd('-', '.', '_');
    }

    private static string ShortHexSuffix(string? id, int length)
    {
        if (string.IsNullOrWhiteSpace(id)) return Guid.NewGuid().ToString("N")[..length];
        var hex = new string(id.Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant();
        if (hex.Length >= length) return hex[^length..];
        var slug = Slug(id, "run", length);
        return slug.Length >= length ? slug[..length] : slug;
    }

    /// <summary>
    /// Allocates a human- and agent-friendly, collision-free artifact directory grouped by:
    /// benchmark-artifacts/&lt;task&gt;/&lt;yyyy-MM-dd_HHmmss&gt;_&lt;batch6&gt;/&lt;provider&gt;_&lt;model&gt;_&lt;effort&gt;_&lt;skills&gt;[_rN]_&lt;run8&gt;.
    /// All runs sharing the same BatchId land in the exact same batch folder.
    /// </summary>
    internal static string BuildGroupedArtifactsDir(
        string taskId,
        string? batchId,
        string runId,
        string provider,
        string modelLabel,
        string effortRaw,
        bool hasSkills,
        BenchmarkTrial? trial = null,
        DateTimeOffset? timestamp = null)
    {
        var taskDir = Path.Combine(BenchmarkArtifacts, Slug(taskId, "benchmark", 48));
        Directory.CreateDirectory(taskDir);

        var batchKey = ShortHexSuffix(batchId ?? runId, 6);
        string? batchDir = null;
        // Parallel attempts can carry different timestamps. Reserve one folder per batch.
        lock (StoreSync)
        {
            try
            {
                batchDir = Directory.EnumerateDirectories(taskDir, $"*_{batchKey}")
                    .OrderByDescending(Directory.GetCreationTimeUtc)
                    .FirstOrDefault();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (batchDir is null)
            {
                var stamp = (timestamp ?? DateTimeOffset.Now).ToLocalTime().ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
                batchDir = Path.Combine(taskDir, $"{stamp}_{batchKey}");
                Directory.CreateDirectory(batchDir);
            }
        }

        var provSlug = Slug(provider, "agent", 16);
        var modelSlug = Slug(modelLabel, "model", 32);
        var effortSlug = Slug(effortRaw is "" or "default" or "unspecified" ? "default" : effortRaw, "default", 14);
        var skillsSlug = hasSkills ? "con-skills" : "sin-skills";
        var roundPart = trial is { Rounds: > 1 } ? $"_r{trial.Round}" : "";
        var runSuffix = ShortHexSuffix(runId, 8);

        var runFolder = $"{provSlug}_{modelSlug}_{effortSlug}_{skillsSlug}{roundPart}_{runSuffix}";
        return Path.Combine(batchDir, runFolder);
    }

    /// <summary>
    /// Writes self-contained run-meta.json inside the run's artifact folder and refreshes
    /// batch-summary.json in the parent batch folder so agents or users can inspect an entire
    /// benchmark batch from a single directory without cross-referencing UUIDs.
    /// </summary>
    internal static void WriteGroupedArtifactsMetadata(BenchmarkRun run, string? nativeResultPath = null)
    {
        var artDir = run.Evaluation?.ArtifactsDir;
        if (string.IsNullOrWhiteSpace(artDir) || !Directory.Exists(artDir)) return;

        string[] auditWarnings = [];
        string[] integrityViolations = [];
        string[] unexpectedSkills = [];
        string[] skillsLoaded = [];
        if (!string.IsNullOrWhiteSpace(nativeResultPath) && File.Exists(nativeResultPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(nativeResultPath));
                var root = doc.RootElement;
                auditWarnings = TextArray(root, "audit_warnings");
                integrityViolations = TextArray(root, "integrity_violations");
                unexpectedSkills = TextArray(root, "unexpected_skills");
                skillsLoaded = TextArray(root.Get("usage"), "skills_loaded");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }

        var attempt = run.Attempt;
        var eval = run.Evaluation;
        object Quota(bool weekly)
        {
            var raw = weekly ? attempt.Week : attempt.Short;
            var reading = attempt.Measurement(weekly);
            return new { status = reading.Status, dropPp = reading.ObservedDrop, beforeAt = raw.Before, afterAt = raw.After };
        }

        var runMeta = new
        {
            schemaVersion = 1,
            task = run.Task,
            batchId = run.BatchId,
            runId = run.RunId,
            runStatus = run.RunStatus,
            sent = attempt.Sent,
            ended = attempt.Ended,
            durationMs = attempt.DurationMs,
            durationSeconds = Math.Round(attempt.DurationMs / 1000.0, 1),
            provider = attempt.Provider,
            plan = attempt.Plan,
            pool = attempt.Pool,
            model = attempt.Model,
            effort = attempt.Effort,
            cliVersion = attempt.CliVersion,
            executionMode = attempt.ExecutionMode,
            cacheNonce = attempt.CacheNonce,
            trial = run.Trial,
            skills = new
            {
                enabled = attempt.HasSkills,
                label = attempt.SkillsLabel,
                hash = attempt.SkillsHash,
                loaded = skillsLoaded,
                activated = attempt.SkillsActivated ?? [],
                unexpectedExternalReads = unexpectedSkills,
            },
            evaluation = new
            {
                passed = run.Passed,
                method = eval?.Method,
                testsPassed = eval?.Completed,
                testsTotal = eval?.Total,
                qualityPct = run.IsOptimization ? eval?.ValidQuality : null,
                scorePct = eval?.Total is > 0 && BenchmarkLeaderboardEngine.RunScorePct(run) is { } score
                    ? Math.Round(score, 2) : (double?)null,
                passedTests = eval?.PassedTests ?? [],
                failedTests = eval?.FailedTests ?? [],
                detail = eval?.Detail,
                taskRef = eval?.TaskRef,
            },
            quota = new
            {
                short5h = Quota(false),
                weekly = Quota(true),
            },
            usage = new
            {
                calls = attempt.Calls,
                tokensTotal = attempt.TokensTotal,
                cachedTokens = attempt.CachedTokens,
                cacheHitPct = attempt.CacheHitPct,
                billingTokens = attempt.BillingTokens,
            },
            security = new
            {
                integrityViolations,
                auditWarnings,
                unexpectedExternalSkillReads = unexpectedSkills,
            },
            files = new
            {
                artifactsDir = artDir,
                logFile = File.Exists(Path.Combine(artDir, "run.log")) ? "run.log" : null,
                evalOutputFile = File.Exists(Path.Combine(artDir, "eval-output.txt")) ? "eval-output.txt" : null,
            },
        };

        try
        {
            var metaPath = Path.Combine(artDir, "run-meta.json");
            var metadata = JsonSerializer.Serialize(runMeta, PrettyJson);
            lock (StoreSync)
            {
                File.WriteAllText(metaPath, metadata);
                UpdateBatchSummaryLocked(artDir, run.Task, run.BatchId);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // Batches may contain older run-meta files with a numeric drop even for a shared or partial reading.
    private static BenchmarkReading ReadArtifactQuota(JsonElement run, bool weekly)
    {
        var data = run.Get("quota").Get(weekly ? "weekly" : "short5h");
        var reading = new BenchmarkReading(data.Text("status") ?? "unavailable", data.Number("dropPp"),
            data.Date("beforeAt"), data.Date("afterAt"), null);
        return reading.ForAttempt(run.Date("sent") ?? default, run.Date("ended") ?? default, weekly);
    }

    private static void UpdateBatchSummaryLocked(string runArtifactsDir, string taskId, string? batchId)
    {
        var batchDir = Path.GetDirectoryName(runArtifactsDir);
        if (string.IsNullOrWhiteSpace(batchDir) || !IsStrictlyInsideArtifactsRoot(batchDir)) return;
        // Only write batch-summary.json for grouped paths (<artifacts>/<task>/<batch>/<run>), not legacy flat <artifacts>/<runId>.
        var taskDir = Path.GetDirectoryName(batchDir);
        if (string.IsNullOrWhiteSpace(taskDir) || !IsStrictlyInsideArtifactsRoot(taskDir)) return;

        var entries = new List<JsonElement>();
        foreach (var child in Directory.EnumerateDirectories(batchDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var metaPath = Path.Combine(child, "run-meta.json");
            if (!File.Exists(metaPath)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
                var r = doc.RootElement;
                var eval = r.Get("evaluation");
                var skills = r.Get("skills");
                var shortQuota = ReadArtifactQuota(r, false);
                var weeklyQuota = ReadArtifactQuota(r, true);
                var usage = r.Get("usage");
                var sec = r.Get("security");
                var summaryObj = new
                {
                    folder = Path.GetFileName(child),
                    runId = r.Text("runId"),
                    provider = r.Text("provider"),
                    model = r.Text("model"),
                    effort = r.Text("effort"),
                    skillsEnabled = skills.Get("enabled").ValueKind == JsonValueKind.True,
                    skillsLabel = skills.Text("label"),
                    skillsActivated = TextArray(skills, "activated"),
                    passed = eval.Get("passed").ValueKind == JsonValueKind.True ? (bool?)true
                        : eval.Get("passed").ValueKind == JsonValueKind.False ? false : null,
                    testsPassed = eval.Count("testsPassed"),
                    testsTotal = eval.Count("testsTotal"),
                    scorePct = eval.Number("scorePct"),
                    failedTests = TextArray(eval, "failedTests"),
                    durationSeconds = r.Number("durationSeconds"),
                    quota5hDropPp = shortQuota.ObservedDrop,
                    quota5hStatus = shortQuota.Status,
                    quotaWeekDropPp = weeklyQuota.ObservedDrop,
                    quotaWeekStatus = weeklyQuota.Status,
                    tokensTotal = usage.Count("tokensTotal"),
                    cacheHitPct = usage.Number("cacheHitPct"),
                    calls = usage.Count("calls"),
                    integrityViolations = TextArray(sec, "integrityViolations"),
                    auditWarnings = TextArray(sec, "auditWarnings"),
                    unexpectedExternalSkillReads = TextArray(sec, "unexpectedExternalSkillReads"),
                };
                using var itemDoc = JsonDocument.Parse(JsonSerializer.Serialize(summaryObj));
                entries.Add(itemDoc.RootElement.Clone());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }

        var batchSummary = new
        {
            schemaVersion = 1,
            task = taskId,
            batchId,
            updatedAt = DateTimeOffset.Now,
            runCount = entries.Count,
            runs = entries,
        };
        var summaryPath = Path.Combine(batchDir, "batch-summary.json");
        var tempPath = summaryPath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(batchSummary, PrettyJson));
        File.Move(tempPath, summaryPath, overwrite: true);
    }

    internal static void DeleteArtifactDirectorySafe(string? artifactsDir, string? taskId = null, string? batchId = null)
    {
        if (string.IsNullOrWhiteSpace(artifactsDir) || !Directory.Exists(artifactsDir)) return;
        if (!IsStrictlyInsideArtifactsRoot(artifactsDir)) return;
        try
        {
            Directory.Delete(artifactsDir, recursive: true);
            var parent = Path.GetDirectoryName(artifactsDir);
            if (!string.IsNullOrWhiteSpace(parent) && IsStrictlyInsideArtifactsRoot(parent) && Directory.Exists(parent))
            {
                var remainingSubdirs = Directory.EnumerateDirectories(parent).Any();
                if (!remainingSubdirs)
                {
                    Directory.Delete(parent, recursive: true);
                    var grandParent = Path.GetDirectoryName(parent);
                    if (!string.IsNullOrWhiteSpace(grandParent) && IsStrictlyInsideArtifactsRoot(grandParent) &&
                        Directory.Exists(grandParent) && !Directory.EnumerateFileSystemEntries(grandParent).Any())
                    {
                        Directory.Delete(grandParent, recursive: false);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(taskId))
                {
                    UpdateBatchSummaryLocked(artifactsDir, taskId, batchId);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsStrictlyInsideArtifactsRoot(string candidatePath)
    {
        try
        {
            var rootFull = Path.GetFullPath(BenchmarkArtifacts).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var candFull = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return candFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

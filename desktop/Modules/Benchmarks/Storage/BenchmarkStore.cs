using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Benchmarks.Domain;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Storage;

internal static partial class BenchmarkStore
{
    internal static readonly string BenchmarkFile = Path.Combine(AppConfig.Current.DataDir, "benchmarks.json");
    internal static readonly string BenchmarkJobs = Path.Combine(AppConfig.Current.DataDir, "benchmark-jobs");
    internal static readonly string BenchmarkArtifacts = Path.Combine(AppConfig.Current.DataDir, "benchmark-artifacts");

    private static readonly Regex SemverPattern = new(@"(\d+)\.(\d+)\.(\d+)", RegexOptions.Compiled);
    private static readonly Regex SafeSkillDirPattern = new(@"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,79}$", RegexOptions.Compiled);
    private static readonly object StoreSync = new();
    private static BenchmarkRun[]? cachedRuns;
    private static DateTime cachedWriteUtc;
    private static long cachedLength = -1;
    private static long revision;

    private static FileStream AcquireFileLock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BenchmarkFile)!);
        var lockPath = BenchmarkFile + ".lock";
        for (var attempt = 0; attempt < 25; attempt++)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (attempt < 24)
            {
                Thread.Sleep(40);
            }
        }
        return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    internal static bool IsSupportedAgyVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var match = SemverPattern.Match(raw);
        if (!match.Success) return false;
        var major = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minor = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var patch = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        var minVersion = Version.TryParse(AppConfig.Current.Benchmarks.MinAgyVersion, out var parsed)
            ? parsed : new Version(1, 5, 19);
        return new Version(major, minor, patch) >= minVersion;
    }

    internal static List<BenchmarkRun> Read() => [.. ReadSnapshot().Runs];

    internal static (BenchmarkRun[] Runs, long Revision) ReadSnapshot()
    {
        lock (StoreSync)
        {
            var info = new FileInfo(BenchmarkFile);
            if (!info.Exists)
            {
                if (cachedRuns is null || cachedRuns.Length > 0 || cachedLength != 0)
                {
                    cachedRuns = [];
                    cachedWriteUtc = DateTime.MinValue;
                    cachedLength = 0;
                    revision++;
                }
                return (cachedRuns, revision);
            }
            if (cachedRuns is not null && info.LastWriteTimeUtc == cachedWriteUtc && info.Length == cachedLength)
                return (cachedRuns, revision);
            var rows = ReadUnlocked().ToArray();
            cachedRuns = rows;
            cachedWriteUtc = info.LastWriteTimeUtc;
            cachedLength = info.Length;
            revision++;
            return (rows, revision);
        }
    }

    private static List<BenchmarkRun> ReadUnlocked() => File.Exists(BenchmarkFile)
        ? JsonSerializer.Deserialize<List<BenchmarkRun>>(File.ReadAllText(BenchmarkFile)) ?? []
        : [];

    private static void UpdateCacheLocked(List<BenchmarkRun> rows)
    {
        var info = new FileInfo(BenchmarkFile);
        cachedRuns = [.. rows];
        cachedWriteUtc = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue;
        cachedLength = info.Exists ? info.Length : 0;
        revision++;
    }

    internal static void Store(BenchmarkRun run)
    {
        lock (StoreSync)
        {
            using var updateLock = AcquireFileLock();
            var rows = ReadUnlocked();
            var attempt = run.Attempt;
            rows.RemoveAll(row => run.RunId is not null
                ? row.RunId == run.RunId
                : row.RunId is null && row.Attempt.Provider == attempt.Provider && row.Attempt.Sent == attempt.Sent &&
                  (row.Attempt.Scope ?? "Prompt") == attempt.Scope && row.Attempt.Pool == attempt.Pool);
            rows.Add(run);
            WriteLocked(rows);
        }
    }

    internal static bool Delete(BenchmarkRun target)
    {
        lock (StoreSync)
        {
            if (!File.Exists(BenchmarkFile)) return false;
            using var updateLock = AcquireFileLock();
            var rows = ReadUnlocked();
            var removed = rows.RemoveAll(row => target.RunId is not null
                ? row.RunId == target.RunId
                : row.RunId is null && row.Task == target.Task && row.Attempt.Provider == target.Attempt.Provider &&
                  row.Attempt.Sent == target.Attempt.Sent && (row.Attempt.Scope ?? "Prompt") == (target.Attempt.Scope ?? "Prompt"));
            if (removed == 0) return false;
            WriteLocked(rows);
            DeleteAttemptFiles(target.RunId);
            DeleteArtifactDirectorySafe(target.Evaluation?.ArtifactsDir, target.Task, target.BatchId);
            return true;
        }
    }

    internal static void ClearAll()
    {
        lock (StoreSync)
        {
            using var updateLock = AcquireFileLock();
            var rows = ReadUnlocked();
            WriteLocked([]);
            foreach (var row in rows) DeleteAttemptFiles(row.RunId);
        }
        try { if (Directory.Exists(BenchmarkArtifacts)) Directory.Delete(BenchmarkArtifacts, recursive: true); }
        catch { }
    }

    internal static bool UpdateVerdict(BenchmarkRun target, bool? passed, int? completed = null, int? total = null, string? detail = null)
    {
        lock (StoreSync)
        {
            if (!File.Exists(BenchmarkFile)) return false;
            using var updateLock = AcquireFileLock();
            var rows = ReadUnlocked();
            var idx = rows.FindIndex(row => target.RunId is not null
                ? row.RunId == target.RunId
                : row.RunId is null && row.Task == target.Task && row.Attempt.Provider == target.Attempt.Provider &&
                  row.Attempt.Sent == target.Attempt.Sent);
            if (idx < 0) return false;
            var current = rows[idx];
            var eval = current.Evaluation ?? new BenchmarkEvaluation("Revisión manual", null, null, null, null);
            var updatedEval = eval with
            {
                Completed = completed ?? eval.Completed,
                Total = total ?? eval.Total,
                Detail = detail ?? (passed switch { true => "Aprobado en revisión visual", false => "Rechazado en revisión visual", _ => eval.Detail }),
            };
            rows[idx] = current with { Passed = passed, Evaluation = updatedEval, RunStatus = null };
            WriteLocked(rows);
            return true;
        }
    }

    internal static string HumanizeTestName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var name = raw.Trim();
        if (name.Contains("::", StringComparison.Ordinal))
            name = name.Split("::").Last();
        var numMatch = Regex.Match(name, @"^test_(\d+)_(.+)$", RegexOptions.IgnoreCase);
        if (numMatch.Success)
        {
            var body = numMatch.Groups[2].Value.Replace('_', ' ').Trim();
            if (body.Length > 0) body = char.ToUpper(body[0], Locale) + body[1..];
            return $"#{numMatch.Groups[1].Value} · {body}";
        }
        if (name.StartsWith("test_", StringComparison.OrdinalIgnoreCase))
            name = name[5..];
        var clean = name.Replace('_', ' ').Trim();
        return clean.Length > 0 ? char.ToUpper(clean[0], Locale) + clean[1..] : raw;
    }

    internal static string[] ExtractFailedTests(BenchmarkEvaluation? eval)
    {
        if (eval is null) return [];
        if (eval.FailedTests is { Length: > 0 } explicitList) return explicitList;
        if (string.IsNullOrWhiteSpace(eval.Detail)) return [];
        var marker = "Fallaron:";
        var idx = eval.Detail.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return [];
        var rest = eval.Detail[(idx + marker.Length)..].Trim();
        return rest.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    internal static (int? Passed, int? Total, string[] PassedTests, string[] FailedTests) ReadHarborCtrfSummary(string trialDirectory)
    {
        var ctrf = Path.Combine(trialDirectory, "verifier", "ctrf.json");
        if (!File.Exists(ctrf)) return (null, null, [], []);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(ctrf));
            var results = doc.RootElement.Get("results");
            var summary = results.Get("summary");
            var total = summary.Count("tests");
            var passed = summary.Count("passed");
            if (total is not > 0 || passed is null || passed < 0 || passed > total || total > int.MaxValue)
                return (null, null, [], []);

            var named = results.Rows("tests").Where(test => !string.IsNullOrWhiteSpace(test.Text("name"))).ToArray();
            var passedTests = named.Where(test => test.Text("status") == "passed").Select(test => test.Text("name")!).ToArray();
            var failedTests = named.Where(test => test.Text("status") == "failed").Select(test => test.Text("name")!).ToArray();
            return ((int)passed, (int)total, passedTests, failedTests);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return (null, null, [], []);
        }
    }

    private static void WriteLocked(List<BenchmarkRun> rows)
    {
        var temp = BenchmarkFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(rows));
        File.Move(temp, BenchmarkFile, overwrite: true);
        UpdateCacheLocked(rows);
    }

    internal static void ExportCsv(IEnumerable<BenchmarkRun> runs, string outputPath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Fecha,ID,Proveedor,Plan,Pool,Tarea,Modelo,Esfuerzo,Skills,HashSkills,Modo,CLI,Resultado,Criterios,Evaluacion,Bajo5h,BajoSemanal,Llamadas,Tokens,TokensCache,CacheHitPct,DuracionMs");
        foreach (var run in runs.OrderByDescending(r => r.Attempt.Sent))
        {
            var a = run.Attempt;
            var res = run.Passed switch { true => "Paso", false => "Fallo", _ => run.RunStatus ?? "Sin evaluar" };
            var crit = run.Evaluation is { Completed: { } c, Total: > 0 } ? $"{c}/{run.Evaluation.Total}" : "";
            string[] cols =
            [
                a.Sent.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                run.RunId ?? "",
                a.Provider,
                a.Plan ?? "",
                a.Pool,
                run.Task,
                a.Model,
                a.Effort,
                a.NormalizedSkills,
                a.SkillsHash ?? "",
                a.ExecutionMode ?? "",
                a.CliVersion ?? "",
                res,
                crit,
                run.Evaluation?.Method ?? "Registro manual",
                a.Short.Status == "observed" && a.Short.Drop.HasValue ? a.Short.Drop.Value.ToString("0.####", CultureInfo.InvariantCulture) : a.Short.Status,
                a.Week.Status == "observed" && a.Week.Drop.HasValue ? a.Week.Drop.Value.ToString("0.####", CultureInfo.InvariantCulture) : a.Week.Status,
                a.Calls?.ToString(CultureInfo.InvariantCulture) ?? "",
                a.TokensTotal?.ToString(CultureInfo.InvariantCulture) ?? "",
                a.CachedTokens?.ToString(CultureInfo.InvariantCulture) ?? "",
                a.CacheHitPct?.ToString("0.##", CultureInfo.InvariantCulture) ?? "",
                a.DurationMs.ToString(CultureInfo.InvariantCulture),
            ];
            sb.AppendLine(string.Join(",", cols.Select(CsvEscape)));
        }
        File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string CsvEscape(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }

    internal const string ExportSchemaVersion = "quotalab-benchmarks-v1";
    private const long MaxImportJsonBytes = 32 * 1024 * 1024;

    private sealed record AnonymizedBenchmarkExport(
        string Schema,
        DateTimeOffset ExportedAt,
        BenchmarkRun[] Runs);

    internal sealed record BenchmarkImportSummary(int Imported, int Duplicates, int Invalid);

    /// <summary>
    /// Strips machine-local paths, process identities, and cache nonces from a run so it can be
    /// safely shared across teammates and merged into another Leaderboard.
    /// </summary>
    internal static BenchmarkRun AnonymizeForSharing(BenchmarkRun run)
    {
        var stableId = string.IsNullOrWhiteSpace(run.RunId)
            ? BuildFallbackRunId(run)
            : run.RunId;
        var cleanEval = run.Evaluation is { } ev
            ? ev with { ArtifactsDir = null, EntryFile = null }
            : null;
        var cleanAttempt = run.Attempt with
        {
            CacheNonce = null,
        };
        return run with
        {
            RunId = stableId,
            Attempt = cleanAttempt,
            Evaluation = cleanEval,
            Owner = null,
            Runner = null,
        };
    }

    internal static void ExportAnonymizedJson(IEnumerable<BenchmarkRun> runs, string outputPath)
    {
        var sanitized = runs
            .Where(r => r.RunStatus != BenchmarkRun.Running)
            .OrderByDescending(r => r.Attempt.Sent)
            .Select(AnonymizeForSharing)
            .ToArray();
        var envelope = new AnonymizedBenchmarkExport(ExportSchemaVersion, DateTimeOffset.UtcNow, sanitized);
        var json = JsonSerializer.Serialize(envelope, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(outputPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    internal static BenchmarkImportSummary ImportAnonymizedJson(string inputPath)
    {
        var info = new FileInfo(inputPath);
        if (!info.Exists || info.Length == 0 || info.Length > MaxImportJsonBytes)
            throw new InvalidDataException("El archivo JSON está vacío o supera el límite de 32 MB.");

        List<BenchmarkRun> incoming;
        using (var doc = JsonDocument.Parse(File.ReadAllText(inputPath, Encoding.UTF8)))
        {
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Runs", out var runsProp) && runsProp.ValueKind == JsonValueKind.Array)
            {
                incoming = JsonSerializer.Deserialize<List<BenchmarkRun>>(runsProp.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            }
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("runs", out var runsLower) && runsLower.ValueKind == JsonValueKind.Array)
            {
                incoming = JsonSerializer.Deserialize<List<BenchmarkRun>>(runsLower.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                incoming = JsonSerializer.Deserialize<List<BenchmarkRun>>(root.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            }
            else
            {
                throw new InvalidDataException("Formato JSON no reconocido. Usá un archivo generado con 'Exportar JSON'.");
            }
        }

        var imported = 0;
        var duplicates = 0;
        var invalid = 0;

        lock (StoreSync)
        {
            using var updateLock = AcquireFileLock();
            var existing = ReadUnlocked();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in existing)
            {
                if (!string.IsNullOrWhiteSpace(row.RunId)) seenIds.Add(row.RunId);
                seenFingerprints.Add(BuildFallbackRunId(row));
            }

            foreach (var raw in incoming)
            {
                if (raw is null || string.IsNullOrWhiteSpace(raw.Task) || raw.Attempt is null ||
                    string.IsNullOrWhiteSpace(raw.Attempt.Provider) || string.IsNullOrWhiteSpace(raw.Attempt.Model) ||
                    raw.Attempt.Sent == default || raw.RunStatus == BenchmarkRun.Running)
                {
                    invalid++;
                    continue;
                }

                var clean = AnonymizeForSharing(raw);
                var fp = BuildFallbackRunId(clean);
                if ((clean.RunId is not null && seenIds.Contains(clean.RunId)) || seenFingerprints.Contains(fp))
                {
                    duplicates++;
                    continue;
                }

                existing.Add(clean);
                if (clean.RunId is not null) seenIds.Add(clean.RunId);
                seenFingerprints.Add(fp);
                imported++;
            }

            if (imported > 0) WriteLocked(existing);
        }

        return new BenchmarkImportSummary(imported, duplicates, invalid);
    }

    private static string BuildFallbackRunId(BenchmarkRun run)
    {
        var raw = $"{run.Task}|{run.Attempt.Provider}|{run.Attempt.Model}|{run.Attempt.Effort}|{run.Attempt.NormalizedSkills}|{run.Attempt.Sent.ToUnixTimeSeconds()}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
        return "shared-" + hash[..24];
    }

    internal static SkillOption[] DiscoverSkills(string? customFolder = null)
    {
        var roots = new List<(string Path, string Label)>();
        if (!string.IsNullOrWhiteSpace(customFolder) && Directory.Exists(customFolder))
        {
            roots.Add((customFolder, "Carpeta elegida"));
        }
        else
        {
            // Look for sibling/local skills library first, then standard agent skill directories
            for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var nested = Path.Combine(dir.FullName, "skills", "skills");
                if (Directory.Exists(nested)) { roots.Add((nested, "Local")); break; }
                var direct = Path.Combine(dir.FullName, "skills");
                if (Directory.Exists(direct) && File.Exists(Path.Combine(direct, "README.md"))) { roots.Add((direct, "Local")); break; }
            }
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var (sub, label) in new[]
            {
                (Path.Combine(profile, ".agents", "skills"), "Agentes"),
                (Path.Combine(profile, ".codex", "skills"), "Codex"),
                (Path.Combine(profile, ".gemini", "antigravity", "skills"), "Antigravity"),
                (Path.Combine(profile, ".claude", "skills"), "Claude Code"),
            })
            {
                if (Directory.Exists(sub)) roots.Add((sub, label));
            }
        }

        var found = new List<SkillOption>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rootPath, sourceLabel) in roots)
        {
            ScanSkillsDirectory(rootPath, rootPath, sourceLabel, depth: 0, found, seenPaths);
            if (found.Count >= 100) break;
        }
        return found.OrderBy(s => s.Group, TextOrder).ThenBy(s => s.Name, TextOrder).ToArray();
    }

    private static void ScanSkillsDirectory(string rootPath, string dir, string sourceLabel, int depth, List<SkillOption> found, HashSet<string> seenPaths)
    {
        if (depth > 4 || found.Count >= 100) return;
        try
        {
            var info = new DirectoryInfo(dir);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            var skillFile = Path.Combine(dir, "SKILL.md");
            if (File.Exists(skillFile))
            {
                var full = Path.GetFullPath(skillFile);
                if (seenPaths.Add(full))
                {
                    var name = Path.GetFileName(dir);
                    if (SafeSkillDirPattern.IsMatch(name))
                    {
                        var bytes = File.ReadAllBytes(full);
                        if (bytes.Length > 0 && bytes.Length <= 128 * 1024)
                        {
                            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..10];
                            var rel = Path.GetRelativePath(rootPath, dir);
                            var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                            var group = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[0]) && parts[0] != "."
                                ? parts[0]
                                : sourceLabel;
                            found.Add(new SkillOption(name, full, hash, sourceLabel, group));
                        }
                    }
                }
                return;
            }
            foreach (var child in Directory.EnumerateDirectories(dir))
            {
                var leaf = Path.GetFileName(child);
                if (leaf.StartsWith('.') || leaf is "node_modules" or "bin" or "obj") continue;
                ScanSkillsDirectory(rootPath, child, sourceLabel, depth + 1, found, seenPaths);
                if (found.Count >= 100) return;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static string FormatSkillsLabel(IReadOnlyList<SkillOption> selected, IReadOnlyList<SkillOption>? allDiscovered = null)
    {
        if (selected.Count == 0) return "Sin skills";
        var ordered = selected.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (ordered.Length <= 3)
            return string.Join(" + ", ordered.Select(s => s.Name));

        if (allDiscovered is { Count: > 0 })
        {
            if (ordered.Length == allDiscovered.Count)
                return $"Todas las skills ({ordered.Length})";
            var groups = ordered.Select(s => s.Group).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (groups.Length == 1)
            {
                var groupTotal = allDiscovered.Count(s => string.Equals(s.Group, groups[0], StringComparison.OrdinalIgnoreCase));
                if (groupTotal == ordered.Length)
                    return $"Grupo: {groups[0]} ({ordered.Length})";
            }
        }
        return $"{ordered.Length} skills ({ordered[0].Name}, {ordered[1].Name}, …)";
    }

    internal static (string SkillsLabel, string SkillsHash, string BundleDir) StageSkillsBundle(
        IReadOnlyList<SkillOption> selected, string destinationDir, IReadOnlyList<SkillOption>? allDiscovered = null)
    {
        Directory.CreateDirectory(destinationDir);
        var ordered = selected.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var hashInput = new StringBuilder();
        foreach (var skill in ordered)
        {
            var safeName = Regex.Replace(skill.Name, @"[^a-zA-Z0-9._-]", "-");
            if (string.IsNullOrWhiteSpace(safeName)) continue;
            var targetDir = Path.Combine(destinationDir, safeName);
            Directory.CreateDirectory(targetDir);
            var bytes = File.ReadAllBytes(skill.FilePath);
            File.WriteAllBytes(Path.Combine(targetDir, "SKILL.md"), bytes);
            hashInput.Append(safeName).Append(':').Append(Convert.ToHexString(SHA256.HashData(bytes))).Append('\n');
        }
        var combinedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput.ToString()))).ToLowerInvariant()[..10];
        var label = FormatSkillsLabel(ordered, allDiscovered);
        return (label, combinedHash, destinationDir);
    }

    internal static BenchmarkUsageTelemetry? ReadSuiteUsage(string trialDirectory)
    {
        var normalizedPath = Path.Combine(trialDirectory, "agent", "benchmark-usage.json");
        if (!File.Exists(normalizedPath))
            normalizedPath = Directory.EnumerateFiles(trialDirectory, "benchmark-usage.json", SearchOption.AllDirectories).FirstOrDefault() ?? "";
        if (File.Exists(normalizedPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(normalizedPath));
                var r = doc.RootElement;
                var activated = r.Rows("skills_activated")
                    .Where(v => v.ValueKind == JsonValueKind.String)
                    .Select(v => v.GetString()!)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToArray();
                return new BenchmarkUsageTelemetry(
                    r.Count("calls"),
                    r.Count("total_tokens"),
                    r.Count("cached_input_tokens"),
                    r.Number("cache_hit_rate_pct"),
                    r.Text("cli_version"),
                    r.Text("mode") switch { "one-shot" => "One-shot", "agentic" => "Agéntico", var m => m },
                    activated.Length > 0 ? activated : null,
                    BenchmarkTokenUsage.From(r));
            }
            catch (Exception error) when (error is IOException or JsonException) { }
        }

        var legacyAg = Directory.EnumerateFiles(trialDirectory, "antigravity-usage.json", SearchOption.AllDirectories).FirstOrDefault();
        if (legacyAg is not null && File.Exists(legacyAg))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(legacyAg));
                var r = doc.RootElement;
                var inTok = r.Count("input_tokens") ?? r.Count("prompt_tokens") ?? 0;
                var cached = r.Count("cached_input_tokens") ?? r.Count("cache_read_input_tokens") ?? 0;
                var total = r.Count("total_tokens");
                var pool = inTok + cached;
                double? hit = pool > 0 ? Math.Round(100.0 * cached / pool, 2) : null;
                return new BenchmarkUsageTelemetry(1, total, cached, hit, null, "One-shot");
            }
            catch (Exception error) when (error is IOException or JsonException) { }
        }
        return null;
    }

}

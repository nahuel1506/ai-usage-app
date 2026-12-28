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

internal sealed record StagedSkillBundle(string SkillsLabel, string SkillsHash, string BundleDir, string FullDigest, string[] Names);

internal static partial class BenchmarkStore
{
    internal static readonly string BenchmarkFile = Path.Combine(AppConfig.Current.DataDir, "benchmarks.json");
    internal static readonly string BenchmarkJobs = Path.Combine(AppConfig.Current.DataDir, "benchmark-jobs");
    internal static readonly string BenchmarkArtifacts = Path.Combine(AppConfig.Current.DataDir, "benchmark-artifacts");

    private static readonly Regex SemverPattern = new(@"(\d+)\.(\d+)\.(\d+)", RegexOptions.Compiled);
    private static readonly Regex SafeSkillDirPattern = new(@"^[\p{L}\p{N}][\p{L}\p{N}._\- ]{0,79}$", RegexOptions.Compiled);
    private const int MaxDiscoveredSkills = 300;
    private const int MaxSkillFileBytes = 256 * 1024;
    private static readonly object StoreSync = new();
    private static BenchmarkRun[]? cachedRuns;
    private static DateTime cachedWriteUtc;
    private static long cachedLength = -1;
    private static long revision;
    private static long resultScopesRevision = -1;
    private static (BenchmarkRun[] Local, BenchmarkRun[] Imported) resultScopes = ([], []);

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

    // Captures and records predating the origin field remain in the local history.
    internal static (BenchmarkRun[] Local, BenchmarkRun[] Imported) ReadResultScopes()
    {
        lock (StoreSync)
        {
            var (rows, version) = ReadSnapshot();
            if (resultScopesRevision == version) return resultScopes;
            var imported = Array.FindAll(rows, row => row.Origin == BenchmarkRun.Imported);
            var local = imported.Length == 0 ? rows : Array.FindAll(rows, row => row.Origin != BenchmarkRun.Imported);
            resultScopes = (local, imported);
            resultScopesRevision = version;
            return resultScopes;
        }
    }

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
            rows.RemoveAll(row => row.SameEntry(run, includeTask: false));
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
            var removed = rows.RemoveAll(row => row.SameEntry(target));
            if (removed == 0) return false;
            WriteLocked(rows);
            if (target.Origin == BenchmarkRun.Imported) return true;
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
            var idx = rows.FindIndex(row => row.SameEntry(target));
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

    private static void CheckExportPath(string outputPath)
    {
        var target = Path.GetFullPath(outputPath);
        if (target.Equals(BenchmarkFile, StringComparison.OrdinalIgnoreCase)
            || target.Equals(Path.Combine(AppConfig.Current.DataDir, "community.json"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Elegí otro destino para conservar los datos de Resultados y Comunidad.");
    }

    internal static void ExportCsv(IEnumerable<BenchmarkRun> runs, string outputPath)
    {
        CheckExportPath(outputPath);
        static string Quota(BenchmarkReading reading) =>
            reading.ObservedDrop?.ToString("0.####", CultureInfo.InvariantCulture) ?? reading.Status;

        var sb = new StringBuilder();
        sb.AppendLine("Fecha,ID,Proveedor,Plan,Pool,Tarea,Modelo,Esfuerzo,Skills,HashSkills,Modo,CLI,Resultado,Criterios,Evaluacion,Bajo5h,BajoSemanal,Llamadas,Tokens,TokensCache,CacheHitPct,DuracionMs,CalidadPct");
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
                Quota(a.Measurement(false)),
                Quota(a.Measurement(true)),
                a.Calls?.ToString(CultureInfo.InvariantCulture) ?? "",
                a.TokensTotal?.ToString(CultureInfo.InvariantCulture) ?? "",
                a.CachedTokens?.ToString(CultureInfo.InvariantCulture) ?? "",
                a.CacheHitPct?.ToString("0.##", CultureInfo.InvariantCulture) ?? "",
                a.DurationMs.ToString(CultureInfo.InvariantCulture),
                run.IsOptimization ? BenchmarkLeaderboardEngine.RunScorePct(run)?.ToString(CultureInfo.InvariantCulture) ?? "" : "",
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

    private sealed record DetailedBenchmarkExport(
        string Schema,
        DateTimeOffset ExportedAt,
        BenchmarkRun[] Runs);

    internal sealed record BenchmarkImportSummary(int Imported, int Duplicates, int Invalid);

    /// <summary>
    /// Legacy v1 removes account and process metadata, but preserves names and free text.
    /// This detailed format is private. Community exports use a separate schema.
    /// </summary>
    internal static BenchmarkRun AnonymizeForSharing(BenchmarkRun run)
    {
        var stableId = string.IsNullOrWhiteSpace(run.RunId)
            ? BuildFallbackRunId(run)
            : run.RunId;
        var cleanEval = run.Evaluation is { } ev
            ? ev with { ArtifactsDir = null, EntryFile = null }
            : null;
        static BenchmarkReading Redact(BenchmarkReading? reading) =>
            reading is null ? BenchmarkReading.Unavailable : reading.Available == null ? reading : reading with { Available = null };
        var cleanAttempt = run.Attempt with
        {
            CacheNonce = null,
            Short = Redact(run.Attempt.Short),
            Week = Redact(run.Attempt.Week),
            ShortReadings = run.Attempt.ShortReadings?.Select(Redact).ToArray(),
            WeekReadings = run.Attempt.WeekReadings?.Select(Redact).ToArray(),
        };
        return run with
        {
            RunId = stableId,
            AccountKey = null,
            Forecast = null,
            Protocol = null,
            Origin = null,
            Attempt = cleanAttempt,
            Evaluation = cleanEval,
            Owner = null,
            Runner = null,
        };
    }

    internal static BenchmarkRun PrepareImport(BenchmarkRun raw) =>
        AnonymizeForSharing(raw) with { Origin = BenchmarkRun.Imported };

    internal static void ExportAnonymizedJson(IEnumerable<BenchmarkRun> runs, string outputPath)
    {
        CheckExportPath(outputPath);
        var sanitized = runs
            .Where(r => r.RunStatus != BenchmarkRun.Running)
            .OrderByDescending(r => r.Attempt.Sent)
            .Select(AnonymizeForSharing)
            .ToArray();
        var envelope = new DetailedBenchmarkExport(ExportSchemaVersion, DateTimeOffset.UtcNow, sanitized);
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
                throw new InvalidDataException("Usá un archivo de «Exportar JSON detallado». Los archivos para compartir se abren en Comunidad.");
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
                    raw.Attempt.Sent == default || raw.RunStatus == BenchmarkRun.Running ||
                    raw.Evaluation?.QualityPct != null && (!raw.IsOptimization || raw.Evaluation.ValidQuality is null))
                {
                    invalid++;
                    continue;
                }

                var clean = PrepareImport(raw);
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

    internal static SkillOption[] DiscoverSkills(string? customFolder = null, string? projectFolder = null)
    {
        var roots = new List<(string Path, string Label, bool IncludeMarkdownCommands, int MaxDepth)>();
        var addedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddRoot(string? path, string label, bool includeCommands = false, int maxDepth = 4)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path);
                if (Directory.Exists(full) && addedRoots.Add(full))
                    roots.Add((full, label, includeCommands, maxDepth));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }

        // 1. Project-local skills & commands always come first when a project is selected.
        if (!string.IsNullOrWhiteSpace(projectFolder) && Directory.Exists(projectFolder))
        {
            AddRoot(Path.Combine(projectFolder, ".claude", "skills"), "Proyecto · Claude", maxDepth: 5);
            AddRoot(Path.Combine(projectFolder, ".claude", "commands"), "Proyecto · Comandos", includeCommands: true, maxDepth: 3);
            AddRoot(Path.Combine(projectFolder, ".agents", "skills"), "Proyecto", maxDepth: 5);
            AddRoot(Path.Combine(projectFolder, ".codex", "skills"), "Proyecto · Codex", maxDepth: 5);
            AddRoot(Path.Combine(projectFolder, ".cursor", "skills"), "Proyecto", maxDepth: 4);
            AddRoot(Path.Combine(projectFolder, ".gemini", "skills"), "Proyecto", maxDepth: 4);
            AddRoot(Path.Combine(projectFolder, "skills"), "Proyecto", maxDepth: 4);
        }

        if (!string.IsNullOrWhiteSpace(customFolder) && Directory.Exists(customFolder))
        {
            AddRoot(customFolder, "Carpeta elegida", includeCommands: false, maxDepth: 5);
        }
        else
        {
            // Look for sibling/local skills library first, then standard agent skill directories
            for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var nested = Path.Combine(dir.FullName, "skills", "skills");
                if (Directory.Exists(nested)) { AddRoot(nested, "Local", maxDepth: 4); break; }
                var direct = Path.Combine(dir.FullName, "skills");
                if (Directory.Exists(direct) && File.Exists(Path.Combine(direct, "README.md"))) { AddRoot(direct, "Local", maxDepth: 4); break; }
            }
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var claudeHome = AppConfig.Current.ResolveClaudeHome();
            AddRoot(Path.Combine(claudeHome, "skills"), "Claude Code", maxDepth: 5);
            AddRoot(Path.Combine(claudeHome, "commands"), "Claude · Comandos", includeCommands: true, maxDepth: 3);
            AddRoot(Path.Combine(claudeHome, "plugins", "cache"), "Claude · Plugins", maxDepth: 6);
            AddRoot(Path.Combine(profile, ".claude", "skills"), "Claude Code", maxDepth: 5);
            AddRoot(Path.Combine(profile, ".claude", "commands"), "Claude · Comandos", includeCommands: true, maxDepth: 3);
            AddRoot(Path.Combine(profile, ".claude", "plugins", "cache"), "Claude · Plugins", maxDepth: 6);
            AddRoot(Path.Combine(profile, ".agents", "skills"), "Agentes", maxDepth: 5);
            AddRoot(Path.Combine(profile, ".codex", "skills"), "Codex", maxDepth: 5);
            AddRoot(Path.Combine(profile, ".gemini", "antigravity", "skills"), "Antigravity", maxDepth: 5);
        }

        var found = new List<SkillOption>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIdentity = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rootPath, sourceLabel, includeCommands, maxDepth) in roots)
        {
            var visitedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ScanSkillsDirectory(rootPath, rootPath, sourceLabel, includeCommands, depth: 0, maxDepth, found, seenPaths, seenIdentity, visitedDirs);
            if (found.Count >= MaxDiscoveredSkills) break;
        }
        return found
            .OrderByDescending(s => s.SourceLabel.StartsWith("Proyecto", StringComparison.Ordinal))
            .ThenBy(s => s.Group, TextOrder)
            .ThenBy(s => s.Name, TextOrder)
            .ToArray();
    }

    private static string ResolveCanonicalDirectory(DirectoryInfo info)
    {
        try
        {
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                return Path.GetFullPath(target.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return Path.GetFullPath(info.FullName);
    }

    private static void TryAddSkillFile(
        string rootPath, string filePath, string skillName, string entryPath, string sourceLabel,
        List<SkillOption> found, HashSet<string> seenPaths, HashSet<string> seenIdentity)
    {
        if (found.Count >= MaxDiscoveredSkills) return;
        var cleanName = skillName.Trim();
        if (!SafeSkillDirPattern.IsMatch(cleanName)) return;
        var full = Path.GetFullPath(filePath);
        if (!seenPaths.Add(full)) return;
        var bytes = File.ReadAllBytes(full);
        if (bytes.Length == 0 || bytes.Length > MaxSkillFileBytes) return;
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        // Avoid duplicate entries when ~/.claude/skills/<x> symlinks directly to ~/.agents/skills/<x>
        if (!seenIdentity.Add($"{cleanName}\0{hash}")) return;
        // A skill's entry is its directory, whereas a Markdown command is the file itself.
        var rel = Path.GetRelativePath(rootPath, entryPath);
        var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var group = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[0]) && parts[0] != "."
            ? $"{sourceLabel} · {parts[0]}"
            : sourceLabel;
        found.Add(new SkillOption(cleanName, full, hash, sourceLabel, group));
    }

    private static void ScanSkillsDirectory(
        string rootPath, string dir, string sourceLabel, bool includeCommands,
        int depth, int maxDepth, List<SkillOption> found, HashSet<string> seenPaths,
        HashSet<string> seenIdentity, HashSet<string> visitedDirs)
    {
        if (depth > maxDepth || found.Count >= MaxDiscoveredSkills) return;
        try
        {
            var info = new DirectoryInfo(dir);
            if (!info.Exists) return;
            var canonical = ResolveCanonicalDirectory(info);
            if (!visitedDirs.Add(canonical)) return;

            var skillFile = Path.Combine(dir, "SKILL.md");
            if (File.Exists(skillFile))
            {
                TryAddSkillFile(rootPath, skillFile, Path.GetFileName(dir), dir, sourceLabel, found, seenPaths, seenIdentity);
                return;
            }

            if (includeCommands)
            {
                foreach (var mdFile in Directory.EnumerateFiles(dir, "*.md"))
                {
                    var stem = Path.GetFileNameWithoutExtension(mdFile);
                    if (string.Equals(stem, "README", StringComparison.OrdinalIgnoreCase)) continue;
                    TryAddSkillFile(rootPath, mdFile, stem, mdFile, sourceLabel, found, seenPaths, seenIdentity);
                    if (found.Count >= MaxDiscoveredSkills) return;
                }
            }

            foreach (var child in Directory.EnumerateDirectories(dir))
            {
                var leaf = Path.GetFileName(child);
                if (leaf.StartsWith('.') || leaf is "node_modules" or "bin" or "obj" or "__pycache__") continue;
                ScanSkillsDirectory(rootPath, child, sourceLabel, includeCommands, depth + 1, maxDepth, found, seenPaths, seenIdentity, visitedDirs);
                if (found.Count >= MaxDiscoveredSkills) return;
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

    internal static string SkillsDigest(IEnumerable<SkillOption> skills) => SkillsFullDigest(skills)[..10];

    // El historial guarda nombres, nunca rutas. Las corridas antiguas solo tienen una etiqueta abreviada.
    // La etiqueta puede sugerir una selección, pero solo una huella coincidente permite restaurarla.
    internal static string[]? MatchPreviousSkills(SkillOption[] catalog, string[]? names, string? label, string? digest)
    {
        if (catalog.Length == 0 || digest?.Length is not (10 or 64)) return null;
        var available = catalog.Select(s => s with { Name = SkillFolderName(s.Name) }).ToArray();
        var candidates = new List<SkillOption[]>();
        var requested = names is { Length: > 0 } ? names : label?.Split(" + ", StringSplitOptions.RemoveEmptyEntries);
        if (requested is { Length: > 0 })
        {
            var wanted = requested.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matching = available.Where(s => wanted.Contains(s.Name)).ToArray();
            if (matching.Length == wanted.Count) candidates.Add(matching);
        }
        if (names is not { Length: > 0 })
        {
            candidates.Add(available);
            candidates.AddRange(available.GroupBy(s => s.Group, StringComparer.OrdinalIgnoreCase).Select(g => g.ToArray()));
            candidates.AddRange(available.Select(s => new[] { s }));
        }
        return candidates.FirstOrDefault(set => SkillsFullDigest(set).StartsWith(digest, StringComparison.OrdinalIgnoreCase))
            ?.Select(s => s.FilePath).ToArray();
    }

    private static string SkillFolderName(string name) => Regex.Replace(name, @"[^a-zA-Z0-9._-]", "-").TrimEnd('.');

    internal static string SelectedSkillsDigest(IEnumerable<SkillOption> skills) =>
        SkillsFullDigest(skills.Select(s => s with { Name = SkillFolderName(s.Name) }).DistinctBy(s => (s.Name, s.ContentHash)));

    private static string SkillsFullDigest(IEnumerable<SkillOption> skills)
    {
        var input = new StringBuilder();
        foreach (var skill in skills.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            input.Append(skill.Name).Append(':').Append(skill.ContentHash).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.ToString()))).ToLowerInvariant();
    }

    internal static Dictionary<string, StagedSkillBundle> StageQueueSkills(
        IEnumerable<PersistedQueueItem> items, string[] sharedPaths, IReadOnlyDictionary<string, SkillOption> catalog,
        string root, CancellationToken token)
    {
        var bySelection = new Dictionary<string, StagedSkillBundle>(StringComparer.OrdinalIgnoreCase);
        var byItem = new Dictionary<string, StagedSkillBundle>();
        var allSkills = catalog.Values.ToArray();
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            if (!item.WithSkills) continue;
            var skills = item.ResolveSkills(catalog, sharedPaths);
            var key = string.Join("|", skills.Select(skill => skill.FilePath));
            if (!bySelection.TryGetValue(key, out var bundle))
            {
                bundle = StageSkillsBundle(skills, Path.Combine(root, $"skills-bundle-{bySelection.Count}"), allSkills);
                bySelection.Add(key, bundle);
            }
            if (item.SkillsDigest is { } expected && !string.Equals(expected, bundle.FullDigest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Cambió el contenido de las skills. Restaurá la versión original o prepará otra tanda.");
            byItem.Add(item.ItemId, bundle);
        }
        return byItem;
    }

    internal static StagedSkillBundle StageSkillsBundle(
        IReadOnlyList<SkillOption> selected, string destinationDir, IReadOnlyList<SkillOption>? allDiscovered = null)
    {
        var bundle = new Dictionary<string, (SkillOption Skill, byte[] Bytes)>(StringComparer.OrdinalIgnoreCase);
        foreach (var skill in selected.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            var safeName = SkillFolderName(skill.Name);
            if (safeName.Length == 0)
                throw new InvalidDataException("Se encontró una skill sin nombre de carpeta válido.");
            var bytes = File.ReadAllBytes(skill.FilePath);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (bundle.TryGetValue(safeName, out var other))
            {
                if (other.Skill.ContentHash == hash) continue;
                throw new InvalidDataException($"Hay dos versiones de la skill «{safeName}». Elegí una sola para la prueba.");
            }
            bundle.Add(safeName, (skill with { Name = safeName, ContentHash = hash }, bytes));
        }

        Directory.CreateDirectory(destinationDir);
        foreach (var (name, item) in bundle)
        {
            var targetDir = Path.Combine(destinationDir, name);
            Directory.CreateDirectory(targetDir);
            File.WriteAllBytes(Path.Combine(targetDir, "SKILL.md"), item.Bytes);
        }
        var staged = bundle.Values.Select(b => b.Skill).ToArray();
        var combinedHash = SkillsFullDigest(staged);
        var label = FormatSkillsLabel(staged, allDiscovered);
        return new StagedSkillBundle(label, combinedHash[..10], destinationDir, combinedHash, staged.Select(s => s.Name).ToArray());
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

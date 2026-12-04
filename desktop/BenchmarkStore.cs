using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static AIUsage.Formatters;

namespace AIUsage;

internal static class BenchmarkStore
{
    internal static readonly string BenchmarkFile = Path.Combine(
        Path.GetDirectoryName(Collector.Recordings)!, "benchmarks.json");

    internal static readonly string BenchmarkJobs = Path.Combine(
        Path.GetDirectoryName(Collector.Recordings)!, "benchmark-jobs");

    internal static readonly string BenchmarkArtifacts = Path.Combine(
        Path.GetDirectoryName(Collector.Recordings)!, "benchmark-artifacts");

    private static readonly Regex SemverPattern = new(@"(\d+)\.(\d+)\.(\d+)", RegexOptions.Compiled);
    private static readonly Regex SafeSkillDirPattern = new(@"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,79}$", RegexOptions.Compiled);
    private static readonly object StoreSync = new();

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
        return new Version(major, minor, patch) >= new Version(1, 5, 19);
    }

    internal static List<BenchmarkRun> Read()
    {
        lock (StoreSync)
        {
            return ReadUnlocked();
        }
    }

    private static List<BenchmarkRun> ReadUnlocked() => File.Exists(BenchmarkFile)
        ? JsonSerializer.Deserialize<List<BenchmarkRun>>(File.ReadAllText(BenchmarkFile)) ?? []
        : [];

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
            return true;
        }
    }

    internal static void ClearAll()
    {
        lock (StoreSync)
        {
            using var updateLock = AcquireFileLock();
            WriteLocked([]);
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

    internal static (int? Passed, int? Total, string? Detail) ReadHarborCtrfSummary(string trialDirectory)
    {
        var ctrf = Path.Combine(trialDirectory, "verifier", "ctrf.json");
        if (!File.Exists(ctrf)) return (null, null, null);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(ctrf));
            var results = doc.RootElement.Get("results");
            var summary = results.Get("summary");
            var total = (int?)(summary.Count("tests"));
            var passed = (int?)(summary.Count("passed"));
            var failedNames = results.Rows("tests")
                .Where(t => !string.Equals(t.Text("status"), "passed", StringComparison.OrdinalIgnoreCase))
                .Select(t =>
                {
                    var name = t.Text("name")?.Split("::").LastOrDefault() ?? "test";
                    var trace = t.Text("trace") ?? "";
                    var reason = trace.Split('\n').LastOrDefault(l => l.TrimStart().StartsWith("E ", StringComparison.Ordinal))?.Trim();
                    return string.IsNullOrEmpty(reason) ? name : $"{name}: {reason[2..].Trim()}";
                })
                .Take(4)
                .ToArray();
            string? detail = failedNames.Length > 0
                ? string.Join(" | ", failedNames)
                : total is > 0 ? $"{passed ?? 0}/{total} tests aprobados" : null;
            return (passed, total, detail);
        }
        catch { return (null, null, null); }
    }

    private static void WriteLocked(List<BenchmarkRun> rows)
    {
        var temp = BenchmarkFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(rows));
        File.Move(temp, BenchmarkFile, overwrite: true);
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
                            found.Add(new SkillOption(name, full, dir, hash, sourceLabel, group));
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
                    activated.Length > 0 ? activated : null);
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

    internal static SkillDeltaRow[] ComputeSkillDeltas(IEnumerable<BenchmarkRun> runs)
    {
        var list = runs.ToArray();
        var baselines = list
            .Where(r => !r.Attempt.HasSkills)
            .GroupBy(r => (r.Task, r.Attempt.Provider, Plan: r.Attempt.Plan ?? "", r.Attempt.Pool, r.Attempt.Model, r.Attempt.Effort,
                Method: r.Evaluation?.Method ?? "Registro manual", Scope: r.Attempt.Scope ?? "Prompt"))
            .ToDictionary(g => g.Key, g => g.ToArray());

        var skillGroups = list
            .Where(r => r.Attempt.HasSkills)
            .GroupBy(r => (r.Task, r.Attempt.Provider, Plan: r.Attempt.Plan ?? "", r.Attempt.Pool, r.Attempt.Model, r.Attempt.Effort,
                Method: r.Evaluation?.Method ?? "Registro manual", Scope: r.Attempt.Scope ?? "Prompt",
                Skills: r.Attempt.NormalizedSkills, Hash: r.Attempt.SkillsHash ?? ""));

        var results = new List<SkillDeltaRow>();
        foreach (var group in skillGroups)
        {
            var baseKey = (group.Key.Task, group.Key.Provider, group.Key.Plan, group.Key.Pool, group.Key.Model,
                group.Key.Effort, group.Key.Method, group.Key.Scope);
            if (!baselines.TryGetValue(baseKey, out var baseRuns)) continue;
            var skillRuns = group.ToArray();

            var baseEval = baseRuns.Count(r => r.Passed.HasValue);
            var skillEval = skillRuns.Count(r => r.Passed.HasValue);
            var basePass = baseRuns.Count(r => r.Passed == true);
            var skillPass = skillRuns.Count(r => r.Passed == true);
            var passComp = $"{basePass}/{baseEval} → {skillPass}/{skillEval}";
            var passDelta = baseEval > 0 && skillEval > 0
                ? FormatSignedPp((100.0 * skillPass / skillEval) - (100.0 * basePass / baseEval))
                : "—";

            var baseShort = MedianObserved(baseRuns.Select(r => r.Attempt.Short));
            var skillShort = MedianObserved(skillRuns.Select(r => r.Attempt.Short));
            var shortDelta = baseShort.HasValue && skillShort.HasValue ? FormatSignedPp(skillShort.Value - baseShort.Value) : "—";

            var baseWeek = MedianObserved(baseRuns.Select(r => r.Attempt.Week));
            var skillWeek = MedianObserved(skillRuns.Select(r => r.Attempt.Week));
            var weekDelta = baseWeek.HasValue && skillWeek.HasValue ? FormatSignedPp(skillWeek.Value - baseWeek.Value) : "—";

            var baseCalls = MedianNullable(baseRuns.Select(r => r.Attempt.Calls.HasValue ? (double?)r.Attempt.Calls.Value : null));
            var skillCalls = MedianNullable(skillRuns.Select(r => r.Attempt.Calls.HasValue ? (double?)r.Attempt.Calls.Value : null));
            var callsDelta = baseCalls.HasValue && skillCalls.HasValue
                ? (skillCalls.Value - baseCalls.Value).ToString("+0.#;-0.#;0", Locale)
                : "—";

            var baseTime = Median(baseRuns.Select(r => (double)r.Attempt.DurationMs));
            var skillTime = Median(skillRuns.Select(r => (double)r.Attempt.DurationMs));
            var diffSec = (skillTime - baseTime) / 1000.0;
            var timeDelta = Math.Abs(diffSec) < 1 ? "0 s" : $"{diffSec:+0;-0;0} s";

            var caches = baseRuns.Concat(skillRuns)
                .Where(r => r.Attempt.CacheHitPct.HasValue)
                .Select(r => r.Attempt.CacheHitPct!.Value).ToArray();
            var cacheAudit = caches.Length == 0 ? "—"
                : caches.Max() <= 1.0 ? "Limpia (≤1 %)"
                : $"Máx. {Percent(caches.Max())}";

            var skillTag = string.IsNullOrEmpty(group.Key.Hash)
                ? group.Key.Skills
                : $"{group.Key.Skills} (#{group.Key.Hash[..Math.Min(6, group.Key.Hash.Length)]})";

            results.Add(new SkillDeltaRow(
                group.Key.Task,
                $"{group.Key.Model} · {group.Key.Effort}",
                $"{group.Key.Provider} · {(string.IsNullOrEmpty(group.Key.Plan) ? "sin plan" : group.Key.Plan)}",
                skillTag,
                passComp,
                passDelta,
                shortDelta,
                weekDelta,
                callsDelta,
                timeDelta,
                cacheAudit));
        }
        return results.OrderBy(r => r.Task, TextOrder).ThenBy(r => r.Setup, TextOrder).ToArray();
    }

    internal static double? MedianObserved(IEnumerable<BenchmarkReading> readings)
    {
        var values = readings.Where(r => r.Status == "observed" && r.Drop.HasValue).Select(r => r.Drop!.Value).ToArray();
        return values.Length == 0 ? null : Median(values);
    }

    internal static double? MedianNullable(IEnumerable<double?> values)
    {
        var arr = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        return arr.Length == 0 ? null : Median(arr);
    }

    internal static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2.0;
    }

    private static string FormatSignedPp(double value) =>
        Math.Abs(value) < 0.005 ? "0 pp" : value.ToString("+0.##;-0.##;0", Locale) + " pp";
}

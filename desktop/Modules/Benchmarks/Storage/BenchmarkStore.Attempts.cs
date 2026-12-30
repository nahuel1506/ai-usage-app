using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Modules.Benchmarks.Storage;

internal static partial class BenchmarkStore
{
    private static string AttemptsFolder => Path.Combine(Path.GetDirectoryName(BenchmarkFile)!, "benchmark-attempts");
    private static readonly Regex AttemptIdPattern = new(@"\A(?:quotalab|aiusage)-[a-f0-9]{32}\z");

    internal static string? AttemptFile(string? runId, string extension) =>
        runId is not null && AttemptIdPattern.IsMatch(runId) ? Path.Combine(AttemptsFolder, runId + extension) : null;

    internal static void DeleteAttemptFiles(string? runId)
    {
        foreach (var extension in new[] { ".txt", ".json", ".tmp" })
        {
            if (AttemptFile(runId, extension) is not { } path) continue;
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static (bool Changed, bool Waiting) ReconcileAttempts(Func<BenchmarkRun, BenchmarkRun?> readCompleted)
    {
        lock (StoreSync)
        {
            if (!Read().Any(row => row.RunStatus == BenchmarkRun.Running && row.Owner?.IsAlive() != true))
                return (false, false);

            using var updateLock = AcquireFileLock();
            var rows = ReadUnlocked();
            var changed = false;
            var waiting = false;
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                if (row.RunStatus != BenchmarkRun.Running || row.Owner?.IsAlive() == true) continue;
                if (row.Runner?.IsAlive() == true)
                {
                    waiting = true;
                    continue;
                }
                rows[index] = readCompleted(row) ?? row with { RunStatus = BenchmarkRun.Interrupted, Owner = null, Runner = null };
                changed = true;
            }
            if (changed) WriteLocked(rows);
            return (changed, waiting);
        }
    }

    internal static BenchmarkRun? ReadNativeResult(BenchmarkRun pending, string path, int? exitCode = null)
    {
        if (!File.Exists(path)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var result = doc.RootElement;
        var status = result.Text("status");
        if (status is not ("ok" or "timeout" or "error")) return null;

        var usage = result.Get("usage");
        var activated = TextArray(usage, "skills_activated");
        var attempt = pending.Attempt with
        {
            DurationMs = result.Count("duration_ms") ?? pending.Attempt.DurationMs,
            Calls = usage.Count("calls"),
            TokensTotal = usage.Count("total_tokens"),
            CachedTokens = usage.Count("cached_input_tokens"),
            CacheHitPct = usage.Number("cache_hit_rate_pct"),
            CliVersion = usage.Text("cli_version") ?? pending.Attempt.CliVersion,
            ExecutionMode = usage.Text("mode") ?? pending.Attempt.ExecutionMode,
            SkillsActivated = activated.Length > 0 ? activated : null,
            BillingTokens = BenchmarkTokenUsage.From(usage),
        };
        var passed = status switch
        {
            "ok" => result.Get("passed").ValueKind switch
            {
                JsonValueKind.True => (bool?)true,
                JsonValueKind.False => false,
                _ => null,
            },
            "timeout" => false,
            _ => null,
        };
        var passedList = TextArray(result, "passed_tests");
        var failedList = TextArray(result, "failed_tests");
        var unexpectedSkills = TextArray(result, "unexpected_skills");
        var auditWarnings = TextArray(result, "audit_warnings");
        var summary = result.Text("eval_summary") ?? result.Text("error");
        if (failedList.Length > 0) summary += $"\nFallaron: {string.Join(", ", failedList)}";
        if (result.Text("eval_hint") is { Length: > 0 } hint) summary += $"\nError: {hint}";
        if (unexpectedSkills.Length > 0) summary += $"\nAviso skills externas: {string.Join(", ", unexpectedSkills)}";
        if (auditWarnings.Length > 0) summary += $"\nAuditoría: {auditWarnings.Length} comando(s) con referencia externa";
        int? CountTests(string key) => result.Count(key) is long count && count is >= 0 and <= int.MaxValue
            ? (int)count : null;
        var evaluation = new BenchmarkEvaluation(
            result.Text("method") ?? (status == "timeout" ? "Nativo · tiempo agotado" : "Nativo"),
            CountTests("tests_passed"), CountTests("tests_total"),
            result.Text("task_ref"), null, summary, result.Text("artifacts_dir"), result.Text("entry_file"),
            passedList.Length > 0 ? passedList : null, failedList.Length > 0 ? failedList : null,
            pending.IsOptimization && status == "ok" ? result.Number("quality_pct") : null);
        if (pending.IsOptimization && status == "ok" && evaluation.ValidQuality is null)
        {
            evaluation = evaluation with { QualityPct = null };
            passed = null;
        }
        if (pending.IsOptimization && evaluation.ValidQuality.HasValue &&
            result.Get("case_quality") is { ValueKind: JsonValueKind.Array } scores && scores.GetArrayLength() == 12)
        {
            var detailed = evaluation with
            {
                CaseQuality = scores.EnumerateArray().Select(value => value.ValueKind switch
                {
                    JsonValueKind.Null => (double?)null,
                    JsonValueKind.Number when value.TryGetDouble(out var n) => n,
                    _ => double.NaN
                }).ToArray()
            };
            if (detailed.HasCaseQuality) evaluation = detailed;
        }
        var runStatus = status switch
        {
            "ok" when pending.IsOptimization && evaluation.QualityPct is null => "Calidad ausente o inválida",
            "ok" => passed is null ? BenchmarkRun.VisualReview : null,
            "timeout" => "Tiempo agotado",
            _ => result.Text("error") ?? (exitCode.HasValue ? $"Error ({exitCode})" : "Error de ejecución"),
        };
        var protocol = pending.Protocol?.CompleteNative(result);
        return pending with { Attempt = attempt, Passed = passed, Evaluation = evaluation, RunStatus = runStatus,
            Protocol = protocol, Owner = null, Runner = null };
    }

    private static string[] TextArray(JsonElement source, string name) =>
        source.Rows(name).Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray();
}

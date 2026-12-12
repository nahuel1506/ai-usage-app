using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal static class BenchmarkDecisions
{
    private static bool Rated(BenchmarkRun r) =>
        r.BelongsTo(r.AccountKey) && r.Passed.HasValue && string.IsNullOrEmpty(r.RunStatus) &&
        (r.Task.StartsWith("native/", StringComparison.Ordinal) || r.Task.StartsWith("terminal-bench@", StringComparison.Ordinal)) &&
        BenchmarkRun.IsTaskDigest(r.TaskVersion) && !string.IsNullOrWhiteSpace(r.Attempt.Model) &&
        !string.IsNullOrWhiteSpace(r.Attempt.CliVersion) && !string.IsNullOrWhiteSpace(r.Attempt.ExecutionMode) &&
        r.Attempt.Ended > r.Attempt.Sent &&
        (!r.Attempt.HasSkills || !string.IsNullOrWhiteSpace(r.Attempt.SkillsHash)) &&
        (r.Evaluation is { Total: > 0, Completed: not null } ||
            r.Task.StartsWith("terminal-bench@", StringComparison.Ordinal) && r.Evaluation is { Total: null, Completed: null }) &&
        BenchmarkLeaderboardEngine.RunScorePct(r).HasValue;

    private static (string Model, string Effort, string? Bundle) Setup(BenchmarkRun r) => (r.Attempt.Model,
        VersusEngine.NormalizeEffortKey(r.Attempt.Effort), r.Attempt.HasSkills ? r.Attempt.SkillsHash : null);

    // Select one observed revision per task before comparing configurations. A different
    // rubric or runner changes the experiment, even when the task ID stayed the same.
    private static BenchmarkRun[] LatestRevision(IEnumerable<BenchmarkRun> runs)
    {
        var ordered = runs.OrderByDescending(r => r.Attempt.Sent).ToArray();
        if (ordered.Length == 0) return [];
        var newest = ordered[0];
        static string? Method(BenchmarkRun r) => r.Evaluation?.Method?.Replace(" · reanudada", "", StringComparison.Ordinal);
        return ordered.Where(r => r.TaskVersion == newest.TaskVersion && r.Evaluation?.Total == newest.Evaluation?.Total
            && Method(r) == Method(newest)).ToArray();
    }

    internal static string? Difficulty(IEnumerable<BenchmarkRun> history)
    {
        var latestGroup = history.Where(Rated)
            .GroupBy(r => (r.AccountKey, r.Attempt.Provider, r.Attempt.Pool, r.Attempt.ComparisonPlan,
                r.Attempt.ExecutionMode, r.Attempt.CliVersion))
            .MaxBy(g => g.Max(r => r.Attempt.Sent));
        if (latestGroup is null) return null;
        var runs = LatestRevision(latestGroup);
        var setups = runs.GroupBy(Setup).ToArray();
        var average = setups.Average(g => g.Average(r => BenchmarkLeaderboardEngine.RunScorePct(r)!.Value));
        var result = runs[0].IsOptimization
            ? $"{Percent(average)} de calidad media"
            : $"{Percent(100 - average)} de criterios sin resolver";
        var status = setups.Length < 2 ? "Falta otra configuración para comparar."
            : runs.All(r => r.Passed == true && BenchmarkLeaderboardEngine.RunScorePct(r) == 100) ? "Todas pasaron. La tarea no distinguió las configuraciones."
            : setups.Min(g => g.Count()) < 3 ? "Muestra inicial." : "Tres o más corridas por configuración.";
        var attempt = runs[0].Attempt;
        return $"{attempt.Provider} · {attempt.ComparisonPlan} · {result} " +
            $"({runs.Length} {(runs.Length == 1 ? "corrida" : "corridas")}, {setups.Length} {(setups.Length == 1 ? "configuración" : "configuraciones")}). {status}";
    }
}

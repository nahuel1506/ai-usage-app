using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

/// <summary>Ranking, common task selection and median statistics for verified runs.</summary>
internal static class BenchmarkLeaderboardEngine
{
    internal static double? MedianObserved(IEnumerable<BenchmarkRun> runs, bool weekly) =>
        MedianNullable(runs.Select(r => r.Attempt.Measurement(weekly).ObservedDrop));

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

    internal static double? RunScorePct(BenchmarkRun run)
    {
        if (run.RunStatus is BenchmarkRun.Running or BenchmarkRun.Interrupted) return null;
        if (run.IsOptimization) return string.IsNullOrEmpty(run.RunStatus) ? run.Evaluation?.ValidQuality : null;
        if (run.Evaluation is { Completed: { } c, Total: { } total })
            return total > 0 && c >= 0 && c <= total ? 100.0 * c / total : null;
        if (run.Passed.HasValue)
            return run.Passed.Value ? 100.0 : 0.0;
        return null;
    }

    internal static BenchmarkRun[] CommonTaskRuns(IReadOnlyList<LeaderboardEntry> entries)
    {
        if (entries.Count < 2) return [];
        static (string Task, string? Version, int? Checks) Identity(BenchmarkRun run) =>
            (run.Task.ToUpperInvariant(), run.TaskVersion, run.Evaluation?.Total);

        var evaluated = entries.Select(entry => entry.Runs
            .Where(run => run.TaskVersion is not null && RunScorePct(run).HasValue).ToArray()).ToArray();
        var common = evaluated[0].Select(Identity).ToHashSet();
        foreach (var runs in evaluated.Skip(1))
            common.IntersectWith(runs.Select(Identity));
        return evaluated.SelectMany(runs => runs).Where(run => common.Contains(Identity(run))).ToArray();
    }

    internal static LeaderboardEntry[] ComputeLeaderboard(
        IEnumerable<BenchmarkRun> runs,
        string axisMode,
        int minRuns,
        IReadOnlyDictionary<string, BenchmarkApiCost>? apiCosts = null,
        IReadOnlyDictionary<string, WeeklyCalibrationPool>? weeklyCalibration = null)
    {
        var allFiltered = runs.ToArray();
        var calibration = weeklyCalibration ?? BenchmarkWeeklyCalibration.BuildMap(allFiltered);
        var grouped = allFiltered
            .GroupBy(r => (
                Provider: r.Attempt.Provider,
                Plan: r.Attempt.ComparisonPlan,
                r.Attempt.Pool,
                Hash: r.Attempt.HasSkills ? r.Attempt.SkillsHash ?? "" : "",
                Model: string.IsNullOrWhiteSpace(r.Attempt.Model) ? "Sin modelo" : r.Attempt.Model,
                Effort: string.IsNullOrWhiteSpace(r.Attempt.Effort) ? "Por defecto" : EffortLabel(r.Attempt.Effort),
                HasSkills: r.Attempt.HasSkills,
                SkillsGroup: r.Attempt.HasSkills ? r.Attempt.NormalizedSkills : "Sin skills"))
            .Select(g =>
            {
                var list = g.OrderByDescending(r => r.Attempt.Sent).ToArray();
                var scored = list
                    .Select(r => (Run: r, Score: RunScorePct(r)))
                    .Where(x => x.Score.HasValue)
                    .ToArray();

                double scorePct = 0;
                double? stdDev = null;
                if (scored.Length > 0)
                {
                    var byTask = scored
                        .GroupBy(x => x.Run.Task, StringComparer.OrdinalIgnoreCase)
                        .Select(tg => tg.Average(x => x.Score!.Value))
                        .ToArray();
                    scorePct = byTask.Average();
                    if (scored.Length >= 2)
                    {
                        var mean = scored.Average(x => x.Score!.Value);
                        var variance = scored.Average(x => Math.Pow(x.Score!.Value - mean, 2));
                        stdDev = Math.Sqrt(variance);
                    }
                }

                var med5h = MedianObserved(list, weekly: false);
                var obs5h = list.Count(r => r.Attempt.Measurement(false).ObservedDrop.HasValue);
                var weekResolved = BenchmarkWeeklyCalibration.ResolveGroup(list, calibration);
                var medWeek = weekResolved.MedianEffective;
                var obsWeek = list.Count(r => r.Attempt.Measurement(true).ObservedDrop.HasValue);
                var medDur = Median(list.Select(r => (double)r.Attempt.DurationMs));
                var caches = list.Where(r => r.Attempt.CacheHitPct.HasValue).Select(r => r.Attempt.CacheHitPct!.Value).ToArray();
                double? avgCache = caches.Length > 0 ? caches.Average() : null;

                var priced = apiCosts is null ? []
                    : list.Select(r => r.RunId is not null && apiCosts.TryGetValue(r.RunId, out var c) ? c : null)
                        .OfType<BenchmarkApiCost>().ToArray();
                double? medApiLow = priced.Length > 0 ? Median(priced.Select(c => c.Low)) : null;
                double? medApiHigh = priced.Length > 0 ? Median(priced.Select(c => c.High)) : null;

                var activatedSet = list
                    .SelectMany(r => r.Attempt.SkillsActivated ?? [])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var shortSkill = !g.Key.HasSkills
                    ? "Sin skills"
                    : activatedSet.Length > 0
                        ? $"Con skills ({activatedSet.Length} usadas)"
                        : "Con skills";
                var skillHint = !g.Key.HasSkills
                    ? "Sin skills (baseline limpio)"
                    : $"Pack: {g.Key.SkillsGroup}" + (activatedSet.Length > 0 ? $"\nActivadas: {string.Join(", ", activatedSet)}" : "");

                if (g.Key.Hash.Length > 0) skillHint += $"\nVersión: #{g.Key.Hash}";
                var key = $"{g.Key.Provider}|{g.Key.Plan}|{g.Key.Pool}|{g.Key.Model}|{g.Key.Effort}|{g.Key.SkillsGroup}|{g.Key.Hash}";
                var distinctTasks = scored
                    .Select(x => x.Run.Task)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                var withTests = scored
                    .Where(x => !x.Run.IsOptimization && x.Run.Evaluation is { Completed: not null, Total: > 0 })
                    .ToArray();
                double? avgTestsPassed = null;
                int? singleTaskTestTotal = null;
                if (distinctTasks == 1 && withTests.Length > 0)
                {
                    var expectedTotal = withTests[0].Run.Evaluation!.Total!.Value;
                    if (withTests.All(x => x.Run.Evaluation!.Total == expectedTotal))
                    {
                        avgTestsPassed = withTests.Average(x => (double)x.Run.Evaluation!.Completed!.Value);
                        singleTaskTestTotal = expectedTotal;
                    }
                }

                return new LeaderboardEntry(
                    key,
                    Rank: 0,
                    g.Key.Provider,
                    g.Key.Model,
                    g.Key.Effort,
                    EffortRank(g.Key.Effort),
                    shortSkill,
                    skillHint,
                    g.Key.HasSkills,
                    scorePct,
                    stdDev,
                    scored.Length,
                    list.Length,
                    scored.Count(x => x.Run.IsOptimization ? x.Score == 100 : x.Run.Passed == true),
                    distinctTasks,
                    avgTestsPassed,
                    singleTaskTestTotal,
                    med5h,
                    obs5h,
                    medWeek,
                    obsWeek,
                    medDur,
                    avgCache,
                    list,
                    medApiLow,
                    medApiHigh,
                    priced.Length,
                    weekResolved.IsEstimated,
                    weekResolved.IsSubOnePct,
                    weekResolved.MedianRaw,
                    weekResolved.CalibrationNote);
            })
            .Where(e => e.TotalRuns >= Math.Max(1, minRuns) && (minRuns <= 1 || e.EvaluatedCount >= minRuns))
            .OrderByDescending(e => e.EvaluatedCount > 0)
            .ThenByDescending(e => Math.Round(e.ScorePct, 2))
            .ThenBy(e => axisMode switch
            {
                "week" => e.MedianWeek ?? double.MaxValue,
                "api" => e.MedianApiLow ?? double.MaxValue,
                _ => e.Median5h ?? double.MaxValue,
            })
            .ThenBy(e => e.MedianDurationMs)
            .ToArray();

        for (var i = 0; i < grouped.Length; i++)
            grouped[i] = grouped[i] with { Rank = i + 1 };
        return grouped;
    }
}

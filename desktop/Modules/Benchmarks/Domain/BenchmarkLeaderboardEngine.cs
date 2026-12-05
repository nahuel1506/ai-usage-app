using static AIUsage.Core.Formatting.Formatters;

namespace AIUsage.Modules.Benchmarks.Domain;

/// <summary>
/// Pure non-UI, non-I/O calculation engine for benchmark leaderboard ranking,
/// skill A/B deltas, and robust median statistics.
/// </summary>
internal static class BenchmarkLeaderboardEngine
{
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

            var skillTag = string.IsNullOrEmpty(group.Key.Hash)
                ? group.Key.Skills
                : $"{group.Key.Skills} (#{group.Key.Hash[..Math.Min(6, group.Key.Hash.Length)]})";

            results.Add(new SkillDeltaRow(
                group.Key.Task,
                $"{group.Key.Model} · {group.Key.Effort}",
                skillTag,
                passComp,
                passDelta,
                shortDelta,
                weekDelta,
                callsDelta,
                timeDelta));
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

    internal static double? RunScorePct(BenchmarkRun run)
    {
        if (run.Evaluation is { Completed: { } c, Total: > 0 } ev)
            return Math.Clamp(100.0 * c / ev.Total.Value, 0, 100);
        if (run.Passed.HasValue)
            return run.Passed.Value ? 100.0 : 0.0;
        return null;
    }

    internal static LeaderboardEntry[] ComputeLeaderboard(
        IEnumerable<BenchmarkRun> runs,
        string axisMode,
        int minRuns,
        IReadOnlyDictionary<string, BenchmarkApiCost>? apiCosts = null)
    {
        var grouped = runs
            .GroupBy(r => (
                Provider: r.Attempt.Provider,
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

                var med5h = MedianObserved(list.Select(r => r.Attempt.Short));
                var obs5h = list.Count(r => r.Attempt.Short.Status == "observed" && r.Attempt.Short.Drop.HasValue);
                var medWeek = MedianObserved(list.Select(r => r.Attempt.Week));
                var obsWeek = list.Count(r => r.Attempt.Week.Status == "observed" && r.Attempt.Week.Drop.HasValue);
                var medDur = Median(list.Select(r => (double)r.Attempt.DurationMs));
                var caches = list.Where(r => r.Attempt.CacheHitPct.HasValue).Select(r => r.Attempt.CacheHitPct!.Value).ToArray();
                double? avgCache = caches.Length > 0 ? caches.Average() : null;

                var priced = apiCosts is null ? []
                    : list.Select(r => r.RunId is not null && apiCosts.TryGetValue(r.RunId, out var c) ? c : null)
                        .OfType<BenchmarkApiCost>().ToArray();
                double? medApiLow = priced.Length > 0 ? Median(priced.Select(c => c.Low)) : null;
                double? medApiHigh = priced.Length > 0 ? Median(priced.Select(c => c.High)) : null;

                var shortSkill = !g.Key.HasSkills
                    ? "Sin skills"
                    : g.Key.SkillsGroup.Length > 20 ? g.Key.SkillsGroup[..18] + "…" : g.Key.SkillsGroup;
                var activatedSet = list
                    .SelectMany(r => r.Attempt.SkillsActivated ?? [])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var skillHint = !g.Key.HasSkills
                    ? "Sin skills (baseline limpio)"
                    : $"Pack: {g.Key.SkillsGroup}" + (activatedSet.Length > 0 ? $"\nActivadas: {string.Join(", ", activatedSet)}" : "");

                var key = $"{g.Key.Provider}|{g.Key.Model}|{g.Key.Effort}|{g.Key.SkillsGroup}";
                var testsPassed = list.Where(r => r.Evaluation is { Completed: not null, Total: > 0 }).Sum(r => r.Evaluation!.Completed!.Value);
                var testsTotal = list.Where(r => r.Evaluation is { Completed: not null, Total: > 0 }).Sum(r => r.Evaluation!.Total!.Value);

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
                    list.Count(r => r.Passed == true),
                    testsPassed,
                    testsTotal,
                    med5h,
                    obs5h,
                    medWeek,
                    obsWeek,
                    medDur,
                    avgCache,
                    list,
                    medApiLow,
                    medApiHigh,
                    priced.Length);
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

    private static string FormatSignedPp(double value) =>
        Math.Abs(value) < 0.005 ? "0 pp" : value.ToString("+0.##;-0.##;0", Locale) + " pp";
}

using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

/// <summary>
/// Pure non-UI, non-I/O calculation engine for benchmark leaderboard ranking,
/// skill A/B deltas, and robust median statistics.
/// </summary>
internal static class BenchmarkLeaderboardEngine
{
    internal static SkillDeltaRow[] ComputeSkillDeltas(
        IEnumerable<BenchmarkRun> runs,
        IReadOnlyDictionary<string, BenchmarkApiCost>? apiCosts = null,
        IReadOnlyDictionary<string, WeeklyCalibrationPool>? weeklyCalibration = null)
    {
        var list = runs.ToArray();
        var calibration = weeklyCalibration ?? BenchmarkWeeklyCalibration.BuildMap(list);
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

            var baseScores = baseRuns.Select(RunScorePct).Where(v => v.HasValue).Select(v => v!.Value).ToArray();
            var skillScores = skillRuns.Select(RunScorePct).Where(v => v.HasValue).Select(v => v!.Value).ToArray();
            var scoreComp = baseScores.Length > 0 && skillScores.Length > 0
                ? $"{Percent(baseScores.Average())} → {Percent(skillScores.Average())}"
                : "—";
            var scoreDelta = baseScores.Length > 0 && skillScores.Length > 0
                ? FormatSignedPp(skillScores.Average() - baseScores.Average())
                : "—";

            var baseShort = MedianObserved(baseRuns.Select(r => r.Attempt.Short));
            var skillShort = MedianObserved(skillRuns.Select(r => r.Attempt.Short));
            var shortDelta = baseShort.HasValue && skillShort.HasValue ? FormatSignedPp(skillShort.Value - baseShort.Value) : "—";

            var baseWeek = BenchmarkWeeklyCalibration.ResolveGroup(baseRuns, calibration).MedianEffective;
            var skillWeek = BenchmarkWeeklyCalibration.ResolveGroup(skillRuns, calibration).MedianEffective;
            var weekDelta = baseWeek.HasValue && skillWeek.HasValue ? FormatSignedPp(skillWeek.Value - baseWeek.Value) : "—";

            var baseApi = MedianApiLow(baseRuns, apiCosts);
            var skillApi = MedianApiLow(skillRuns, apiCosts);
            var apiDelta = baseApi.HasValue && skillApi.HasValue ? FormatSignedUsd(skillApi.Value - baseApi.Value) : "—";

            var baseCalls = MedianNullable(baseRuns.Select(r => r.Attempt.Calls.HasValue ? (double?)r.Attempt.Calls.Value : null));
            var skillCalls = MedianNullable(skillRuns.Select(r => r.Attempt.Calls.HasValue ? (double?)r.Attempt.Calls.Value : null));
            var callsDelta = baseCalls.HasValue && skillCalls.HasValue
                ? (skillCalls.Value - baseCalls.Value).ToString("+0.#;-0.#;0", Locale)
                : "—";

            var baseTime = Median(baseRuns.Select(r => (double)r.Attempt.DurationMs));
            var skillTime = Median(skillRuns.Select(r => (double)r.Attempt.DurationMs));
            var diffSec = (skillTime - baseTime) / 1000.0;
            var timeDelta = Math.Abs(diffSec) < 1 ? "0 s" : $"{diffSec:+0;-0;0} s";

            var activated = skillRuns
                .SelectMany(r => r.Attempt.SkillsActivated ?? [])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var shortSkill = activated.Length > 0
                ? $"{activated.Length} {(activated.Length == 1 ? "usada" : "usadas")}"
                : "Con skills";
            var skillHint = $"Pack: {group.Key.Skills}"
                + (string.IsNullOrEmpty(group.Key.Hash) ? "" : $" (#{group.Key.Hash[..Math.Min(6, group.Key.Hash.Length)]})")
                + (activated.Length > 0 ? $"\nActivadas: {string.Join(", ", activated)}" : "");

            results.Add(new SkillDeltaRow(
                VersusEngine.ShortTaskName(group.Key.Task),
                $"{group.Key.Model} · {EffortLabel(group.Key.Effort)}",
                shortSkill,
                skillHint,
                scoreComp,
                scoreDelta,
                shortDelta,
                weekDelta,
                apiDelta,
                callsDelta,
                timeDelta));
        }
        return results.OrderBy(r => r.Task, TextOrder).ThenBy(r => r.Setup, TextOrder).ToArray();
    }

    private static double? MedianApiLow(BenchmarkRun[] runs, IReadOnlyDictionary<string, BenchmarkApiCost>? apiCosts)
    {
        if (apiCosts is null) return null;
        var vals = runs
            .Select(r => r.RunId is not null && apiCosts.TryGetValue(r.RunId, out var c) ? (double?)c.Low : null)
            .Where(v => v.HasValue)
            .Select(v => v!.Value)
            .ToArray();
        return vals.Length == 0 ? null : Median(vals);
    }

    private static string FormatSignedUsd(double diff)
    {
        if (Math.Abs(diff) < 0.005) return "$0";
        var sign = diff > 0 ? "+" : "−";
        return sign + Money(Math.Abs(diff));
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
        IReadOnlyDictionary<string, BenchmarkApiCost>? apiCosts = null,
        IReadOnlyDictionary<string, WeeklyCalibrationPool>? weeklyCalibration = null)
    {
        var allFiltered = runs.ToArray();
        var calibration = weeklyCalibration ?? BenchmarkWeeklyCalibration.BuildMap(allFiltered);
        var grouped = allFiltered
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
                var weekResolved = BenchmarkWeeklyCalibration.ResolveGroup(list, calibration);
                var medWeek = weekResolved.MedianEffective;
                var obsWeek = list.Count(r => r.Attempt.Week.Status == "observed" && r.Attempt.Week.Drop.HasValue);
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

                var key = $"{g.Key.Provider}|{g.Key.Model}|{g.Key.Effort}|{g.Key.SkillsGroup}";
                var distinctTasks = scored
                    .Select(x => x.Run.Task)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                var withTests = scored
                    .Where(x => x.Run.Evaluation is { Completed: not null, Total: > 0 })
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
                    list.Count(r => r.Passed == true),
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

    internal static TestHeatmapData ComputeTestHeatmap(
        IReadOnlyList<LeaderboardEntry> entries,
        Func<string, string> humanizeTestName,
        Func<BenchmarkEvaluation?, string[]> extractFailedTests)
    {
        var cols = entries
            .Where(e => e.Runs.Any(r => (r.Evaluation?.PassedTests?.Length ?? 0) > 0 || extractFailedTests(r.Evaluation).Length > 0))
            .Take(10)
            .ToArray();
        if (cols.Length == 0) return new TestHeatmapData([], [], 0);

        var distinctTasks = cols
            .SelectMany(e => e.Runs)
            .Select(r => r.Task)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        var includeTaskPrefix = distinctTasks > 1;

        var testKeys = new Dictionary<string, (string TaskShort, string RawTest)>(StringComparer.OrdinalIgnoreCase);
        var perColStats = new Dictionary<string, (int Passed, int Total)>[cols.Length];

        for (var ci = 0; ci < cols.Length; ci++)
        {
            var stats = new Dictionary<string, (int Passed, int Total)>(StringComparer.OrdinalIgnoreCase);
            perColStats[ci] = stats;
            foreach (var run in cols[ci].Runs)
            {
                var taskShort = VersusEngine.ShortTaskName(run.Task);
                foreach (var t in run.Evaluation?.PassedTests ?? [])
                {
                    var key = includeTaskPrefix ? $"{taskShort}|{t}" : t;
                    testKeys.TryAdd(key, (taskShort, t));
                    var cur = stats.GetValueOrDefault(key);
                    stats[key] = (cur.Passed + 1, cur.Total + 1);
                }
                foreach (var t in extractFailedTests(run.Evaluation))
                {
                    var key = includeTaskPrefix ? $"{taskShort}|{t}" : t;
                    testKeys.TryAdd(key, (taskShort, t));
                    var cur = stats.GetValueOrDefault(key);
                    stats[key] = (cur.Passed, cur.Total + 1);
                }
            }
        }

        if (testKeys.Count == 0) return new TestHeatmapData([], [], 0);

        var columns = cols.Select(e =>
        {
            var skillTag = e.HasSkills ? " · skills" : "";
            return new HeatmapColumn(
                e.Key,
                e.Model,
                $"{e.Effort}{skillTag}",
                $"{e.Model} ({e.Effort}) · {e.Provider}\n{e.SkillsHint}\nScore: {Percent(e.ScorePct)} (n={e.EvaluatedCount})");
        }).ToArray();

        var rows = new List<HeatmapRow>(testKeys.Count);
        foreach (var kv in testKeys.OrderBy(k => k.Value.TaskShort, TextOrder).ThenBy(k => k.Value.RawTest, TextOrder))
        {
            var key = kv.Key;
            var (taskShort, rawTest) = kv.Value;
            var cells = new HeatmapCell[cols.Length];
            var rates = new List<double>();

            for (var ci = 0; ci < cols.Length; ci++)
            {
                if (perColStats[ci].TryGetValue(key, out var st) && st.Total > 0)
                {
                    var pct = 100.0 * st.Passed / st.Total;
                    rates.Add(pct);
                    var display = st.Total == 1
                        ? (st.Passed == 1 ? "✓" : "✗")
                        : $"{st.Passed}/{st.Total}";
                    var tip = $"{humanizeTestName(rawTest)}\n{columns[ci].Header} ({columns[ci].SubHeader}): {st.Passed}/{st.Total} aprobadas ({Percent(pct)})";
                    cells[ci] = new HeatmapCell(st.Passed, st.Total, pct, display, tip);
                }
                else
                {
                    cells[ci] = new HeatmapCell(0, 0, null, "—", "Sin corrida para este test");
                }
            }

            var hasDisagreement = rates.Count >= 2 && (rates.Max() - rates.Min()) >= 0.5;
            var label = includeTaskPrefix
                ? $"{taskShort} · {humanizeTestName(rawTest)}"
                : humanizeTestName(rawTest);
            rows.Add(new HeatmapRow(rawTest, label, taskShort, hasDisagreement, cells));
        }

        return new TestHeatmapData(columns, rows.ToArray(), rows.Count(r => r.HasDisagreement));
    }

    internal static VersionDriftRow[] ComputeVersionDrift(
        IEnumerable<BenchmarkRun> runs,
        IReadOnlyDictionary<string, BenchmarkApiCost>? apiCosts = null,
        IReadOnlyDictionary<string, WeeklyCalibrationPool>? weeklyCalibration = null)
    {
        var allRuns = runs.ToArray();
        var calibration = weeklyCalibration ?? BenchmarkWeeklyCalibration.BuildMap(allRuns);
        var results = new List<VersionDriftRow>();
        var groups = allRuns
            .Where(r => RunScorePct(r).HasValue)
            .GroupBy(r => (
                r.Task,
                r.Attempt.Provider,
                Model: string.IsNullOrWhiteSpace(r.Attempt.Model) ? "Sin modelo" : r.Attempt.Model,
                Effort: string.IsNullOrWhiteSpace(r.Attempt.Effort) ? "Por defecto" : EffortLabel(r.Attempt.Effort),
                HasSkills: r.Attempt.HasSkills));

        foreach (var group in groups)
        {
            var ordered = group.OrderBy(r => r.Attempt.Sent).ToArray();
            if (ordered.Length < 2) continue;

            // Bucket by CLI version when multiple versions exist, otherwise by local calendar day (or earliest vs latest run)
            var distinctVersions = ordered
                .Select(r => r.Attempt.CliVersion?.Trim())
                .Where(v => !string.IsNullOrEmpty(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            BenchmarkRun[] firstBucket;
            BenchmarkRun[] lastBucket;
            string spanLabel;
            if (distinctVersions.Length >= 2)
            {
                var firstVer = ordered.First(r => !string.IsNullOrWhiteSpace(r.Attempt.CliVersion)).Attempt.CliVersion!.Trim();
                var lastVer = ordered.Last(r => !string.IsNullOrWhiteSpace(r.Attempt.CliVersion)).Attempt.CliVersion!.Trim();
                firstBucket = ordered.Where(r => string.Equals(r.Attempt.CliVersion?.Trim(), firstVer, StringComparison.OrdinalIgnoreCase)).ToArray();
                lastBucket = ordered.Where(r => string.Equals(r.Attempt.CliVersion?.Trim(), lastVer, StringComparison.OrdinalIgnoreCase)).ToArray();
                spanLabel = $"{ShortCliVersion(firstVer)} → {ShortCliVersion(lastVer)}";
            }
            else
            {
                var distinctDays = ordered.Select(r => r.Attempt.Sent.ToLocalTime().Date).Distinct().ToArray();
                if (distinctDays.Length >= 2)
                {
                    var firstDay = distinctDays[0];
                    var lastDay = distinctDays[^1];
                    firstBucket = ordered.Where(r => r.Attempt.Sent.ToLocalTime().Date == firstDay).ToArray();
                    lastBucket = ordered.Where(r => r.Attempt.Sent.ToLocalTime().Date == lastDay).ToArray();
                    spanLabel = $"{firstDay:dd/MM} → {lastDay:dd/MM}";
                }
                else
                {
                    firstBucket = [ordered[0]];
                    lastBucket = [ordered[^1]];
                    spanLabel = $"{ordered[0].Attempt.Sent.ToLocalTime():dd/MM HH:mm} → {ordered[^1].Attempt.Sent.ToLocalTime():HH:mm}";
                }
            }

            var firstScore = firstBucket.Select(RunScorePct).Where(v => v.HasValue).Average(v => v!.Value);
            var lastScore = lastBucket.Select(RunScorePct).Where(v => v.HasValue).Average(v => v!.Value);
            var scoreTrend = $"{Percent(firstScore)} → {Percent(lastScore)}";
            var scoreDelta = FormatSignedPp(lastScore - firstScore);

            var f5 = MedianObserved(firstBucket.Select(r => r.Attempt.Short));
            var l5 = MedianObserved(lastBucket.Select(r => r.Attempt.Short));
            var shortDelta = f5.HasValue && l5.HasValue ? FormatSignedPp(l5.Value - f5.Value) : "—";

            var fw = BenchmarkWeeklyCalibration.ResolveGroup(firstBucket, calibration).MedianEffective;
            var lw = BenchmarkWeeklyCalibration.ResolveGroup(lastBucket, calibration).MedianEffective;
            var weekDelta = fw.HasValue && lw.HasValue ? FormatSignedPp(lw.Value - fw.Value) : "—";

            var fa = MedianApiLow(firstBucket, apiCosts);
            var la = MedianApiLow(lastBucket, apiCosts);
            var apiDelta = fa.HasValue && la.HasValue ? FormatSignedUsd(la.Value - fa.Value) : "—";

            var setup = $"{group.Key.Model} · {group.Key.Effort}" + (group.Key.HasSkills ? " · skills" : "");
            var tip = $"Serie cronológica ({ordered.Length} corridas)\n"
                + $"Inicio: {LocalTime(firstBucket[0].Attempt.Sent)} — Score {Percent(firstScore)}"
                + (firstBucket[0].Attempt.CliVersion is { Length: > 0 } fv ? $" ({fv})" : "")
                + $"\nÚltima: {LocalTime(lastBucket[^1].Attempt.Sent)} — Score {Percent(lastScore)}"
                + (lastBucket[^1].Attempt.CliVersion is { Length: > 0 } lv ? $" ({lv})" : "");

            results.Add(new VersionDriftRow(
                VersusEngine.ShortTaskName(group.Key.Task),
                setup,
                spanLabel,
                $"{ordered.Length} corr.",
                scoreTrend,
                scoreDelta,
                shortDelta,
                weekDelta,
                apiDelta,
                tip));
        }

        return results.OrderBy(r => r.Task, TextOrder).ThenBy(r => r.Setup, TextOrder).ToArray();
    }

    private static string ShortCliVersion(string raw)
    {
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.FirstOrDefault(p => char.IsDigit(p[0])) ?? raw;
    }

    private static string FormatSignedPp(double value) =>
        Math.Abs(value) < 0.005 ? "0 pp" : value.ToString("+0.##;-0.##;0", Locale) + " pp";
}

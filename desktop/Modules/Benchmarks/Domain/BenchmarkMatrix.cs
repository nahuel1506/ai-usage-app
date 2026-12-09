namespace QuotaLab.Modules.Benchmarks.Domain;

/// <summary>A point and its table cell always describe the same evaluated attempt.</summary>
internal sealed record BenchmarkMatrix(
    BenchmarkMatrix.Environment Scope,
    LeaderboardEntry[] Columns,
    BenchmarkMatrix.Row[] Rows,
    LeaderboardEntry[] CommonEntries)
{
    internal sealed record Environment(string Provider, string Plan, string Pool, string? Account, string? Origin);
    internal sealed record TaskKey(string Name, string? Version, int? Tests, string? Method, string? Protocol,
        int? Timeout, bool? Clean);
    internal sealed record Row(TaskKey Task, LeaderboardEntry[] Entries);

    internal static double? Metric(LeaderboardEntry entry, string axis) => axis switch
    {
        "time" => entry.MedianDurationMs > 0 ? entry.MedianDurationMs / 60_000d : null,
        "week" => entry.MedianWeek,
        "api" => entry.MedianApiLow,
        _ => entry.Median5h,
    };

    internal static BenchmarkMatrix[] Build(IEnumerable<LeaderboardEntry> filtered,
        IReadOnlyDictionary<string, BenchmarkApiCost>? costs)
    {
        // Take the latest evaluated run independently per setup and task version. In particular,
        // a new shared reading must not borrow a better measurement from an older attempt.
        var attempts = filtered.SelectMany(column => column.Runs
            .Where(run => BenchmarkLeaderboardEngine.RunScorePct(run).HasValue)
            .Select(run => (column.Key, Run: run)))
            .OrderByDescending(item => item.Run.Attempt.Sent);
        return attempts.GroupBy(x => new Environment(x.Run.Attempt.Provider, x.Run.Attempt.ComparisonPlan,
                x.Run.Attempt.Pool, x.Run.AccountKey, x.Run.Origin))
            .Select(group =>
            {
                var rows = group.GroupBy(item => Identity(item.Run))
                    .Select(g => new Row(g.Key, Entries(g.DistinctBy(pair => (pair.Key, pair.Run.Protocol?.Variant)).Select(pair => pair.Run), costs)))
                    .ToArray();
                var columns = rows.SelectMany(r => r.Entries).DistinctBy(c => c.Key)
                    .OrderBy(c => c.Model, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.EffortOrder)
                    .ThenBy(c => c.Effort).ThenBy(Variant, StringComparer.Ordinal).ThenBy(c => c.HasSkills).ThenBy(c => c.Key, StringComparer.Ordinal)
                    .ToArray();

                // Only one common revision counts per task. Captures without a version and
                // runs that failed the integrity audit cannot establish an equivalent test.
                var common = rows.Where(row => columns.Length > 1 && row.Entries.Length == columns.Length
                        && row.Task.Version is not null && row.Task.Clean != false)
                    .DistinctBy(row => row.Task.Name, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(row => row.Entries.Select(e => e.Runs[0]));
                return new BenchmarkMatrix(group.Key, columns, rows, Entries(common, costs));
            }).ToArray();
    }

    internal static string Variant(LeaderboardEntry entry) => entry.Runs[0].Protocol?.Variant ?? "";

    private static TaskKey Identity(BenchmarkRun run) =>
        new(run.Task, run.TaskVersion, run.Evaluation?.Total, run.Evaluation?.Method, run.Protocol?.Version,
            run.Protocol?.TimeoutSeconds, run.Protocol?.AuditClean);

    private static LeaderboardEntry[] Entries(IEnumerable<BenchmarkRun> runs,
        IReadOnlyDictionary<string, BenchmarkApiCost>? costs) =>
        runs.GroupBy(r => r.Protocol?.Variant).SelectMany(group =>
            BenchmarkLeaderboardEngine.ComputeLeaderboard(group, "5h", 1, costs,
                new Dictionary<string, WeeklyCalibrationPool>())).Select(e => e with
        {
            // Variant is a model ID. Two IDs can share a display name and effort.
            Key = $"{Variant(e).Length}:{Variant(e)}{e.Key}",
            // Each task carries equal weight. Never plot a partial subset against the full score.
            Median5h = e.Obs5hCount == e.TotalRuns ? e.Median5h : null,
            MedianWeek = e.ObsWeekCount == e.TotalRuns ? BenchmarkLeaderboardEngine.MedianObserved(e.Runs, true) : null,
            WeekIsEstimated = false,
            WeekIsSubOnePct = false,
            MedianDurationMs = e.Runs.All(r => r.Attempt.DurationMs > 0) ? e.MedianDurationMs : 0,
            MedianApiLow = e.ApiPricedCount == e.TotalRuns ? e.MedianApiLow : null,
            MedianApiHigh = e.ApiPricedCount == e.TotalRuns ? e.MedianApiHigh : null,
        }).ToArray();
}

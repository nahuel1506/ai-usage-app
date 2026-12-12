using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

/// <summary>One vote per task; costs and scores always describe exactly the same attempts.</summary>
internal sealed record GeneralRanking(string[] Tasks, GeneralRanking.Row[] Ranked, GeneralRanking.Row[] Pending)
{
    internal sealed record Row(LeaderboardEntry Entry, string QuotaScope, string[] MissingTasks,
        double? MeanDurationMs, double? TotalApiLow, double? TotalApiHigh, double? Total5h, double? TotalWeek)
    {
        internal string Id => Entry.Key;
        internal string Label => $"{Entry.Model} · {Entry.Effort}" + (Entry.HasSkills ? $" · {Entry.SkillsLabel}" : "");
        internal double ScorePct => Entry.ScorePct;
    }

    internal static double? Metric(Row row, string axis) => axis switch
    {
        "time" => row.MeanDurationMs / 60_000d,
        "week" => row.TotalWeek,
        "5h" => row.Total5h,
        "api" => row.TotalApiLow,
        _ => null,
    };

    internal static string ConfigurationId(BenchmarkRun run)
    {
        var a = run.Attempt;
        return BenchmarkProtocol.Fingerprint(a.Provider, a.ComparisonPlan, a.Pool, run.AccountKey ?? "",
            run.Origin ?? "", a.Model, run.Protocol?.Variant ?? "", EffortLabel(a.Effort),
            a.NormalizedSkills, a.SkillsHash ?? "", run.Protocol?.SkillsDigest ?? "");
    }

    private static (string? Version, int? Tests, string? Method) Revision(BenchmarkRun run) =>
        (run.TaskVersion, run.Evaluation?.Total, run.Evaluation?.Method switch
        {
            "Nativo · tiempo agotado" => "Nativo · tests ocultos",
            var method => method,
        });

    internal static IEnumerable<BenchmarkRun> ComparableRuns(IEnumerable<BenchmarkRun> runs)
    {
        var attempts = runs.Where(r => r.Origin is not (BenchmarkRun.Capture or BenchmarkRun.Imported)
                && r.TaskVersion != null && r.Protocol?.AuditClean != false
                && BenchmarkLeaderboardEngine.RunScorePct(r).HasValue)
            .OrderByDescending(r => r.Attempt.Sent).ThenBy(r => r.RunId, StringComparer.Ordinal);
        foreach (var task in attempts.GroupBy(r => r.Task, StringComparer.OrdinalIgnoreCase))
        {
            var revision = Revision(task.First());
            // The Antigravity driver has a different protocol fingerprint and effective timeout.
            // Only compare each provider's current runner against the same task revision.
            foreach (var provider in task.Where(r => Revision(r) == revision).GroupBy(r => r.Attempt.Provider))
            {
                var current = provider.First().Protocol;
                var matching = provider.Where(r => r.Protocol?.Version == current?.Version
                    && r.Protocol?.TimeoutSeconds == current?.TimeoutSeconds);
                foreach (var run in matching) yield return run;
            }
        }
    }

    internal static GeneralRanking Build(IEnumerable<BenchmarkRun> runs,
        IReadOnlyDictionary<string, BenchmarkApiCost>? costs = null)
    {
        var tasks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bySetup = new Dictionary<string, List<BenchmarkRun>>();
        foreach (var run in ComparableRuns(runs))
        {
            tasks.Add(run.Task);
            var id = ConfigurationId(run);
            if (!bySetup.TryGetValue(id, out var list)) bySetup[id] = list = [];
            // ComparableRuns emits one contiguous group per task, newest attempt first per provider.
            if (list.Count == 0 || !StringComparer.OrdinalIgnoreCase.Equals(list[^1].Task, run.Task))
                list.Add(run);
        }
        var rows = bySetup.Select(pair => Aggregate(pair.Key, pair.Value, tasks, costs)).ToArray();
        var ranked = rows.Where(r => r.MissingTasks.Length == 0)
            .OrderByDescending(r => r.ScorePct).ThenBy(r => r.TotalApiLow ?? double.MaxValue)
            .ThenBy(r => r.MeanDurationMs ?? double.MaxValue).ThenBy(r => r.Id, StringComparer.Ordinal)
            .Select((r, i) => r with { Entry = r.Entry with { Rank = i + 1 } }).ToArray();
        var pending = rows.Where(r => r.MissingTasks.Length > 0)
            .OrderBy(r => r.MissingTasks.Length).ThenBy(r => r.Label, StringComparer.Ordinal).ToArray();
        return new([.. tasks], ranked, pending);
    }

    private static Row Aggregate(string id, List<BenchmarkRun> runs, HashSet<string> tasks,
        IReadOnlyDictionary<string, BenchmarkApiCost>? costs)
    {
        var entry = BenchmarkLeaderboardEngine.ComputeLeaderboard(runs, "api", 1, costs,
            new Dictionary<string, WeeklyCalibrationPool>()).Single() with { Key = id, Rank = 0 };
        var sample = runs[0];
        var a = sample.Attempt;
        var scope = BenchmarkProtocol.Fingerprint(a.Provider, a.ComparisonPlan, a.Pool, sample.AccountKey ?? "");
        var missing = tasks.Except(runs.Select(r => r.Task), StringComparer.OrdinalIgnoreCase).ToArray();
        if (missing.Length > 0) return new(entry, scope, missing, null, null, null, null, null);

        double? TotalDrop(bool weekly)
        {
            if (!sample.MatchesPlan(a.ComparisonPlan)) return null;
            double total = 0;
            foreach (var run in runs)
            {
                if (run.Attempt.Measurement(weekly).ObservedDrop is not { } drop) return null;
                total += drop;
            }
            return total;
        }

        double? low = null, high = null;
        if (costs != null && entry.ApiPricedCount == runs.Count)
        {
            var prices = runs.Select(r => costs[r.RunId!]).ToArray();
            if (prices.All(p => p.Low >= 0 && p.High >= p.Low && double.IsFinite(p.High)))
            {
                low = prices.Sum(p => p.Low);
                high = prices.Sum(p => p.High);
            }
        }
        return new(entry, scope, missing,
            runs.All(r => r.Attempt.DurationMs > 0) ? runs.Average(r => r.Attempt.DurationMs) : null,
            low, high, TotalDrop(false), TotalDrop(true));
    }

    internal static (string Id, string Label, double Cost, double Score)[] Frontier(
        IEnumerable<(string Id, string Label, double Cost, double Score)> points)
    {
        var ordered = points.Where(p => p.Cost >= 0 && double.IsFinite(p.Cost) && p.Score is >= 0 and <= 100)
            .OrderBy(p => p.Cost).ThenByDescending(p => p.Score);
        var result = new List<(string Id, string Label, double Cost, double Score)>();
        foreach (var point in ordered)
        {
            // Equal coordinates are both efficient. Ties on just one axis are not.
            if (result.Count == 0 || point.Score > result[^1].Score
                || (point.Cost, point.Score) == (result[^1].Cost, result[^1].Score))
                result.Add(point);
        }
        return [.. result];
    }
}

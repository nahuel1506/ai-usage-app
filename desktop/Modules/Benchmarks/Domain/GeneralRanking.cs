using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

/// <summary>One vote per task; costs and scores always describe exactly the same attempts.</summary>
internal sealed record GeneralRanking(string[] Tasks, GeneralRanking.Row[] Ranked, GeneralRanking.Row[] Pending)
{
    // Fixed membership keeps a newly added challenge from invalidating every existing ranking.
    internal static IReadOnlyList<string> CoreTasks { get; } =
        ["native/sql-engine-forensics", "native/paged-btree-aries", "native/fulfillment-replay-v1"];

    internal sealed record Row(string Id, BenchmarkRun[] Runs, string[] MissingTasks, RankingAmounts Amounts)
    {
        internal int Rank { get; init; }
        internal double ScorePct { get; } = Runs.Average(r => BenchmarkLeaderboardEngine.RunScorePct(r)!.Value);
        internal string QuotaScope { get; } = Scope(Runs[0]);
    }

    private static string Scope(BenchmarkRun run) => BenchmarkProtocol.Fingerprint(run.Attempt.Provider,
        run.Attempt.ComparisonPlan.ToUpperInvariant(), run.Attempt.Pool, run.AccountKey?.ToLowerInvariant() ?? "");

    internal static string ConfigurationId(BenchmarkRun run)
    {
        var a = run.Attempt;
        // The same skill bundle may be labelled as an entire group on one machine and a subset on another.
        var bundle = run.Protocol?.SkillsDigest is { Length: > 0 } digest ? "digest:" + digest
            : a.SkillsHash is { Length: > 0 } hash ? "hash:" + hash : "label:" + a.NormalizedSkills;
        return ModelConfiguration(run, bundle);
    }

    internal static string ModelConfiguration(BenchmarkRun run, string bundle = "") =>
        BenchmarkProtocol.Fingerprint(Scope(run), run.Origin ?? "", run.Attempt.Model, run.Protocol?.Variant ?? "",
            NormalizeEffortKey(run.Attempt.Effort), bundle);

    internal static (string? Version, int? Tests, string? Method) Revision(BenchmarkRun run) =>
        (run.TaskVersion, run.Evaluation?.Total, run.Evaluation?.Method switch
        {
            "Nativo · tiempo agotado" => "Nativo · tests ocultos",
            var method => method,
        });

    internal static IEnumerable<BenchmarkRun> ComparableRuns(IEnumerable<BenchmarkRun> runs)
    {
        var attempts = runs.Where(r => r.Origin is not (BenchmarkRun.Capture or BenchmarkRun.Imported)
                && r.TaskVersion != null && r.Protocol?.AuditClean != false
                && r.RunStatus is null or "" or "Tiempo agotado"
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

    // This check needs the whole local journal, before filtering a particular account or task.
    // A retry replaces the earlier cancellation for that task, slot, round and skill condition.
    internal static Dictionary<BenchmarkRun, string> Unfinished(IEnumerable<BenchmarkRun> history)
    {
        var excluded = new Dictionary<BenchmarkRun, string>(ReferenceEqualityComparer.Instance);
        var suites = history.Where(r => r.Origin == BenchmarkRun.Suite)
            .GroupBy(r => r.Trial?.SuiteId is { Length: > 0 } id ? id : r.BatchId);
        foreach (var suite in suites)
        {
            if (string.IsNullOrWhiteSpace(suite.Key)) continue;
            var latest = BenchmarkBatch.Latest(suite);
            if (BenchmarkBatch.IncompleteReason(latest) is { } reason)
                foreach (var run in suite) excluded[run] = reason;
            else if (latest.Length != suite.Count())
                foreach (var prior in suite.Except<BenchmarkRun>(latest, ReferenceEqualityComparer.Instance))
                    excluded[prior] = "Reemplazada al reanudar";
        }
        return excluded;
    }

    // Both boards use exactly one result per test, with its own measurements. Only the required tests change.
    internal static GeneralRanking Build(IEnumerable<BenchmarkRun> runs,
        IReadOnlyDictionary<string, BenchmarkApiCost>? costs = null, string? taskId = null)
    {
        string[] tasks = string.IsNullOrEmpty(taskId) ? [.. CoreTasks] : [taskId];
        var comparer = StringComparer.OrdinalIgnoreCase;
        var bySetup = ComparableRuns(runs.Where(r => tasks.Contains(r.Task, comparer))).GroupBy(ConfigurationId);
        var ranked = new List<Row>();
        var pending = new List<Row>();
        foreach (var group in bySetup)
        {
            // ComparableRuns is newest-first within a given task and provider.
            var latest = group.DistinctBy(r => r.Task, comparer).OrderByDescending(r => r.Attempt.Sent).ToArray();
            var missing = tasks.Except(latest.Select(r => r.Task), comparer).ToArray();
            if (missing.Length == 0)
                ranked.Add(new(group.Key, latest, missing, RankingAmounts.Mean(latest, costs)));
            else
                pending.Add(new(group.Key, latest, missing, RankingAmounts.Unavailable));
        }

        var sorted = ranked.OrderByDescending(r => r.ScorePct)
            .ThenBy(r => r.Amounts.ApiLow ?? double.MaxValue).ThenBy(r => r.Amounts.DurationMs ?? double.MaxValue)
            .ThenBy(r => r.Id, StringComparer.Ordinal).ToArray();
        int rank = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            if (i == 0 || Math.Abs(sorted[i].ScorePct - sorted[i - 1].ScorePct) > 1e-8) rank = i + 1;
            sorted[i] = sorted[i] with { Rank = rank };
        }
        return new(tasks, sorted, pending.OrderBy(r => r.MissingTasks.Length)
            .ThenByDescending(r => r.Runs[0].Attempt.Sent).ThenBy(r => r.Id, StringComparer.Ordinal).ToArray());
    }

    internal static (string Id, string Label, double Cost, double Score)[] Frontier(
        IEnumerable<(string Id, string Label, double Cost, double Score)> points, int maximum = 100)
    {
        var ordered = points.Where(p => p.Cost >= 0 && double.IsFinite(p.Cost) && p.Score >= 0 && p.Score <= maximum)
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

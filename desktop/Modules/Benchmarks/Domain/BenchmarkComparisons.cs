using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal static class BenchmarkComparisons
{
    internal sealed record SkillCase(Row Latest, Row? Without, Row? Previous);

    // Rank uses the last valid attempt. The drill-down keeps the other rounds of
    // that batch, never retries or an unrelated earlier experiment.
    internal static Row[] LatestRounds(IEnumerable<BenchmarkRun> eligible, IReadOnlyDictionary<string, BenchmarkApiCost>? costs)
        => LatestByConfiguration(GeneralRanking.ComparableRuns(eligible), costs);

    private static Row[] LatestByConfiguration(IEnumerable<BenchmarkRun> comparable, IReadOnlyDictionary<string, BenchmarkApiCost>? costs)
    {
        return comparable
            .GroupBy(r => (Task: r.Task.ToUpperInvariant(), Id: GeneralRanking.ConfigurationId(r)))
            .Select(group =>
            {
                var last = group.First();
                BenchmarkRun[] rounds = last.Trial == null || string.IsNullOrEmpty(last.BatchId) ? [last]
                    : group.Where(r => r.BatchId == last.BatchId && r.Trial?.Slot == last.Trial.Slot)
                        .DistinctBy(r => r.Trial!.Round).ToArray();
                return new Row(group.Key.Id, rounds, [], RankingAmounts.Median(rounds, costs));
            }).ToArray();
    }

    internal static SkillCase[] ForSkill(string name, IEnumerable<BenchmarkRun> eligible,
        IReadOnlyDictionary<string, BenchmarkApiCost>? costs)
    {
        var runs = eligible.ToArray();
        var tasks = runs.Where(r => SingleSkill(r, name)).Select(r => r.Task).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (tasks.Count == 0) return [];
        // Select the current task and runner revision before filtering by skill.
        var comparable = GeneralRanking.ComparableRuns(runs.Where(r => tasks.Contains(r.Task))).ToArray();
        var rows = LatestByConfiguration(comparable, costs);
        var baselines = comparable.Where(r => r.Trial?.ComparesSkills == true && NoSkills(r))
            .ToLookup(r => (r.BatchId, r.Trial!.Slot));
        var cases = new List<SkillCase>();
        foreach (var group in rows.GroupBy(row => SkillSetup(row.Runs[0])))
        {
            var versions = group.Where(row => SingleSkill(row.Runs[0], name))
                .OrderByDescending(row => row.Runs[0].Attempt.Sent).ToArray();
            if (versions.Length == 0) continue;
            var latest = versions[0];
            var without = Baseline(latest, group.FirstOrDefault(row => row.Runs.All(NoSkills)));
            var previous = versions.Skip(1).FirstOrDefault(row => !SameVersion(row.Runs[0], latest.Runs[0]));
            if (without != null || previous != null) cases.Add(new(latest, without, previous));
        }
        return cases.OrderByDescending(c => c.Latest.Runs[0].Attempt.Sent).ToArray();

        // A later stand-alone run must not replace the reference from the paired trial.
        Row? Baseline(Row latest, Row? historical)
        {
            var run = latest.Runs[0];
            if (run.Trial is not { ComparesSkills: true } trial || string.IsNullOrEmpty(run.BatchId)) return historical;
            var setup = SkillSetup(run);
            var paired = baselines[(run.BatchId, trial.Slot)]
                .Where(r => r.Trial!.SuiteId == trial.SuiteId && SkillSetup(r) == setup)
                .DistinctBy(r => r.Trial!.Round).ToArray();
            if (paired.Length == 0 && string.IsNullOrEmpty(trial.SuiteId)) return historical;

            bool Complete(BenchmarkRun[] rows) => rows.Length == trial.Rounds && rows.All(r =>
                r.Trial is { ComparesSkills: true } t && t.SuiteId == trial.SuiteId && t.Rounds == trial.Rounds &&
                t.Round > 0 && t.Round <= trial.Rounds && SkillSetup(r) == setup);
            return Complete(latest.Runs) && Complete(paired) ? new Row(GeneralRanking.ConfigurationId(paired[0]),
                paired, [], RankingAmounts.Median(paired, costs)) : null;
        }
    }

    private static (string Task, string Model, string? Cli, string? Mode) SkillSetup(BenchmarkRun run) =>
        (run.Task.ToUpperInvariant(), GeneralRanking.ModelConfiguration(run), run.Attempt.CliVersion, run.Attempt.ExecutionMode);

    internal static bool NoSkills(BenchmarkRun run) => !run.Attempt.HasSkills &&
        run.Trial?.SkillNames is not { Length: > 0 } && run.Attempt.SkillsActivated is not { Length: > 0 } &&
        string.IsNullOrEmpty(run.Protocol?.SkillsDigest);

    private static bool SingleSkill(BenchmarkRun run, string name)
    {
        if (string.IsNullOrWhiteSpace(run.Protocol?.SkillsDigest) && string.IsNullOrWhiteSpace(run.Attempt.SkillsHash))
            return false;
        // Older journals saved the exact name for a single selection. Never
        // attribute a bundle to one member or infer activation from a chat.
        var label = run.Trial?.SkillNames switch
        {
            [var only] => only,
            null => run.Attempt.NormalizedSkills,
            _ => null
        };
        return string.Equals(label, name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameVersion(BenchmarkRun a, BenchmarkRun b)
    {
        var x = a.Protocol?.SkillsDigest ?? a.Attempt.SkillsHash!;
        var y = b.Protocol?.SkillsDigest ?? b.Attempt.SkillsHash!;
        // A legacy SkillsHash is the prefix of the digest.
        return x.StartsWith(y, StringComparison.OrdinalIgnoreCase) || y.StartsWith(x, StringComparison.OrdinalIgnoreCase);
    }
}

using QuotaLab.Modules.Benchmarks.Domain;
using static QuotaLab.Core.Formatting.Formatters;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

// The journal can contain prior accounts, retired tasks and project copies. Only the current
// account's verified attempts can affect a position or contribute to its cost.
internal sealed class LibraryHistory
{
    internal const string Projects = "@projects";

    internal sealed record Item(DateTimeOffset Date, BenchmarkRun? Run, JournalEntry? Project)
    {
        private string? id;
        internal string? ConfigurationId => Run == null ? null : id ??= GeneralRanking.ConfigurationId(Run);
    }
    private BenchmarkRun[]? source;
    private BenchmarkRun[] current = [];
    private HashSet<BenchmarkRun> eligible = new(ReferenceEqualityComparer.Instance);
    private Dictionary<BenchmarkRun, string> unfinished = new(ReferenceEqualityComparer.Instance);
    private JournalEntry[] projects = [];
    private Item[] timeline = [];
    private IReadOnlyDictionary<string, BenchmarkApiCost>? costs;
    private int priceRevision = -1;

    internal string[] Tasks { get; private set; } = [];
    internal event Action<bool, bool, bool>? Changed;
    internal event Action<BenchmarkRun>? RunSelected;

    internal void Update(BenchmarkRun[] runs, BenchmarkRun[] scoped, JournalEntry[] labs,
        IReadOnlyDictionary<string, BenchmarkApiCost> prices, int revision)
    {
        bool historyChanged = !ReferenceEquals(source, runs);
        bool scopeChanged = historyChanged || !current.SequenceEqual(scoped, ReferenceEqualityComparer.Instance);
        bool entriesChanged = historyChanged || !projects.SequenceEqual(labs);
        if (historyChanged)
        {
            source = runs;
            Tasks = runs.Select(r => r.Task).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            unfinished = GeneralRanking.Unfinished(runs);
        }
        if (scopeChanged)
        {
            current = scoped;
            eligible = new(scoped, ReferenceEqualityComparer.Instance);
        }
        if (entriesChanged)
        {
            projects = labs;
            timeline = runs.Select(r => new Item(r.Attempt.Sent, r, null))
                .Concat(labs.Select(e => new Item(e.Created, null, e)))
                .OrderByDescending(e => e.Date).ToArray();
        }
        var pricesChanged = priceRevision != revision;
        costs = prices;
        priceRevision = revision;
        Changed?.Invoke(entriesChanged, scopeChanged, pricesChanged);
    }

    internal GeneralRanking Rank(string scope, BenchmarkRun[]? excluding = null)
    {
        if (scope == Projects) return new([], [], []);
        var attempts = current.Where(r => !unfinished.ContainsKey(r));
        if (excluding != null)
        {
            var ids = excluding.Where(r => r.RunId != null).Select(r => (r.RunId, r.AccountKey, r.Origin)).ToHashSet();
            attempts = attempts.Where(r => r.RunId != null ? !ids.Contains((r.RunId, r.AccountKey, r.Origin))
                : !excluding.Any(c => c.SameEntry(r)));
        }
        return GeneralRanking.Build(attempts, costs, scope);
    }

    internal Row[] ComparisonRows() => BenchmarkComparisons.LatestRounds(current.Where(r => !unfinished.ContainsKey(r)), costs);

    internal Item[] For(string scope, Row? selected)
    {
        if (scope == Projects) return timeline.Where(e => e.Project != null).ToArray();
        var rows = scope.Length == 0 ? timeline : timeline.Where(e =>
            scope.Equals(e.Run?.Task, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (selected == null) return rows;

        // Rank evidence first, then every earlier attempt by this exact configuration.
        return rows.Where(e => e.Run != null ? e.ConfigurationId == selected.Id
                : e.Project!.Candidates.Any(c => MatchesProject(c, selected.Runs[0])))
            .OrderByDescending(e => e.Run != null && selected.Runs.Contains(e.Run, ReferenceEqualityComparer.Instance))
            .ToArray();
    }

    // Project copies lack the suite's skill digests. Only match an explicit list of the same
    // named skills, never an abbreviated pack or a manual verdict. They have no effect on rank.
    private static bool MatchesProject(LabCandidate candidate, BenchmarkRun run)
    {
        var attempt = run.Attempt;
        var eq = StringComparer.OrdinalIgnoreCase;
        if (!eq.Equals(candidate.Provider, attempt.Provider) || !eq.Equals(candidate.Model, attempt.Model)
            || NormalizeEffortKey(candidate.Effort) != NormalizeEffortKey(attempt.Effort)
            || !string.IsNullOrEmpty(candidate.Pool) && !eq.Equals(candidate.Pool, attempt.Pool)) return false;
        if (candidate.Skills is not { Length: > 0 } skills) return !attempt.HasSkills;
        if (run.Trial?.SkillNames is { Length: > 0 } names)
            return skills.Order(eq).SequenceEqual(names.Order(eq), eq);
        return attempt.HasSkills && eq.Equals(string.Join(" + ", skills.Order(eq)), attempt.NormalizedSkills);
    }

    internal bool Eligible(BenchmarkRun run) => eligible.Contains(run);
    internal BenchmarkRun Resolve(BenchmarkRun run) =>
        eligible.Contains(run) || source == null ? run : source.FirstOrDefault(r => r.SameEntry(run)) ?? run;
    internal string? UnfinishedReason(BenchmarkRun run) => unfinished.GetValueOrDefault(run);
    internal void OpenRun(BenchmarkRun run) => RunSelected?.Invoke(run);
}

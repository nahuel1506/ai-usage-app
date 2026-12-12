using System.Windows;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

// Keeps the complete local history separate from the current account's ranking.
internal sealed class LibraryHistory
{
    private BenchmarkRun[]? source;
    private BenchmarkRun[] current = [];
    private HashSet<BenchmarkRun> eligible = new(ReferenceEqualityComparer.Instance);
    private JournalEntry[] projects = [];
    private JournalEntry[] recent = [];
    private ILookup<string, BenchmarkRun> history = Array.Empty<BenchmarkRun>().ToLookup(r => r.Task);
    private IReadOnlyDictionary<string, BenchmarkApiCost>? costs;
    private int priceRevision = -1;

    internal JournalEntry[] Entries { get; private set; } = [];
    internal event Action<bool, bool>? Changed;
    internal event Action<BenchmarkRun>? RunSelected;

    internal void Update(BenchmarkRun[] runs, BenchmarkRun[] scoped, JournalEntry[] labs,
        IReadOnlyDictionary<string, BenchmarkApiCost> prices, int revision)
    {
        var historyChanged = !ReferenceEquals(source, runs);
        var scopeChanged = historyChanged || !current.SequenceEqual(scoped, ReferenceEqualityComparer.Instance);
        if (historyChanged)
        {
            source = runs;
            recent = ExperimentJournal.History(runs, []);
            history = runs.ToLookup(r => r.Task, StringComparer.OrdinalIgnoreCase);
        }
        if (scopeChanged)
        {
            current = scoped;
            eligible = new(scoped, ReferenceEqualityComparer.Instance);
        }
        var entriesChanged = historyChanged || !projects.SequenceEqual(labs);
        if (entriesChanged)
        {
            projects = labs;
            Entries = projects.Concat(recent).OrderByDescending(p => p.Created).ToArray();
        }

        var pricesChanged = priceRevision != revision;
        costs = prices;
        priceRevision = revision;
        Changed?.Invoke(entriesChanged, scopeChanged || pricesChanged);
    }

    internal int Count(string id) => history[id].Count();

    internal IEnumerable<(string Id, string Name)> Retired(HashSet<string> known, string query) =>
        history.Where(g => !known.Contains(g.Key) && g.Key.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Select(g => (g.Key, VersusEngine.ShortTaskName(g.Key)));

    internal string LatestResult(string id)
    {
        var latest = history[id].MaxBy(run => run.Attempt.Sent);
        if (latest is null) return "";
        var item = new JournalAttempt(latest, 0, default);
        var readings = new List<string> { item.Score };
        if (item.Short != "—") readings.Add("5 h " + item.Short);
        if (item.Weekly != "—") readings.Add("Sem. " + item.Weekly);
        return string.Join("   ·   ", readings);
    }

    internal void UpdateRanking(GeneralRankingView ranking, LibraryTask[] catalog) =>
        ranking.Update(current, costs, catalog);

    internal FrameworkElement Results(string id, LibraryTask? task, string? expandedKey, Action launch, Action<string?> expand)
    {
        void OpenRun(BenchmarkRun run) => RunSelected?.Invoke(run);
        return task != null
            ? TaskResults.Build(task, history[id], expandedKey, launch, OpenRun, expand, eligible.Contains)
            : TaskResults.Build(VersusEngine.ShortTaskName(id), history[id], expandedKey, null, OpenRun, expand, eligible.Contains);
    }
}

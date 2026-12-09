using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Benchmarks.Domain;

// One immutable snapshot per revision, shared by the graph, detail and comparison matrix.
// Running attempts depend on the current time and must be matched again.
internal sealed class WindowBenchmarkLookup(IReadOnlyList<BenchmarkRun> runs, string? account)
{
    private readonly record struct Key(ProviderKind Provider, string? Pool, DateTimeOffset? Start,
        DateTimeOffset? End, DateTimeOffset? Reset, bool Weekly, string? Plan);
    private readonly Dictionary<Key, WindowBenchmarkSummary> matched = [];
    private readonly bool running = runs.Any(r => r.RunStatus == BenchmarkRun.Running && r.BelongsTo(account));
    internal IReadOnlyList<BenchmarkRun> Runs { get; } = runs.Where(r => r.BelongsTo(account)).ToArray();

    internal WindowBenchmarkSummary Match(ProviderKind provider, string? pool, DateTimeOffset? start,
        DateTimeOffset? end, DateTimeOffset? reset, bool weekly, string? plan = null)
    {
        var key = new Key(provider, pool, start, end, reset, weekly, plan);
        if (matched.TryGetValue(key, out var summary)) return summary;
        summary = BenchmarkWindowMatcher.MatchForWindow(Runs, provider, pool, start, end, reset, weekly, account, plan);
        if (!running && (end ?? reset).HasValue)
        {
            if (matched.Count >= 512) matched.Clear();
            matched.Add(key, summary);
        }
        return summary;
    }
}

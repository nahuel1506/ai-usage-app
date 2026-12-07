using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal sealed record WindowBenchmarkEntry(
    BenchmarkRun Run,
    double? DropPp,
    string Status,
    bool IsRunning);

internal sealed record WindowBenchmarkSummary(
    WindowBenchmarkEntry[] Runs,
    double AttributedDropPp,
    int RunningCount)
{
    internal static WindowBenchmarkSummary Empty { get; } = new([], 0, 0);
}

/// <summary>
/// Pure domain helper that matches persisted/running QuotaLab benchmark attempts to a specific
/// account quota window (5 h or weekly) without polluting personal chat averages.
/// </summary>
internal static class BenchmarkWindowMatcher
{
    private static readonly TimeSpan ResetTolerance = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan BoundaryTolerance = TimeSpan.FromMinutes(2);

    internal static WindowBenchmarkSummary MatchForWindow(
        IReadOnlyList<BenchmarkRun> allRuns,
        ProviderKind provider,
        string? pool,
        DateTimeOffset? startsAt,
        DateTimeOffset? endsAt,
        DateTimeOffset? resetsAt,
        bool weekly)
    {
        if (allRuns.Count == 0 || (!startsAt.HasValue && !endsAt.HasValue && !resetsAt.HasValue))
            return WindowBenchmarkSummary.Empty;

        var provName = provider.ToString();
        var windowAnchorReset = resetsAt ?? endsAt;
        var winStart = startsAt ?? (endsAt?.AddMinutes(weekly ? -10080 : -300));
        var winEnd = endsAt ?? resetsAt ?? DateTimeOffset.UtcNow;
        var now = DateTimeOffset.UtcNow;

        var matched = new List<WindowBenchmarkEntry>();
        double attributedSum = 0;
        var runningCount = 0;

        foreach (var run in allRuns)
        {
            var att = run.Attempt;
            if (!string.Equals(att.Provider, provName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!PoolMatches(provider, pool, att.Pool))
                continue;

            var reading = weekly ? att.Week : att.Short;
            var isRunning = string.Equals(run.RunStatus, BenchmarkRun.Running, StringComparison.OrdinalIgnoreCase);

            var belongs = false;
            if (reading.Reset is { Year: >= 2000 } runReset && windowAnchorReset is { Year: >= 2000 } winReset)
            {
                belongs = (runReset - winReset).Duration() <= ResetTolerance;
            }
            else if (winStart.HasValue)
            {
                var runStart = att.Sent;
                var runEnd = isRunning
                    ? (now > runStart ? now : runStart)
                    : (att.Ended >= att.Sent ? att.Ended : att.Sent);
                belongs = runStart <= winEnd + BoundaryTolerance && runEnd >= winStart.Value - BoundaryTolerance;
            }

            if (!belongs) continue;

            double? drop = reading.Status is "observed" or "partial" && reading.Drop is >= 0
                ? reading.Drop.Value
                : null;
            if (drop is > 0) attributedSum += drop.Value;
            if (isRunning) runningCount++;

            var status = isRunning ? "running" : reading.Status;
            matched.Add(new WindowBenchmarkEntry(run, drop, status, isRunning));
        }

        if (matched.Count == 0) return WindowBenchmarkSummary.Empty;

        var ordered = matched
            .OrderByDescending(e => e.IsRunning)
            .ThenByDescending(e => e.DropPp ?? -1)
            .ThenByDescending(e => e.Run.Attempt.Sent)
            .ToArray();

        return new WindowBenchmarkSummary(ordered, Math.Round(attributedSum, 4), runningCount);
    }

    private static bool PoolMatches(ProviderKind provider, string? windowPool, string? attemptPool)
    {
        if (string.IsNullOrWhiteSpace(windowPool) || provider != ProviderKind.Antigravity)
            return true;
        if (string.IsNullOrWhiteSpace(attemptPool))
            return false;
        return string.Equals(windowPool.Trim(), attemptPool.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

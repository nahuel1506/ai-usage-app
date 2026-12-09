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

    internal static WindowBenchmarkSummary MatchForWindow(
        IReadOnlyList<BenchmarkRun> allRuns,
        ProviderKind provider,
        string? pool,
        DateTimeOffset? startsAt,
        DateTimeOffset? endsAt,
        DateTimeOffset? resetsAt,
        bool weekly, string? account, string? windowPlan = null)
    {
        if (allRuns.Count == 0 || (!startsAt.HasValue && !endsAt.HasValue && !resetsAt.HasValue))
            return WindowBenchmarkSummary.Empty;

        var windowAnchorReset = resetsAt ?? endsAt;
        var winStart = startsAt ?? (windowAnchorReset is { Year: >= 2000 } anchorReset
            ? anchorReset.AddMinutes(weekly ? -10080 : -300) : (DateTimeOffset?)null);
        var now = DateTimeOffset.UtcNow;
        var winEnd = endsAt ?? resetsAt ?? now;

        var matched = new List<WindowBenchmarkEntry>();
        double attributedSum = 0;
        var runningCount = 0;

        foreach (var run in allRuns)
        {
            var att = run.Attempt;
            if (!att.IsProvider(provider) || !run.BelongsTo(account))
                continue;

            // Some providers label every sample with the provider name, regardless of tier.
            if (!string.IsNullOrWhiteSpace(windowPlan) && !windowPlan.Equals("unknown", StringComparison.OrdinalIgnoreCase)
                && !(ProviderKindExtensions.TryParseName(windowPlan, out var generic) && generic == provider)
                && !run.MatchesPlan(windowPlan)) continue;

            if (!PoolMatches(provider, pool, att.Pool))
                continue;

            var reading = weekly ? att.Week : att.Short;
            var isRunning = string.Equals(run.RunStatus, BenchmarkRun.Running, StringComparison.OrdinalIgnoreCase);

            if (winStart is not { } start || winEnd <= start) continue;
            var runEnd = isRunning ? now : att.Ended;
            if (att.Sent >= winEnd || (att.Sent < start && runEnd <= start)) continue;

            // A matching reset alone is insufficient. Separate episodes can share an end time.
            var from = reading.Before ?? att.Sent;
            var to = reading.After ?? runEnd;
            var anchor = reading.Reset;
            // An explicit rollover has independently measured portions for this view only.
            var measured = reading.Rollover is null ? att.Measurement(weekly) : reading;
            var amount = measured.Drop;
            if (reading.Rollover is { } parts)
            {
                if (winEnd - parts.PreviousReset <= ResetTolerance && start < parts.PreviousReset)
                {
                    anchor = parts.PreviousReset;
                    to = parts.LastPreviousSample;
                    amount = to > from ? parts.PreviousDrop : null;
                }
                else
                {
                    // The first sample after a verified restart is relative to zero.
                    from = parts.PreviousReset > start ? parts.PreviousReset : start;
                    amount = parts.NewDrop;
                }
            }
            else if (reading.ActivatedFromIdle && from < start) from = start;

            if (anchor is { Year: >= 2000 } runReset && windowAnchorReset is { Year: >= 2000 } winReset &&
                (runReset - winReset).Duration() > ResetTolerance) continue;
            var contained = from >= start && from < winEnd && to >= from && to <= winEnd;
            double? drop = !isRunning && contained && measured.Status is ("observed" or "partial") && amount is >= 0 and <= 100
                ? amount : null;
            if (drop is > 0) attributedSum += drop.Value;
            if (isRunning) runningCount++;

            var status = isRunning ? "running" : measured.Status;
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
        if (provider != ProviderKind.Antigravity)
            return true;
        if (string.IsNullOrWhiteSpace(windowPool) || string.IsNullOrWhiteSpace(attemptPool))
            return false;
        return string.Equals(windowPool.Trim(), attemptPool.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

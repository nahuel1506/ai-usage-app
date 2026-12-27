using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Modules.Benchmarks.Execution;

internal static class BenchmarkQuota
{
    private static DateTimeOffset? ResetTime(JsonElement window) =>
        window.Date("resetsAt") is { Year: >= 2000 } valid ? valid : null;

    // Both limits share account identity and interval validity. Each window has its own reset and coverage.
    internal static (BenchmarkReading Short, BenchmarkReading Week) Measure(
        QuotaSample before,
        QuotaSample after,
        string pool,
        bool concurrentLocal = false,
        IReadOnlyList<QuotaSample>? intermediateSamples = null,
        DateTimeOffset? sent = null,
        DateTimeOffset? ended = null)
    {
        static (BenchmarkReading, BenchmarkReading) Both(BenchmarkReading reading) => (reading, reading);
        if (before.Provider != after.Provider || before.Quota.Text("source") != after.Quota.Text("source") ||
            before.AccountScope != after.AccountScope || before.At >= after.At)
            return Both(BenchmarkReading.Unavailable);
        if (before.AccountScope is null || !before.AccountComparable || !after.AccountComparable)
            return Both(new BenchmarkReading("unverified", null, before.At, after.At, null));

        if (after.At <= sent || before.At >= ended) return Both(BenchmarkReading.Unavailable);
        var status = concurrentLocal ? "shared" : before.At > sent || after.At < ended ? "partial" : "observed";
        var oldPlan = before.Quota.Text("plan");
        var newPlan = after.Quota.Text("plan");
        if (oldPlan != newPlan || BenchmarkCandidate.ObservedPlan(before, before.Provider, pool) != BenchmarkCandidate.ObservedPlan(after, after.Provider, pool)
            || intermediateSamples?.Any(s => s.At > before.At && s.At < after.At &&
                (s.AccountScope != before.AccountScope || s.Quota.Text("plan") != oldPlan)) == true)
            return Both(new BenchmarkReading("discontinuity", null, before.At, after.At, null));

        // A premature weekly reset can indicate an account switch, even with the same installation ID.
        var oldWeek = before.Window(10080, pool);
        var newWeek = after.Window(10080, pool);
        if (ResetTime(oldWeek) is { } oldWReset
            && ResetTime(newWeek) is { } newWReset
            && oldWeek.Number("usedPercent") is > 0
            && oldWReset > after.At + TimeSpan.FromMinutes(5)
            && (newWReset - oldWReset).Duration() > TimeSpan.FromMinutes(5))
            return Both(new BenchmarkReading("discontinuity", null, before.At, after.At, oldWReset));

        return (
            ReadWindow(300, before.Window(300, pool), after.Window(300, pool)),
            ReadWindow(10080, oldWeek, newWeek));

        BenchmarkReading ReadWindow(int minutes, JsonElement oldWindow, JsonElement newWindow)
        {
            if (oldWindow.Number("usedPercent") is not { } oldUsed || newWindow.Number("usedPercent") is not { } newUsed
                || oldUsed is < 0 or > 100 || newUsed is < 0 or > 100)
                return BenchmarkReading.Unavailable;
            var reset = ResetTime(oldWindow);
            var nextReset = ResetTime(newWindow);

            // An idle account can have an absent, expired or sliding reset time before the first request.
            if (oldUsed == 0 && nextReset > after.At)
            {
                var shift = nextReset - reset;
                var sliding = shift > TimeSpan.FromSeconds(5) && shift <= after.At - before.At + TimeSpan.FromMinutes(2);
                var usedBeforeReset = reset is not null && intermediateSamples?.Any(s => s.At > before.At && s.At < reset &&
                    s.Window(minutes, pool).Number("usedPercent") is > 0) == true;
                if (!usedBeforeReset && (reset is null || reset <= after.At || sliding))
                    return new BenchmarkReading(status, Math.Round(newUsed, 4), before.At, after.At, nextReset)
                        { ActivatedFromIdle = true }.WithUsage(oldUsed, newUsed);
            }

            if (reset is null || nextReset is null)
                return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
            if (before.At < reset.Value && reset.Value <= after.At && nextReset.Value > after.At
                && nextReset.Value - reset.Value >= TimeSpan.FromMinutes(Math.Max(1, minutes - 5)))
                return ReadRollover(minutes, reset.Value, nextReset.Value, oldUsed, newUsed);
            if (reset.Value <= after.At || (nextReset.Value - reset.Value).Duration() > TimeSpan.FromSeconds(5))
                return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
            if (newUsed < oldUsed)
            {
                // Antigravity replicas can oscillate slightly within the same window.
                if (before.Provider == ProviderKind.Antigravity && oldUsed - newUsed <= 0.35)
                    return new BenchmarkReading(concurrentLocal ? "shared" : "partial", 0, before.At, after.At, reset);
                return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
            }

            return new BenchmarkReading(status, Math.Round(newUsed - oldUsed, 4), before.At, after.At, reset)
                .WithUsage(oldUsed, newUsed);
        }

        BenchmarkReading ReadRollover(int minutes, DateTimeOffset reset, DateTimeOffset nextReset, double oldUsed, double newUsed)
        {
            // Peak and latest sample are independent maxima, so out-of-order samples need no sorting.
            var prePeak = oldUsed;
            var lastOldAt = before.At;
            if (intermediateSamples is not null)
            {
                foreach (var mid in intermediateSamples)
                {
                    if (mid.At <= before.At || mid.At >= after.At || mid.At > reset) continue;
                    var window = mid.Window(minutes, pool);
                    if (window.Number("usedPercent") is not { } used || used is < 0 or > 100) continue;
                    if (ResetTime(window) is not { } at || (at - reset).Duration() > TimeSpan.FromSeconds(5))
                        continue;
                    if (used > prePeak) prePeak = used;
                    if (mid.At > lastOldAt) lastOldAt = mid.At;
                }
            }
            if (reset - lastOldAt > TimeSpan.FromSeconds(120))
                return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);

            var span = new BenchmarkRollover(reset, lastOldAt, Math.Round(prePeak - oldUsed, 4), Math.Round(newUsed, 4));
            var totalDrop = Math.Round(span.PreviousDrop + span.NewDrop, 4);
            return new BenchmarkReading(concurrentLocal ? "shared" : "partial", totalDrop, before.At, after.At, nextReset)
                { Rollover = span };
        }
    }
}

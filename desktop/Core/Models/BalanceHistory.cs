using QuotaLab.Core.Json;

namespace QuotaLab.Core.Models;

internal readonly record struct BalanceLimit(double? Remaining, DateTimeOffset? Reset)
{
    internal static BalanceLimit Read(QuotaSample sample, int minutes, string? pool)
    {
        var window = sample.Window(minutes, pool);
        var reset = window.Date("resetsAt");
        return new(window.Number("usedPercent") is { } used ? Math.Clamp(100 - used, 0, 100) : null,
            reset is { Year: >= 2000 } ? reset : null);
    }
}

// A week of readings fits in memory without keeping the collector's JSON reports alive.
internal sealed record BalanceFrame(DateTimeOffset At, ProviderKind Provider, string? Account, string? Plan, BalanceLimit Short, BalanceLimit Week,
    BalanceLimit AltShort, BalanceLimit AltWeek)
{
    internal static BalanceFrame From(QuotaSample sample)
    {
        bool alternate = sample.Provider == ProviderKind.Antigravity;
        string? primary = sample.Provider == ProviderKind.Codex ? null : sample.Provider.DefaultPool();
        return new(sample.At, sample.Provider, sample.AccountScope, sample.Quota.Text("plan"), BalanceLimit.Read(sample, 300, primary),
            BalanceLimit.Read(sample, 10080, primary), alternate ? BalanceLimit.Read(sample, 300, "claude_gpt") : default,
            alternate ? BalanceLimit.Read(sample, 10080, "claude_gpt") : default);
    }

    internal BalanceLimit Limit(string? pool, int minutes) => pool == "claude_gpt"
        ? (minutes == 300 ? AltShort : AltWeek) : (minutes == 300 ? Short : Week);
}

internal readonly record struct BalancePoint(DateTimeOffset At, double Value, DateTimeOffset? Reset, bool Connected);

internal sealed class BalanceHistory
{
    private readonly SortedList<DateTimeOffset, BalanceFrame> frames = [];

    internal void Record(BalanceFrame frame)
    {
        frames[frame.At] = frame;
        var cutoff = frames.Keys[^1].AddDays(-7);
        // Prune in batches so the oldest entry does not shift an entire week on every poll.
        if (frames.Keys[0] < cutoff.AddHours(-1))
            while (frames.Count > 0 && frames.Keys[0] < cutoff) frames.RemoveAt(0);
    }

    internal void Import(BalanceHistory saved)
    {
        foreach (var frame in saved.frames.Values)
            if (!frames.ContainsKey(frame.At)) Record(frame);
    }

    internal List<BalancePoint> Series(QuotaSample? latest, string? pool, int minutes, DateTimeOffset now)
    {
        var points = new List<BalancePoint>();
        if (latest is null) return points;
        var last = BalanceFrame.From(latest);
        var start = now.AddMinutes(-minutes);
        BalancePoint? previous = null;
        void Add(BalanceFrame frame)
        {
            if (!string.Equals(frame.Plan, last.Plan, StringComparison.OrdinalIgnoreCase))
            {
                points.Clear();
                previous = null;
                return;
            }
            var limit = frame.Limit(pool, minutes);
            if (limit.Remaining is not { } value)
            {
                previous = null;
                return;
            }
            var connected = latest.AccountScope is not null && previous is { } prior &&
                frame.At - prior.At <= TimeSpan.FromMinutes(5) &&
                ((prior.Reset is { } a && limit.Reset is { } b && (a - b).Duration() <= TimeSpan.FromSeconds(2) && a > frame.At)
                 || (prior.Reset is null && limit.Reset is null && Math.Abs(prior.Value - value) < .001));
            var point = new BalancePoint(frame.At, value, limit.Reset, connected);
            points.Add(point);
            previous = point;
        }
        if (latest.AccountScope is not null)
            foreach (var frame in frames.Values)
                if (frame.Provider == latest.Provider && frame.Account == latest.AccountScope &&
                    frame.At >= start && frame.At < last.At && frame.At <= now) Add(frame);
        if (last.At >= start && last.At <= now) Add(last);
        return points;
    }
}

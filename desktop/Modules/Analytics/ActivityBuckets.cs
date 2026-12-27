namespace QuotaLab.Modules.Analytics;

// Both charts use the same reset boundaries. A five-hour window may begin at 23:15.
internal sealed class ActivityBuckets
{
    private readonly DateTimeOffset _start;
    private readonly DateTimeOffset _end;
    private readonly long _ticks;
    internal bool Daily => _ticks == TimeSpan.TicksPerDay;
    internal string[] Labels { get; }

    private ActivityBuckets(DateTimeOffset start, DateTimeOffset end, bool weekly)
    {
        _start = start;
        _end = end;
        _ticks = weekly ? TimeSpan.TicksPerDay : TimeSpan.TicksPerHour;
        var length = (end - start).Ticks;
        // Invalid or unbounded windows must not allocate a series of arbitrary length.
        var count = length <= 0 ? 0 : (length - 1) / _ticks + 1;
        Labels = count > 31 ? [] : new string[count];
        for (int i = 0; i < Labels.Length; i++)
            Labels[i] = start.AddTicks(i * _ticks).ToLocalTime().ToString(weekly ? "%d" : "HH:mm");
    }

    internal static ActivityBuckets Create(DateTimeOffset start, DateTimeOffset end, bool weekly, DateTimeOffset? through = null)
    {
        // The report includes events at the cutoff. Each quota window excludes the next reset.
        if (through is { } cutoff && cutoff < end) end = cutoff.AddTicks(1);
        return new(start, end, weekly);
    }

    internal int Index(DateTimeOffset? time)
    {
        if (Labels.Length == 0 || time is not { } at || at < _start || at >= _end) return -1;
        return (int)((at - _start).Ticks / _ticks);
    }

    internal double?[] Sum<T>(IEnumerable<T> rows, Func<T, DateTimeOffset?> time, Func<T, double?> value) =>
        Sum(rows, time, value, out _);

    internal double?[] Sum<T>(IEnumerable<T> rows, Func<T, DateTimeOffset?> time, Func<T, double?> value, out int[] counts)
    {
        var sums = new double?[Labels.Length];
        counts = new int[sums.Length];
        foreach (var row in rows)
        {
            int i = Index(time(row));
            if (i < 0) continue;
            counts[i]++;
            if (value(row) is >= 0 and < double.PositiveInfinity and var amount)
                sums[i] = sums[i].GetValueOrDefault() + amount;
        }
        // A quiet interval is zero. A prompt without any reliable data leaves a gap.
        for (int i = 0; i < sums.Length; i++)
            if (counts[i] == 0) sums[i] = 0;
        return sums;
    }
}

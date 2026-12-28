namespace QuotaLab.Modules.Benchmarks.Domain;

// Only a complete group can restore an account interval. Estimates live in the report,
// never on a BenchmarkReading used for ranking, history or calibration.
internal sealed class BenchmarkQuotaSplit
{
    internal sealed record Entry(string Id, BenchmarkReading? Short, BenchmarkReading? Week, BenchmarkApiCost? Price);

    private readonly Dictionary<(string Id, bool Weekly), double> estimates = [];
    internal bool Shared { get; private set; }
    internal bool HasMissingReadings { get; private set; }
    internal bool HasMissingCosts { get; private set; }
    internal bool CanEstimate => estimates.Count != 0;
    internal double? Get(string id, bool weekly) => estimates.TryGetValue((id, weekly), out var value) ? value : null;

    internal BenchmarkQuotaSplit(Entry[] entries)
    {
        Allocate(entries, false);
        Allocate(entries, true);
    }

    private void Allocate(Entry[] entries, bool weekly)
    {
        BenchmarkReading? Select(Entry e) => weekly ? e.Week : e.Short;
        var groups = entries.Where(e => Select(e)?.Shared != null).GroupBy(e => Select(e)!.Shared!.GroupId);
        foreach (var group in groups)
        {
            Shared = true;
            var rows = group.ToArray();
            var interval = Interval(rows.Select(Select).OfType<BenchmarkReading>().ToArray());
            if (interval?.ObservedDrop is not { } total ||
                rows.Any(r => string.IsNullOrEmpty(r.Id)) || rows.DistinctBy(r => r.Id).Count() != rows.Length)
            {
                HasMissingReadings = true;
                continue;
            }
            // Use the standard tariff, not the upper bound for long contexts.
            var weight = rows.Sum(r => r.Price?.Low ?? 0);
            if (rows.Any(r => r.Price?.Low is not > 0) || !double.IsFinite(weight))
            {
                HasMissingCosts = true;
                continue;
            }
            foreach (var row in rows)
                estimates[(row.Id, weekly)] = total * (row.Price!.Low / weight);
        }
    }

    internal static BenchmarkReading AccountTotal(BenchmarkReading[] readings, bool planChanged = false)
    {
        if (!readings.Any(r => r.Shared != null)) return BenchmarkReading.Combine(readings, planChanged);
        var intervals = readings.Where(r => r.Shared == null).ToList();
        foreach (var group in readings.Where(r => r.Shared != null).GroupBy(r => r.Shared!.GroupId))
            intervals.Add(Interval(group.ToArray()) ?? new BenchmarkReading("shared", null, null, null, null));
        return planChanged ? new("partial", null, null, null, null)
            : BenchmarkReading.Combine(intervals.ToArray(), false);
    }

    private static BenchmarkReading? Interval(BenchmarkReading[] group)
    {
        if (group.Length < 2 || group.Any(r => r.Status != "shared" || string.IsNullOrEmpty(r.Shared?.GroupId))) return null;
        var anchors = group.Where(r => r.Shared!.Count != 0 || r.Shared.Total.HasValue).ToArray();
        if (anchors is not [var last] || last.Shared!.Count != group.Length ||
            last.Shared.Total is not (>= 0 and <= 100) || last.Reset == null || !(last.After > last.Before)) return null;
        return new BenchmarkReading("observed", last.Shared.Total, last.Before, last.After, last.Reset);
    }
}

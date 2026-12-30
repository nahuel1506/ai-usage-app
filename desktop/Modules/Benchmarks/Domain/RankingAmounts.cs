namespace QuotaLab.Modules.Benchmarks.Domain;

/// <summary>Each axis requires all the winning samples. An absent reading never becomes a zero.</summary>
internal sealed record RankingAmounts(double? FiveHours, double? Weekly, double? ApiLow, double? ApiHigh, double? DurationMs)
{
    internal double? Metric(string axis) => axis switch
    {
        "5h" => FiveHours,
        "week" => Weekly,
        "api" => ApiLow,
        "time" => DurationMs / 60_000d,
        _ => null
    };

    internal static RankingAmounts From(BenchmarkRun run, IReadOnlyDictionary<string, BenchmarkApiCost>? costs)
    {
        var a = run.Attempt;
        bool plan = run.MatchesPlan(a.ComparisonPlan);
        var api = run.RunId is { Length: > 0 } id && costs?.TryGetValue(id, out var price) == true
            && price.Low >= 0 && price.High >= price.Low && double.IsFinite(price.High) ? price : null;
        return new(plan ? a.Measurement(false).ObservedDrop : null, plan ? a.Measurement(true).ObservedDrop : null,
            api?.Low, api?.High, a.DurationMs is > 0 and <= long.MaxValue / TimeSpan.TicksPerMillisecond ? a.DurationMs : null);
    }

    internal static RankingAmounts Unavailable { get; } = new(null, null, null, null, null);

    internal static RankingAmounts Mean(BenchmarkRun[] runs, IReadOnlyDictionary<string, BenchmarkApiCost>? costs) =>
        Aggregate(runs, costs, values => values.Average());

    internal static RankingAmounts Median(BenchmarkRun[] runs, IReadOnlyDictionary<string, BenchmarkApiCost>? costs) =>
        Aggregate(runs, costs, BenchmarkLeaderboardEngine.Median);

    private static RankingAmounts Aggregate(BenchmarkRun[] runs, IReadOnlyDictionary<string, BenchmarkApiCost>? costs,
        Func<IEnumerable<double>, double> aggregate)
    {
        var samples = runs.Select(run => From(run, costs)).ToArray();
        if (samples.Length == 1) return samples[0];
        double? Complete(Func<RankingAmounts, double?> metric)
        {
            if (samples.Length == 0 || samples.Any(s => !metric(s).HasValue)) return null;
            var value = aggregate(samples.Select(s => metric(s)!.Value));
            return double.IsFinite(value) ? value : null;
        }
        var high = Complete(s => s.ApiHigh);
        return new(Complete(s => s.FiveHours), Complete(s => s.Weekly),
            high.HasValue ? Complete(s => s.ApiLow) : null, high, Complete(s => s.DurationMs));
    }
}

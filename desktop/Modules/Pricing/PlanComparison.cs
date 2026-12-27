namespace QuotaLab.Modules.Pricing;

internal sealed record PlanComparison(decimal ExtraPercent, decimal? Target)
{
    internal static double? MonthlyPrice(IReadOnlyDictionary<string, double> prices, string planKey, double? fallback) =>
        prices.TryGetValue(planKey, out var value) ? value : fallback;

    // Equal monthly cost per successful task at the same quality.
    internal static PlanComparison? Calculate(decimal current, decimal alternative, int? completed)
    {
        if (current <= 0 || alternative <= 0 || completed <= 0) return null;
        var ratio = alternative / current;
        return new((ratio - 1) * 100, completed.HasValue ? Math.Ceiling(completed.Value * alternative / current) : null);
    }
}

using QuotaLab.Core.Formatting;

namespace QuotaLab.Modules.Analytics;

internal sealed record LivePoolSnapshot(
    string ProviderKey,
    string ProviderLabel,
    string PoolKey,
    string PoolLabel,
    double? Left5h,
    double? LeftWeek,
    bool IsStale);

internal sealed record BenchmarkModelHint(
    string ProviderKey,
    string PoolKey,
    string Model,
    string Effort,
    double ScorePct,
    int EvaluatedCount);

internal sealed record BestModelRecommendation(
    string Headline,
    string Detail,
    string TargetProviderTag,
    string TargetPool,
    string SeverityKey); // "AccentSuccess" | "AccentPrimary" | "AccentAmber" | "AccentDanger"

/// <summary>
/// Pure recommendation engine combining live multi-provider quota headroom and optional local benchmark scores
/// to surface the best provider/model currently available without burning a nearly-exhausted quota window.
/// </summary>
internal static class BestAvailableAdvisor
{
    internal static BestModelRecommendation? Evaluate(
        IReadOnlyList<LivePoolSnapshot> pools,
        IReadOnlyList<BenchmarkModelHint> benchmarkHints)
    {
        var usable = pools.Where(p => !p.IsStale && Bottleneck(p) > 0).ToArray();
        if (usable.Length == 0) return null;

        static double EffectiveHeadroom(LivePoolSnapshot p)
        {
            if (p.Left5h.HasValue && p.LeftWeek.HasValue)
                return Math.Min(p.Left5h.Value, p.LeftWeek.Value) * 0.7 + ((p.Left5h.Value + p.LeftWeek.Value) * 0.5) * 0.3;
            return p.Left5h ?? p.LeftWeek ?? 0;
        }

        static double Bottleneck(LivePoolSnapshot p) =>
            p.Left5h.HasValue && p.LeftWeek.HasValue
                ? Math.Min(p.Left5h.Value, p.LeftWeek.Value)
                : (p.Left5h ?? p.LeftWeek ?? 0);

        var scored = usable.Select(p =>
        {
            var headroom = EffectiveHeadroom(p);
            var minLeft = Bottleneck(p);
            var topHint = benchmarkHints
                .Where(h => h.EvaluatedCount > 0 &&
                    string.Equals(h.ProviderKey, p.ProviderKey, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrEmpty(h.PoolKey) || string.Equals(h.PoolKey, p.PoolKey, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(h => h.ScorePct)
                .ThenByDescending(h => h.EvaluatedCount)
                .FirstOrDefault();

            // Balance quality + availability: never recommend a pool below 15 % if a healthier pool exists
            var qualityBonus = minLeft >= 20 && topHint is not null ? topHint.ScorePct * 0.35 : 0;
            var rankScore = headroom + qualityBonus;
            return (Pool: p, Headroom: headroom, MinLeft: minLeft, TopHint: topHint, RankScore: rankScore);
        })
        .OrderByDescending(x => x.MinLeft >= 15)
        .ThenByDescending(x => x.RankScore)
        .ToArray();

        var best = scored[0];
        var p = best.Pool;
        var label = string.Equals(p.PoolLabel, p.ProviderLabel, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(p.PoolLabel)
            ? p.ProviderLabel
            : $"{p.ProviderLabel} · {p.PoolLabel}";

        var severity = best.MinLeft < 15 ? "AccentDanger"
            : best.MinLeft < 30 ? "AccentAmber"
            : "AccentSuccess";

        if (best.TopHint is { } hint && best.MinLeft >= 15)
        {
            return new BestModelRecommendation(
                Headline: $"{hint.Model} ({Formatters.EffortLabel(hint.Effort)}) en {label}",
                Detail: $"{Formatters.Percent(hint.ScorePct)} de éxito en {hint.EvaluatedCount} {(hint.EvaluatedCount == 1 ? "corrida" : "corridas")}",
                TargetProviderTag: p.ProviderKey, TargetPool: p.PoolKey,
                SeverityKey: severity);
        }

        if (usable.Length == 1 && best.MinLeft >= 15) return null;
        return new BestModelRecommendation(
            Headline: label,
            Detail: best.MinLeft < 15
                ? "Queda poca cuota en los grupos disponibles."
                : "El grupo con más margen para seguir trabajando.",
            TargetProviderTag: p.ProviderKey, TargetPool: p.PoolKey,
            SeverityKey: severity);
    }
}

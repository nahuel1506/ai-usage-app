using QuotaLab.Core.Formatting;

namespace QuotaLab.Modules.Analytics;

internal enum PaceSeverity { Healthy, Elevated, Critical }

internal sealed record WeeklyPaceAssessment(PaceSeverity Severity, string SummaryText, string DetailTooltip);

internal static class QuotaPaceService
{
    internal static WeeklyPaceAssessment? AssessWeeklyPace(
        double? remainingPct,
        DateTimeOffset? resetsAt,
        DateTimeOffset observedAt)
    {
        if (remainingPct is not { } remaining || !double.IsFinite(remaining) || resetsAt is not { } reset) return null;
        var elapsed = TimeSpan.FromDays(7) - (reset - observedAt);
        if (observedAt >= reset || elapsed < TimeSpan.FromHours(2)) return null;

        var used = 100.0 - Math.Clamp(remaining, 0.0, 100.0);
        var elapsedPct = elapsed.TotalDays / 7.0 * 100.0;
        var duration = elapsed.TotalDays < 1
            ? $"{Formatters.Fixed(elapsed.TotalHours, "0")} h"
            : $"{Formatters.Fixed(elapsed.TotalDays, "0.#")} d";
        var consumption = $"{Formatters.Percent(used)} en {duration}";
        var detail = $"Consumiste {consumption}. Transcurrió el {Formatters.Fixed(elapsedPct, "0")} % de la semana.";
        if (used < 2)
            return new(PaceSeverity.Healthy, $"Ritmo bajo · {consumption}", detail);
        if (remaining <= 0)
            return new(PaceSeverity.Critical, $"Cuota semanal agotada · reinicia {Formatters.LocalTime(reset)}", detail);

        var paceRatio = used / elapsedPct;
        var (severity, label) = paceRatio switch
        {
            >= 1.45 => (PaceSeverity.Critical, "Gasto acelerado"),
            >= 1.12 => (PaceSeverity.Elevated, "Ritmo elevado"),
            > 0.9 => (PaceSeverity.Elevated, "Ritmo al límite"),
            _ => (PaceSeverity.Healthy, "Ritmo equilibrado"),
        };
        return new(severity, $"{label} · {consumption}", $"{detail} El consumo equivale a {Formatters.Fixed(paceRatio, "0.0")}× el ritmo uniforme.");
    }
}

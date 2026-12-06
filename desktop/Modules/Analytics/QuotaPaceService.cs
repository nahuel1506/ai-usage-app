using QuotaLab.Core.Formatting;

namespace QuotaLab.Modules.Analytics;

internal enum PaceSeverity { Healthy, Elevated, Critical }

internal sealed record WeeklyPaceAssessment(
    PaceSeverity Severity,
    double UsedPct,
    double ElapsedPct,
    double ElapsedDays,
    double PaceRatio,
    DateTimeOffset? ProjectedExhaustionAt,
    double ProjectedMarginPct,
    string SummaryText,
    string DetailTooltip);

/// <summary>
/// Pure domain calculator comparing weekly quota consumption against elapsed weekly window time,
/// projecting exhaustion dates or healthy end-of-week margins.
/// </summary>
internal static class QuotaPaceService
{
    private const double WeekMinutes = 10080.0;

    internal static WeeklyPaceAssessment? AssessWeeklyPace(
        double? remainingPct,
        DateTimeOffset? resetsAt,
        DateTimeOffset nowUtc)
    {
        if (!remainingPct.HasValue || !resetsAt.HasValue) return null;
        var remaining = Math.Clamp(remainingPct.Value, 0.0, 100.0);
        var used = 100.0 - remaining;

        var windowStart = resetsAt.Value.AddMinutes(-WeekMinutes);
        var elapsed = nowUtc - windowStart;
        var timeLeft = resetsAt.Value - nowUtc;
        if (timeLeft <= TimeSpan.Zero || elapsed < TimeSpan.FromHours(2)) return null;

        var elapsedHours = elapsed.TotalHours;
        var elapsedDays = elapsed.TotalDays;
        var elapsedPct = Math.Clamp((elapsed.TotalMinutes / WeekMinutes) * 100.0, 0.01, 99.99);

        if (used < 2.0)
        {
            return new WeeklyPaceAssessment(
                PaceSeverity.Healthy,
                used,
                elapsedPct,
                elapsedDays,
                0.0,
                null,
                100.0 - used,
                $"Ritmo bajo · {used.ToString("0.#", Formatters.Locale)} % en {FormatDays(elapsedDays)}",
                $"Transcurrió {elapsedPct.ToString("0", Formatters.Locale)} % de la semana ({FormatDays(elapsedDays)}) con consumo mínimo.");
        }

        var ratePerHour = used / elapsedHours;
        var paceRatio = used / elapsedPct;
        var projectedTotalPct = ratePerHour * (WeekMinutes / 60.0);
        var projectedMargin = 100.0 - projectedTotalPct;

        if (remaining <= 0.1)
        {
            return new WeeklyPaceAssessment(
                PaceSeverity.Critical,
                used,
                elapsedPct,
                elapsedDays,
                paceRatio,
                nowUtc,
                0.0,
                $"Cuota semanal agotada · reinicia {Formatters.LocalTime(resetsAt.Value)}",
                $"Consumiste el 100 % en {FormatDays(elapsedDays)} ({elapsedPct.ToString("0", Formatters.Locale)} % de la semana).");
        }

        if (paceRatio >= 1.12 && projectedTotalPct > 105.0)
        {
            var hoursToEmpty = remaining / ratePerHour;
            var exhaustionAt = nowUtc.AddHours(hoursToEmpty);
            var critical = paceRatio >= 1.45 || hoursToEmpty < 24.0;
            var dayLabel = FormatShortDayTime(exhaustionAt);
            var summary = critical
                ? $"Gasto acelerado · {used.ToString("0", Formatters.Locale)} % en {FormatDays(elapsedDays)} · se agotaría {dayLabel}"
                : $"Ritmo elevado · {used.ToString("0", Formatters.Locale)} % en {FormatDays(elapsedDays)} · se agotaría {dayLabel}";
            var tip = $"Ritmo actual: {paceRatio.ToString("0.0", Formatters.Locale)}× respecto al tiempo transcurrido ({elapsedPct.ToString("0", Formatters.Locale)} % de la semana).\n"
                + $"A este ritmo la cuota semanal llegaría a 0 % alrededor del {Formatters.LocalTime(exhaustionAt)} (antes del reinicio el {Formatters.LocalTime(resetsAt.Value)}).";
            return new WeeklyPaceAssessment(
                critical ? PaceSeverity.Critical : PaceSeverity.Elevated,
                used,
                elapsedPct,
                elapsedDays,
                paceRatio,
                exhaustionAt,
                projectedMargin,
                summary,
                tip);
        }

        var marginClamped = Math.Clamp(projectedMargin, 0.0, 99.0);
        var healthySummary = marginClamped >= 10.0
            ? $"Ritmo equilibrado · margen est. ~{marginClamped.ToString("0", Formatters.Locale)} %"
            : $"Ritmo al límite · {used.ToString("0", Formatters.Locale)} % en {FormatDays(elapsedDays)}";
        var healthyTip = $"Consumiste {used.ToString("0.#", Formatters.Locale)} % en {FormatDays(elapsedDays)} ({elapsedPct.ToString("0", Formatters.Locale)} % de la semana, ritmo {paceRatio.ToString("0.0", Formatters.Locale)}×).\n"
            + $"Proyección al reinicio ({Formatters.LocalTime(resetsAt.Value)}): ~{Math.Min(100, projectedTotalPct).ToString("0", Formatters.Locale)} % usado.";
        return new WeeklyPaceAssessment(
            marginClamped < 10.0 ? PaceSeverity.Elevated : PaceSeverity.Healthy,
            used,
            elapsedPct,
            elapsedDays,
            paceRatio,
            null,
            marginClamped,
            healthySummary,
            healthyTip);
    }

    private static string FormatDays(double days) =>
        days < 1.0
            ? $"{Math.Max(1, Math.Round(days * 24.0)).ToString("0", Formatters.Locale)} h"
            : $"{days.ToString("0.#", Formatters.Locale)} d";

    private static string FormatShortDayTime(DateTimeOffset utc)
    {
        var local = utc.ToLocalTime();
        var today = DateTimeOffset.Now.Date;
        if (local.Date == today) return $"hoy {local:HH:mm}";
        if (local.Date == today.AddDays(1)) return $"mañana {local:HH:mm}";
        var dayName = local.ToString("ddd", Formatters.Locale).TrimEnd('.');
        return $"{dayName} {local:HH:mm}";
    }
}

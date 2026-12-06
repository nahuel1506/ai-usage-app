using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Analytics;

internal enum QuotaAlertKind { LowQuota, QuotaReset }

internal sealed record QuotaAlertEvent(
    QuotaAlertKind Kind,
    ProviderKind Provider,
    string Pool,
    int Minutes,
    double LeftPercent,
    string Title,
    string Message);

/// <summary>
/// Pure non-UI state tracker detecting discrete low-quota and quota-reset transitions
/// without spamming duplicate notifications inside the same reset cycle.
/// </summary>
internal sealed class QuotaAlertTracker
{
    private sealed class WindowState
    {
        public double? LastLeft;
        public DateTimeOffset? LastResetAt;
        public bool LowNotifiedInCycle;
    }

    private readonly Dictionary<(ProviderKind, string, int), WindowState> tracked = [];

    internal QuotaAlertEvent[] Evaluate(
        QuotaSample sample,
        bool notifyLow,
        int lowThresholdPct,
        bool notifyReset)
    {
        var alerts = new List<QuotaAlertEvent>();
        var threshold = Math.Clamp(lowThresholdPct, 5, 50);

        foreach (var row in sample.Quota.Rows("windows"))
        {
            var minutesLong = row.Count("minutes");
            if (minutesLong is not (300 or 10080)) continue;
            var minutes = (int)minutesLong.Value;
            var used = row.Number("usedPercent");
            if (!used.HasValue) continue;
            var left = Math.Clamp(100.0 - used.Value, 0.0, 100.0);
            var pool = row.Text("pool") ?? sample.Provider.DefaultPool();
            var resetAt = row.Date("resetsAt");
            var key = (sample.Provider, pool.ToLowerInvariant(), minutes);

            if (!tracked.TryGetValue(key, out var state))
            {
                state = new WindowState
                {
                    LastLeft = left,
                    LastResetAt = resetAt,
                    // Do not spam immediately at startup if the user opens the app already low.
                    LowNotifiedInCycle = left <= threshold,
                };
                tracked[key] = state;
                continue;
            }

            var cycleRolled = resetAt.HasValue && state.LastResetAt.HasValue &&
                (resetAt.Value - state.LastResetAt.Value).TotalMinutes > 5;
            if (cycleRolled) state.LowNotifiedInCycle = false;

            var windowLabel = BuildWindowLabel(sample.Provider, pool, minutes);

            if (notifyReset && state.LastLeft is < 95.0 && (left >= 99.0 || (cycleRolled && left >= 98.0)))
            {
                alerts.Add(new QuotaAlertEvent(
                    QuotaAlertKind.QuotaReset,
                    sample.Provider,
                    pool,
                    minutes,
                    left,
                    $"{sample.Provider.DisplayName()} · Cuota reiniciada",
                    $"La ventana {windowLabel} volvió al {Formatters.Percent(left)} disponible."));
                state.LowNotifiedInCycle = false;
            }
            else if (notifyLow && !state.LowNotifiedInCycle && left <= threshold && (state.LastLeft is null || state.LastLeft > threshold || cycleRolled))
            {
                var resetHint = resetAt.HasValue ? $" · {Formatters.FormatCountdown(resetAt.Value)}" : "";
                alerts.Add(new QuotaAlertEvent(
                    QuotaAlertKind.LowQuota,
                    sample.Provider,
                    pool,
                    minutes,
                    left,
                    $"{sample.Provider.DisplayName()} · Cuota baja",
                    $"Te queda {Formatters.Percent(left)} en {windowLabel}{resetHint}."));
                state.LowNotifiedInCycle = true;
            }

            // Re-arm low-quota alert if quota recovers well above threshold
            if (left > threshold + 10.0) state.LowNotifiedInCycle = false;
            state.LastLeft = left;
            if (resetAt.HasValue) state.LastResetAt = resetAt;
        }

        return [.. alerts];
    }

    private static string BuildWindowLabel(ProviderKind provider, string pool, int minutes)
    {
        var win = minutes == 300 ? "de 5 h" : "semanal";
        if (provider != ProviderKind.Antigravity) return win;
        var group = pool.Equals("claude_gpt", StringComparison.OrdinalIgnoreCase) ? "Claude / GPT" : "Gemini";
        return $"{group} ({win})";
    }
}

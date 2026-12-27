using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Overview;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Shell;

internal sealed record MiniViewData(ProviderKind Provider, string? Pool, string? Account, string Label,
    string Reading, string CompactReading, bool Fresh, BalanceCell? Short, BalanceCell? Week,
    RecentChatRow? Prompt, int? Minutes, DateTimeOffset? NextChange, string EmptyMessage)
{
    public string PromptValue => Prompt?.Prompt.Text ?? "—";
    public string? Duration => Prompt?.DurationMs is { } ms ? PromptDuration(ms) : null;
    public string PromptInfo => Prompt is null ? EmptyMessage
        : string.Join("  ·  ", new[] { Prompt.Stamp,
            Minutes == 300 ? "Cuota de 5 h" : "Cuota semanal", Prompt.Prompt.Caption }.Where(s => !string.IsNullOrEmpty(s)));

    internal static MiniViewData For(ProviderState state, string? pool, string label, DateTimeOffset now)
    {
        var sample = state.Detected ? state.AccountBalance : null;
        DateTimeOffset? next = state.NextBalanceExpiry(pool, now);

        BalanceCell? Meter(int minutes)
        {
            if (sample?.Left(minutes, pool) is not { } left) return null;
            if (sample.ValidUntil <= now) return null;
            var reset = sample.Window(minutes, pool).Date("resetsAt");
            if (reset <= now) return new("—", null, "Esperando lectura", "La cuota se reinició.");
            // Expire saved or paused balances too, even after their freshness timer elapsed.
            if (reset is { } end && (next is null || end < next)) next = end;
            var caption = BalanceCell.ResetCaption(reset, minutes, now);
            return new(Percent(left), left, caption, caption);
        }

        var shortCell = Meter(300);
        var weekCell = Meter(10080);
        var hasReading = shortCell?.Measured == true || weekCell?.Measured == true;
        var fresh = hasReading && state.HasFreshReading(now);
        var stamp = sample?.At.ToLocalTime().ToString(sample.At.LocalDateTime.Date == now.LocalDateTime.Date
            ? "HH:mm" : "dd/MM HH:mm", Locale);
        var passive = hasReading && state.HasPassiveReading(now);
        var status = !hasReading ? "Sin lectura" : fresh ? "Saldo disponible" : passive ? "Último informe" : "Lectura anterior";
        var chats = hasReading ? RecentChats.For(state, pool, now, preferFiveHours: true) : null;
        var prompt = chats?.Minutes is null ? null : chats.Rows.FirstOrDefault();
        var message = !hasReading ? "Esperando una lectura de cuota"
            : state.QuotaRevision != state.AnalyticsRevision ? "Actualizando el historial…"
            : chats?.Minutes is null ? "Sin lectura para este período" : "Sin actividad en este período";
        return new(state.Kind, pool, state.AccountScope, label, hasReading ? $"{status} · {stamp}" : status,
            fresh || passive ? stamp! : status, fresh, shortCell, weekCell, prompt, chats?.Minutes, next, message);
    }
}

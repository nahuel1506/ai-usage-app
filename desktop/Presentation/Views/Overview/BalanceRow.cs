using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Collection;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Overview;

internal sealed record BalanceCell(string Text, double? Available, string Reset, string Hint, bool WeeklyOnly = false)
{
    public bool Measured => Available.HasValue;
    public bool HasReset => Reset.Length > 0;

    internal static BalanceCell From(ProviderState state, string? pool, int minutes, DateTimeOffset now)
    {
        var sample = state.AccountBalance;
        if (sample?.Left(minutes, pool) is not { } left)
        {
            bool weeklyOnly = minutes == 300 && state.Kind == ProviderKind.Codex &&
                sample?.AvailableWindows(pool).WeeklyOnly == true && sample.Window(300, pool).ValueKind == JsonValueKind.Undefined;
            return weeklyOnly ? new("Solo semanal", null, "", "La cuenta informa únicamente la cuota semanal.", WeeklyOnly: true)
                : new("Sin lectura", null, "", "El agente todavía no informó el saldo de esta ventana.");
        }
        var reset = sample.Window(minutes, pool).Date("resetsAt");
        if (sample.ValidUntil <= now)
            return new("—", null, "Esperando informe", "El último informe de Claude Desktop ya no está vigente.");
        if (sample.FromClaudeDesktop)
            return new(Percent(left), left, "", "Claude Desktop informó el saldo sin indicar el próximo reinicio.");
        if (state.Kind == ProviderKind.ClaudeCode && reset <= now)
            return new("—", null, "Esperando lectura", "La cuota se reinició. Esperando el próximo informe de Claude Code.");
        var notes = new List<string>();
        var caption = ResetCaption(reset, minutes, now);
        if (reset is { Year: >= 2000 } time) notes.Add("Reinicio informado · " + LocalTime(time));
        var estimate = PromptEstimate.For(state, pool, minutes, now);
        notes.AddRange(new[] { estimate.Value, estimate.Basis, estimate.Detail }.OfType<string>().Where(t => t.Length > 0));
        if (minutes == 10080 && state.HasFreshReading(now) && reset > now &&
            QuotaPaceService.AssessWeeklyPace(left, reset, sample.At) is { } pace)
            notes.Add(pace.SummaryText + " · " + pace.DetailTooltip);
        return new(Percent(left), left, caption, string.Join(Environment.NewLine, notes));
    }

    internal static string ResetCaption(DateTimeOffset? reset, int minutes, DateTimeOffset now)
    {
        if (reset is not { Year: >= 2000 } time) return "";
        var local = time.ToLocalTime();
        return time <= now ? $"Reinicio · {LocalTime(time)}"
            : minutes == 300 || local.Date == now.ToLocalTime().Date ? $"Reinicia a las {local:HH:mm}"
            : "Reinicia el " + local.ToString("d MMM", Locale).TrimEnd('.') + ".";
    }
}

internal sealed record BalanceRow(ProviderKind Provider, string Name, string Source, BalanceCell Short, BalanceCell Week,
    string LastRead, string Notice, string BadgeText = "", string BadgeTooltip = "", bool IsWarningBadge = false,
    string? Pool = null, string? ReadingWarning = null, bool Passive = false)
{
    public string AccountLabel => Provider == ProviderKind.Antigravity
        ? $"{Provider.DisplayName()} · {Name.Replace(" / ", "\u00a0/\u00a0")}" : Name;
    public bool HasBadge => BadgeText.Length > 0;
    public string ReadingLabel => $"{ReadingWarning ?? (Passive ? "Último informe" : "Última lectura")} · {LastRead}";
    public string AccessibleName => AccountLabel + (Source == Provider.DisplayName() ? "" : $", {Source}") +
        (HasBadge ? $", {BadgeText}" : "") + $". 5 horas: {Short.Text} {Short.Reset}. Semanal: {Week.Text} {Week.Reset}. {ReadingLabel}.";
}

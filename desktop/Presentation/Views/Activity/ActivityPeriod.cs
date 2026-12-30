using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed record ActivityPeriod(string Key, string Label, DateTimeOffset? Start, DateTimeOffset? End,
    bool Current, bool Weekly, double? Value, string Hint, bool Empty = false, double? Estimated = null, double? Account = null,
    DateTimeOffset? EarlyResetObservedAt = null, bool CalendarWeek = false, string? ResetRange = null, double? PartialPp = null)
{
    // Only the visual total combines the two amounts. The measured value stays independent.
    public double? DisplayValue => Empty ? null : Total(Value, Estimated.GetValueOrDefault());
    public string ValueLabel => Empty ? "Sin actividad" : DisplayValue is null ? "Sin medición"
        : FormatTotal(Value, Estimated.GetValueOrDefault());

    internal string AccountLabel => Percent(Account);
    internal bool HasBalance => Account is >= 0 and <= 100;

    internal static string BalanceLabel(double? used, bool current) =>
        $"{Percent(100 - used)} {(current ? "disponible" : "sin usar")}";

    internal string Description
    {
        get
        {
            var lines = new List<string>();
            if (Account is { } account && (DisplayValue is null || Math.Abs(account - DisplayValue.Value) >= 0.005))
                lines.Add($"Uso de la cuenta · {Percent(account)}");
            if (Value > 0 && Estimated is > 0 and var estimate)
                lines.Add($"Medido · {Percent(Value)}   Estimado · {QuotaEstimate.Format(estimate)}");
            if (Hint.Length > 0) lines.Add(Hint);
            return string.Join(Environment.NewLine, lines);
        }
    }

    private static double? Total(double? measured, double estimated) =>
        estimated > 0 ? measured.GetValueOrDefault() + estimated : measured;

    internal static string FormatTotal(double? measured, double estimated) =>
        Total(measured, estimated) is not { } total ? "—"
            : estimated > 0 ? QuotaEstimate.Format(total) : Percent(total);

    public string DateLabel => !Weekly && Start is { } start && End.HasValue
        ? start.ToLocalTime().ToString("d MMM", Locale).TrimEnd('.') + " · " + Interval
        : Interval;
    public string HistoryLabel => Current ? DateLabel + " · Actual" : DateLabel;
    public string? ResetLabel => Current ? null : ResetRange ?? (EarlyResetObservedAt is { } reset
        ? $"Reinicio anticipado · {reset.ToLocalTime():HH:mm}" : null);

    internal static string? FormatResetRange(JsonElement window)
    {
        var range = window.Get("earlyResetRange");
        if (range.Date("from")?.ToLocalTime() is not { } from || range.Date("to")?.ToLocalTime() is not { } to || from >= to)
            return null;
        return from.Date == to.Date ? $"Reinicio entre {from:HH:mm} y {to:HH:mm}"
            : $"Reinicio entre {from:dd/MM HH:mm} y {to:dd/MM HH:mm}";
    }

    internal string Interval => FormatInterval(Start, End, Weekly, Label);

    internal static string FormatInterval(DateTimeOffset? start, DateTimeOffset? end, bool weekly, string fallback)
    {
        if (start is null || end is null) return fallback;
        var a = start.Value.ToLocalTime();
        var b = end.Value.ToLocalTime();
        if (!weekly) return $"{a:HH:mm}–{b:HH:mm}";
        var first = a.Month == b.Month ? a.Day.ToString(Locale) : a.ToString("d MMM", Locale).TrimEnd('.');
        return $"{first}–{b.ToString("d MMM", Locale).TrimEnd('.')}";
    }
}

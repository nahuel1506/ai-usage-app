using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed record ActivityPeriod(string Key, string Label, DateTimeOffset? Start, DateTimeOffset? End,
    bool Current, bool Weekly, double? Value, string Hint, bool Empty = false, double? Estimated = null)
{
    // Only the visual total combines the two amounts. The measured value stays independent.
    public double? DisplayValue => Estimated is > 0 ? Value.GetValueOrDefault() + Estimated : Value;
    public string ValueLabel => Empty ? "Sin actividad" : DisplayValue is not { } total ? "Sin medición"
        : Estimated is > 0 ? QuotaEstimate.Format(total) : Percent(total);

    public string? Range => !Weekly && Start.HasValue && End.HasValue ? Interval : null;
    public string Stamp
    {
        get
        {
            if (Start is not { } start || End is not { } end) return Label;
            var from = start.ToLocalTime();
            if (!Weekly) return from.ToString("d MMM", Locale).TrimEnd('.');
            var to = end.ToLocalTime();
            return from.Month == to.Month ? Interval : $"{from:d'/'MM}–{to:d'/'MM}";
        }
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

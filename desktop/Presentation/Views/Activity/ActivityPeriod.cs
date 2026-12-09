using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed record ActivityPeriod(string Key, string Label, DateTimeOffset? Start, DateTimeOffset? End,
    bool Current, bool Weekly, double? Value, string Hint, bool Empty = false)
{
    public string ValueLabel => Empty ? "Sin actividad" : Value.HasValue ? Percent(Value) : "Sin medición";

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

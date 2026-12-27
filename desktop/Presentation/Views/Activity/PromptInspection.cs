using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed record PromptPreview(InteractionRow Row)
{
    internal string Key => Row.Key;
    internal string Label => Row.Label;
    internal string Amount => Row.Quota.ListAmount;
    internal bool Numeric => Row.Quota.Attributed.HasValue;
    internal string? Duration => Row.DurationMs.HasValue ? Row.Duration : null;
    internal string Hint => $"{Row.Label}\n{Row.Metadata}\n{Row.Quota.Hint}";
    internal string Model => Row.Model;
    internal string Effort => Row.Effort;
    internal string Price => UsdAmount(Row.CostUsd, Row.PartialCost);
    internal string Stamp => (Row.At is null ? Row.Clock : ShortStamp(Row.At)) + (Row.Quota.Partial ? " · Parcial" : "");

    internal static string ShortStamp(DateTimeOffset? at) => at is { } date ? $"{ShortDay(at)}, {date.LocalDateTime:HH:mm}" : "—";

    internal static string ShortDay(DateTimeOffset? at)
    {
        if (at is null) return "—";
        var local = at.Value.ToLocalTime();
        return (DateTime.Today - local.Date).Days switch
        {
            0 => "Hoy",
            1 => "Ayer",
            _ => local.ToString("d MMM", Locale).TrimEnd('.')
        };
    }
}

internal sealed record PromptLimit(string Text, string Hint, bool Numeric, bool Active);
internal sealed record PromptCostPart(string Label, double Amount, string Color)
{
    internal string Price => Money(Amount);
}

internal sealed class PromptInspection(InteractionRow row, QuotaAvailability quota, double? periodCost)
{
    internal string Key => row.Key;
    public string Label => row.Label;
    public string ApiHint => row.ApiHint;
    public string? Model => row.Model is "" or "—" ? null : row.Model;
    public string Effort => row.Effort;
    internal string? PriceNote => row.ApiIssue;
    internal string Stamp => row.Day is null ? row.Clock : $"{row.Day} · {row.Clock}";
    internal string? TimeHint => row.TimeHint;
    internal string Duration => row.Duration;
    internal string Tokens => row.TokensShort + (row.PartialTokens ? " · parcial" : "");
    internal PromptSkill[] Skills => row.Skills;
    internal string? CostShare => periodCost is > 0 && row.CostUsd is { } cost ? Percent(100 * cost / periodCost.Value) : null;
    internal string Cost => UsdAmount(row.CostUsd, row.PartialCost);
    internal IEnumerable<PromptCostPart> Parts => row.CostUsd.HasValue ? CostParts(row.ApiCost) : [];
    internal PromptLimit? Five => quota.HasFiveHours ? Limit(row.ShortQuota, !row.Weekly) : null;
    internal PromptLimit? Week => quota.HasWeekly ? Limit(row.WeeklyQuota, row.Weekly) : null;
    internal string Hint => row.Quota.Hint;
    internal string Method => row.Quota.Estimate is { } estimate ? $"Estimación · {estimate.Method}" : row.Quota.Reading switch
    {
        ActivityReading.Shared => "Hubo actividad simultánea. No se pudo aislar el consumo.",
        ActivityReading.Complete => "Medida entre dos lecturas.",
        ActivityReading.Partial => "Se midió solo un tramo del prompt.",
        _ when row.Quota.CrossedReset => "El prompt cruzó un reinicio de cuota.",
        _ => "Faltan lecturas comparables."
    };

    private static PromptLimit Limit(PromptQuotaCell cell, bool active) =>
        new(cell.ListAmount, cell.Hint, cell.Attributed.HasValue, active);

    internal static IEnumerable<PromptCostPart> CostParts(JsonElement apiCost)
    {
        var parts = apiCost.Get("breakdown");
        if (parts.Number("inputUsd") is { } input) yield return new("Entrada sin caché", input, "AccentPrimary");
        if (parts.Number("cacheReadUsd") is { } read) yield return new("Lectura de caché", read, "AccentSecondary");
        if (parts.Number("cacheWriteUsd") is > 0 and var write) yield return new("Escritura de caché", write, "AccentPurple");
        if (parts.Number("outputUsd") is { } output) yield return new("Salida", output, "AccentAmber");
    }
}

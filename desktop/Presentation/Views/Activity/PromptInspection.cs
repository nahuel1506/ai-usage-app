using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed record PromptLimit(string Text, string Hint, bool Numeric, bool Active);
internal sealed record PromptCostPart(string Label, double Amount, string Color)
{
    internal string Price => Money(Amount);
}

internal sealed class PromptInspection(InteractionRow row, QuotaAvailability quota, int index, int count, double? periodCost)
{
    internal string Key => row.Key;
    public string Label => row.Label;
    public string ApiHint => row.ApiHint;
    internal string Stamp => row.Day is null ? row.Clock : $"{row.Day} · {row.Clock}";
    internal string? TimeHint => row.TimeHint;
    internal bool HasPrevious => index > 0;
    internal bool HasNext => index + 1 < count;
    internal string Duration => row.Duration;
    internal string Tokens => row.TokensShort;
    internal PromptSkill[] Skills => row.Skills;
    internal string? CostShare => periodCost is > 0 && row.CostUsd is { } cost ? Percent(100 * cost / periodCost.Value) : null;
    internal string Cost => row.CostUsd is null ? "—" : $"US{Money(row.CostUsd)}" + (row.PartialCost ? " · parcial" : "");
    internal IEnumerable<PromptCostPart> Parts => row.CostUsd.HasValue ? CostParts(row.ApiCost) : [];
    internal PromptLimit? Five => quota.HasFiveHours ? Limit(row.ShortQuota, !row.Weekly) : null;
    internal PromptLimit? Week => quota.HasWeekly ? Limit(row.WeeklyQuota, row.Weekly) : null;
    internal string Hint => row.Quota.Hint;
    internal string Method => row.Quota.Estimate is { } estimate ? $"Estimación · {estimate.Method}" : row.Quota.Status switch
    {
        "Compartida" => "Hubo actividad simultánea. No se pudo aislar el consumo.",
        "Medida" => "Medida entre dos lecturas.",
        "Parcial" => "Se midió solo un tramo del prompt.",
        "Reinicio" => "El prompt cruzó un reinicio de cuota.",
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

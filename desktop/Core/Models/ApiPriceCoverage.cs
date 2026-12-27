using System.Text.Json;
using QuotaLab.Core.Json;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Core.Models;

internal readonly record struct ApiPriceCoverage(double? Usd, long? PricedRequests, long? TotalRequests)
{
    internal bool IsComplete => PricedRequests is > 0 and var priced && priced == TotalRequests;
    internal bool IsPartial => PricedRequests is > 0 and var priced && priced < TotalRequests;

    internal static string? ExplainGap(JsonElement cost, string? model = null)
    {
        var reasons = cost.Get("missingReasons");
        if (reasons.ValueKind != JsonValueKind.Array || reasons.GetArrayLength() == 0) return null;
        if (reasons.GetArrayLength() > 1) return "Faltan datos de uso o tarifas en algunas llamadas.";
        var reason = reasons[0];
        if (reason.ValueKind != JsonValueKind.String) return null;
        return reason.GetString() switch
        {
            "missing-usage" => "Faltan datos de tokens para calcular el equivalente.",
            "incomplete-pricing" => "La tarifa no cubre todos los tipos de tokens usados.",
            "missing-model" => "El proveedor no indicó el modelo utilizado.",
            "unpriced-model" when model != null && IsModelCode(model) => "El proveedor aún no identificó el modelo.",
            "unpriced-model" => "Falta la tarifa del modelo para la fecha del prompt.",
            _ => null
        };
    }

    internal string? CoverageLabel => (PricedRequests, TotalRequests) switch
    {
        (_, 0) => "Sin llamadas registradas",
        ({ } priced, { } total) => $"{Number(priced)} de {CountLabel(total, "llamada tarifada", "llamadas tarifadas")}",
        _ => null
    };

    internal static ApiPriceCoverage Read(JsonElement summary)
    {
        var cost = summary.Get("apiCost");
        return new(cost.Number("usd"), cost.Count("pricedRequests"),
            cost.Count("totalRequests") ?? summary.Count("observedRequests"));
    }
}

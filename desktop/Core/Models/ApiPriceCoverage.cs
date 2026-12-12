using System.Text.Json;
using QuotaLab.Core.Json;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Core.Models;

internal readonly record struct ApiPriceCoverage(double? Usd, long? PricedRequests, long? TotalRequests)
{
    internal bool IsComplete => PricedRequests is > 0 and var priced && priced == TotalRequests;
    internal bool IsPartial => PricedRequests is > 0 and var priced && priced < TotalRequests;

    internal string? CoverageLabel => (PricedRequests, TotalRequests) switch
    {
        (_, 0) => "Sin llamadas registradas",
        ({ } priced, { } total) => $"{Number(priced)} de {Number(total)} {(total == 1 ? "llamada tarifada" : "llamadas tarifadas")}",
        _ => null
    };

    internal static ApiPriceCoverage Read(JsonElement summary)
    {
        var cost = summary.Get("apiCost");
        return new(cost.Number("usd"), cost.Count("pricedRequests"),
            cost.Count("totalRequests") ?? summary.Count("observedRequests"));
    }
}

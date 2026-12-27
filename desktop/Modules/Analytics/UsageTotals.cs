using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Analytics;

// A missing measurement affects coverage only when some part of the subtotal is known.
internal readonly record struct UsageTotals(double? Cost, bool PartialCost, long? Tokens, bool PartialTokens)
{
    internal static UsageTotals From(JsonElement item)
    {
        var price = ApiPriceCoverage.Read(item);
        var samples = item.Count("tokenSamples");
        // Older reports can have a token count without a sample count. Explicit zero means unavailable.
        var tokens = samples != 0 && item.Count("tokens") is >= 0 and var value ? value : (long?)null;
        return new(price.Usd, price.IsPartial, tokens, tokens.HasValue && samples < item.Count("steps"));
    }

    internal static UsageTotals From(InteractionRow row) =>
        new(row.CostUsd, row.PartialCost, row.TotalTokens, row.PartialTokens);

    internal static UsageTotals Sum(IEnumerable<UsageTotals> readings, bool incomplete)
    {
        double? cost = null;
        long? tokens = null;
        var partialPrice = incomplete;
        var partialTokens = incomplete;
        foreach (var reading in readings)
        {
            if (reading.Cost is >= 0 and var price && double.IsFinite(price)) cost = (cost ?? 0) + price;
            else partialPrice = true;
            if (reading.Tokens is >= 0 and var count) tokens = (tokens ?? 0) + count;
            else partialTokens = true;
            partialPrice |= reading.PartialCost;
            partialTokens |= reading.PartialTokens;
        }
        return new(cost, cost.HasValue && partialPrice, tokens, tokens.HasValue && partialTokens);
    }
}

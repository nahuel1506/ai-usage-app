using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Analytics;

// Both sources represent individual prompts. Never use a rolling account summary for a chat.
internal sealed record AccountModelUsage(string Model, string? Effort, int Prompts, long? MeanDurationMs,
    int Timed, PromptQuotaSummary Quota, double Estimated = 0, int EstimatedCount = 0,
    double? MeasuredPp = null, double? CostUsd = null, bool PartialCost = false)
{
    private readonly record struct Sample(string? Model, string? Effort, double? Duration, double? Measured,
        bool Partial, double? Estimated, double? CostUsd = null, bool PartialCost = false);

    private static Sample WindowSample(JsonElement item, string? model, WindowPromptQuota quota, UsageTotals usage) =>
        new(model, item.Text("effort"), item.Number("durationMs"), quota.Measured,
            quota.Reading == ActivityReading.Partial, quota.Estimated, usage.Cost, usage.PartialCost);

    internal static AccountModelUsage[] Group(IEnumerable<ActivityMoment> moments) =>
        Group(moments.Select(m => WindowSample(m.Item, m.Model, m.Quota, m.Usage)));

    internal static AccountModelUsage[] Group(IEnumerable<JsonElement> prompts, bool weekly) =>
        Group(prompts.Select(item => WindowSample(item, item.Text("model"),
            WindowPromptQuota.Read(item, weekly), UsageTotals.From(item))));

    internal static AccountModelUsage[] Group(IEnumerable<InteractionRow> rows) =>
        Group(rows.Select(row =>
        {
            var partial = row.Quota.Partial;
            return new Sample(row.Model, row.Effort, row.DurationMs,
                row.Quota.Complete || partial ? row.Quota.Value : null, partial,
                row.Quota.Estimate?.Pp, row.CostUsd, row.PartialCost);
        }));

    internal static (string Model, string? Effort) Key(string? model, string? effort) =>
        (model is null or "" or "—" ? "Sin modelo" : model,
            effort is "" or "—" or "unspecified" ? null : effort);

    private static AccountModelUsage[] Group(IEnumerable<Sample> prompts) =>
        prompts.GroupBy(item => Key(item.Model, item.Effort))
            .Select(group =>
            {
                var readings = new List<double>();
                var partial = 0;
                var timed = 0;
                var estimates = 0;
                var incompleteCost = false;
                double elapsed = 0;
                double estimated = 0;
                double? measured = null, cost = null;
                foreach (var item in group)
                {
                    if (item.Duration is >= 0 and var ms && ms < TimeSpan.MaxValue.TotalMilliseconds)
                    {
                        elapsed += ms;
                        timed++;
                    }
                    // Partial readings contribute to the total, never to the median.
                    if (item.Measured is >= 0 and var value)
                    {
                        measured = (measured ?? 0) + value;
                        if (item.Partial) partial++;
                        else readings.Add(value);
                    }
                    else if (item.Estimated is > 0 and var share)
                    {
                        estimated += share;
                        estimates++;
                    }
                    if (item.CostUsd is >= 0 and var usd && double.IsFinite(usd))
                        cost = (cost ?? 0) + usd;
                    else incompleteCost = true;
                    incompleteCost |= item.PartialCost;
                }
                return new AccountModelUsage(group.Key.Model, group.Key.Effort, group.Count(),
                    timed > 0 ? (long)Math.Round(elapsed / timed) : null, timed,
                    PromptQuotaSummary.FromCompleteReadings(readings, partial),
                    estimated, estimates, measured, cost, cost.HasValue && incompleteCost);
            })
            .OrderByDescending(row => row.MeasuredPp.HasValue || row.Estimated > 0 ? row.MeasuredPp.GetValueOrDefault() + row.Estimated : -1)
            .ThenByDescending(row => row.Prompts).ThenBy(row => row.Model, TextOrder).ThenBy(row => row.Effort)
            .ToArray();
}

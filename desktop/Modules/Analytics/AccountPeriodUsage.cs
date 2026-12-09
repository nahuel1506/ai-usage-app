using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Analytics;

// Both sources represent individual prompts. Never use a rolling account summary for a chat.
internal sealed record AccountModelUsage(string Model, string? Effort, int Prompts, long? MeanDurationMs,
    int Timed, PromptQuotaSummary Quota)
{
    private readonly record struct Sample(string? Model, string? Effort, double? Duration, double? Complete, bool Partial);

    internal static AccountModelUsage[] Group(IEnumerable<JsonElement> prompts, bool weekly)
    {
        var status = weekly ? "statusWeek" : "status5h";
        var metric = weekly ? "dropWeek" : "drop5h";
        return Group(prompts.Select(item =>
        {
            var value = item.Number(metric);
            var reading = item.Text(status);
            return new Sample(item.Text("model"), item.Text("effort"), item.Number("durationMs"),
                reading == "observed" ? value : null, reading == "partial" && value.HasValue);
        }));
    }

    internal static AccountModelUsage[] Group(IEnumerable<InteractionRow> rows) =>
        Group(rows.Select(row => new Sample(row.Model, row.Effort, row.DurationMs,
            row.Quota.Complete && row.Quota.Value is >= 0 ? row.Quota.Value : null,
            row.Quota is { Status: "Parcial", Value: not null, CrossedReset: false, IsShared: false })));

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
                double elapsed = 0;
                foreach (var item in group)
                {
                    if (item.Duration is >= 0 and var ms && ms < TimeSpan.MaxValue.TotalMilliseconds)
                    {
                        elapsed += ms;
                        timed++;
                    }
                    if (item.Complete is { } value) readings.Add(value);
                    if (item.Partial) partial++;
                }
                return new AccountModelUsage(group.Key.Model, group.Key.Effort, group.Count(),
                    timed > 0 ? (long)Math.Round(elapsed / timed) : null, timed,
                    PromptQuotaSummary.FromCompleteReadings(readings, partial));
            })
            .OrderByDescending(row => row.Prompts).ThenBy(row => row.Model, TextOrder).ThenBy(row => row.Effort)
            .ToArray();
}

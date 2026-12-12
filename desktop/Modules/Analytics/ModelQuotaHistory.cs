using System.Text.Json;
using QuotaLab.Core.Json;

namespace QuotaLab.Modules.Analytics;

internal sealed record ModelQuotaHistory(double? Median, long Measured, long Prompts, double? Estimated = null)
{
    internal static ModelQuotaHistory? ForScope(JsonElement history, string? pool, string? project, bool weekly, AccountModelUsage model)
    {
        if (pool is null) return null;
        var rows = project is null ? history.Rows("account") : history.Get("projects").Rows(project);
        var row = rows.FirstOrDefault(r => r.Text("pool") == pool
            && AccountModelUsage.Key(r.Text("model"), r.Text("effort")) == (model.Model, model.Effort));
        var metric = row.Get(weekly ? "weekly" : "fiveHours");
        return row.Count("prompts") is { } total && metric.Count("measured") is { } measured
            ? new(metric.Number("median"), measured, total, metric.Number("estimatedPp"))
            : null;
    }

    internal static Dictionary<(string, string?), ModelQuotaHistory> ForChat(
        IEnumerable<JsonElement> turns, string? pool, bool weekly, DateTimeOffset? through)
    {
        if (pool is null || through is null) return [];
        var since = through.Value.AddDays(-30);
        var prompts = ChatPromptRows.Build(turns, pool, weekly, default, null, null);
        var recent = prompts.Where(prompt => prompt.At is { } at && at > since && at <= through.Value);
        return AccountModelUsage.Group(recent).ToDictionary(model => (model.Model, model.Effort),
            model => new ModelQuotaHistory(model.Quota.Median, model.Quota.Measured, model.Prompts, model.EstimatedCount > 0 ? model.Estimated : null));
    }
}

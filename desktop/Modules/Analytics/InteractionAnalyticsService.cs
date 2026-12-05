using System.Text.Json;
using AIUsage.Core.Json;
using AIUsage.Core.Models;

namespace AIUsage.Modules.Analytics;

internal sealed record ChatWindowSummary(
    bool Active,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    double? Drop,
    double? AccountUsed,
    long Prompts);

internal sealed record ChatSummarySnapshot(
    ChatWindowSummary? FocusWindow,
    double?[] ActiveWindowDrops,
    double? PrimaryAvgDrop,
    int PrimaryMeasuredCount,
    double? SecondaryWeekAvgDrop,
    int SecondaryWeekMeasuredCount,
    int PartialCount,
    int QuestionCount,
    long TotalSteps,
    long TotalTokens,
    double? CachePct,
    double? TotalUsd,
    string[] Models);

internal sealed record WindowAverageSnapshot(
    double? Average,
    double? Peak,
    int MeasuredCount);

/// <summary>
/// Pure non-UI analytics and JSON aggregation service for chats, projects, and quota windows.
/// Decouples metric calculations from WPF controls in MainWindow.Analytics and MainWindow.Interactions.
/// </summary>
internal static class InteractionAnalyticsService
{
    internal static JsonElement TurnImpact(JsonElement turn, int minutes, string? pool) =>
        turn.Rows("quota").FirstOrDefault(row => row.Count("minutes") == minutes && (pool is null || row.Text("pool") == pool));

    internal static string JoinLabels(JsonElement container, string field)
    {
        var items = container.Rows(field)
            .Where(item => item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            .Select(item => item.GetString()!).Distinct().ToArray();
        return items.Length == 0 ? "—" : string.Join(", ", items);
    }

    internal static WindowAverageSnapshot ComputeWindowAverage(IEnumerable<double?> usage)
    {
        var measured = usage.Where(p => p.HasValue).Select(p => p!.Value).ToArray();
        return measured.Length == 0
            ? new WindowAverageSnapshot(null, null, 0)
            : new WindowAverageSnapshot(measured.Average(), measured.Max(), measured.Length);
    }

    internal static JsonElement[] ComputeScopedQuotaBlocks(
        JsonElement period,
        int minutes,
        string? projectFilter,
        JsonElement[]? precomputedWeeks = null)
    {
        if (projectFilter is null)
            return period.Rows("quotaBlocks").FirstOrDefault(row => row.Count("minutes") == minutes).Rows("blocks").ToArray();

        var weekly = minutes == 10080;
        var weeks = precomputedWeeks ?? QuotaHierarchyService.VisibleWeeks(period.Rows("quotaHierarchy"), projectFilter, weekly);
        var windows = weekly
            ? weeks.Where(w => w.Get("hasOfficialWeek").ValueKind == JsonValueKind.True)
            : weeks.SelectMany(w => QuotaHierarchyService.VisibleBlocks(w, projectFilter));
        var metric = weekly ? "dropWeek" : "drop5h";
        var rows = windows.SelectMany(w => (weekly
            ? QuotaHierarchyService.WeekProjects(w, projectFilter)
            : w.Rows("projects").Where(p => string.Equals(p.Text("project"), projectFilter, StringComparison.OrdinalIgnoreCase)))
            .Select(p => new
            {
                pool = w.Text("pool"),
                startsAt = w.Text("startsAt"),
                endsAt = w.Text("endsAt"),
                resetsAt = w.Text("resetsAt"),
                windowId = w.Text("windowId"),
                active = QuotaHierarchyService.IsCurrent(w),
                usedPct = p.Number(metric),
                accountUsedPct = w.Number("usedPct"),
                prompts = p.Count("prompts"),
                exactPp = p.Number(weekly ? "exactWeekPp" : "exact5hPp"),
                partialPp = p.Number(weekly ? "partialWeekPp" : "partial5hPp"),
                chats = p.Rows("chats")
                    .Select(c => new { title = c.Text("title"), drop = c.Number(metric), prompts = c.Count("prompts") })
                    .Where(c => c.drop.HasValue).Take(6),
            }));
        return JsonSerializer.SerializeToElement(rows).EnumerateArray().ToArray();
    }

    internal static ChatSummarySnapshot ComputeChatSummary(
        ProviderKind provider,
        JsonElement[] allTurns,
        JsonElement quotaHistory,
        string? pool,
        bool useWeekly)
    {
        long totalSteps = 0, totalTokens = 0, totalIn = 0, totalCache = 0;
        double totalUsd = 0;
        var hasUsd = false;
        var questionCount = 0;
        var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        double obs5hSum = 0, obsWeekSum = 0;
        int obs5hCount = 0, obsWeekCount = 0, partialCount = 0;
        var primaryMinutes = useWeekly ? 10080 : 300;

        foreach (var t in allTurns)
        {
            totalSteps += t.Count("observedRequests") ?? 0;
            totalTokens += t.Count("tokensObserved") ?? 0;
            var oc = t.Get("observedCounts");
            totalIn += oc.Count("input_tokens") ?? 0;
            totalCache += oc.Count("cached_input_tokens") ?? 0;
            if (t.Get("apiCost").Number("usd") is { } u) { totalUsd += u; hasUsd = true; }
            foreach (var m in t.Rows("configuredModels"))
                if (m.ValueKind == JsonValueKind.String && m.GetString() is { } ms) models.Add(ms);

            if (t.Text("kind") == "question")
            {
                questionCount++;
                var i5 = TurnImpact(t, 300, pool);
                if (i5.Text("status") == "observed" && i5.Number("deltaPp") is { } d5) { obs5hSum += d5; obs5hCount++; }
                var iw = TurnImpact(t, 10080, pool);
                if (iw.Text("status") == "observed" && iw.Number("deltaPp") is { } dw) { obsWeekSum += dw; obsWeekCount++; }
                var ip = primaryMinutes == 10080 ? iw : i5;
                if (ip.Text("status") == "partial" && ip.Number("deltaPp").HasValue) partialCount++;
            }
        }

        var inputPool = provider == ProviderKind.Codex ? totalIn : (totalIn + totalCache);
        var cachePct = inputPool > 0 ? (double?)Math.Round(100.0 * totalCache / inputPool, 1) : null;

        var rawWindows = (useWeekly ? quotaHistory.Rows("weeks") : quotaHistory.Rows("blocks").Concat(quotaHistory.Rows("current")))
            .Where(w => pool is null || w.Text("pool") == pool)
            .Select(w =>
            {
                var q = (useWeekly ? w : w.Get("short")).Get("questions");
                return (
                    Key: QuotaHierarchyService.WindowKey(w, primaryMinutes),
                    Summary: new ChatWindowSummary(
                        w.Get("active").ValueKind == JsonValueKind.True,
                        w.Date("startsAt"),
                        w.Date("endsAt"),
                        q.Number("deltaPp"),
                        q.Number("usedPct"),
                        q.Count("activities") ?? 0));
            })
            .Where(x => x.Summary.Active || x.Summary.Prompts > 0)
            .DistinctBy(x => x.Key, StringComparer.Ordinal)
            .OrderByDescending(x => x.Summary.Active)
            .ThenByDescending(x => x.Summary.StartsAt ?? DateTimeOffset.MinValue)
            .Select(x => x.Summary)
            .ToArray();

        var focusWin = rawWindows.FirstOrDefault(x => x.Active && x.Prompts > 0)
            ?? rawWindows.FirstOrDefault(x => x.Prompts > 0);

        var primaryCount = useWeekly ? obsWeekCount : obs5hCount;
        var primaryAvg = primaryCount > 0 ? (useWeekly ? obsWeekSum : obs5hSum) / primaryCount : (double?)null;
        var secWeekAvg = !useWeekly && obsWeekCount > 0 ? (double?)(obsWeekSum / obsWeekCount) : null;

        return new ChatSummarySnapshot(
            focusWin,
            rawWindows.Where(w => w.Prompts > 0).Select(w => w.Drop).ToArray(),
            primaryAvg,
            primaryCount,
            secWeekAvg,
            obsWeekCount,
            partialCount,
            questionCount,
            totalSteps,
            totalTokens,
            cachePct,
            hasUsd ? totalUsd : null,
            models.ToArray());
    }
}

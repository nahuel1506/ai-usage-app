using System.Text.Json;
using QuotaLab.Core.Json;

namespace QuotaLab.Modules.Analytics;

internal enum ActivityReading { Complete, Partial, Shared, Missing, Inactive }
internal sealed record ActivityWeekShare(DateTimeOffset? Reset, double? Usage);

/// <summary>The selected scope changes the figures, never the account total or its allocation.</summary>
internal sealed record ActivityAllocationData(
    double? Usage, ActivityReading State, ActivityWeekShare[] WeeklyParts, double? Account,
    double Unassigned, double Benchmarks, bool Reconciles, double? Estimated = null)
{
    internal double? Balance => Account is { } used ? Math.Clamp(100 - used, 0, 100) : null;
    // Unassigned already excludes benchmark usage. Estimates partition that remainder,
    // never increase the account reading or displace a measured turn.
    internal double? MeasuredAccount => Account is { } used ? Math.Max(0, Math.Round(used - Unassigned - Benchmarks, 6)) : null;
    internal double EstimatedAccount => Math.Clamp(Estimated ?? 0, 0, Unassigned);
    internal double RemainingAfterEstimates => Math.Round(Unassigned - EstimatedAccount, 6);

    internal static ActivityAllocationData From(JsonElement window, bool weekly, string? project, string? session,
        JsonElement chatWindow = default, double benchmarkPp = 0)
    {
        var rows = weekly ? QuotaHierarchyService.WeekProjects(window, null)
                          : QuotaHierarchyService.ProjectRows(window, "projects", null);
        var field = weekly ? "dropWeek" : "drop5h";
        var account = weekly && window.Get("hasOfficialWeek").ValueKind == JsonValueKind.False
            ? null : window.Number("usedPct");
        var attributed = rows.Sum(p => p.Number(field) ?? 0);
        var measured = window.Number("exactPp") is { } exact ? exact + (window.Number("partialPp") ?? 0) : attributed;
        var remainder = account is { } used
            ? Math.Clamp(window.Number("unassignedPp") ?? used - measured, 0, Math.Max(0, used)) : 0;
        var benchmarks = Math.Clamp(benchmarkPp, 0, remainder);
        // Aggregates can be capped by the collector if the meter went backwards.
        // Don't rescale or assign the discrepancy to any of the projects.
        var reconciles = account is { } total && Math.Abs(total - attributed - remainder) < 0.005;

        var scope = project is null ? rows : rows.Where(p => Key(p) == project).ToArray();
        if (session is not null)
            scope = scope.SelectMany(p => p.Rows("chats")).Where(c => c.Text("session") == session).ToArray();
        var all = project is null && session is null;
        var source = scope.FirstOrDefault();
        var summary = (weekly ? chatWindow : chatWindow.Get("short")).Get("questions");
        var history = session is not null && summary.ValueKind == JsonValueKind.Object;
        var usage = history ? summary.Number("deltaPp") : all ? account : source.Number(field);
        var state = history ? HistoryState(summary, usage)
            : all || window.ValueKind != JsonValueKind.Object ? (account.HasValue ? ActivityReading.Complete : ActivityReading.Missing)
            : ScopeState(source, session is not null, weekly, usage);
        // The per-kind history has counts but no status per turn. Only the matching
        // questions in this window can establish that an unmeasured reading was shared.
        if (history && state == ActivityReading.Missing && ScopeState(source, true, weekly, null) == ActivityReading.Shared)
            state = ActivityReading.Shared;

        // Older histories carry turn ids without a per-kind weekly summary. In that
        // case use only this chat's matching hierarchy rows, never the account total.
        var weeklyHistory = history && !weekly ? chatWindow.Rows("weekly").ToArray() : [];
        ActivityWeekShare[] parts = weekly ? [] : weeklyHistory.Any(w => w.Get("questions").ValueKind == JsonValueKind.Object)
            ? weeklyHistory.Where(w => w.Get("questions").Count("activities") != 0)
                .Select(w => new ActivityWeekShare(w.Date("resetsAt"), w.Get("questions").Number("deltaPp")))
                .OrderBy(p => p.Reset).ToArray()
            : WeeklyPartsFor(scope);
        var estimateField = weekly ? "estimatedWeekPp" : "estimated5hPp";
        var estimated = history ? summary.Number("estimatedPp") : all ? window.Number("estimatedPp") ?? rows.Sum(p => p.Number(estimateField))
            : source.Number(estimateField);
        return new(usage, state, parts, account,
            remainder - benchmarks, benchmarks, reconciles, estimated);
    }

    private static string Key(JsonElement row) => row.Text("projectReference") ?? row.Text("project") ?? "";

    private static ActivityReading HistoryState(JsonElement summary, double? usage)
    {
        if (summary.Count("activities") == 0) return ActivityReading.Inactive;
        if (usage is null) return ActivityReading.Missing;
        return summary.Count("partial") > 0 || summary.Count("measured") < summary.Count("activities")
            ? ActivityReading.Partial : ActivityReading.Complete;
    }

    internal static ActivityReading ScopeState(JsonElement row, bool chat, bool weekly, double? usage)
    {
        if (row.ValueKind != JsonValueKind.Object) return ActivityReading.Inactive;
        if (usage.HasValue && row.Number(weekly ? "partialWeekPp" : "partial5hPp") > 0)
            return ActivityReading.Partial;
        var prompts = chat ? row.Rows("items") : row.Rows("chats").SelectMany(c => c.Rows("items"));
        foreach (var item in prompts)
        {
            var status = item.Text(weekly ? "statusWeek" : "status5h");
            if (usage.HasValue && status is not (null or "observed")) return ActivityReading.Partial;
            if (usage is null && status == "shared") return ActivityReading.Shared;
        }
        return usage.HasValue ? ActivityReading.Complete : ActivityReading.Missing;
    }

    private static ActivityWeekShare[] WeeklyPartsFor(JsonElement[] scope)
    {
        // A 5 h block may cross a weekly reset. Only add measurements of the same counter.
        var parts = scope.SelectMany(p => p.Rows("weekDrops")).ToArray();
        if (parts.Length == 0)
        {
            var measured = scope.Select(p => p.Number("dropWeek")).OfType<double>().ToArray();
            return measured.Length == 0 ? [] : [new(null, measured.Sum())];
        }
        return parts.GroupBy(part => part.Date("resetsAt")).OrderBy(group => group.Key).Select(group =>
        {
            var measured = group.Select(part => part.Number("deltaPp")).OfType<double>().ToArray();
            return new ActivityWeekShare(group.Key, measured.Length == 0 ? null : measured.Sum());
        }).ToArray();
    }
}

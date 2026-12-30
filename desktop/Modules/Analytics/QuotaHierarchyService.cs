using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Analytics;

/// <summary>
/// Pure non-UI quota hierarchy queries, sorting, keys, and range labels.
/// Shared by InteractionAnalyticsService and Presentation/Views/Activity/HierarchyRenderer.
/// </summary>
internal static class QuotaHierarchyService
{
    private static bool ProjectMatches(JsonElement project, string? filter) =>
        filter is null || string.Equals(project.Text("projectReference") ?? project.Text("project"), filter, StringComparison.Ordinal);

    internal static JsonElement[] ProjectRows(JsonElement window, string field, string? filter) =>
        window.Rows(field).Where(p => ProjectMatches(p, filter)).ToArray();

    internal static IOrderedEnumerable<JsonElement> ChronoOrder(IEnumerable<JsonElement> windows) =>
        windows.OrderBy(w => IsCurrent(w) ? 1 : 0)
            .ThenBy(w => w.Date("startsAt") ?? DateTimeOffset.MinValue)
            .ThenBy(w => w.Text("pool"), StringComparer.Ordinal);

    internal static bool IsCurrent(JsonElement window) =>
        window.Get("active").ValueKind == JsonValueKind.True;

    // A 5 h block may sit under a calendar week or an earlier official week.
    // Only the block's own dates and reset determine whether it is current.
    internal static IEnumerable<JsonElement> OfficialWindows(JsonElement[] weeks, int minutes) =>
        minutes == 10080 ? weeks.Where(w => w.Get("hasOfficialWeek").ValueKind == JsonValueKind.True)
            : weeks.SelectMany(w => w.Rows("blocks5h"));

    internal static JsonElement CurrentWindow(JsonElement[] weeks, QuotaSample sample, string? pool,
        int minutes, DateTimeOffset now)
    {
        var live = sample.Window(minutes, pool);
        var reset = live.Date("resetsAt");
        if (live.Number("usedPercent") is null || reset <= now) return default;
        var key = pool ?? sample.Provider.DefaultPool();
        var jitter = TimeSpan.FromMinutes(minutes == 10080 ? 15 : 2);
        var matches = OfficialWindows(weeks, minutes)
            .Where(w => IsCurrent(w) && w.Text("pool") == key &&
                w.Count("minutes") == minutes && w.Date("startsAt") <= now && now < w.Date("endsAt") &&
                (reset is null || w.Date("resetsAt") is { } end && (end - reset.Value).Duration() <= jitter) &&
                (w.Text("plan") is not { } plan || sample.Quota.Text("plan") is not { } current ||
                    plan.Equals(current, StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(w => WindowKey(w, minutes)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : default;
    }

    internal static JsonElement[] WeekProjects(JsonElement week, string? filter) =>
        ProjectRows(week, week.Get("hasOfficialWeek").ValueKind == JsonValueKind.True ? "weeklyProjects" : "directProjects", filter);

    internal static string WindowKey(JsonElement window, int minutes) =>
        window.Text("windowId") ?? $"{minutes}:{window.Text("pool")}:{window.Text("resetsAt") ?? window.Text("endsAt")}";

    internal static string FormatShortWeekRange(DateTimeOffset? start, DateTimeOffset? end)
    {
        if (!start.HasValue || !end.HasValue) return "Semana";
        var s = start.Value.ToLocalTime();
        var e = end.Value.ToLocalTime();
        return $"{s:dd/MM} → {e:dd/MM}";
    }

    internal static string Format5hRange(DateTimeOffset? start, DateTimeOffset? end)
    {
        if (!start.HasValue || !end.HasValue) return "Ventana";
        var s = start.Value.ToLocalTime();
        var e = end.Value.ToLocalTime();
        return s.Date == e.Date ? $"{s:dd/MM HH:mm} → {e:HH:mm}" : $"{s:dd/MM HH:mm} → {e:dd/MM HH:mm}";
    }
}

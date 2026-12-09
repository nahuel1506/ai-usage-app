using System.Text.Json;
using QuotaLab.Core.Json;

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

    internal static IOrderedEnumerable<JsonElement> RecentFirst(IEnumerable<JsonElement> windows) =>
        windows.OrderByDescending(IsCurrent).ThenByDescending(w => w.Date("startsAt"))
            .ThenBy(w => w.Text("pool"), StringComparer.Ordinal);

    internal static IOrderedEnumerable<JsonElement> ChronoOrder(IEnumerable<JsonElement> windows) =>
        windows.OrderBy(w => IsCurrent(w) ? 1 : 0)
            .ThenBy(w => w.Date("startsAt") ?? DateTimeOffset.MinValue)
            .ThenBy(w => w.Text("pool"), StringComparer.Ordinal);

    internal static bool IsCurrent(JsonElement window) =>
        window.Get("active").ValueKind == JsonValueKind.True;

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

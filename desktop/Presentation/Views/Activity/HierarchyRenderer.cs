using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed class HierarchySelectionState
{
    public ChatBlockSelection? HistoryOrigin { get; set; }
    public string? WeekKey { get; set; }
    public string? BlockKey { get; set; }
    public bool FollowCurrent { get; set; } = true;
    internal bool Timeline { get; set; }
    internal bool ZoomSpan { get; set; }
    internal (DateTimeOffset Start, DateTimeOffset End)? SelectedSpan { get; set; }
    public ActivityDirectoryState Directory { get; } = new();

    public void ChangeWindow(bool current)
    {
        FollowCurrent = current;
        ZoomSpan = false;
        SelectedSpan = null;
        Directory.Reset();
    }

    public void ResetAll(bool keepTimeline = false)
    {
        if (!keepTimeline) Timeline = false;
        HistoryOrigin = null;
        WeekKey = null;
        BlockKey = null;
        ChangeWindow(true);
    }
}

internal static partial class HierarchyRenderer
{
    internal static bool IsCurrent(JsonElement window) => QuotaHierarchyService.IsCurrent(window);

    internal static JsonElement[] WeekProjects(JsonElement week, string? filter) =>
        QuotaHierarchyService.WeekProjects(week, filter);

    // A short window can intersect two weeks. Keep its observations together.
    internal static JsonElement[] OrderedWindows(JsonElement[] weeks, bool weekly) =>
        QuotaHierarchyService.ChronoOrder(weekly ? weeks : weeks.SelectMany(w => w.Rows("blocks5h"))
            .DistinctBy(w => WindowKey(w, 300))).ToArray();

    internal static JsonElement[] WindowProjects(JsonElement window, bool weekly, string? projectFilter) =>
        weekly ? WeekProjects(window, projectFilter) : QuotaHierarchyService.ProjectRows(window, "projects", projectFilter);

    internal static double? MeasuredUsage(JsonElement[] projects, bool weekly)
    {
        var field = weekly ? "dropWeek" : "drop5h";
        double? total = null;
        foreach (var project in projects)
            if (project.Number(field) is { } value) total = (total ?? 0) + value;
        return total;
    }

    internal static int ResolveSelection(JsonElement[] windows, bool weekly, HierarchySelectionState selection)
    {
        if (windows.Length == 0) return -1;
        var minutes = weekly ? 10080 : 300;
        var key = weekly ? selection.WeekKey : selection.BlockKey;
        var selected = Array.FindIndex(windows, w => WindowKey(w, minutes) == key);
        // ChronoOrder puts the active window last. If none is active, prefer
        // recent activity over an expired reading from an older session.
        var latest = windows.Length - 1;
        if (selected < 0 || (selection.FollowCurrent && selected != latest))
        {
            selected = latest;
            // Keep following while the first account reading is still pending.
            selection.ChangeWindow(true);
        }
        var window = windows[selected];
        if (weekly)
        {
            selection.WeekKey = WindowKey(window, minutes);
            selection.BlockKey = null;
        }
        else selection.BlockKey = WindowKey(window, minutes);
        return selected;
    }

    internal static ChatBlockSelection WindowSelection(JsonElement window, int minutes)
    {
        var start = window.Date("startsAt");
        var end = window.Date("endsAt");
        return new(WindowKey(window, minutes),
            minutes == 300 ? QuotaHierarchyService.Format5hRange(start, end)
                           : QuotaHierarchyService.FormatShortWeekRange(start, end), minutes, start, end,
            minutes == 10080 && window.Get("hasOfficialWeek").ValueKind == JsonValueKind.False, window.Text("pool"),
            IsCurrent(window));
    }

    internal static JsonElement[] Render(
        StackPanel container, TextBlock emptyLabel, JsonElement[] weeks,
        HierarchySelectionState selection, ProviderKind provider, bool showPool, bool hasWeekly,
        bool weekly, string? projectFilter, Action<string> onOpenChat,
        WindowBenchmarkLookup benchmarkRuns, Action<string> onOpenProject, Action<BenchmarkRun>? onOpenBenchmarks = null,
        JsonElement modelHistory = default, JsonElement accountUsage = default,
        Action<ActivityPromptSelection>? onOpenPrompt = null, Action? onOpenTimeline = null,
        Action<string?>? onSelectSkill = null)
    {
        container.Children.Clear();
        var windows = OrderedWindows(weeks, weekly);
        emptyLabel.Visibility = windows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (windows.Length == 0)
        {
            emptyLabel.Text = !weekly && weeks.Length > 0
                ? "No hay ventanas de 5 h para este período." + (hasWeekly ? " Probá con Semanal." : "")
                : projectFilter is null ? "Todavía no hay ventanas registradas en este período."
                : "Este proyecto no tiene ventanas registradas en el período.";
            selection.ResetAll();
            return windows;
        }

        var minutes = weekly ? 10080 : 300;
        var selected = ResolveSelection(windows, weekly, selection);
        if (selection.Timeline) return windows;
        var window = windows[selected];
        var projects = WindowProjects(window, weekly, projectFilter);
        var rows = projectFilter is null ? projects : projects.SelectMany(p => p.Rows("chats")).ToArray();
        var entries = rows.Select(r => ActivityDirectoryEntry.From(r, projectFilter is not null, weekly)).ToArray();
        var body = new StackPanel();
        container.Children.Add(body);
        var official = !weekly || window.Get("hasOfficialWeek").ValueKind == JsonValueKind.True;
        var benchSummary = official
            ? benchmarkRuns.Match(
                provider, window.Text("pool"),
                window.Date("startsAt"), window.Date("endsAt"), window.Date("resetsAt"), weekly, window.Text("plan"))
            : WindowBenchmarkSummary.Empty;

        var projectName = projectFilter is null ? null : projects.FirstOrDefault().Text("project") ?? "Sin proyecto";
        RenderDistribution(body, window, weekly, showPool, hasWeekly, projectFilter, projectName, entries, benchSummary,
            selection.Directory, projectFilter is null ? onOpenProject : onOpenChat, onOpenChat,
            onOpenBenchmarks, modelHistory, accountUsage, onOpenPrompt, onOpenTimeline, onSelectSkill);
        return windows;
    }

    internal static string WindowKey(JsonElement window, int minutes) =>
        QuotaHierarchyService.WindowKey(window, minutes);
}

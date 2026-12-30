using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;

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

    private sealed record DirectoryRequest(
        ProviderKind Provider, bool ShowPool, bool HasWeekly, WindowBenchmarkSummary Benchmarks,
        ActivityDirectoryState State, Action<string> Open, Action<string> OpenChat, Action<BenchmarkRun>? OpenBenchmarks,
        JsonElement ModelHistory, JsonElement AccountUsage, Action<ActivityPromptSelection>? Inspect,
        Action? Timeline, Action<string?>? OnSelectSkill,
        string Theme, bool Dark, DateTime Day, TimeZoneInfo Zone);

    // Keep parsed prompts only as long as their panel is mounted.
    private sealed class DirectoryPanel : StackPanel
    {
        internal (JsonElement Window, bool Weekly, string? Project) Source { get; }
        internal string? ProjectName { get; }
        internal ActivityDirectoryEntry[] Entries { get; }
        private DirectoryRequest? displayed;
        private DirectoryPosition position;

        private readonly record struct DirectoryPosition(string? Skill, (string, string)? Prompt, DirectoryOrder Order,
            bool Ascending, int Page, int PageSize, int BenchmarkPage, int BenchmarkPageSize)
        {
            internal static DirectoryPosition From(ActivityDirectoryState state) =>
                new(state.SelectedSkill, state.BrowsedPrompt, state.Order, state.Ascending,
                    state.Entries.Page, state.Entries.PageSize, state.Benchmarks.Page, state.Benchmarks.PageSize);
        }

        internal DirectoryPanel(JsonElement window, bool weekly, string? project)
        {
            Source = (window, weekly, project);
            var projects = WindowProjects(window, weekly, project);
            var rows = project is null ? projects : projects.SelectMany(p => p.Rows("chats")).ToArray();
            ProjectName = project is null ? null : projects.FirstOrDefault().Text("project") ?? "Sin proyecto";
            Entries = rows.Select(r => ActivityDirectoryEntry.From(r, project is not null, weekly)).ToArray();
        }

        internal bool Matches(JsonElement window, bool weekly, string? project)
        {
            if (Source.Weekly != weekly || Source.Project != project) return false;
            var prior = Source.Window;
            if (prior.Equals(window)) return true;
            if (prior.Text("windowId") != window.Text("windowId") || prior.Number("usedPct") != window.Number("usedPct"))
                return false;

            // A new document can differ only in the polling clock. That clock
            // grows the bar chart at the next hour/day relative to the reset.
            if (prior.Date("through") != window.Date("through"))
            {
                if (prior.Date("through") is not { } before || window.Date("through") is not { } after ||
                    window.Date("startsAt") is not { } start || before < start || after < before) return false;
                long ticks = weekly ? TimeSpan.TicksPerDay : TimeSpan.TicksPerHour;
                if ((before - start).Ticks / ticks != (after - start).Ticks / ticks) return false;
            }
            var next = window.EnumerateObject();
            foreach (var property in prior.EnumerateObject())
            {
                if (!next.MoveNext() || !next.Current.NameEquals(property.Name)) return false;
                // Short periods have their own panel. The weekly view consumes
                // weeklyProjects or directProjects, including their prompt data.
                if (property.NameEquals("through") || (weekly && property.NameEquals("blocks5h"))) continue;
                if (!JsonElement.DeepEquals(property.Value, next.Current.Value)) return false;
            }
            return !next.MoveNext();
        }

        private static bool SameData(JsonElement a, JsonElement b) => a.Equals(b) ||
            (a.ValueKind == b.ValueKind && a.ValueKind != JsonValueKind.Undefined && JsonElement.DeepEquals(a, b));

        private bool SameRequest(DirectoryRequest request)
        {
            if (displayed is null) return false;
            if (displayed == request) return true;
            var controls = request with { ModelHistory = displayed.ModelHistory, AccountUsage = displayed.AccountUsage };
            return displayed == controls && SameData(displayed.ModelHistory, request.ModelHistory)
                && SameData(displayed.AccountUsage, request.AccountUsage);
        }

        internal void Show(DirectoryRequest request)
        {
            var state = request.State;
            if (position == DirectoryPosition.From(state) && SameRequest(request)) return;
            displayed = null;
            Children.Clear();
            // Browsing recent prompts and paging the two tables update their own controls.
            // Track what is actually visible, including changes made between report refreshes.
            void RememberPosition() => position = DirectoryPosition.From(state);
            RenderDistribution(this, request, RememberPosition);
            RememberPosition();
            displayed = request;
        }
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
        var windows = OrderedWindows(weeks, weekly);
        emptyLabel.Visibility = windows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (windows.Length == 0)
        {
            container.Children.Clear();
            emptyLabel.Text = !weekly && weeks.Length > 0
                ? "No hay ventanas de 5 h para este período." + (hasWeekly ? " Probá con Semanal." : "")
                : projectFilter is null ? "Todavía no hay ventanas registradas en este período."
                : "Este proyecto no tiene ventanas registradas en el período.";
            selection.ResetAll();
            return windows;
        }

        var minutes = weekly ? 10080 : 300;
        var selected = ResolveSelection(windows, weekly, selection);
        if (selection.Timeline)
        {
            container.Children.Clear();
            return windows;
        }
        var window = windows[selected];
        var body = container.Children.Count == 1 ? container.Children[0] as DirectoryPanel : null;
        if (body == null || !body.Matches(window, weekly, projectFilter))
        {
            container.Children.Clear();
            body = new DirectoryPanel(window, weekly, projectFilter);
            container.Children.Add(body);
        }
        var official = !weekly || window.Get("hasOfficialWeek").ValueKind == JsonValueKind.True;
        var benchSummary = official
            ? benchmarkRuns.Match(
                provider, window.Text("pool"),
                window.Date("startsAt"), window.Date("endsAt"), window.Date("resetsAt"), weekly, window.Text("plan"))
            : WindowBenchmarkSummary.Empty;

        body.Show(new(provider, showPool, hasWeekly, benchSummary,
            selection.Directory, projectFilter is null ? onOpenProject : onOpenChat, onOpenChat,
            onOpenBenchmarks, modelHistory, accountUsage, onOpenPrompt, onOpenTimeline, onSelectSkill,
            ThemeManager.ActiveThemeId, ThemeManager.IsDark, DateTime.Today, TimeZoneInfo.Local));
        return windows;
    }

    internal static string WindowKey(JsonElement window, int minutes) =>
        QuotaHierarchyService.WindowKey(window, minutes);
}

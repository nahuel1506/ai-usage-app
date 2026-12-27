using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private void SelectWindowScale(string window)
    {
        pickedActivityWindow = true;
        if (window == activityWindowScale) return;
        var oldWindow = IsSingleChatSelected() ? Current.SelectedChatBlock : CurrentActivityWindow();
        activityWindowScale = window;
        var selection = hierarchySelections[activeProvider];
        var origin = selection.HistoryOrigin;
        var skill = selection.Directory.SelectedSkill;
        selection.ResetAll(keepTimeline: true);
        if (IsSingleChatSelected())
        {
            var history = Current.SelectedChatBlock is null && !Current.SelectLatestChatWindow;
            if (history) selection.HistoryOrigin = CorrespondingChatPeriod(ActivityWindowMinutes, origin);
            else if (!Current.SelectLatestChatWindow || Current.PromptDetailOpen)
            {
                Current.SelectedChatBlock = CorrespondingChatPeriod(ActivityWindowMinutes, oldWindow);
                Current.SelectLatestChatWindow = Current.SelectedChatBlock is null;
            }
            Current.PromptsPager.Reset();
        }
        else if (oldWindow is { Start: { } start, End: { } end })
        {
            var weeks = ScopedWeeks(Current.CurrentAnalytics.Get("periods").Get("30d")).ToArray();
            var match = HierarchyRenderer.OrderedWindows(weeks, ActivityWindowMinutes == 10080)
                .LastOrDefault(w => w.Date("startsAt") < end && w.Date("endsAt") > start);
            if (match.ValueKind == JsonValueKind.Object)
            {
                SetWindowKey(selection, HierarchyRenderer.WindowSelection(match, ActivityWindowMinutes));
                selection.ChangeWindow(HierarchyRenderer.IsCurrent(match));
            }
        }
        if (!IsSingleChatSelected()) selection.Directory.SetSkill(skill);
        RenderActivityScopeTree(Current);
        RenderActivityContent();
    }

    private void UpdateActivityHeadings()
    {
        var chat = IsSingleChatSelected();
        var ribbon = !chat && Current.QuotaFor(AggregatePool).Any;
        AggregateUi.AccountPeriods.Visibility = VisibleWhen(ribbon);
        ActivityUi.ScopeHeading.Visibility = VisibleWhen(!chat && !ribbon && SelectedProjectFilter() is not null);
    }

    private BenchmarkRun[] activityRuns = [];
    private WindowBenchmarkLookup? scopedHistory;
    private (ProviderKind Provider, string? Account, long Revision) historyScope;
    private WindowBenchmarkLookup activityHistory
    {
        get
        {
            var scope = (activeProvider, Current.AccountScope, activityHistoryRevision);
            if (scopedHistory is null || scope != historyScope)
            {
                historyScope = scope;
                scopedHistory = new(activityRuns.Where(r => r.Attempt.IsProvider(activeProvider)).ToArray(), Current.AccountScope);
            }
            return scopedHistory;
        }
    }

    private long activityHistoryRevision = -1;
    private bool readingActivityHistory, activityHistoryFailed;

    private async Task RefreshActivityHistoryAsync()
    {
        if (readingActivityHistory || closing) return;
        readingActivityHistory = true;
        try
        {
            var (runs, revision) = await Task.Run(BenchmarkStore.ReadSnapshot);
            if (revision == activityHistoryRevision || closing) return;
            activityRuns = runs;
            activityHistoryRevision = revision;
            activityHistoryFailed = false;
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or JsonException)
        {
            if (activityHistoryFailed) return;
            activityHistoryFailed = true;
            activityHistoryRevision = -1;
            activityRuns = [];
        }
        finally { readingActivityHistory = false; }
        if (closing || !AggregateUi.IsVisible || hierarchySelections[activeProvider].Timeline) return;
        RenderActivityDirectory();
    }

    private void RenderChatDirectoryPage()
    {
        if (IsSingleChatSelected()) return;
        if (Current.QuotaFor(AggregatePool).Any && !hierarchySelections[activeProvider].Timeline) _ = RefreshActivityHistoryAsync();
        RenderActivityDirectory();
    }

    private void SelectDirectorySkill(string? name)
    {
        var directory = hierarchySelections[activeProvider].Directory;
        directory.SetSkill(name == directory.SelectedSkill ? null : name);
        RenderActivityDirectory();
        ActivityUi.ActivityScroll.ScrollToTop();
    }

    private void RenderActivityDirectory()
    {
        SyncAggregatePool();
        UpdateActivityHeadings();
        var minutes = ActivityWindowMinutes;
        var weekly = minutes == 10080;
        var period = Current.CurrentAnalytics.Get("periods").Get("30d");
        var projectFilter = SelectedProjectFilter();
        if (!Current.QuotaFor(AggregatePool).Any)
        {
            HideChatTimeline();
            RenderChatsWithoutQuota(projectFilter, ScopedWeeks(period));
            return;
        }
        AggregateUi.UsageHierarchyEmpty.Text = "Todavía no hay ventanas registradas en este período.";
        var weeks = ScopedWeeks(period).ToArray();
        var sel = hierarchySelections[activeProvider];

        var windows = HierarchyRenderer.Render(AggregateUi.UsageHierarchyPanel, AggregateUi.UsageHierarchyEmpty, weeks, sel,
            provider: activeProvider,
            showPool: activeProvider == ProviderKind.Antigravity && ActivityUi.PoolPicker.Visibility != Visibility.Visible,
            hasWeekly: Current.QuotaFor(AggregatePool).HasWeekly,
            weekly: weekly,
            projectFilter: projectFilter,
            onOpenChat: session => OpenChatFromExplorer(session, AggregatePool),
            benchmarkRuns: activityHistory,
            onOpenBenchmarks: OpenBenchmarkResult,
            onOpenProject: SelectProjectFromExplorer,
            modelHistory: Current.CurrentAnalytics.Get("modelHistory30d"),
            accountUsage: activeProvider == ProviderKind.Codex ? Current.CurrentAnalytics.Get("accountUsage") : default,
            onOpenPrompt: OpenDirectoryPrompt, onOpenTimeline: ToggleChatTimeline, onSelectSkill: SelectDirectorySkill);
        RenderActivityWindows(windows, minutes, projectFilter);
        if (sel.Timeline && CurrentActivityWindow() is { } selected)
        {
            var window = windows.First(w => HierarchyRenderer.WindowKey(w, minutes) == selected.Key);
            ShowChatTimeline(window, selected, sel, projectFilter);
            return;
        }
        HideChatTimeline();
        RenderAccountQuotaKpi(minutes);
    }

    private void RenderChatsWithoutQuota(string? project, IEnumerable<JsonElement> weeks)
    {
        activityWindows.Remove(activeProvider);
        AggregateUi.LatestReadingNote.Text = "Sin lecturas de cuota. Podés consultar el historial de cada chat.";
        AggregateUi.LatestReadingNote.Visibility = VisibleWhen(Current.AvailableSessions.Length > 0);
        var panel = AggregateUi.UsageHierarchyPanel;
        panel.Children.Clear();
        var directory = hierarchySelections[activeProvider].Directory;
        var sessions = Current.AvailableSessions.Where(s => project is null || s.ProjectReference == project).ToArray();
        var prompts = CalendarSkillPrompt.Collect(weeks, sessions);
        var history = SkillHistory.Calendar(prompts, SelectedProjectLabel(), sessions, Current.AvailableProjects);
        var selected = directory.ResolveSkill(history.Skills);
        var matches = prompts;
        if (selected is not null)
        {
            matches = prompts.Where(p => p.Skills.Any(s => s.Name.Equals(selected, StringComparison.OrdinalIgnoreCase))).ToArray();
            var ids = matches.Select(p => p.Session).ToHashSet();
            sessions = sessions.Where(s => ids.Contains(s.Reference)).ToArray();
            var clear = HierarchyRenderer.ClearDirectorySkill(selected, () => SelectDirectorySkill(null));
            clear.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(clear);
        }
        foreach (var session in sessions.OrderByDescending(s => s.UpdatedAt))
        {
            var row = new DockPanel();
            var date = new TextBlock { Text = session.UpdatedAt?.ToLocalTime().ToString("dd/MM HH:mm", Locale),
                Foreground = Ui.Theme("TextMuted"), Margin = new Thickness(10, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(date, Dock.Right);
            row.Children.Add(date);
            row.Children.Add(Ui.Icon("IconChatGeo", Ui.Theme("TextMuted"), size: 13, margin: new Thickness(0, 0, 8, 0)));
            row.Children.Add(new TextBlock { Text = session.Label, TextTrimming = TextTrimming.CharacterEllipsis });
            var open = new Button { Content = row, Style = (Style)panel.FindResource("ReadingLink"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 7, 8, 7) };
            System.Windows.Automation.AutomationProperties.SetName(open, session.Label);
            open.Click += (_, _) => OpenChatFromExplorer(session.Reference, AggregatePool);
            panel.Children.Add(open);
        }
        if (prompts.Length > 0)
            panel.Children.Add(HierarchyRenderer.CalendarSummaries(matches, project is not null, directory, history, SelectDirectorySkill));
        AggregateUi.UsageHierarchyEmpty.Text = Current.Detected ? "Todavía no hay chats registrados para esta selección."
            : providersChecked ? "Para ver tus chats, configurá un agente en Configuración → Agentes." : "Buscando agentes…";
        AggregateUi.UsageHierarchyEmpty.Visibility = VisibleWhen(panel.Children.Count == 0);
    }

    private static string? ClaudeDesktopBalanceNote(ProviderState state)
    {
        if (state.AccountBalance is not { FromClaudeDesktop: true } sample) return null;
        var now = DateTimeOffset.UtcNow;
        if (!sample.HasActiveWindow(now)) return "Claude Desktop · Esperando un informe de cuota reciente.";
        var parts = new List<string> { "Uso de la cuenta" };
        if (sample.Window(300).Number("usedPercent") is { } shortUse) parts.Add($"5 h {Percent(shortUse)}");
        if (sample.Window(10080).Number("usedPercent") is { } weeklyUse) parts.Add($"Semanal {Percent(weeklyUse)}");
        parts.Add($"Claude Desktop, {LocalTime(sample.At)}");
        parts.Add("Sin hora de reinicio · ≈ indica una estimación");
        return string.Join(" · ", parts);
    }

    private void RenderAccountQuotaKpi(int minutes)
    {
        if (!Current.QuotaFor(AggregatePool).Any) return;
        var note = AggregateUi.LatestReadingNote;
        note.Visibility = Visibility.Collapsed;
        if (activityWindowScale == "api" || hierarchySelections[activeProvider].Timeline) return;
        if (ClaudeDesktopBalanceNote(Current) is { } desktopNote)
        {
            note.Text = desktopNote;
            note.Visibility = Visibility.Visible;
            return;
        }
        if (SelectedProjectFilter() is not null) return;
        var now = DateTimeOffset.UtcNow;
        var sample = Current.AccountBalance;
        if (sample?.Left(minutes, AggregatePool, now) is not { } left) return;
        var fresh = Current.HasFreshReading(now);
        var missingHistory = AggregateUi.UsageHierarchyPanel.Children.Count == 0;
        if (fresh && !missingHistory) return;
        var reading = fresh ? "En curso" : Current.HasPassiveReading(now)
            ? $"Último informe · {LocalTime(sample.At)}" : $"Lectura anterior · {ClockTime(sample.At)}";
        note.Text = missingHistory ? $"{reading} · {Percent(Math.Clamp(100 - left, 0, 100))} usado en la cuenta" : reading;
        note.Visibility = Visibility.Visible;
    }
}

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
        selection.ResetAll();
        if (IsSingleChatSelected())
        {
            var history = Current.SelectedChatBlock is null && !Current.SelectLatestChatWindow;
            if (history) selection.HistoryOrigin = CorrespondingChatPeriod(ActivityWindowMinutes, origin);
            else Current.SelectedChatBlock = CorrespondingChatPeriod(ActivityWindowMinutes, oldWindow);
            Current.SelectLatestChatWindow = !history && Current.SelectedChatBlock is null;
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
        if (closing || !AggregateUi.IsVisible) return;
        RenderActivityDirectory();
    }

    private void RenderChatDirectoryPage()
    {
        if (IsSingleChatSelected()) return;
        if (Current.QuotaFor(AggregatePool).Any) _ = RefreshActivityHistoryAsync();
        RenderActivityDirectory();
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
            RenderChatsWithoutQuota(projectFilter);
            return;
        }
        AggregateUi.UsageHierarchyEmpty.Text = "Todavía no hay ventanas registradas en este período.";
        var weeks = ScopedWeeks(period).ToArray();
        var sel = hierarchySelections[activeProvider];

        var windows = HierarchyRenderer.Render(AggregateUi.UsageHierarchyPanel, AggregateUi.UsageHierarchyEmpty, weeks, sel,
            provider: activeProvider,
            showPool: activeProvider == ProviderKind.Antigravity && ActivityUi.PoolPicker.Visibility != Visibility.Visible,
            hasWeekly: Current.QuotaFor(AggregatePool).HasWeekly,
            onSelectionChanged: RenderActivityDirectory,
            weekly: weekly,
            projectFilter: projectFilter,
            onOpenChat: session => OpenChatFromExplorer(session, AggregatePool),
            benchmarkRuns: activityHistory,
            onOpenBenchmarks: () => SelectPage("benchmarks"),
            onOpenProject: SelectProjectFromExplorer,
            modelHistory: Current.CurrentAnalytics.Get("modelHistory30d"),
            accountUsage: activeProvider == ProviderKind.Codex ? Current.CurrentAnalytics.Get("accountUsage") : default,
            ribbon: AggregateUi.AccountPeriods);
        RenderActivityWindows(windows, minutes, projectFilter);
        RenderAccountQuotaKpi(minutes);
    }

    private void RenderChatsWithoutQuota(string? project)
    {
        activityWindows.Remove(activeProvider);
        AggregateUi.LatestReadingNote.Text = "Sin lecturas de cuota. Podés consultar el historial de cada chat.";
        AggregateUi.LatestReadingNote.Visibility = VisibleWhen(Current.AvailableSessions.Length > 0);
        var panel = AggregateUi.UsageHierarchyPanel;
        panel.Children.Clear();
        foreach (var session in Current.AvailableSessions.Where(s => project is null || s.ProjectReference == project)
                     .OrderByDescending(s => s.UpdatedAt))
        {
            var row = new DockPanel();
            var date = new TextBlock { Text = session.UpdatedAt?.ToLocalTime().ToString("dd/MM HH:mm", Locale),
                Foreground = Ui.Theme("TextMuted"), Margin = new Thickness(10, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(date, Dock.Right);
            row.Children.Add(date);
            row.Children.Add(Ui.Icon("IconChatGeo", Ui.Theme("TextMuted"), size: 13, margin: new Thickness(0, 0, 8, 0)));
            row.Children.Add(new TextBlock { Text = session.Label, TextTrimming = TextTrimming.CharacterEllipsis });
            var open = new Button { Content = row, Style = (Style)panel.FindResource("SegmentButton"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 7, 8, 7) };
            System.Windows.Automation.AutomationProperties.SetName(open, session.Label);
            open.Click += (_, _) => OpenChatFromExplorer(session.Reference, AggregatePool);
            panel.Children.Add(open);
        }
        AggregateUi.UsageHierarchyEmpty.Text = Current.Detected ? "Todavía no hay chats registrados para esta selección."
            : providersChecked ? "Para ver tus chats, configurá un agente en Configuración → Agentes." : "Buscando agentes…";
        AggregateUi.UsageHierarchyEmpty.Visibility = VisibleWhen(panel.Children.Count == 0);
    }

    private void RenderAccountQuotaKpi(int minutes)
    {
        if (!Current.QuotaFor(AggregatePool).Any) return;
        var note = AggregateUi.LatestReadingNote;
        note.Visibility = Visibility.Collapsed;
        if (SelectedProjectFilter() is not null || activityWindowScale == "api") return;
        var sample = Current.LatestSample;
        if (sample is null || sample.Left(minutes, AggregatePool) is not { } left) return;
        var stale = !Current.LatestSucceeded || sample.At.AddSeconds(2 * Collector.IntervalSeconds) < DateTimeOffset.UtcNow;
        var missingHistory = AggregateUi.UsageHierarchyPanel.Children.Count == 0;
        if (!stale && !missingHistory) return;
        var reading = stale ? $"Lectura anterior · {ClockTime(sample.At)}" : "En curso";
        note.Text = missingHistory ? $"{reading} · {Percent(Math.Clamp(100 - left, 0, 100))} usado en la cuenta" : reading;
        note.Visibility = Visibility.Visible;
    }
}

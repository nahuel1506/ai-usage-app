using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AIUsage.Core.Config;
using AIUsage.Core.Json;
using AIUsage.Core.Models;
using AIUsage.Modules.Collection;
using AIUsage.Presentation.Charts;
using AIUsage.Presentation.Shared;
using AIUsage.Presentation.Views.Activity;
using AIUsage.Presentation.Views.Benchmarks;
using AIUsage.Presentation.Views.Overview;

namespace AIUsage;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush Online = ThemeManager.FrozenBrush("#16A34A");
    private static readonly SolidColorBrush MutedDot = ThemeManager.FrozenBrush("#65738A");
    private static readonly SolidColorBrush Amber = ThemeManager.FrozenBrush("#D97706");
    private static readonly SolidColorBrush NavActiveBg = ThemeManager.FrozenBrush("#1E2A45");
    private static readonly SolidColorBrush NavActiveBorder = ThemeManager.FrozenBrush("#3B4D7A");
    private static readonly SolidColorBrush NavMutedFg = ThemeManager.FrozenBrush("#9FB0CC");

    private OverviewView OverviewUi => OverviewPanel;
    private ActivityView ActivityUi => ActivityPanel;
    private ActivityAggregateView AggregateUi => ActivityPanel.AggregateView;
    private ActivitySingleChatView ChatUi => ActivityPanel.SingleChatView;
    private BenchmarksView BenchmarksUi => BenchmarksPanel;
    private BenchmarkRunTabView RunUi => BenchmarksPanel.RunTab;
    private BenchmarkResultsTabView ResultsUi => BenchmarksPanel.ResultsTab;
    private BenchmarkValueTabView ValueUi => BenchmarksPanel.ValueTab;

    private readonly Dictionary<ProviderKind, ProviderState> providers = new()
    {
        [ProviderKind.Codex] = new ProviderState(ProviderKind.Codex),
        [ProviderKind.Antigravity] = new ProviderState(ProviderKind.Antigravity),
    };

    private IReadOnlyDictionary<ProviderKind, JsonElement> AnalyticsByProvider() =>
        providers.ToDictionary(kv => kv.Key, kv => kv.Value.CurrentAnalytics);

    private readonly DispatcherTimer resizeDebounce;
    private readonly DispatcherTimer searchDebounce;
    private readonly Dictionary<ProviderKind, HierarchySelectionState> hierarchySelections = new()
    {
        [ProviderKind.Codex] = new(),
        [ProviderKind.Antigravity] = new(),
    };

    private ProviderKind activeProvider = ProviderKind.Codex;
    private ProviderKind overviewChartProvider = ProviderKind.Codex;
    private string activePage = "overview";
    private int chatBlocksGranularity = 300;
    private string activePeriod = "30d";
    private int analyticsBlockMinutes = 300;
    private long sessionSelectionSequence;
    private long turnDetailSequence;
    private string activeComparisonMetric = "drop5h";
    private bool isDarkTheme;
    private bool closing;
    private bool closeReady;
    private bool updatingSessionPicker;
    private bool suppressPromptSelection;
    private string? lastOpenedPromptKey;
    private ChartRenderer.ChatTimelineBar[] lastChatTimelineBars = [];
    private bool lastChatTimelineWeekly;
    private bool userPickedMetric;
    private string interactionSortColumn = nameof(InteractionRow.At);
    private ListSortDirection interactionSortDirection = ListSortDirection.Descending;

    private ProviderState Current => providers[activeProvider];

    private static bool IsWeeklyOnly(ProviderState state) =>
        state.LatestSample is { } sample && sample.IsWeeklyOnly;

    public MainWindow()
    {
        InitializeComponent();
        WireChildViews();

        resizeDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        resizeDebounce.Tick += (_, _) =>
        {
            resizeDebounce.Stop();
            RedrawActiveCharts();
        };
        searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        searchDebounce.Tick += (_, _) =>
        {
            searchDebounce.Stop();
            if (ChatUi.InteractionsGrid is not null && Current.PendingSession is null)
            {
                Current.PromptsPager.Reset();
                RenderInteractions();
            }
        };

        var savedTheme = AppSettings.Load().DarkTheme;
        ApplyTheme(savedTheme ?? ThemeManager.DetectSystemDarkTheme());
        ShowInteractionSort();
        UpdatePeriodButtons();
        UpdateMetricButtons();
        UpdateAnalyticsBlockWindowButtons();
        UpdateOverviewChartButtons();
        SelectProvider(ProviderKind.Codex, refreshView: false);
        SelectPage("overview");
        Loaded += LoadDashboard;
        Closing += CloseDashboard;
    }

    private void WireChildViews()
    {
        OverviewUi.JumpToProviderActivityRequested += JumpToProviderActivity;
        OverviewUi.SelectOverviewChartProviderRequested += SelectOverviewChartProvider;
        OverviewUi.ChartSizeChangedRequested += ChartSizeChanged;
        OverviewUi.OpenRecordingsRequested += OpenRecordings;

        ActivityUi.SwitchProviderRequested += SwitchProvider;
        ActivityUi.SelectProjectRequested += SelectProject;
        ActivityUi.SelectSessionRequested += SelectSession;
        ActivityUi.SelectPeriodRequested += SelectPeriod;
        ActivityUi.ResetActivityFiltersRequested += ResetActivityFilters;

        AggregateUi.SelectAnalyticsBlockWindowRequested += SelectAnalyticsBlockWindow;
        AggregateUi.SelectComparisonMetricRequested += SelectComparisonMetric;
        AggregateUi.ExpandAnalyticsSectionRequested += ExpandAnalyticsSection;
        AggregateUi.ChartSizeChangedRequested += ChartSizeChanged;

        ChatUi.ClearChatBlockFilterRequested += ClearChatBlockFilter;
        ChatUi.CloseInteractionDetailRequested += CloseInteractionDetail;
        ChatUi.ResetInteractionSortRequested += ResetInteractionSort;
        ChatUi.SelectChatBlockGranularityRequested += SelectChatBlockGranularity;
        ChatUi.UseBenchmarkChatRequested += UseBenchmarkChat;
        ChatUi.UseBenchmarkPromptRequested += UseBenchmarkPrompt;
        ChatUi.ExpandAnalyticsSectionRequested += ExpandAnalyticsSection;
        ChatUi.ClickInteractionRowRequested += ClickInteractionRow;
        ChatUi.ChangeChatQuotaPoolRequested += ChangeChatQuotaPool;
        ChatUi.FilterInteractionsRequested += FilterInteractions;
        ChatUi.SelectInteractionRequested += SelectInteraction;
        ChatUi.ChartSizeChangedRequested += ChartSizeChanged;
        ChatUi.SortInteractionsRequested += SortInteractions;
        ChatUi.SearchInteractionsRequested += SearchInteractions;

        BenchmarksUi.SelectBenchmarkTabRequested += SelectBenchmarkTab;

        RunUi.BrowseCustomBaseDirRequested += BrowseCustomBaseDir;
        RunUi.BrowseCustomEvalDirRequested += BrowseCustomEvalDir;
        RunUi.CancelBenchmarkAttemptRequested += CancelBenchmarkAttempt;
        RunUi.ClearBenchmarkSkillsRequested += ClearBenchmarkSkills;
        RunUi.CopyBenchmarkTaskRequested += CopyBenchmarkTask;
        RunUi.ImportBenchmarkResultRequested += ImportBenchmarkResult;
        RunUi.OpenBenchmarkTaskSourceRequested += OpenBenchmarkTaskSource;
        RunUi.ReloadBenchmarkModelsRequested += ReloadBenchmarkModels;
        RunUi.ReloadBenchmarkSkillsRequested += ReloadBenchmarkSkills;
        RunUi.RunBenchmarkSuiteRequested += RunBenchmarkSuite;
        RunUi.SaveBenchmarkRequested += SaveBenchmark;
        RunUi.SelectAllBenchmarkSkillsRequested += SelectAllBenchmarkSkills;
        RunUi.SelectBenchmarkSkillsFolderRequested += SelectBenchmarkSkillsFolder;
        RunUi.SelectBenchmarkRepetitionsRequested += SelectBenchmarkRepetitions;
        RunUi.SelectVersusPeriodRequested += SelectVersusPeriod;
        RunUi.SelectVersusScopeModeRequested += SelectVersusScopeMode;
        RunUi.StopBenchmarkSuiteRequested += StopBenchmarkSuite;
        RunUi.ToggleBenchmarkSkillCheckRequested += ToggleBenchmarkSkillCheck;
        RunUi.FilterVersusTaskRequested += FilterVersusTask;
        RunUi.SelectBenchmarkSkillGroupRequested += SelectBenchmarkSkillGroup;
        RunUi.SelectBenchmarkSkillModeRequested += SelectBenchmarkSkillMode;
        RunUi.SelectBenchmarkTaskRequested += SelectBenchmarkTask;
        RunUi.SelectCustomEvalModeRequested += SelectCustomEvalMode;
        RunUi.SelectManualBenchmarkTaskRequested += SelectManualBenchmarkTask;
        RunUi.SelectVersusRaceRequested += SelectVersusRace;

        ResultsUi.ToggleBenchmarkParetoRequested += ToggleBenchmarkPareto;
        ResultsUi.ClearAllBenchmarksRequested += ClearAllBenchmarks;
        ResultsUi.ClearLeaderboardEffortsRequested += ClearLeaderboardEfforts;
        ResultsUi.ClearLeaderboardModelsRequested += ClearLeaderboardModels;
        ResultsUi.ExportBenchmarksCsvRequested += ExportBenchmarksCsv;
        ResultsUi.JumpToBenchmarkRunTabRequested += JumpToBenchmarkRunTab;
        ResultsUi.SelectAllLeaderboardEffortsRequested += SelectAllLeaderboardEfforts;
        ResultsUi.SelectAllLeaderboardModelsRequested += SelectAllLeaderboardModels;
        ResultsUi.SelectAntigravityLeaderboardModelsRequested += SelectAntigravityLeaderboardModels;
        ResultsUi.SelectBenchmarkAxisRequested += SelectBenchmarkAxis;
        ResultsUi.SelectCodexLeaderboardModelsRequested += SelectCodexLeaderboardModels;
        ResultsUi.SelectRecentRunsScopeRequested += SelectRecentRunsScope;
        ResultsUi.ClickBenchmarkRunRowRequested += ClickBenchmarkRunRow;
        ResultsUi.ClickLeaderboardRowRequested += ClickLeaderboardRow;
        ResultsUi.FilterBenchmarksRequested += FilterBenchmarks;
        ResultsUi.SelectBenchmarkRunRequested += SelectBenchmarkRun;
        ResultsUi.SelectLeaderboardEntryRequested += SelectLeaderboardEntry;
        ResultsUi.ChartSizeChangedRequested += ChartSizeChanged;

        ValueUi.ClickTranslatePresetRequested += ClickTranslatePreset;
        ValueUi.SelectValueProviderRequested += SelectValueProvider;
        ValueUi.SelectValueCalibSourceRequested += SelectValueCalibSource;
        ValueUi.EditBenchmarkValueMonthlyRequested += EditBenchmarkValueMonthly;
        ValueUi.EditValueTranslateUsdRequested += EditValueTranslateUsd;
    }

    private void ToggleTheme(object sender, RoutedEventArgs e)
    {
        ApplyTheme(!isDarkTheme);
        AppSettings.SaveTheme(isDarkTheme);
        UpdatePeriodButtons();
        UpdateMetricButtons();
        UpdateAnalyticsBlockWindowButtons();
        UpdateActivityChrome();
        UpdateOverviewChartButtons();
        UpdateVersusPeriodButtons();
        UpdateVersusScopeButtons();
        UpdateBenchmarkAxisButtons();
        UpdateRecentScopeButtons();
        UpdateValueProviderButtons();

        foreach (var state in providers.Values) state.HistoryDirty = true;

        switch (activePage)
        {
            case "overview":
                RefreshHistoryIfVisible();
                DrawVisibleCharts();
                break;
            case "activity":
                if (IsSingleChatSelected())
                {
                    RenderInteractions();
                    RenderSessionComparison();
                }
                else
                {
                    RenderCostAnalytics();
                    RenderAnalyticsPage();
                }
                break;
            case "benchmarks":
                RenderBenchmarks();
                if (IsVersusVisible) RenderVersus();
                if (IsValueTabVisible) RenderBenchmarkValueTab();
                break;
        }
    }

    private void ApplyTheme(bool dark)
    {
        isDarkTheme = dark;
        ThemeManager.Apply(dark);
        ThemeButton.Content = dark ? "Tema claro" : "Tema oscuro";
    }

    private void SwitchProvider(object sender, RoutedEventArgs e)
    {
        var tag = (string)((Button)sender).Tag;
        var next = tag == "antigravity" ? ProviderKind.Antigravity : ProviderKind.Codex;
        if (benchmarkSuiteRunning || next == activeProvider) return;
        SelectProvider(next, refreshView: true);
    }

    private void JumpToProviderActivity(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        var tag = (string)((Button)sender).Tag;
        var next = tag == "antigravity" ? ProviderKind.Antigravity : ProviderKind.Codex;
        if (next != activeProvider)
        {
            activeProvider = next;
            userPickedMetric = false;
            UpdateProviderLabels();
            if (Current.LatestSample is { } latest) UpdateSourcesView(Current, latest);
            else ClearProviderView();
            RenderInteractionIndex(Current, renderContent: false);
        }
        SelectPage("activity");
    }

    private void SelectProvider(ProviderKind kind, bool refreshView)
    {
        activeProvider = kind;
        userPickedMetric = false;
        UpdateProviderLabels();
        UpdateActivityChrome();
        UpdateButtons();

        if (!refreshView) return;

        var state = Current;
        state.HistoryDirty = true;
        RefreshTopStatus();
        if (state.LatestSample is { } latest)
        {
            RenderOverviewProvider(state, latest);
            UpdateSourcesView(state, latest);
        }
        else
        {
            ClearProviderView();
        }
        RenderInteractionIndex(state, renderContent: false);
        RefreshHistoryIfVisible();
        if (activePage == "activity")
        {
            if (IsSingleChatSelected())
            {
                RenderInteractions();
                RenderSessionComparison();
            }
            else
            {
                RenderCostAnalytics();
                RenderAnalyticsPage();
            }
            _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
        }
        else if (activePage == "benchmarks")
        {
            RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
            if (IsValueTabVisible) RenderBenchmarkValueTab();
        }
    }

    private void UpdateProviderLabels()
    {
        ChatUi.ChatQuotaPoolBox.Visibility = activeProvider == ProviderKind.Antigravity ? Visibility.Visible : Visibility.Collapsed;
        SyncWindowMode(Current);
    }

    private void Navigate(object sender, RoutedEventArgs e) => SelectPage((string)((Button)sender).Tag);

    private void SelectPage(string mode)
    {
        activePage = mode;
        PageTitle.Text = mode switch
        {
            "overview" => "Resumen",
            "activity" => "Chats y análisis",
            "benchmarks" => "Benchmarks",
            _ => "Resumen",
        };
        OverviewPanel.Visibility = mode == "overview" ? Visibility.Visible : Visibility.Collapsed;
        ActivityPanel.Visibility = mode == "activity" ? Visibility.Visible : Visibility.Collapsed;
        BenchmarksPanel.Visibility = mode == "benchmarks" ? Visibility.Visible : Visibility.Collapsed;

        foreach (var button in new[] { OverviewNav, ActivityNav, BenchmarksNav })
        {
            var selected = Equals(button.Tag, mode);
            button.Background = selected ? NavActiveBg : Brushes.Transparent;
            button.BorderBrush = selected ? NavActiveBorder : Brushes.Transparent;
            button.Foreground = selected ? Brushes.White : NavMutedFg;
        }
        UpdateActivityChrome();
        UpdateButtons();
        RefreshTopStatus();
        MainScroll.ScrollToTop();
        if (mode == "overview")
        {
            foreach (var p in providers.Values)
                if (p.LatestSample is { } s) RenderOverviewProvider(p, s);
            RefreshHistoryIfVisible();
            DrawVisibleCharts();
        }
        else if (mode == "activity")
        {
            SyncWindowMode(Current);
            if (IsSingleChatSelected())
            {
                RenderInteractions();
                RenderSessionComparison();
            }
            else
            {
                RenderCostAnalytics();
                RenderAnalyticsPage();
            }
            _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
        }
        else if (mode == "benchmarks")
        {
            RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
            if (IsValueTabVisible) RenderBenchmarkValueTab();
            _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
        }
    }

    private void ChartSizeChanged(object sender, SizeChangedEventArgs e)
    {
        resizeDebounce.Stop();
        resizeDebounce.Start();
    }

    private void ExpandAnalyticsSection(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource))
            _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
    }

    private void RedrawActiveCharts()
    {
        if (AggregateUi.CostBarChart.IsVisible)
        {
            var trendKey = activePeriod == "24h" ? "7d" : activePeriod;
            var trendPeriod = Current.CurrentAnalytics.Get("periods").Get(trendKey);
            if (trendPeriod.ValueKind == JsonValueKind.Object)
                ChartRenderer.DrawCostBarChart(AggregateUi.CostBarChart, AggregateUi.CostBarEmpty, trendPeriod);
        }
        if (ActivityPanel.Visibility == Visibility.Visible && AggregateUi.Visibility == Visibility.Visible)
        {
            var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
            if (period.ValueKind == JsonValueKind.Object)
            {
                if (AggregateUi.QuotaBlocksChart.IsVisible)
                {
                    var activeMinutes = IsWeeklyOnly(Current) ? 10080 : analyticsBlockMinutes;
                    var blocks = GetScopedQuotaBlocks(period, activeMinutes, SelectedProjectFilter());
                    DrawUsageQuotaChart(blocks, activeMinutes, SelectedProjectFilter() is not null);
                }
                if (AggregateUi.ContextImpactChart.IsVisible)
                    ChartRenderer.DrawContextImpactChart(AggregateUi.ContextImpactChart, AggregateUi.ContextImpactEmpty, AggregateUi.ContextImpactInsight, period.Rows("contextBuckets"));
                if (AggregateUi.EffortImpactChart.IsVisible)
                    ChartRenderer.DrawEffortComparisonChart(AggregateUi.EffortImpactChart, AggregateUi.EffortImpactEmpty, AggregateUi.EffortImpactInsight, period.Rows("byEffort"));
                if (AggregateUi.ModelComparisonChart.IsVisible)
                    ChartRenderer.DrawModelComparisonChart(AggregateUi.ModelComparisonChart, AggregateUi.ModelComparisonEmpty,
                        SelectedModelEffortScope(period).Rows("byModelEffort"), activeComparisonMetric);
            }
        }
        if (ChatUi.ChatQuotaBlocksChart is not null && ChatUi.ChatQuotaBlocksChart.IsVisible)
            RedrawChatQuotaBlocksChart();
        if (ChatUi.SessionCompChart.IsVisible)
        {
            var comp = Current.CurrentInteractions.Rows("sessionModelComparison");
            ChartRenderer.DrawModelComparisonChart(ChatUi.SessionCompChart, ChatUi.SessionCompEmpty, comp,
                IsWeeklyOnly(Current) ? "dropWeek" : "drop5h");
        }
        if (ResultsUi.BenchmarkScatterChart is not null && ResultsUi.BenchmarkScatterChart.IsVisible)
            RedrawBenchmarkScatter();
        DrawVisibleCharts();
    }

    private void DrawVisibleCharts()
    {
        if (OverviewPanel.Visibility == Visibility.Visible)
            ChartRenderer.DrawQuotaChart(OverviewUi.OverviewChart, OverviewUi.OverviewEmpty, providers[overviewChartProvider]);
    }

    internal void NotifyRecoverableError(Exception error)
    {
        if (closing || Status is null) return;
        SetStatusDisplay("Se recuperó de un error interno (detalle guardado en crash.log)", Amber);
    }

    private void OpenRecordings(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Collector.Recordings);
            Process.Start(new ProcessStartInfo(Collector.Recordings) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException)
        {
            SetProviderStatus(Current, "Error al abrir carpeta", Amber);
        }
    }
}

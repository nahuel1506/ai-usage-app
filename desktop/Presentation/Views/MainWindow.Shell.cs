using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Modules.Updates;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;
using QuotaLab.Presentation.Views.Overview;
using QuotaLab.Presentation.Views.Settings;
using QuotaLab.Presentation.Views.Shell;

namespace QuotaLab;

public partial class MainWindow : Window
{
    private TitleBarView TitleBarUi => TitleBar;
    private OverviewView OverviewUi => OverviewPanel;
    private ActivityView ActivityUi => ActivityPanel;
    private ActivityAggregateView AggregateUi => ActivityPanel.AggregateView;
    private ActivitySingleChatView ChatUi => ActivityPanel.SingleChatView;
    private BenchmarksView BenchmarksUi => BenchmarksPanel;
    private BenchmarkRunTabView RunUi => BenchmarksPanel.RunTab;
    private BenchmarkResultsTabView ResultsUi => BenchmarksPanel.ResultsTab;
    private BenchmarkValueTabView ValueUi => BenchmarksPanel.ValueTab;
    private SettingsView SettingsUi => SettingsPanel;

    private readonly Dictionary<ProviderKind, ProviderState> providers = new()
    {
        [ProviderKind.Codex] = new ProviderState(ProviderKind.Codex),
        [ProviderKind.Antigravity] = new ProviderState(ProviderKind.Antigravity),
        [ProviderKind.ClaudeCode] = new ProviderState(ProviderKind.ClaudeCode),
    };

    private IReadOnlyDictionary<ProviderKind, JsonElement> AnalyticsByProvider() =>
        providers.ToDictionary(kv => kv.Key, kv => kv.Value.CurrentAnalytics);

    private readonly DispatcherTimer resizeDebounce;
    private readonly DispatcherTimer searchDebounce;
    private readonly Dictionary<ProviderKind, HierarchySelectionState> hierarchySelections = new()
    {
        [ProviderKind.Codex] = new(),
        [ProviderKind.Antigravity] = new(),
        [ProviderKind.ClaudeCode] = new(),
    };

    private ProviderKind activeProvider = ProviderKind.Codex;
    private ProviderKind? overviewChartProvider = null; // null = "Todos" (all detected providers)
    private int overviewAllWindowMinutes = 300;
    private string activePage = "overview";
    private int chatBlocksGranularity = 300;
    private string activePeriod = "30d";
    private string activeAnalyticsMode = "5h";
    private string lastAnalyticsQuotaWindow = "5h";
    private bool userPickedAnalyticsMode;
    private long sessionSelectionSequence;
    private long turnDetailSequence;
    private bool isDarkTheme;
    private string activeThemeId = ThemeManager.DefaultThemeId;
    private bool closing;
    private bool closeReady;
    private bool updatingSessionPicker;
    private bool suppressPromptSelection;
    private string? lastOpenedPromptKey;
    private ChartRenderer.ChatTimelineBar[] lastChatTimelineBars = [];
    private bool lastChatTimelineWeekly;
    private string interactionSortColumn = nameof(InteractionRow.At);
    private ListSortDirection interactionSortDirection = ListSortDirection.Descending;

    private int ActiveAnalyticsMinutes => activeAnalyticsMode == "week" || IsWeeklyOnly(Current) ? 10080 : 300;
    private string ActiveComparisonMetric => activeAnalyticsMode switch
    {
        "week" => "dropWeek",
        "api" => "avgTurn",
        _ => IsWeeklyOnly(Current) ? "dropWeek" : "drop5h",
    };

    private ProviderState Current => providers[activeProvider];

    private static bool IsWeeklyOnly(ProviderState state) =>
        state.LatestSample is { } sample && sample.IsWeeklyOnly;

    public MainWindow()
    {
        InitializeComponent();
        ClampWindowToWorkArea();
        WireChildViews();

        SidebarVersionText.Text = $"v{AppUpdates.CurrentVersion}";
        SourceInitialized += (_, _) => TryEnableNativeRoundedCorners();
        StateChanged += (_, _) => SyncWindowChromeState();
        SyncWindowChromeState();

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

        var savedSettings = AppSettings.Load();
        activeThemeId = ThemeManager.Resolve(savedSettings.ThemeId).Id;
        ApplyTheme(savedSettings.DarkTheme ?? ThemeManager.DetectSystemDarkTheme(), activeThemeId, animate: false);
        InitializeTrayAndPreferences();
        ShowInteractionSort();
        UpdatePeriodButtons();
        UpdateAnalyticsModeButtons();
        UpdateOverviewChartButtons();
        SelectProvider(ProviderKind.Codex, refreshView: false);
        SelectPage("overview", animate: false);
        ApplyProviderAvailability();
        Loaded += LoadDashboard;
        Closing += CloseDashboard;
        Closed += (_, _) => lifetime.Cancel();
        PreviewKeyDown += HandleWindowKeyDown;
        PreviewMouseDown += HandleWindowMouseDown;
    }

    private void HandleWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (PromptDetailModal?.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                CloseInteractionDetail(sender, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (Keyboard.FocusedElement is not TextBox)
            {
                if (e.Key == Key.Left && PromptDetailModal.PrevPromptBtn.IsEnabled && PromptDetailModal.PromptNavGroup.Visibility == Visibility.Visible)
                {
                    NavigatePrevPrompt(sender, new RoutedEventArgs());
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Right && PromptDetailModal.NextPromptBtn.IsEnabled && PromptDetailModal.PromptNavGroup.Visibility == Visibility.Visible)
                {
                    NavigateNextPrompt(sender, new RoutedEventArgs());
                    e.Handled = true;
                    return;
                }
            }
        }
        else if (e.Key == Key.Left && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt &&
            activePage == "activity" && IsSingleChatSelected())
        {
            BackToAllChats(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void HandleWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.XButton1) return;
        if (PromptDetailModal?.Visibility == Visibility.Visible)
        {
            CloseInteractionDetail(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (activePage == "activity" && IsSingleChatSelected())
        {
            BackToAllChats(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void WireChildViews()
    {
        TitleBarUi.RefreshRequested += Refresh;
        TitleBarUi.ToggleRecordingRequested += ToggleRecording;
        TitleBarUi.ToggleThemeRequested += ToggleTheme;
        TitleBarUi.OpenSettingsRequested += OpenPreferences;
        TitleBarUi.MinimizeRequested += (_, _) => WindowState = WindowState.Minimized;
        TitleBarUi.MaximizeRestoreRequested += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        TitleBarUi.CloseRequested += (_, _) => Close();

        SettingsUi.SelectColorModeRequested += SelectSettingsColorMode;
        SettingsUi.PreferenceChangedRequested += OnSettingsPreferenceChanged;
        SettingsUi.TestNotificationRequested += OnTestNotificationClicked;
        SettingsUi.RescanProvidersRequested += OnRescanProvidersClicked;
        SettingsUi.RescanRuntimesRequested += OnRescanRuntimesClicked;
        SettingsUi.OpenRecordingsRequested += OpenRecordings;
        SettingsUi.UpdateApplicationRequested += UpdateApplication;
        SettingsUi.ExportDataBackupRequested += OnExportDataBackupClicked;
        SettingsUi.ChangeDataDirectoryRequested += OnChangeDataDirectoryClicked;
        SettingsUi.ResetDataDirectoryRequested += OnResetDataDirectoryClicked;
        SettingsUi.ClearQuotaRecordingsRequested += OnClearQuotaRecordingsClicked;
        SettingsUi.ClearBenchmarkArtifactsRequested += OnClearBenchmarkArtifactsClicked;
        SettingsUi.ClearBenchmarkHistoryRequested += OnClearBenchmarkHistoryClicked;
        SettingsUi.RestartApplicationRequested += OnRestartApplicationClicked;

        UpdateBanner.ActionRequested += UpdateApplication;
        UpdateBanner.NotesRequested += ShowUpdateNotes;
        UpdateBanner.DismissRequested += DismissUpdateBanner;

        OverviewUi.CodexSetupButton.Click += LocateCodex;
        OverviewUi.ProviderLocateCodexButton.Click += LocateCodex;
        OverviewUi.ProviderLocateAgyButton.Click += LocateAgy;
        OverviewUi.ProviderLocateClaudeButton.Click += LocateClaude;
        OverviewUi.AntigravitySetupButton.Click += SetupAntigravity;
        OverviewUi.AntigravityLocateButton.Click += LocateAgy;
        OverviewUi.ClaudeSetupButton.Click += SetupClaude;
        OverviewUi.ClaudeLocateButton.Click += LocateClaude;
        OverviewUi.JumpToProviderActivityRequested += JumpToProviderActivity;
        OverviewUi.SelectOverviewChartProviderRequested += SelectOverviewChartProvider;
        OverviewUi.SelectOverviewChartWindowRequested += SelectOverviewChartWindow;
        OverviewUi.ChartSizeChangedRequested += ChartSizeChanged;

        ActivityUi.SwitchProviderRequested += SwitchProvider;
        ActivityUi.ToggleExplorerPaneRequested += ToggleExplorerPane;
        ActivityUi.SearchExplorerRequested += SearchExplorer;

        AggregateUi.SelectPeriodRequested += SelectPeriod;
        AggregateUi.ClearProjectScopeRequested += ClearProjectScope;
        AggregateUi.SelectAnalyticsUnitRequested += SelectAnalyticsUnit;
        AggregateUi.SelectAnalyticsWindowRequested += SelectAnalyticsWindow;
        AggregateUi.ChartSizeChangedRequested += ChartSizeChanged;

        ChatUi.BackToAllChatsRequested += BackToAllChats;
        ChatUi.OpenChatParentProjectRequested += OpenChatParentProject;
        ChatUi.ClearChatBlockFilterRequested += ClearChatBlockFilter;
        ChatUi.ResetInteractionSortRequested += ResetInteractionSort;
        ChatUi.SelectChatBlockGranularityRequested += SelectChatBlockGranularity;
        ChatUi.UseBenchmarkChatRequested += UseBenchmarkChat;
        ChatUi.ExpandAnalyticsSectionRequested += ExpandAnalyticsSection;
        ChatUi.ClickInteractionRowRequested += ClickInteractionRow;
        ChatUi.ChangeChatQuotaPoolRequested += ChangeChatQuotaPool;
        ChatUi.FilterInteractionsRequested += FilterInteractions;
        ChatUi.SelectInteractionRequested += SelectInteraction;
        ChatUi.ChartSizeChangedRequested += ChartSizeChanged;
        ChatUi.SortInteractionsRequested += SortInteractions;
        ChatUi.SearchInteractionsRequested += SearchInteractions;

        PromptDetailModal.CloseInteractionDetailRequested += CloseInteractionDetail;
        PromptDetailModal.UseBenchmarkPromptRequested += UseBenchmarkPrompt;
        PromptDetailModal.OpenParentChatRequested += OpenParentChatFromModal;
        PromptDetailModal.NavigatePrevPromptRequested += NavigatePrevPrompt;
        PromptDetailModal.NavigateNextPromptRequested += NavigateNextPrompt;

        BenchmarksUi.SelectBenchmarkTabRequested += SelectBenchmarkTab;

        RunUi.AddVersusContenderRequested += AddVersusContender;
        RunUi.SweepBaseModelEffortsRequested += SweepBaseModelEfforts;
        RunUi.ResetVersusSlotsRequested += ResetVersusSlots;
        RunUi.SelectGlobalSkillsModeRequested += SelectGlobalSkillsMode;
        RunUi.SelectBenchmarkTimeoutPresetRequested += SelectBenchmarkTimeoutPreset;
        RunUi.ToggleBenchmarkSkillsDrawerRequested += ToggleBenchmarkSkillsDrawer;
        RunUi.StepBenchmarkRoundsRequested += StepBenchmarkRounds;
        RunUi.EditBenchmarkRoundsRequested += EditBenchmarkRounds;
        RunUi.CommitBenchmarkRoundsRequested += CommitBenchmarkRounds;
        RunUi.EditBenchmarkTimeoutRequested += EditBenchmarkTimeout;
        RunUi.CommitBenchmarkTimeoutRequested += CommitBenchmarkTimeout;
        RunUi.FilterBenchmarkSkillsRequested += FilterBenchmarkSkills;
        RunUi.ToggleBenchmarkParallelRequested += ToggleBenchmarkParallel;
        RunUi.BrowseCustomBaseDirRequested += BrowseCustomBaseDir;
        RunUi.BrowseCustomEvalDirRequested += BrowseCustomEvalDir;
        RunUi.CancelBenchmarkAttemptRequested += CancelBenchmarkAttempt;
        RunUi.ClearBenchmarkSkillsRequested += ClearBenchmarkSkills;
        RunUi.ClearTaskQueueRequested += ClearTaskQueue;
        RunUi.CopyBenchmarkTaskRequested += CopyBenchmarkTask;
        RunUi.ImportBenchmarkResultRequested += ImportBenchmarkResult;
        RunUi.OpenBenchmarkTaskSourceRequested += OpenBenchmarkTaskSource;
        RunUi.QueueAllNativeTasksRequested += QueueAllNativeTasks;
        RunUi.QueueFrontierTasksRequested += QueueFrontierTasks;
        RunUi.ReloadBenchmarkModelsRequested += ReloadBenchmarkModels;
        RunUi.ReloadBenchmarkSkillsRequested += ReloadBenchmarkSkills;
        RunUi.ResumeBenchmarkQuotaWaitRequested += ResumeBenchmarkQuotaWait;
        RunUi.RunBenchmarkSuiteRequested += RunBenchmarkSuite;
        RunUi.ResumePendingQueueRequested += ResumePendingQueue;
        RunUi.DiscardPendingQueueRequested += DiscardPendingQueue;
        RunUi.InstallMissingDepRequested += OnInstallMissingBenchmarkDepClicked;
        RunUi.LocateMissingDepRequested += OnLocateMissingBenchmarkDepClicked;
        RunUi.SaveBenchmarkRequested += SaveBenchmark;
        RunUi.SelectAllBenchmarkSkillsRequested += SelectAllBenchmarkSkills;
        RunUi.SelectBenchmarkSkillsFolderRequested += SelectBenchmarkSkillsFolder;
        RunUi.JumpToBenchmarkResultsTabRequested += JumpToBenchmarkResultsTab;
        RunUi.TogglePauseAllBenchmarksRequested += TogglePauseAllBenchmarks;
        RunUi.StopBenchmarkSuiteRequested += StopBenchmarkSuite;
        RunUi.ToggleBenchmarkQuotaPauseRequested += ToggleBenchmarkQuotaPause;
        RunUi.ToggleBenchmarkSkillCheckRequested += ToggleBenchmarkSkillCheck;
        RunUi.SelectBenchmarkQuotaPausePctRequested += SelectBenchmarkQuotaPausePct;
        RunUi.SelectBenchmarkSkillGroupRequested += SelectBenchmarkSkillGroup;
        RunUi.SelectBenchmarkTaskRequested += SelectBenchmarkTask;
        RunUi.SelectCustomEvalModeRequested += SelectCustomEvalMode;
        RunUi.SelectManualBenchmarkTaskRequested += SelectManualBenchmarkTask;
        RunUi.SelectVersusRaceRequested += SelectVersusRace;

        ResultsUi.ToggleBenchmarkParetoRequested += ToggleBenchmarkPareto;
        ResultsUi.ClearAllBenchmarksRequested += ClearAllBenchmarks;
        ResultsUi.ClearLeaderboardEffortsRequested += ClearLeaderboardEfforts;
        ResultsUi.ClearLeaderboardModelsRequested += ClearLeaderboardModels;
        ResultsUi.ExportBenchmarksCsvRequested += ExportBenchmarksCsv;
        ResultsUi.ExportBenchmarksJsonRequested += ExportBenchmarksJson;
        ResultsUi.ImportBenchmarksJsonRequested += ImportBenchmarksJson;
        ResultsUi.JumpToBenchmarkRunTabRequested += JumpToBenchmarkRunTab;
        ResultsUi.SelectAllLeaderboardEffortsRequested += SelectAllLeaderboardEfforts;
        ResultsUi.SelectAllLeaderboardModelsRequested += SelectAllLeaderboardModels;
        ResultsUi.SelectAntigravityLeaderboardModelsRequested += SelectAntigravityLeaderboardModels;
        ResultsUi.SelectBenchmarkUnitRequested += SelectBenchmarkUnit;
        ResultsUi.SelectBenchmarkWindowRequested += SelectBenchmarkWindow;
        ResultsUi.SelectClaudeLeaderboardModelsRequested += SelectClaudeLeaderboardModels;
        ResultsUi.SelectCodexLeaderboardModelsRequested += SelectCodexLeaderboardModels;
        ResultsUi.SelectRecentRunsScopeRequested += SelectRecentRunsScope;
        ResultsUi.SelectHeatmapFilterRequested += SelectHeatmapFilter;
        ResultsUi.ExpandTestHeatmapRequested += ExpandTestHeatmap;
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

    private void ClampWindowToWorkArea()
    {
        var wa = SystemParameters.WorkArea;
        if (wa.Width > 0 && wa.Height > 0)
        {
            var maxW = Math.Max(640, wa.Width - 20);
            var maxH = Math.Max(460, wa.Height - 20);
            if (MinWidth > maxW) MinWidth = maxW;
            if (MinHeight > maxH) MinHeight = maxH;
            if (Width > maxW) Width = maxW;
            if (Height > maxH) Height = maxH;
        }
    }

    private void SyncWindowChromeState()
    {
        var maximized = WindowState == WindowState.Maximized;
        if (maximized)
        {
            var frame = SystemParameters.WindowResizeBorderThickness;
            var padX = Math.Clamp(Math.Round(frame.Left + SystemParameters.BorderWidth), 6, 12);
            var padY = Math.Clamp(Math.Round(frame.Top + SystemParameters.BorderWidth), 6, 12);
            WindowChromeBorder.Padding = new Thickness(padX, padY, padX, padY);
        }
        else
        {
            WindowChromeBorder.Padding = new Thickness(0);
        }
        WindowChromeBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        TitleBarUi.MaximizeIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty,
            maximized ? "IconWinRestoreGeo" : "IconWinMaxGeo");
        TitleBarUi.MaximizeButton.ToolTip = maximized ? "Restaurar" : "Maximizar";
    }

    private void TryEnableNativeRoundedCorners()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var preference = 2; // DWMWCP_ROUND on Windows 11
            _ = DwmSetWindowAttribute(hwnd, 33, ref preference, sizeof(int));
        }
        catch { /* Windows 10 or non-DWM fallback */ }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void ToggleTheme(object sender, RoutedEventArgs e)
    {
        ApplyTheme(!isDarkTheme, activeThemeId, animate: true);
        AppSettings.SaveTheme(isDarkTheme, activeThemeId);
        RefreshAfterThemeChange();
    }

    private void SelectThemePreset(string themeId)
    {
        var resolved = ThemeManager.Resolve(themeId).Id;
        if (string.Equals(resolved, activeThemeId, StringComparison.OrdinalIgnoreCase)) return;
        ApplyTheme(isDarkTheme, resolved, animate: true);
        AppSettings.SaveTheme(isDarkTheme, activeThemeId);
        RefreshAfterThemeChange();
    }

    private void SelectSettingsColorMode(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode }) return;
        var dark = string.Equals(mode, "dark", StringComparison.OrdinalIgnoreCase);
        if (dark == isDarkTheme) return;
        ApplyTheme(dark, activeThemeId, animate: true);
        AppSettings.SaveTheme(isDarkTheme, activeThemeId);
        RefreshAfterThemeChange();
    }

    private void ApplyTheme(bool dark, string? themeId = null, bool animate = false)
    {
        isDarkTheme = dark;
        activeThemeId = ThemeManager.Resolve(themeId ?? activeThemeId).Id;
        ThemeManager.Apply(activeThemeId, dark);

        // Rentora-style Sun (when dark -> switch to light) / Moon (when light -> switch to dark)
        TitleBarUi.ThemeIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, dark ? "IconSunGeo" : "IconMoonGeo");
        TitleBarUi.ThemeButton.ToolTip = dark ? "Cambiar a tema claro" : "Cambiar a tema oscuro";

        // Harmonize titlebar QuotaLab brand squircle with active 2+1 palette
        var grad = new LinearGradientBrush(
            Ui.ThemeSolid("BrandStart").Color,
            Ui.ThemeSolid("BrandEnd").Color,
            new Point(0, 0),
            new Point(1, 1));
        grad.Freeze();
        TitleBarUi.BrandBadge.Background = grad;

        if (animate) Motion.CrossfadeTheme(WorkspaceHost);
    }

    private void RefreshAfterThemeChange()
    {
        InvalidateLeaderboardFilterMenus();

        switch (activePage)
        {
            case "overview":
                DrawVisibleCharts();
                break;
            case "activity":
                RenderActivityScopeTree(Current);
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
            case "settings":
                RenderSettingsPage();
                break;
        }
    }

    private void SwitchProvider(object sender, RoutedEventArgs e)
    {
        var next = ProviderKindExtensions.FromTag((string)((Button)sender).Tag);
        if (benchmarkSuiteRunning || next == activeProvider || !providers[next].Detected) return;
        SelectProvider(next, refreshView: true);
    }

    private void JumpToProviderActivity(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        var next = ProviderKindExtensions.FromTag((string)((Button)sender).Tag);
        if (!providers[next].Detected) return;
        if (next != activeProvider)
        {
            activeProvider = next;
            userPickedAnalyticsMode = false;
            UpdateProviderLabels();
            if (Current.LatestSample is { } latest) UpdateSourcesView(Current, latest);
            else ClearProviderView();
            RenderInteractionIndex(Current, renderContent: false);
        }
        SelectPage("activity");
    }

    private void SelectProvider(ProviderKind kind, bool refreshView)
    {
        CloseInteractionDetail(this, new RoutedEventArgs());
        activeProvider = kind;
        userPickedAnalyticsMode = false;
        UpdateProviderLabels();
        UpdateActivityChrome();
        UpdateButtons();

        if (!refreshView) return;

        var state = Current;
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
        SyncWindowMode(Current);
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        var target = (string)((Button)sender).Tag;
        if (target == "activity" && activePage == "activity" && IsSingleChatSelected())
        {
            BackToAllChats(sender, e);
            return;
        }
        SelectPage(target);
    }

    private void SelectPage(string mode, bool animate = true)
    {
        CloseInteractionDetail(this, new RoutedEventArgs());
        var changed = !string.Equals(activePage, mode, StringComparison.Ordinal);
        activePage = mode;
        TitleBarUi.PageTitle.Text = mode switch
        {
            "overview" => "Resumen",
            "activity" => "Chats y análisis",
            "benchmarks" => "Benchmarks",
            "settings" => "Configuración",
            _ => "Resumen",
        };
        OverviewPanel.Visibility = mode == "overview" ? Visibility.Visible : Visibility.Collapsed;
        ActivityPanel.Visibility = mode == "activity" ? Visibility.Visible : Visibility.Collapsed;
        BenchmarksPanel.Visibility = mode == "benchmarks" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = mode == "settings" ? Visibility.Visible : Visibility.Collapsed;
        MainScroll.Visibility = mode == "activity" ? Visibility.Collapsed : Visibility.Visible;

        Ui.ApplySegmentedSelection(mode, OverviewNav, ActivityNav, BenchmarksNav, SettingsNav);
        Ui.SetButtonSelection(TitleBarUi.SettingsButton, mode == "settings");
        UpdateActivityChrome();
        UpdateButtons();
        RefreshTopStatus();
        if (mode == "activity") ActivityUi.ActivityScroll.ScrollToTop();
        else MainScroll.ScrollToTop();

        FrameworkElement activePanel = mode switch
        {
            "activity" => ActivityPanel,
            "benchmarks" => BenchmarksPanel,
            "settings" => SettingsPanel,
            _ => OverviewPanel,
        };
        if (animate && changed) Motion.RevealView(activePanel);

        if (mode == "overview")
        {
            foreach (var p in providers.Values)
                if (p.LatestSample is { } s) RenderOverviewProvider(p, s, refreshRollup: false);
            RenderUnifiedOverviewRollup();
            DrawVisibleCharts();
        }
        else if (mode == "activity")
        {
            SyncWindowMode(Current);
            RenderActivityScopeTree(Current);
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
        else if (mode == "settings")
        {
            RenderSettingsPage();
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
                var isApi = activeAnalyticsMode == "api" || !Current.QuotaFor().Any;
                var chartMode = isApi ? "api" : activeAnalyticsMode;
                if (AggregateUi.QuotaBlocksChart.IsVisible)
                {
                    var activeMinutes = ActiveAnalyticsMinutes;
                    var blocks = GetScopedQuotaBlocks(period, activeMinutes, SelectedProjectFilter());
                    DrawUsageQuotaChart(blocks, activeMinutes, SelectedProjectFilter() is not null);
                }
                if (AggregateUi.ContextImpactChart.IsVisible)
                    ChartRenderer.DrawContextImpactChart(AggregateUi.ContextImpactChart, AggregateUi.ContextImpactEmpty,
                        AggregateUi.ContextImpactInsight, period.Rows("contextBuckets"), chartMode);
                if (AggregateUi.ModelComparisonChart.IsVisible)
                    ChartRenderer.DrawModelComparisonChart(AggregateUi.ModelComparisonChart, AggregateUi.ModelComparisonEmpty,
                        SelectedModelEffortScope(period).Rows("byModelEffort"), ActiveComparisonMetric, Current.QuotaFor());
                if (AggregateUi.TokenCompositionChart is not null && AggregateUi.TokenCompositionChart.IsVisible)
                    ChartRenderer.DrawTokenCompositionDonut(AggregateUi.TokenCompositionChart, AggregateUi.TokenCompositionLegend, AggregateUi.TokenCompositionEmpty, period);
            }
        }
        if (ChatUi.ChatQuotaBlocksChart is not null && ChatUi.ChatQuotaBlocksChart.IsVisible)
            RedrawChatQuotaBlocksChart();
        if (ChatUi.SessionCompChart.IsVisible)
        {
            var comp = Current.CurrentInteractions.Rows("sessionModelComparison");
            var quota = Current.QuotaFor(SelectedChatQuotaPool());
            ChartRenderer.DrawModelComparisonChart(ChatUi.SessionCompChart, ChatUi.SessionCompEmpty, comp,
                quota.HasFiveHours ? "drop5h" : "dropWeek", quota);
        }
        if (ResultsUi.BenchmarkScatterChart is not null && ResultsUi.BenchmarkScatterChart.IsVisible)
            RedrawBenchmarkScatter();
        DrawVisibleCharts();
    }

    private void DrawVisibleCharts()
    {
        if (OverviewPanel.Visibility != Visibility.Visible) return;
        if (overviewChartProvider is { } single)
        {
            ChartRenderer.DrawQuotaChart(OverviewUi.OverviewChart, OverviewUi.OverviewEmpty,
                OverviewUi.OverviewMultiLegend, providers[single]);
        }
        else
        {
            ChartRenderer.DrawMultiProviderQuotaChart(OverviewUi.OverviewChart, OverviewUi.OverviewEmpty,
                OverviewUi.OverviewMultiLegend, DetectedProviders(), overviewAllWindowMinutes);
        }
    }

    internal void NotifyRecoverableError(Exception error)
    {
        if (closing || TitleBarUi?.Status is null) return;
        SetStatusDisplay("Se recuperó de un error interno (detalle guardado en crash.log)", ProviderStatusLevel.Warning);
    }

    private void OpenRecordings(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppConfig.Current.DataDir);
            Process.Start(new ProcessStartInfo(AppConfig.Current.DataDir) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException)
        {
            SetProviderStatus(Current, "Error al abrir carpeta", ProviderStatusLevel.Warning);
        }
    }
}

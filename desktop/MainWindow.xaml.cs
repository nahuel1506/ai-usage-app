using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using static AIUsage.Formatters;

namespace AIUsage;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush Online = FrozenBrush("#16A34A");
    private static readonly SolidColorBrush MutedDot = FrozenBrush("#65738A");
    private static readonly SolidColorBrush Amber = FrozenBrush("#D97706");

    private readonly Dictionary<ProviderKind, ProviderState> providers = new()
    {
        [ProviderKind.Codex] = new ProviderState(ProviderKind.Codex, MutedDot),
        [ProviderKind.Antigravity] = new ProviderState(ProviderKind.Antigravity, MutedDot),
    };

    private readonly DispatcherTimer resizeDebounce;
    private readonly Dictionary<ProviderKind, HierarchySelectionState> hierarchySelections = new()
    {
        [ProviderKind.Codex] = new(),
        [ProviderKind.Antigravity] = new(),
    };
    private const int ChatBlocksPerPage = 6;
    private const int ChatPromptsPerPage = 12;
    private const int RankingRowsPerPage = 10;

    private ProviderKind activeProvider = ProviderKind.Codex;
    private ProviderKind overviewChartProvider = ProviderKind.Codex;
    private string activePage = "overview";
    private int chatBlocksGranularity = 300;
    private string activePeriod = "30d";
    private int analyticsBlockMinutes = 300;
    private string analyticsRankMode = "tree";
    private long sessionSelectionSequence;
    private string activeComparisonMetric = "drop5h";
    private bool isDarkTheme;
    private bool closing;
    private bool closeReady;
    private bool updatingSessionPicker;
    private bool suppressPromptSelection;
    private string? lastOpenedPromptKey;
    private bool userPickedMetric;
    private string interactionSortColumn = nameof(InteractionRow.At);
    private ListSortDirection interactionSortDirection = ListSortDirection.Descending;

    private ProviderState Current => providers[activeProvider];

    private static bool IsWeeklyOnly(ProviderState state) =>
        state.LatestSample is { } sample && sample.IsWeeklyOnly;

    public MainWindow()
    {
        InitializeComponent();
        resizeDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        resizeDebounce.Tick += (_, _) =>
        {
            resizeDebounce.Stop();
            RedrawActiveCharts();
        };

        ApplyTheme(ThemeManager.DetectSystemDarkTheme());
        ShowInteractionSort();
        UpdatePeriodButtons();
        UpdateMetricButtons();
        UpdateAnalyticsBlockWindowButtons();
        UpdateUsageRankingModeButtons();
        UpdateActivityChrome();
        UpdateOverviewChartButtons();
        SelectProvider(ProviderKind.Codex, refreshView: false);
        SelectPage("overview");
        Loaded += LoadDashboard;
        Closing += CloseDashboard;
    }

    private void ToggleTheme(object sender, RoutedEventArgs e)
    {
        ApplyTheme(!isDarkTheme);
        UpdatePeriodButtons();
        UpdateMetricButtons();
        UpdateAnalyticsBlockWindowButtons();
        UpdateUsageRankingModeButtons();
        UpdateActivityChrome();
        UpdateOverviewChartButtons();
        UpdateVersusPeriodButtons();
        UpdateVersusScopeButtons();
        RenderCostAnalytics();
        RenderAnalyticsPage();
        RenderInteractions();
        RenderSessionComparison();
        if (IsVersusVisible) RenderVersus();
        DrawVisibleCharts();
    }

    private void ApplyTheme(bool dark)
    {
        isDarkTheme = dark;
        ThemeManager.Apply(dark);
        ThemeButton.Content = dark ? "Tema claro" : "Tema oscuro";
        UpdateProviderChrome();
    }

    private async void LoadDashboard(object sender, RoutedEventArgs e)
    {
        await Task.WhenAll(
            InitializeProviderAsync(providers[ProviderKind.Codex]),
            InitializeProviderAsync(providers[ProviderKind.Antigravity]));
    }

    private async Task InitializeProviderAsync(ProviderState state)
    {
        if (state.Busy || state.Collector is not null) return;
        state.Busy = true;
        UpdateButtons();
        try
        {
            var saved = await Collector.LoadSavedAsync(state.Kind);
            state.Samples.AddRange(saved);
            state.HistoryDirty = true;
            if (state.Samples.LastOrDefault() is { } last)
            {
                state.LatestSample = last;
                UpdateSidebarSummary(state, last);
                RenderOverviewProvider(state, last);
                if (state.Kind == overviewChartProvider) RefreshHistoryIfVisible();
                if (state.Kind == activeProvider) Display(state, last);
            }
            state.Busy = false;
            await CollectAsync(state, watch: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetProviderStatus(state, "Sin grabaciones previas.", Amber);
            state.Busy = false;
            await CollectAsync(state, watch: true);
        }
    }

    private void SwitchProvider(object sender, RoutedEventArgs e)
    {
        var tag = (string)((Button)sender).Tag;
        var next = tag == "antigravity" ? ProviderKind.Antigravity : ProviderKind.Codex;
        if (benchmarkSuiteRunning) return;
        var fromSidebar = ReferenceEquals(sender, CodexProviderButton) || ReferenceEquals(sender, AntigravityProviderButton);
        if (fromSidebar && activePage == "overview")
        {
            SelectProvider(next, refreshView: true);
            SelectPage("activity");
            return;
        }
        if (next == activeProvider) return;
        SelectProvider(next, refreshView: true);
    }

    private void JumpToProviderActivity(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        var tag = (string)((Button)sender).Tag;
        var next = tag == "antigravity" ? ProviderKind.Antigravity : ProviderKind.Codex;
        SelectProvider(next, refreshView: true);
        SelectPage("activity");
    }

    private void SelectOverviewChartProvider(object sender, RoutedEventArgs e)
    {
        var tag = (string)((Button)sender).Tag;
        var next = tag == "antigravity" ? ProviderKind.Antigravity : ProviderKind.Codex;
        if (next == overviewChartProvider) return;
        overviewChartProvider = next;
        providers[next].HistoryDirty = true;
        UpdateOverviewChartButtons();
        RefreshHistoryIfVisible();
        DrawVisibleCharts();
    }

    private void UpdateOverviewChartButtons()
    {
        if (OvChartCodexBtn is null) return;
        var activeBg = (Brush)Application.Current.Resources["AccentPrimary"];
        var mutedFg = (Brush)Application.Current.Resources["TextMuted"];
        foreach (var btn in new[] { OvChartCodexBtn, OvChartAgBtn })
        {
            var isCodexBtn = Equals(btn.Tag, "codex");
            var selected = isCodexBtn == (overviewChartProvider == ProviderKind.Codex);
            btn.Background = selected ? activeBg : Brushes.Transparent;
            btn.Foreground = selected ? Brushes.White : mutedFg;
        }
        var chartState = providers[overviewChartProvider];
        var isCodex = overviewChartProvider == ProviderKind.Codex;
        var weeklyOnly = IsWeeklyOnly(chartState);
        OverviewLegend1.Text = isCodex ? "●  5 h" : "●  Gemini 5 h";
        OverviewLegend2.Text = isCodex ? "●  Semanal" : "●  Gemini Semanal";
        OverviewLegend1.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
        HistoryCol1.Header = isCodex ? "5 h disponible" : "Gemini 5 h disp.";
        HistoryCol2.Header = isCodex ? "Semanal disponible" : "Gemini Sem. disp.";
        HistoryCol1.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
        if (HistoryExpander is not null)
            HistoryExpander.Header = $"Historial de lecturas · {(isCodex ? "Codex" : "Antigravity")}";
    }

    private string? SelectedProjectFilter()
    {
        if (ProjectPicker?.SelectedItem is not ProjectOption proj || proj.Reference == "*") return null;
        return proj.Reference == "" ? "Sin proyecto" : (proj.RawName ?? proj.Label);
    }

    private bool IsSingleChatSelected() =>
        SessionPicker?.SelectedItem is SessionOption s && s.Reference != "*";

    private void ResetToAllChats(object sender, RoutedEventArgs e)
    {
        var state = Current;
        state.SelectedChatFilter = "*";
        state.SelectedChatBlock = null;
        state.PromptDetailOpen = false;
        if (SessionPicker.ItemsSource is SessionOption[] items && items.Length > 0)
        {
            updatingSessionPicker = true;
            try { SessionPicker.SelectedItem = items[0]; }
            finally { updatingSessionPicker = false; }
        }
        SyncActivityScopeVisibility();
        RenderCostAnalytics();
        RenderAnalyticsPage();
        _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
    }

    private async void OpenChatFromExplorer(string sessionRef)
    {
        var state = Current;
        var target = state.AvailableSessions.FirstOrDefault(s => s.Reference == sessionRef);
        if (target is null) return;
        state.SelectedChatFilter = sessionRef;
        state.SelectedChatBlock = null;
        state.ChatBlocksPage = 0;
        state.PromptsPage = 0;
        state.PromptDetailOpen = false;

        updatingSessionPicker = true;
        try
        {
            if (ProjectPicker.ItemsSource is ProjectOption[] projs && !string.IsNullOrEmpty(target.ProjectReference))
            {
                var projMatch = projs.FirstOrDefault(p => p.Reference == target.ProjectReference);
                if (projMatch is not null) ProjectPicker.SelectedItem = projMatch;
            }
            UpdateSessionPicker(state, state.CurrentInteractions.Text("selectedSession"));
            if (SessionPicker.ItemsSource is SessionOption[] sess)
            {
                var sMatch = sess.FirstOrDefault(s => s.Reference == sessionRef);
                if (sMatch is not null) SessionPicker.SelectedItem = sMatch;
            }
        }
        finally { updatingSessionPicker = false; }

        SyncActivityScopeVisibility();
        MainScroll.ScrollToTop();
        if (SessionPicker.SelectedItem is SessionOption chosen && chosen.Reference != "*" && NeedsSession(state, chosen))
            await RequestSession(state, chosen);
        else
            RenderInteractions();
    }

    private void SyncActivityScopeVisibility()
    {
        var singleChat = IsSingleChatSelected();
        if (ActivityAggregateView is not null)
            ActivityAggregateView.Visibility = singleChat ? Visibility.Collapsed : Visibility.Visible;
        if (ActivitySingleChatView is not null)
            ActivitySingleChatView.Visibility = singleChat ? Visibility.Visible : Visibility.Collapsed;
        if (ActivityPeriodBox is not null)
            ActivityPeriodBox.Visibility = singleChat ? Visibility.Collapsed : Visibility.Visible;
        if (BackToAllChatsBtn is not null)
            BackToAllChatsBtn.Visibility = singleChat ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectChatBlockGranularity(object sender, RoutedEventArgs e)
    {
        var minutes = int.Parse((string)((Button)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);
        if (minutes == chatBlocksGranularity) return;
        chatBlocksGranularity = minutes;
        Current.SelectedChatBlock = null;
        Current.ChatBlocksPage = 0;
        Current.PromptsPage = 0;
        UpdateActivityChrome();
        RenderInteractions();
    }

    private void ClearChatBlockFilter(object sender, RoutedEventArgs e)
    {
        if (Current.SelectedChatBlock is null) return;
        Current.SelectedChatBlock = null;
        Current.PromptsPage = 0;
        RenderInteractions();
    }

    private void UpdateActivityChrome()
    {
        if (ActProvCodexBtn is null) return;
        var activeBg = (Brush)Application.Current.Resources["AccentPrimary"];
        var mutedFg = (Brush)Application.Current.Resources["TextMuted"];

        foreach (var btn in new[] { ActProvCodexBtn, ActProvAgBtn })
        {
            var isCodexBtn = Equals(btn.Tag, "codex");
            var selected = isCodexBtn == (activeProvider == ProviderKind.Codex);
            btn.Background = selected ? activeBg : Brushes.Transparent;
            btn.Foreground = selected ? Brushes.White : mutedFg;
        }
        SyncActivityScopeVisibility();

        var weeklyOnly = IsWeeklyOnly(Current);
        var effChatMin = weeklyOnly ? 10080 : chatBlocksGranularity;
        if (ChatBlocksModeBox is not null)
            ChatBlocksModeBox.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
        if (ChatBlocks5hBtn is not null)
        {
            foreach (var btn in new[] { ChatBlocks5hBtn, ChatBlocksWeekBtn })
            {
                var selected = Equals(btn.Tag, effChatMin.ToString(System.Globalization.CultureInfo.InvariantCulture));
                btn.Background = selected ? activeBg : Brushes.Transparent;
                btn.Foreground = selected ? Brushes.White : mutedFg;
            }
        }
        if (ActPlanText is not null)
        {
            var rawPlan = Current.LatestSample?.Quota.Text("plan");
            ActPlanText.Text = FormatPlanLabel(rawPlan, weeklyOnly, activeProvider);
        }
    }

    private void SelectProvider(ProviderKind kind, bool refreshView)
    {
        activeProvider = kind;
        userPickedMetric = false;
        UpdateProviderChrome();
        UpdateProviderLabels();
        UpdateActivityChrome();
        UpdateButtons();

        if (!refreshView) return;

        var state = Current;
        state.HistoryDirty = true;
        RefreshTopStatus();
        if (state.LatestSample is { } latest)
            Display(state, latest);
        else
            ClearProviderView();
        RefreshHistoryIfVisible();
        if (activePage == "activity")
        {
            SyncActivityScopeVisibility();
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
    }

    private void UpdateProviderChrome()
    {
        var showSelection = activePage == "activity";
        var isCodex = activeProvider == ProviderKind.Codex;
        CodexProviderButton.Background = FrozenBrush(showSelection && isCodex ? "#1E2A45" : "#141C2B");
        CodexProviderButton.BorderBrush = FrozenBrush(showSelection && isCodex ? "#6366F1" : "#212D42");
        AntigravityProviderButton.Background = FrozenBrush(showSelection && !isCodex ? "#1E2A45" : "#141C2B");
        AntigravityProviderButton.BorderBrush = FrozenBrush(showSelection && !isCodex ? "#6366F1" : "#212D42");
    }

    private void UpdateProviderLabels()
    {
        var isCodex = activeProvider == ProviderKind.Codex;
        WindowOpt1.Content = isCodex ? "5 horas" : "Gemini · 5 h";
        WindowOpt2.Content = isCodex ? "Semanal" : "Gemini · Sem.";
        WindowOpt3.Visibility = isCodex ? Visibility.Collapsed : Visibility.Visible;
        WindowOpt4.Visibility = isCodex ? Visibility.Collapsed : Visibility.Visible;
        if (isCodex && WindowPicker.SelectedIndex > 1) WindowPicker.SelectedIndex = 0;
        SyncWindowMode(Current);
    }

    private void SyncWindowMode(ProviderState state)
    {
        if (state.Kind != activeProvider || WindowPicker is null) return;
        var weeklyOnly = IsWeeklyOnly(state);
        var isCodex = state.Kind == ProviderKind.Codex;

        WindowOpt1.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
        if (Avg5hKpiCard is not null)
        {
            Avg5hKpiCard.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
            AnalyticsKpiGrid.Columns = weeklyOnly ? 1 : 2;
        }
        if (BlockWinToggleBox is not null)
            BlockWinToggleBox.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
        if (MetricToggleBox is not null)
            MetricToggleBox.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
        if (ModelEffortCol5h is not null)
            ModelEffortCol5h.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
        if (SessionCompCol5h is not null)
            SessionCompCol5h.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;

        if (weeklyOnly)
        {
            if (WindowPicker.SelectedIndex == 0)
            {
                updatingSessionPicker = true;
                try { WindowPicker.SelectedIndex = 1; }
                finally { updatingSessionPicker = false; }
            }
            if (analyticsBlockMinutes != 10080) analyticsBlockMinutes = 10080;
            if (activeComparisonMetric == "drop5h")
            {
                activeComparisonMetric = "dropWeek";
                UpdateMetricButtons();
            }
        }
        else if (!userPickedMetric && !isCodex && activeComparisonMetric == "dropWeek")
        {
            activeComparisonMetric = "drop5h";
            UpdateMetricButtons();
        }
        UpdateActivityChrome();
        UpdateAnalyticsBlockWindowButtons();
    }

    private void ClearProviderView()
    {
        ApiCostValue.Text = QuotaRateValue.Text = CacheSavingsValue.Text = PaceValue.Text = "—";
        CacheHitRateLabel.Text = "";
        CacheHitBar.Value = 0;
        InteractionsGrid.ItemsSource = null;
        InteractionCoverage.Text = "";
        InteractionDetail.Visibility = Visibility.Collapsed;
        SessionQuotaCard.Visibility = Visibility.Collapsed;
        SessionComparisonCard.Visibility = Visibility.Collapsed;
        SessionComparisonEmpty.Visibility = Visibility.Collapsed;
        SetChatStatus("Buscando chats…");
    }

    private void SelectPeriod(object sender, RoutedEventArgs e)
    {
        var period = (string)((Button)sender).Tag;
        if (period == activePeriod) return;
        activePeriod = period;
        UpdatePeriodButtons();
        RenderCostAnalytics();
        RenderAnalyticsPage();
    }

    private void UpdatePeriodButtons()
    {
        var activeBg = (Brush)Application.Current.Resources["AccentPrimary"];
        var mutedFg = (Brush)Application.Current.Resources["TextMuted"];
        foreach (var btn in new[] { AnPeriod24hBtn, AnPeriod7dBtn, AnPeriod30dBtn })
        {
            var selected = Equals(btn.Tag, activePeriod);
            btn.Background = selected ? activeBg : Brushes.Transparent;
            btn.Foreground = selected ? Brushes.White : mutedFg;
        }
    }

    private void SelectComparisonMetric(object sender, RoutedEventArgs e)
    {
        var metric = (string)((Button)sender).Tag;
        userPickedMetric = true;
        if (metric == activeComparisonMetric) return;
        activeComparisonMetric = metric;
        UpdateMetricButtons();
        RenderAnalyticsPage();
    }

    private void SelectAnalyticsBlockWindow(object sender, RoutedEventArgs e)
    {
        var minutes = int.Parse((string)((Button)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);
        if (minutes == analyticsBlockMinutes) return;
        analyticsBlockMinutes = minutes;
        UpdateAnalyticsBlockWindowButtons();
        RenderAnalyticsPage();
    }

    private void UpdateAnalyticsBlockWindowButtons()
    {
        if (BlockWin5hBtn is null) return;
        var activeBg = (Brush)Application.Current.Resources["AccentPrimary"];
        var mutedFg = (Brush)Application.Current.Resources["TextMuted"];
        var weeklyOnly = IsWeeklyOnly(Current);
        BlockWin5hBtn.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
        if (weeklyOnly && analyticsBlockMinutes != 10080) analyticsBlockMinutes = 10080;
        foreach (var btn in new[] { BlockWin5hBtn, BlockWinWeekBtn })
        {
            var selected = Equals(btn.Tag, analyticsBlockMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture));
            btn.Background = selected ? activeBg : Brushes.Transparent;
            btn.Foreground = selected ? Brushes.White : mutedFg;
        }
    }

    private void SelectUsageRankingMode(object sender, RoutedEventArgs e)
    {
        var mode = (string)((Button)sender).Tag;
        if (mode == analyticsRankMode) return;
        analyticsRankMode = mode;
        UpdateUsageRankingModeButtons();
        RenderUsageRanking();
    }

    private void UpdateUsageRankingModeButtons()
    {
        if (RankModeTreeBtn is null) return;
        var activeBg = (Brush)Application.Current.Resources["AccentPrimary"];
        var mutedFg = (Brush)Application.Current.Resources["TextMuted"];
        foreach (var btn in new[] { RankModeTreeBtn, RankModeChatsBtn, RankModePromptsBtn })
        {
            var selected = Equals(btn.Tag, analyticsRankMode);
            btn.Background = selected ? activeBg : Brushes.Transparent;
            btn.Foreground = selected ? Brushes.White : mutedFg;
        }
    }

    private void UpdateMetricButtons()
    {
        var activeBg = (Brush)Application.Current.Resources["AccentPrimary"];
        var mutedFg = (Brush)Application.Current.Resources["TextMuted"];
        foreach (var btn in new[] { MetricDrop5hBtn, MetricDropWeekBtn })
        {
            var selected = Equals(btn.Tag, activeComparisonMetric);
            btn.Background = selected ? activeBg : Brushes.Transparent;
            btn.Foreground = selected ? Brushes.White : mutedFg;
        }
    }

    private async void Refresh(object sender, RoutedEventArgs e)
    {
        var targets = activePage == "overview" ? providers.Values.ToArray() : [Current];
        await Task.WhenAll(targets.Select(RefreshProviderAsync));
    }

    private async Task RefreshProviderAsync(ProviderState state)
    {
        if (!state.Recording || state.Active is not { } process)
        {
            if (!state.Busy) await CollectAsync(state, watch: false);
            return;
        }
        if (state.ManualRefreshPending || state.Stopping) return;
        state.ManualRefreshPending = true;
        UpdateButtons();
        SetProviderStatus(state, "Actualizando…", MutedDot);
        try
        {
            await process.StandardInput.WriteLineAsync("sample");
            await process.StandardInput.FlushAsync();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            state.ManualRefreshPending = false;
            UpdateButtons();
            SetProviderStatus(state, "Error al refrescar", Amber);
        }
    }

    private async void ToggleRecording(object sender, RoutedEventArgs e)
    {
        var targets = activePage == "overview" ? providers.Values.ToArray() : [Current];
        var anyRecording = targets.Any(s => s.Recording && s.Active is not null);
        if (anyRecording)
        {
            foreach (var state in targets.Where(s => s.Recording && s.Active is not null))
            {
                state.Stopping = true;
                SetProviderStatus(state, "Pausando…", Amber);
            }
            UpdateButtons();
            await Task.WhenAll(targets.Where(s => s.Active is not null).Select(s => StopSafeAsync(s.Active!)));
            return;
        }
        await Task.WhenAll(targets.Where(s => !s.Busy).Select(s => CollectAsync(s, watch: true)));
    }

    private async Task CollectAsync(ProviderState state, bool watch)
    {
        if (closing || state.Active is not null) return;
        state.Busy = true;
        state.Recording = watch;
        state.Stopping = false;
        state.LatestSucceeded = false;
        UpdateButtons();
        var providerName = state.Kind == ProviderKind.Codex ? "Codex" : "Antigravity";
        SetProviderStatus(state, watch ? "Conectando…" : "Consultando…", MutedDot);
        try
        {
            state.Collector ??= new Collector(state.Kind);
            using var process = await state.Collector.StartAsync(watch);
            state.Active = process;
            UpdateButtons();
            if (closing) await Collector.StopAsync(process);
            var errorTask = process.StandardError.ReadToEndAsync();
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (await Collector.DecodeAsync(line) is not { } root) continue;
                if (QuotaSample.From(root, watch, state.Kind) is { } sample)
                {
                    state.LatestSucceeded = true;
                    state.ManualRefreshPending = false;
                    state.LatestSample = sample;
                    if (root.Get("analytics").ValueKind == JsonValueKind.Object)
                        state.CurrentAnalytics = root.Get("analytics");
                    AddSample(state, sample);
                    UpdateSidebarSummary(state, sample);
                    RenderOverviewProvider(state, sample);
                    UpdateSourcesView(state, sample);
                    if (state.Kind == activeProvider)
                    {
                        UpdateButtons();
                        Display(state, sample);
                    }
                    else
                    {
                        UpdateButtons();
                        RefreshTopStatus();
                    }
                    if (!state.Stopping)
                        SetProviderStatus(state, watch ? "En vivo" : "Actualizado", Online);
                }
                else if (root.Text("type") == "collection-error" && !state.Stopping)
                {
                    state.LatestSucceeded = false;
                    state.ManualRefreshPending = false;
                    UpdateButtons();
                    SetProviderStatus(state, "Reintentando…", Amber);
                }
            }
            await process.WaitForExitAsync();
            var errors = await errorTask;
            if (state.Stopping) SetProviderStatus(state, "En pausa", MutedDot);
            else if (watch && !closing) SetProviderStatus(state, "Detenido", Amber);
            else if (!state.LatestSucceeded) SetProviderStatus(state, FriendlyError(state.Kind, errors), Amber);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            SetProviderStatus(state, error is Win32Exception ? "Node.js 24 requerido" : $"Error en {providerName}", Amber);
        }
        finally
        {
            state.Active = null;
            state.PendingSession = null;
            state.SessionSelectionId = null;
            state.Busy = false;
            state.Recording = false;
            state.ManualRefreshPending = false;
            state.Stopping = false;
            UpdateButtons();
            CheckCloseComplete();
        }
    }

    private void UpdateSidebarSummary(ProviderState state, QuotaSample sample)
    {
        if (state.Kind == ProviderKind.Codex)
        {
            var left5h = sample.Left(300);
            var leftWeek = sample.Left(10080);
            state.SubLabel = left5h.HasValue ? $"{Percent(left5h)} · 5 h disp."
                : leftWeek.HasValue ? $"{Percent(leftWeek)} · sem. disp."
                : "Conectado";
            CodexSubLabel.Text = state.SubLabel;
        }
        else
        {
            var left5h = sample.Left(300, "gemini");
            var reqs = sample.Root.Get("tokenRecords").Get("sameAccount").Count("observedRequests");
            state.SubLabel = left5h.HasValue ? $"{Percent(left5h)} · 5 h disp." : $"{Number(reqs)} pasos (24 h)";
            AntigravitySubLabel.Text = state.SubLabel;
        }
    }

    private static string FriendlyError(ProviderKind kind, string errors)
    {
        if (kind == ProviderKind.Antigravity) return "Sin acceso a ~/.gemini/antigravity";
        if (errors.Contains("cuenta ChatGPT", StringComparison.Ordinal)) return "Iniciá sesión en Codex";
        if (errors.Contains("iniciar Codex", StringComparison.Ordinal)) return "Codex no encontrado";
        return "Error de conexión";
    }

    private async void CloseDashboard(object? sender, CancelEventArgs e)
    {
        if (benchmarkSuiteRunning)
        {
            e.Cancel = true;
            SelectPage("benchmarks");
            StopBenchmarkSuite(sender ?? this, new RoutedEventArgs());
            return;
        }
        var running = providers.Values.Where(p => p.Busy || p.Active is not null).ToList();
        if (closeReady || running.Count == 0) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        UpdateButtons();
        var stopTasks = running.Where(p => p.Active is not null).Select(p => StopSafeAsync(p.Active!)).ToList();
        if (stopTasks.Count > 0) await Task.WhenAll(stopTasks);
        CheckCloseComplete();
    }

    private static async Task StopSafeAsync(Process process)
    {
        try { await Collector.StopAsync(process); }
        catch (InvalidOperationException) { }
    }

    private void CheckCloseComplete()
    {
        if (closing && !closeReady && providers.Values.All(p => !p.Busy && p.Active is null))
        {
            closeReady = true;
            Close();
        }
    }

    private void UpdateButtons()
    {
        var state = Current;
        ProjectPicker.IsEnabled = SessionPicker.IsEnabled = state.Recording && state.Active is not null && !state.Stopping && !closing;
        if (activePage == "overview")
        {
            var all = providers.Values.ToArray();
            var anyStopping = all.Any(s => s.Stopping);
            var anyRecording = all.Any(s => s.Recording);
            var canRefresh = all.Any(s => !s.Stopping && !s.ManualRefreshPending && (!s.Busy || (s.Recording && s.Active is not null)));
            var canToggle = all.Any(s => !s.Stopping && (!s.Busy || (s.Recording && s.Active is not null)));
            RefreshButton.IsEnabled = !closing && canRefresh;
            RecordButton.IsEnabled = !closing && canToggle;
            RecordButton.Content = anyStopping ? "Pausando…" : anyRecording ? "Pausar" : "Reanudar";
        }
        else
        {
            RefreshButton.IsEnabled = !closing && !state.Stopping && !state.ManualRefreshPending && (!state.Busy || (state.Recording && state.Active is not null));
            RecordButton.IsEnabled = !closing && !state.Stopping && (!state.Busy || (state.Recording && state.Active is not null));
            RecordButton.Content = state.Stopping ? "Pausando…" : state.Recording ? "Pausar" : "Reanudar";
        }
    }

    private void SetProviderStatus(ProviderState state, string message, Brush color)
    {
        state.StatusMessage = message;
        state.StatusColor = color;
        if (state.Kind == ProviderKind.Codex)
        {
            CodexStatusDot.Fill = color;
            if (OvCodexDot is not null) OvCodexDot.Fill = color;
            if (OvCodexMeta is not null)
                OvCodexMeta.Text = state.LatestSample is { } cs ? $"{message} · {ClockTime(cs.At)}" : message;
        }
        else
        {
            AntigravityStatusDot.Fill = color;
            if (OvAgDot is not null) OvAgDot.Fill = color;
            if (OvAgMeta is not null)
                OvAgMeta.Text = state.LatestSample is { } ags ? $"{message} · {ClockTime(ags.At)}" : message;
        }
        RefreshTopStatus();
    }

    private void RefreshTopStatus()
    {
        if (activePage == "overview")
        {
            var c = providers[ProviderKind.Codex];
            var a = providers[ProviderKind.Antigravity];
            var bothLive = c.StatusColor == Online && a.StatusColor == Online;
            var anyLive = c.StatusColor == Online || a.StatusColor == Online;
            var dot = bothLive || anyLive ? Online : (c.StatusColor == Amber || a.StatusColor == Amber ? Amber : MutedDot);
            var msg = bothLive ? "Codex y Antigravity en vivo"
                : c.StatusColor == Online ? $"Codex en vivo · Antigravity: {a.StatusMessage}"
                : a.StatusColor == Online ? $"Antigravity en vivo · Codex: {c.StatusMessage}"
                : $"Codex: {c.StatusMessage} · Antigravity: {a.StatusMessage}";
            SetStatusDisplay(msg, dot);
            var latestAt = new[] { c.LatestSample?.At, a.LatestSample?.At }.Where(t => t.HasValue).Max();
            ProviderDetail.Text = latestAt.HasValue ? $"· {ClockTime(latestAt.Value)}" : "";
            ProviderDetail.ToolTip = latestAt.HasValue ? $"Última lectura {LocalTime(latestAt.Value)}" : null;
        }
        else
        {
            var state = Current;
            SetStatusDisplay(state.StatusMessage, state.StatusColor);
            if (state.LatestSample is { } sample)
            {
                var planLabel = FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, state.Kind);
                ProviderDetail.Text = $"· {planLabel} · {ClockTime(sample.At)}";
                ProviderDetail.ToolTip = $"{planLabel} · Última lectura {LocalTime(sample.At)}";
            }
            else
            {
                ProviderDetail.Text = "";
                ProviderDetail.ToolTip = null;
            }
        }
    }

    private void SetStatusDisplay(string message, Brush color)
    {
        Status.Text = message;
        Status.ToolTip = message.Contains("en vivo", StringComparison.OrdinalIgnoreCase)
            ? $"Consulta automática cada {Collector.IntervalSeconds} s" : null;
        StatusDot.Fill = color;
    }

    private void RenderOverviewProvider(ProviderState state, QuotaSample sample)
    {
        if (OvCodexShortQuota is null) return;
        var weeklyOnly = sample.IsWeeklyOnly;
        var profiles = state.CurrentAnalytics.Rows("promptQuota").ToArray();

        if (state.Kind == ProviderKind.Codex)
        {
            OvCodexDot.Fill = state.StatusColor;
            OvCodexPlanText.Text = FormatPlanLabel(sample.Quota.Text("plan"), weeklyOnly, ProviderKind.Codex);
            OvCodexMeta.Text = $"{state.StatusMessage} · {ClockTime(sample.At)}";
            OvCodexShortCard.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
            OvCodexQuotaGrid.Columns = weeklyOnly ? 1 : 2;

            SetQuota(sample, 300, null, OvCodexShortQuota, OvCodexShortBar, OvCodexShortReset, "AccentPrimary");
            SetQuota(sample, 10080, null, OvCodexWeekQuota, OvCodexWeekBar, OvCodexWeekReset, "AccentSecondary");
            SetAutonomyEstimate(profiles, "codex", 300, sample, OvCodexShortAutonomy);
            SetAutonomyEstimate(profiles, "codex", 10080, sample, OvCodexWeekAutonomy);
        }
        else
        {
            OvAgDot.Fill = state.StatusColor;
            OvAgPlanText.Text = weeklyOnly ? "Solo semanal" : "Gemini & Claude/GPT";
            OvAgMeta.Text = $"{state.StatusMessage} · {ClockTime(sample.At)}";
            OvAgGemShortCard.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
            OvAgAltShortCard.Visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
            OvAgQuotaGrid.Columns = weeklyOnly ? 2 : 4;

            SetQuota(sample, 300, "gemini", OvAgGemShortQuota, OvAgGemShortBar, OvAgGemShortReset, "AccentPrimary");
            SetQuota(sample, 10080, "gemini", OvAgGemWeekQuota, OvAgGemWeekBar, OvAgGemWeekReset, "AccentSecondary");
            SetQuota(sample, 300, "claude_gpt", OvAgAltShortQuota, OvAgAltShortBar, OvAgAltShortReset, "AccentPurple");
            SetQuota(sample, 10080, "claude_gpt", OvAgAltWeekQuota, OvAgAltWeekBar, OvAgAltWeekReset, "AccentAmber");
            SetAutonomyEstimate(profiles, "gemini", 300, sample, OvAgGemShortAutonomy);
            SetAutonomyEstimate(profiles, "gemini", 10080, sample, OvAgGemWeekAutonomy);
            SetAutonomyEstimate(profiles, "claude_gpt", 300, sample, OvAgAltShortAutonomy);
            SetAutonomyEstimate(profiles, "claude_gpt", 10080, sample, OvAgAltWeekAutonomy);
        }

        if (state.Kind == overviewChartProvider)
            UpdateOverviewChartButtons();
    }

    private void Display(ProviderState state, QuotaSample sample)
    {
        SyncWindowMode(state);
        RefreshTopStatus();
        RenderOverviewProvider(state, sample);
        UpdateSourcesView(state, sample);
        if (ActivityPanel.IsVisible && ActivityAggregateView.IsVisible)
        {
            RenderCostAnalytics();
            RenderAnalyticsPage();
        }
        if (IsVersusVisible) RenderVersus();
        DisplayInteractions(state, sample.Root);
    }

    private static void SetAutonomyEstimate(JsonElement[] profiles, string pool, int minutes, QuotaSample sample, TextBlock text)
    {
        var profile = profiles.FirstOrDefault(row => row.Text("pool") == pool && row.Count("minutes") == minutes);
        var count = profile.Count("count") ?? 0;
        var left = sample.Left(minutes, pool == "codex" ? null : pool);
        var low = profile.Number("low");
        var high = profile.Number("high");
        text.Visibility = left.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (!left.HasValue || count < 8 || high is not > 0)
        {
            text.Text = count < 8 ? "Estimación sin muestra suficiente" : "Sin baja medible aún";
            text.ToolTip = $"{Number(count)} prompts aislados con dos lecturas. Mínimo 8 para estimar; los 0 % observados pueden ocultar bajas por redondeo.";
            return;
        }
        var validation = profile.Get("validation");
        var checkedCount = validation.Count("checked") ?? 0;
        var within = validation.Count("inside") ?? 0;
        var validationText = checkedCount > 0
            ? $" En la verificación histórica, el rango de baja por prompt abarcó {Number(within)} de {Number(checkedCount)} casos posteriores."
            : " Todavía no hay casos posteriores suficientes para verificar el rango.";
        var fewer = (long)Math.Floor(left.Value / high.Value);
        if (low is not > 0)
        {
            text.Text = $"≥ {Number(fewer)} prompts restantes";
            text.ToolTip = $"Cota conservadora (p75: {Percent(high)} / prompt en {Number(count)} prompts aislados). Al menos el 25 % de tus prompts marcó 0 % por redondeo del proveedor, por lo que no se fija tope superior." + validationText;
            return;
        }
        var more = (long)Math.Floor(left.Value / low.Value);
        text.Text = fewer == more ? $"≈ {Number(fewer)} prompts restantes" : $"≈ {Number(fewer)}–{Number(more)} prompts restantes";
        text.ToolTip = $"Baja típica por prompt: {Percent(profile.Number("typical"))}. Rango basado en el 50 % central de {Number(count)} prompts aislados con lecturas comparables (últimos 30 días). Si aplican ambas ventanas, rige la que se agote primero." + validationText;
    }

    private void UpdateSourcesView(ProviderState state, QuotaSample sample)
    {
        var isCodex = state.Kind == ProviderKind.Codex;
        var coverage = sample.Root.Get("historyCoverage");
        var read = coverage.Count("scannedFiles");
        var discovered = coverage.Count("discoveredFiles");
        var tokenRecords = sample.Root.Get("tokenRecords");
        var requestCount = tokenRecords.Get("sameAccount").Count("observedRequests");
        var unverified = tokenRecords.Get("unverifiedAccount").Count("observedRequests");

        var catalog = state.CurrentAnalytics.Get("catalog");
        if (catalog.ValueKind == JsonValueKind.Object)
        {
            var syncedAt = catalog.Date("syncedAt");
            var extCount = catalog.Count("externalModels") ?? 0;
            PricingSourceDetail.Text = $"Tarifas base fechadas ({catalog.Text("builtInVersion") ?? "2026-11-24"}) para OpenAI, Google Gemini y Anthropic, con tramos de contexto (>272 k / >200 k).\n"
                + (syncedAt.HasValue
                    ? $"Última sincronización pública: {LocalTime(syncedAt.Value)} ({Number(extCount)} modelos en caché, se renueva cada 24 h)."
                    : "Sincronización automática cada 24 h activa en segundo plano.");
        }

        if (isCodex)
        {
            var planLabel = FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, ProviderKind.Codex);
            CodexSourceDetail.Text = $"Plan detectado: {planLabel} · Última lectura {LocalTime(sample.At)} ({Number(sample.Quota.Count("readMs"))} ms).\n"
                + $"Rollouts: {Number(read)}/{Number(discovered)} archivos · {Number(requestCount)} pasos (24 h)"
                + (unverified > 0 ? $" · {Number(unverified)} excluidos sin cuenta verificable." : ".");
        }
        else
        {
            AgSourceDetail.Text = (sample.Quota.Text("source") == "agy-cli"
                    ? $"agy /usage: {LocalTime(sample.At)} ({Number(sample.Quota.Count("readMs"))} ms · 0 tokens).\n"
                    : "Esperando lectura de agy /usage.\n")
                + $"SQLite: {Number(read)}/{Number(discovered)} chats · {Number(requestCount)} pasos en las últimas 24 h.";
        }
    }

    private void RenderCostAnalytics()
    {
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        if (period.ValueKind != JsonValueKind.Object)
        {
            ApiCostValue.Text = QuotaRateValue.Text = CacheSavingsValue.Text = PaceValue.Text = "—";
            CostBarChart.Children.Clear();
            CostBarEmpty.Visibility = Visibility.Visible;
            return;
        }

        var apiCost = period.Get("apiCost");
        var usd = apiCost.Number("usd");
        ApiCostValue.Text = Money(usd);
        ApiCostSub.Text = usd.HasValue
            ? $"{Number(apiCost.Count("pricedRequests"))} de {Number(apiCost.Count("totalRequests"))} llamadas tarifadas"
            : "Sin prompts tarifados";

        // Empirical calibration for user's actual plan (falls back to avg/active day until isolated drops are measured)
        var qa = period.Get("quotaAverages");
        var p30Qa = Current.CurrentAnalytics.Get("periods").Get("30d").Get("quotaAverages");
        var usdPer1Pct5h = qa.Number("usdPer1Pct5h") ?? p30Qa.Number("usdPer1Pct5h");
        var calCount5h = qa.Number("usdPer1Pct5h").HasValue ? (qa.Count("calibrated5hTurns") ?? 0) : (p30Qa.Count("calibrated5hTurns") ?? 0);
        var usdPer1PctW = qa.Number("usdPer1PctWeek") ?? p30Qa.Number("usdPer1PctWeek");
        var calCountW = qa.Number("usdPer1PctWeek").HasValue ? (qa.Count("calibratedWeekTurns") ?? 0) : (p30Qa.Count("calibratedWeekTurns") ?? 0);
        var avgDay = qa.Number("avgUsdPerActiveDay");
        var activeDays = qa.Count("activeDays") ?? 0;

        if (usdPer1Pct5h.HasValue && !IsWeeklyOnly(Current))
        {
            QuotaRateTitle.Text = "1 % de cuota 5 h (tu plan)";
            QuotaRateValue.Text = Money(usdPer1Pct5h);
            QuotaRateSub.Text = $"Medido en {Number(calCount5h)} prompts aislados"
                + (avgDay.HasValue ? $" · {Money(avgDay)}/día" : "");
            QuotaRateCard.ToolTip = $"Calibración empírica de tu plan actual (sin asumir multiplicadores):\n"
                + $"• 1 % de cuota 5 h ≈ {Money(usdPer1Pct5h)} equiv. API ({Number(calCount5h)} prompts aislados)"
                + (usdPer1PctW.HasValue ? $"\n• 1 % de cuota semanal ≈ {Money(usdPer1PctW)} equiv. API" : "")
                + (avgDay.HasValue ? $"\n• Promedio diario ({activeDays} días activos): {Money(avgDay)}" : "");
        }
        else if (usdPer1PctW.HasValue)
        {
            QuotaRateTitle.Text = "1 % de cuota semanal (tu plan)";
            QuotaRateValue.Text = Money(usdPer1PctW);
            QuotaRateSub.Text = $"Medido en {Number(calCountW)} prompts aislados"
                + (avgDay.HasValue ? $" · {Money(avgDay)}/día" : "");
            QuotaRateCard.ToolTip = $"Calibración empírica de tu plan actual (sin asumir multiplicadores):\n"
                + $"• 1 % de cuota semanal ≈ {Money(usdPer1PctW)} equiv. API ({Number(calCountW)} prompts aislados)"
                + (avgDay.HasValue ? $"\n• Promedio diario ({activeDays} días activos): {Money(avgDay)}" : "");
        }
        else
        {
            QuotaRateTitle.Text = "Promedio por día activo";
            QuotaRateValue.Text = Money(avgDay);
            QuotaRateSub.Text = activeDays > 0
                ? $"{Number(activeDays)} {(activeDays == 1 ? "día" : "días")} con uso · calibrando $/1 %"
                : "Sin días con uso en este período";
            QuotaRateCard.ToolTip = "Cuando haya prompts aislados con baja de cuota medida, esta tarjeta mostrará el costo API empírico por cada 1 % de tu plan actual.";
        }

        var saved = apiCost.Number("cacheSavingsUsd");
        var hitRate = apiCost.Number("cacheHitRatePct");
        CacheSavingsValue.Text = Money(saved);
        CacheHitRateLabel.Text = hitRate.HasValue ? $"{hitRate.Value.ToString("0.#", Locale)} % hit" : "—";
        CacheHitBar.Value = hitRate ?? 0;

        var prompts = period.Count("observedTurns") ?? 0;
        var steps = period.Count("observedRequests") ?? 0;
        var avgPrompt = period.Number("avgCostPerTurnUsd");
        var avgSteps = period.Get("quotaAverages").Number("avgStepsPerTurn");
        PaceValue.Text = avgPrompt.HasValue ? $"{Money(avgPrompt)} / prompt" : $"{Number(prompts)} prompts";
        PaceSub.Text = $"{Number(prompts)} prompts · {avgSteps?.ToString("0.#", Locale) ?? "—"} pasos/prompt ({Number(steps)} pasos)";

        // Daily spend chart: show clean daily bars for 7d/30d; in 24h show 7d daily trend so it's always useful and never noisy
        var trendPeriodKey = activePeriod == "24h" ? "7d" : activePeriod;
        var trendPeriod = Current.CurrentAnalytics.Get("periods").Get(trendPeriodKey);
        CostChartTitle.Text = trendPeriodKey == "30d" ? "Tendencia diaria de gasto (30 días)" : "Tendencia diaria de gasto (7 días)";
        CostChartSub.Text = $"Total: {Money(trendPeriod.Get("apiCost").Number("usd"))}";

        if (CostBarChart.IsVisible && trendPeriod.ValueKind == JsonValueKind.Object)
            ChartRenderer.DrawCostBarChart(CostBarChart, CostBarEmpty, trendPeriod);
    }

    private void RenderUsageRanking()
    {
        if (UsageRankingGrid is null) return;
        UpdateAnalyticsBlockWindowButtons();
        UpdateUsageRankingModeButtons();
        var weeklyOnly = IsWeeklyOnly(Current);
        var minutes = weeklyOnly ? 10080 : analyticsBlockMinutes;
        var winLabel = minutes == 10080 ? "semanal" : "de 5 horas";
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        var projectFilter = SelectedProjectFilter();

        if (analyticsRankMode == "tree")
        {
            UsageRankingTitle.Text = projectFilter is not null
                ? $"Explorador de consumo · {projectFilter}"
                : "Explorador de consumo";
            UsageRankingHint.Text = weeklyOnly
                ? "Elegí una semana arriba para explorar sus proyectos, chats y prompts (hacé clic en «Abrir chat →» para entrar al detalle completo)."
                : "Elegí una semana arriba, seleccioná un bloque de 5 h a la izquierda y explorá sus chats y prompts a la derecha (sin scroll interno, todo paginado).";
            UsageRankingTableWrap.Visibility = Visibility.Collapsed;
            UsageHierarchyContainer.Visibility = Visibility.Visible;
            var weeks = period.ValueKind == JsonValueKind.Object ? period.Rows("quotaHierarchy") : [];
            var sel = hierarchySelections[activeProvider];
            HierarchyRenderer.Render(UsageHierarchyPanel, UsageHierarchyEmpty, weeks, sel,
                showPoolBadge: activeProvider == ProviderKind.Antigravity,
                onSelectionChanged: RenderUsageRanking,
                weeklyOnly: weeklyOnly,
                projectFilter: projectFilter,
                onOpenChat: OpenChatFromExplorer);
            return;
        }

        UsageHierarchyContainer.Visibility = Visibility.Collapsed;
        var summary = period.Rows("quotaRankings").FirstOrDefault(row => row.Count("minutes") == minutes);
        var allRows = summary.Rows(analyticsRankMode).ToArray();
        if (projectFilter is not null)
        {
            var allowedChatTitles = Current.AvailableSessions
                .Where(s => s.ProjectReference == ((ProjectPicker.SelectedItem as ProjectOption)?.Reference ?? "*"))
                .Select(s => s.Label)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            allRows = allRows.Where(row =>
                string.Equals(row.Text("project"), projectFilter, StringComparison.OrdinalIgnoreCase)
                || (analyticsRankMode == "chats" && allowedChatTitles.Contains(row.Text("title") ?? ""))).ToArray();
        }

        var isChats = analyticsRankMode == "chats";
        UsageRankingTitle.Text = (isChats ? $"Consumo por chat ({winLabel})" : $"Prompts de mayor baja ({winLabel})")
            + (projectFilter is not null ? $" · {projectFilter}" : "");
        UsageRankingTitleCol.Header = isChats ? "Chat" : "Prompt";
        UsageRankingDrop.Header = isChats ? "Máx. en 1 bloque" : "Bajó";
        UsageRankingDetailCol.Header = isChats ? "Bloques activos" : "Modelo";
        UsageRankingDate.Header = isChats ? "Último envío" : "Enviado";
        UsageRankingDate.Visibility = Visibility.Visible;
        UsageRankingTableWrap.Visibility = allRows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UsageRankingHint.Text = allRows.Length == 0
            ? $"Todavía no hay bajas medibles en la ventana {winLabel} para este filtro."
            : isChats
                ? "Ordenado por el pico máximo consumido dentro de un único bloque real (siempre 0–100 %, sin sumar reinicios)."
                : "Prompts individuales con mayor baja aislada observada en este período.";

        var totalPages = Math.Max(1, (int)Math.Ceiling(allRows.Length / (double)RankingRowsPerPage));
        Current.RankingPage = Math.Clamp(Current.RankingPage, 0, totalPages - 1);
        var pagedRows = allRows.Skip(Current.RankingPage * RankingRowsPerPage).Take(RankingRowsPerPage).ToArray();

        UsageRankingGrid.ItemsSource = pagedRows.Select(row =>
        {
            string detail;
            if (isChats)
            {
                var blks = row.Count("blocks") ?? 1;
                var avgBlk = row.Number("avgBlockDrop");
                var prm = row.Count("prompts") ?? 0;
                detail = blks > 1
                    ? $"{blks} bloques · prom. {Percent(avgBlk)} ({Number(prm)} pr.)"
                    : $"1 bloque · {Number(prm)} {(prm == 1 ? "prompt" : "prompts")}";
            }
            else
            {
                detail = row.Text("model") ?? "—";
            }
            return new
            {
                Time = row.Date("at") is { } at ? LocalTime(at) : "—",
                Title = isChats ? (row.Text("title") ?? "—") : CleanPromptPreview(row.Text("title")),
                Pool = SessionQuotaPool(row),
                Drop = Percent(row.Number("drop")),
                Detail = detail,
            };
        }).ToArray();

        UsageRankingPager.Children.Clear();
        UsageRankingPagerBar.Visibility = totalPages > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (totalPages > 1)
        {
            var surfaceAlt = (Brush)Application.Current.Resources["BgSurfaceAlt"];
            var border = (Brush)Application.Current.Resources["BorderSubtle"];
            var primary = (Brush)Application.Current.Resources["TextPrimary"];
            var muted = (Brush)Application.Current.Resources["TextMuted"];
            UsageRankingPager.Children.Add(HierarchyRenderer.BuildPager(Current.RankingPage, totalPages,
                () => { Current.RankingPage--; RenderUsageRanking(); },
                () => { Current.RankingPage++; RenderUsageRanking(); },
                surfaceAlt, border, primary, muted));
            var startIdx = Current.RankingPage * RankingRowsPerPage + 1;
            var endIdx = Math.Min(allRows.Length, startIdx + pagedRows.Length - 1);
            UsageRankingPageInfo.Text = $"Mostrando {startIdx}–{endIdx} de {Number(allRows.Length)}";
        }
    }

    private IEnumerable<JsonElement> GetScopedQuotaBlocks(JsonElement period, int minutes, string? projectFilter)
    {
        if (string.IsNullOrEmpty(projectFilter))
        {
            return period.Rows("quotaBlocks")
                .FirstOrDefault(row => row.Count("minutes") == minutes)
                .Rows("blocks");
        }

        // Project-scoped bars derived directly from real quotaHierarchy blocks containing this project
        var list = new List<object>();
        foreach (var wk in period.Rows("quotaHierarchy"))
        {
            if (minutes == 10080)
            {
                var projs = wk.Rows("blocks5h").SelectMany(b => b.Rows("projects"))
                    .Concat(wk.Rows("directProjects"))
                    .Where(p => string.Equals(p.Text("project") ?? "Sin proyecto", projectFilter, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (projs.Length == 0) continue;
                var drop = Math.Min(100, projs.Sum(p => p.Number("dropWeek") ?? 0));
                var prm = projs.Sum(p => p.Count("prompts") ?? 0);
                var chats = projs.SelectMany(p => p.Rows("chats"))
                    .GroupBy(c => c.Text("title") ?? "Chat")
                    .Select(g => new { title = g.Key, drop = Math.Round(g.Sum(x => x.Number("dropWeek") ?? 0), 2), prompts = g.Sum(x => x.Count("prompts") ?? 0) })
                    .OrderByDescending(c => c.drop).ToArray();
                list.Add(new
                {
                    pool = wk.Text("pool") ?? "codex",
                    minutes = 10080,
                    startsAt = wk.Text("startsAt"),
                    endsAt = wk.Text("endsAt"),
                    active = wk.Get("active").ValueKind == JsonValueKind.True,
                    usedPct = Math.Round(drop, 2),
                    attributedDropPp = Math.Round(drop, 2),
                    prompts = prm,
                    topChat = chats.FirstOrDefault()?.title,
                    chats,
                });
            }
            else
            {
                foreach (var b5 in wk.Rows("blocks5h"))
                {
                    var projs = b5.Rows("projects")
                        .Where(p => string.Equals(p.Text("project") ?? "Sin proyecto", projectFilter, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    if (projs.Length == 0) continue;
                    var drop = Math.Min(100, projs.Sum(p => p.Number("drop5h") ?? 0));
                    var prm = projs.Sum(p => p.Count("prompts") ?? 0);
                    var chats = projs.SelectMany(p => p.Rows("chats"))
                        .Select(c => new { title = c.Text("title") ?? "Chat", drop = Math.Round(c.Number("drop5h") ?? 0, 2), prompts = c.Count("prompts") ?? 0 })
                        .OrderByDescending(c => c.drop).ToArray();
                    list.Add(new
                    {
                        pool = b5.Text("pool") ?? "codex",
                        minutes = 300,
                        startsAt = b5.Text("startsAt"),
                        endsAt = b5.Text("endsAt"),
                        active = b5.Get("active").ValueKind == JsonValueKind.True,
                        usedPct = Math.Round(drop, 2),
                        attributedDropPp = Math.Round(drop, 2),
                        prompts = prm,
                        topChat = chats.FirstOrDefault()?.title,
                        chats,
                    });
                }
            }
        }
        list.Reverse();
        return JsonSerializer.SerializeToElement(list).EnumerateArray().ToArray();
    }

    private void RenderAnalyticsPage()
    {
        RenderUsageRanking();
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        if (period.ValueKind != JsonValueKind.Object)
        {
            Avg5hSessionValue.Text = AvgWeekSessionValue.Text = "—";
            Avg5hTurnSub.Text = AvgWeekTurnSub.Text = "";
            ModelEffortGrid.ItemsSource = null;
            QuotaBlocksChart.Children.Clear();
            QuotaBlocksEmpty.Visibility = Visibility.Visible;
            ModelComparisonChart.Children.Clear();
            ContextImpactChart.Children.Clear();
            EffortImpactChart.Children.Clear();
            return;
        }

        var projectFilter = SelectedProjectFilter();
        var qa = period.Get("quotaAverages");

        if (projectFilter is not null)
        {
            var weeks = period.Rows("quotaHierarchy").ToArray();
            var matching5h = weeks.SelectMany(w => w.Rows("blocks5h"))
                .Select(b => b.Rows("projects").Where(p => string.Equals(p.Text("project") ?? "Sin proyecto", projectFilter, StringComparison.OrdinalIgnoreCase)).ToArray())
                .Where(arr => arr.Length > 0).ToArray();
            var drops5h = matching5h.Select(arr => arr.Sum(p => p.Number("drop5h") ?? 0)).Where(d => d > 0).ToArray();
            var prm5h = matching5h.Sum(arr => arr.Sum(p => p.Count("prompts") ?? 0));

            Avg5hKpiTitle.Text = $"5 horas · «{projectFilter}» (promedio por bloque)";
            Avg5hSessionValue.Text = drops5h.Length > 0 ? Percent(drops5h.Average()) : "—";
            Avg5hTurnSub.Text = drops5h.Length > 0
                ? $"Pico: {Percent(drops5h.Max())} · {Number(prm5h)} prompts en {drops5h.Length} {(drops5h.Length == 1 ? "bloque" : "bloques")}"
                : "Sin bajas de 5 h medidas para este proyecto";

            var matchingWk = weeks
                .Select(w => w.Rows("blocks5h").SelectMany(b => b.Rows("projects")).Concat(w.Rows("directProjects"))
                    .Where(p => string.Equals(p.Text("project") ?? "Sin proyecto", projectFilter, StringComparison.OrdinalIgnoreCase)).ToArray())
                .Where(arr => arr.Length > 0).ToArray();
            var dropsWk = matchingWk.Select(arr => arr.Sum(p => p.Number("dropWeek") ?? 0)).Where(d => d > 0).ToArray();
            var prmWk = matchingWk.Sum(arr => arr.Sum(p => p.Count("prompts") ?? 0));

            AvgWeekKpiTitle.Text = $"Semanal · «{projectFilter}» (promedio por semana)";
            AvgWeekSessionValue.Text = dropsWk.Length > 0 ? Percent(dropsWk.Average()) : "—";
            AvgWeekTurnSub.Text = dropsWk.Length > 0
                ? $"Pico: {Percent(dropsWk.Max())} · {Number(prmWk)} prompts en {dropsWk.Length} {(dropsWk.Length == 1 ? "semana" : "semanas")}"
                : "Sin bajas semanales medidas para este proyecto";
        }
        else
        {
            Avg5hKpiTitle.Text = "5 horas · promedio por chat (en 1 bloque)";
            AvgWeekKpiTitle.Text = "Semanal · promedio por chat (en 1 bloque)";

            var avg5hChat = qa.Number("avg5hPerChatBlockPp") ?? qa.Number("avg5hPerSessionPp");
            var avg5hTurn = qa.Number("avg5hPerTurnPp");
            var m5hBlocks = qa.Count("measured5hChatBlocks") ?? qa.Count("measured5hSessions") ?? 0;
            var m5hTurns = qa.Count("measured5hTurns") ?? 0;
            Avg5hSessionValue.Text = avg5hChat.HasValue ? Percent(avg5hChat) : "—";
            Avg5hTurnSub.Text = m5hTurns > 0
                ? $"{Percent(avg5hTurn)} / prompt · {Number(m5hTurns)} prompts en {Number(m5hBlocks)} {(m5hBlocks == 1 ? "bloque de chat" : "bloques de chat")}"
                : "Dejá el monitor abierto para medir bajas";

            var avgWChat = qa.Number("avgWeekPerChatBlockPp") ?? qa.Number("avgWeekPerSessionPp");
            var avgWTurn = qa.Number("avgWeekPerTurnPp");
            var mWBlocks = qa.Count("measuredWeekChatBlocks") ?? qa.Count("measuredWeekSessions") ?? 0;
            var mWTurns = qa.Count("measuredWeekTurns") ?? 0;
            AvgWeekSessionValue.Text = avgWChat.HasValue ? Percent(avgWChat) : "—";
            AvgWeekTurnSub.Text = mWTurns > 0
                ? $"{Percent(avgWTurn)} / prompt · {Number(mWTurns)} prompts en {Number(mWBlocks)} {(mWBlocks == 1 ? "semana de chat" : "semanas de chat")}"
                : "Sin muestras semanales medidas";
        }

        var chatCount = qa.Count("sessionCount") ?? 0;
        var promptCount = period.Count("observedTurns") ?? 0;
        var rows = period.Rows("byModelEffort").ToList();
        var measuredTokens = period.Count("tokenSamples") ?? 0;
        var tokens = measuredTokens == 0 ? "Sin tokens medidos" : $"{ShortNumber(period.Count("tokensObserved"))} tokens";
        AnalyticsCoverage.Text = $"{tokens} · {Number(chatCount)} chats · {Number(promptCount)} prompts";
        AnalyticsCoverage.ToolTip = $"{Number(measuredTokens)} de {Number(period.Count("observedRequests"))} pasos con total de tokens";
        ModelEffortGrid.ItemsSource = FormatComparisonRows(rows);

        var activeMinutes = IsWeeklyOnly(Current) ? 10080 : analyticsBlockMinutes;
        QuotaBlocksChartTitle.Text = projectFilter is not null
            ? $"Consumo por bloque · {projectFilter}"
            : "Consumo histórico por bloque de cuota";
        var blockRows = GetScopedQuotaBlocks(period, activeMinutes, projectFilter);
        if (QuotaBlocksChart.IsVisible)
            ChartRenderer.DrawQuotaBlocksChart(QuotaBlocksChart, QuotaBlocksEmpty, QuotaBlocksSubtitle, blockRows, activeMinutes,
                block => SelectBlockFromChart(block, activeMinutes));
        if (ContextImpactChart.IsVisible)
            ChartRenderer.DrawContextImpactChart(ContextImpactChart, ContextImpactEmpty, ContextImpactInsight, period.Rows("contextBuckets"));
        if (EffortImpactChart.IsVisible)
            ChartRenderer.DrawEffortComparisonChart(EffortImpactChart, EffortImpactEmpty, EffortImpactInsight, period.Rows("byEffort"));
        if (ModelComparisonChart.IsVisible)
            ChartRenderer.DrawModelComparisonChart(ModelComparisonChart, ModelComparisonEmpty, rows, activeComparisonMetric);
    }

    private void SelectBlockFromChart(JsonElement clickedBlock, int minutes)
    {
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        if (period.ValueKind != JsonValueKind.Object) return;
        var weeks = period.Rows("quotaHierarchy").ToArray();
        var sel = hierarchySelections[activeProvider];
        var pool = clickedBlock.Text("pool");
        var endsAt = clickedBlock.Text("endsAt");

        if (minutes == 10080)
        {
            var targetKey = $"wk:{pool}:{endsAt}";
            if (weeks.Any(w => HierarchyRenderer.WeekKey(w) == targetKey))
            {
                sel.WeekKey = targetKey;
                sel.BlockKey = null;
                sel.ChatFilterKey = null;
            }
        }
        else
        {
            var targetBlockKey = $"b5:{pool}:{endsAt}";
            foreach (var wk in weeks)
            {
                if (wk.Rows("blocks5h").Any(b => HierarchyRenderer.BlockKey(b) == targetBlockKey))
                {
                    sel.WeekKey = HierarchyRenderer.WeekKey(wk);
                    sel.BlockKey = targetBlockKey;
                    sel.ChatFilterKey = null;
                    break;
                }
            }
        }

        analyticsRankMode = "tree";
        UpdateUsageRankingModeButtons();
        RenderUsageRanking();
    }

    private void RenderSessionComparison()
    {
        var hasChat = Current.PendingSession is null &&
            SessionPicker.SelectedItem is SessionOption session && session.Reference != "*" &&
            session.Reference == Current.CurrentInteractions.Text("selectedSession");
        var compRows = hasChat ? Current.CurrentInteractions.Rows("sessionModelComparison").ToList() : [];
        SessionComparisonCard.Visibility = compRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionComparisonEmpty.Visibility = hasChat && compRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionCompChartPanel.Visibility = compRows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (SessionCompHeader is not null)
            SessionCompHeader.Text = compRows.Count > 0
                ? $"Modelos usados en este chat ({compRows.Count} {(compRows.Count == 1 ? "configuración" : "configuraciones")})"
                : "Modelos usados en este chat";
        SessionCompGrid.ItemsSource = FormatComparisonRows(compRows);
        if (SessionCompChart.IsVisible)
            ChartRenderer.DrawModelComparisonChart(SessionCompChart, SessionCompEmpty, compRows,
                IsWeeklyOnly(Current) ? "dropWeek" : "drop5h");
    }

    private static List<object> FormatComparisonRows(IEnumerable<JsonElement> rows) =>
        rows.Select(r =>
        {
            var effRaw = r.Text("effort");
            var eff = effRaw == "unspecified" || string.IsNullOrEmpty(effRaw) ? "Sin especificar" : EffortLabel(effRaw);
            var d5 = r.Number("avg5hDropPp");
            var m5 = r.Count("measured5hTurns") ?? 0;
            var dw = r.Number("avgWeekDropPp");
            var mw = r.Count("measuredWeekTurns") ?? 0;
            var avgSteps = r.Number("avgStepsPerTurn");
            return (object)new
            {
                Model = r.Text("model") ?? "—",
                Effort = eff,
                Turns = Number(r.Count("turns")),
                AvgSteps = avgSteps.HasValue ? avgSteps.Value.ToString("0.#", Locale) : "—",
                Cache = Percent(r.Number("cacheHitRatePct")),
                Cost = Money(r.Number("usd")),
                AvgTurn = Money(r.Number("avgCostPerTurnUsd")),
                Drop5h = d5.HasValue ? $"{Percent(d5)} ({m5})" : "—",
                DropWeek = dw.HasValue ? $"{Percent(dw)} ({mw})" : "—",
            };
        }).ToList();

    private void DisplayInteractions(ProviderState state, JsonElement root)
    {
        var details = root.Get("interactionDetails");
        if (state.SessionSelectionId != details.Text("selectionId")) return;
        var actual = details.Text("selectedSession");
        state.PendingSession = null;
        state.CurrentInteractions = details;
        state.AvailableSessions = details.Rows("sessions").Select(session =>
        {
            var fallback = session.Date("startedAt") is { } started ? $"Chat · {LocalTime(started)}" : "Chat local";
            var title = session.Text("title");
            var label = !string.IsNullOrEmpty(title) ? title : fallback;
            return new SessionOption(session.Text("reference") ?? "", label, session.Date("updatedAt") ?? session.Date("startedAt"),
                session.Get("partial").ValueKind == JsonValueKind.True,
                session.Text("projectReference") ?? "", session.Text("projectSource"));
        }).OrderByDescending(session => session.UpdatedAt).ThenBy(session => session.Label, TextOrder).ToArray();

        var preferredProject = state.SelectedProject;
        var projects = new List<ProjectOption> { new("*", $"Todos los proyectos ({state.AvailableSessions.Length})", null) };
        foreach (var project in details.Rows("projects"))
        {
            if (project.Text("reference") is not { } key || project.Text("name") is not { } name) continue;
            var local = project.Get("local").ValueKind == JsonValueKind.True ? " · local" : "";
            projects.Add(new ProjectOption(key, $"{name}{local} ({state.AvailableSessions.Count(s => s.ProjectReference == key)})", name));
        }
        var ungrouped = state.AvailableSessions.Count(s => s.ProjectReference == "");
        var staleCatalog = details.Get("projectCatalogStale").ValueKind == JsonValueKind.True;
        ProjectPicker.ToolTip = staleCatalog
            ? details.Date("projectCatalogAt") is { } catalogAt
                ? $"Catálogo sin actualizar · última lectura {LocalTime(catalogAt)}"
                : "Esperando catálogo de proyectos de Codex"
            : null;
        if (ungrouped > 0)
            projects.Add(new ProjectOption("", staleCatalog ? $"Proyecto pendiente ({ungrouped})" : $"Sin proyecto ({ungrouped})", "Sin proyecto"));

        updatingSessionPicker = true;
        try
        {
            var previous = ProjectPicker.ItemsSource as ProjectOption[];
            if (previous is null || !previous.SequenceEqual(projects)) ProjectPicker.ItemsSource = projects.ToArray();
            var items = (ProjectOption[])ProjectPicker.ItemsSource;
            ProjectPicker.SelectedItem = items.FirstOrDefault(p => p.Reference == preferredProject) ?? items[0];
            UpdateSessionPicker(state, actual);
        }
        finally { updatingSessionPicker = false; }
        SyncActivityScopeVisibility();
        if (SessionPicker.SelectedItem is SessionOption session && session.Reference != "*" && session.Reference != actual &&
            state.Recording && state.Active is not null && !state.Stopping && !closing)
            _ = RequestSession(state, session);
        else if (IsSingleChatSelected())
            RenderInteractions();
        else if (ActivityPanel.IsVisible)
        {
            RenderCostAnalytics();
            RenderAnalyticsPage();
        }
    }

    private void UpdateSessionPicker(ProviderState state, string? actual)
    {
        var projItem = ProjectPicker.SelectedItem as ProjectOption;
        var project = projItem?.Reference ?? "*";
        state.SelectedProject = project;
        var scoped = project == "*" ? state.AvailableSessions :
            state.AvailableSessions.Where(s => s.ProjectReference == project).ToArray();
        var allLabel = project == "*"
            ? $"Todos los chats ({scoped.Length})"
            : $"Todos los chats de «{projItem?.RawName ?? "este proyecto"}» ({scoped.Length})";
        var options = new SessionOption[scoped.Length + 1];
        options[0] = new SessionOption("*", allLabel, null, false, project, null);
        Array.Copy(scoped, 0, options, 1, scoped.Length);

        var previous = SessionPicker.ItemsSource as SessionOption[];
        if (previous is null || !previous.SequenceEqual(options)) SessionPicker.ItemsSource = options;
        var visible = (SessionOption[])SessionPicker.ItemsSource;
        var preferred = state.SelectedChatFilter;
        SessionPicker.SelectedItem = visible.FirstOrDefault(s => s.Reference == preferred) ?? visible[0];
        state.SelectedChatFilter = (SessionPicker.SelectedItem as SessionOption)?.Reference ?? "*";
    }

    private async void SelectProject(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSessionPicker || SessionPicker is null) return;
        var state = Current;
        state.RankingPage = 0;
        var sel = hierarchySelections[activeProvider];
        sel.WeekKey = null;
        sel.BlockKey = null;
        sel.ChatFilterKey = null;
        sel.WeekPage = 0;
        sel.BlockPage = 0;
        sel.PromptPage = 0;

        updatingSessionPicker = true;
        try { UpdateSessionPicker(state, state.CurrentInteractions.Text("selectedSession")); }
        finally { updatingSessionPicker = false; }

        SyncActivityScopeVisibility();
        if (SessionPicker.SelectedItem is SessionOption session && session.Reference != "*" && NeedsSession(state, session))
            await RequestSession(state, session);
        else if (IsSingleChatSelected())
        {
            state.PendingSession = null;
            RenderInteractions();
        }
        else
        {
            state.PendingSession = null;
            RenderCostAnalytics();
            RenderAnalyticsPage();
            _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
        }
    }

    private async void SelectSession(object sender, SelectionChangedEventArgs e)
    {
        var state = Current;
        if (updatingSessionPicker || SessionPicker.SelectedItem is not SessionOption session) return;
        state.SelectedChatFilter = session.Reference;
        state.ChatBlocksPage = 0;
        state.PromptsPage = 0;
        state.PromptDetailOpen = false;
        SyncActivityScopeVisibility();
        if (session.Reference == "*")
        {
            state.PendingSession = null;
            SetChatStatus(null);
            RenderCostAnalytics();
            RenderAnalyticsPage();
            _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
            return;
        }
        if (NeedsSession(state, session))
            await RequestSession(state, session);
        else
            RenderInteractions();
    }

    private static bool NeedsSession(ProviderState state, SessionOption session) =>
        state.PendingSession is { } pending ? pending != session.Reference
            : state.CurrentInteractions.Text("selectedSession") != session.Reference;

    private async Task RequestSession(ProviderState state, SessionOption session)
    {
        if (!state.Recording || state.Stopping || state.Active is not { } process) return;
        var previousSelectionId = state.SessionSelectionId;
        var selectionId = (++sessionSelectionSequence).ToString(System.Globalization.CultureInfo.InvariantCulture);
        state.SessionSelectionId = selectionId;
        state.PendingSession = session.Reference;
        SetChatStatus("Cargando chat…");
        InteractionCoverage.Text = "";
        InteractionsGrid.ItemsSource = null;
        SessionQuotaCard.Visibility = Visibility.Collapsed;
        RenderSessionComparison();
        try
        {
            await process.StandardInput.WriteLineAsync($"session {session.Reference} {selectionId}");
            await process.StandardInput.FlushAsync();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            if (state.SessionSelectionId != selectionId) return;
            state.SessionSelectionId = previousSelectionId;
            state.PendingSession = null;
            RenderInteractions();
            SetChatStatus("No se pudo abrir el chat. Volvé a seleccionarlo.");
            SetProviderStatus(state, "Error al abrir chat", Amber);
        }
    }

    private void FilterInteractions(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingSessionPicker && InteractionsGrid is not null && Current.PendingSession is null)
        {
            Current.PromptsPage = 0;
            RenderInteractions();
        }
    }

    private void SearchInteractions(object sender, TextChangedEventArgs e)
    {
        if (InteractionsGrid is not null && Current.PendingSession is null)
        {
            Current.PromptsPage = 0;
            RenderInteractions(preserveScroll: false);
        }
    }

    private (string? Pool, int Minutes) SelectedQuotaBucket()
    {
        if (activeProvider == ProviderKind.Codex)
            return (null, WindowPicker.SelectedIndex == 1 ? 10080 : 300);
        return WindowPicker.SelectedIndex switch
        {
            1 => ("gemini", 10080),
            2 => ("claude_gpt", 300),
            3 => ("claude_gpt", 10080),
            _ => ("gemini", 300),
        };
    }

    private void RenderInteractions(bool preserveScroll = true)
    {
        var state = Current;
        if (SessionPicker.SelectedItem is not SessionOption session || session.Reference == "*" || session.Reference != state.CurrentInteractions.Text("selectedSession"))
        {
            InteractionsGrid.ItemsSource = null;
            if (SessionQuotaCard is null || ChatState is null) return;
            SessionQuotaCard.Visibility = Visibility.Collapsed;
            InteractionDetail.Visibility = Visibility.Collapsed;
            InteractionCoverage.Text = "";
            if (SessionPicker.SelectedItem is SessionOption { Reference: not "*" })
                SetChatStatus(state.CurrentInteractions.ValueKind == JsonValueKind.Undefined ? "Buscando chats…" : "Cargando chat…");
            else
                SetChatStatus(null);
            RenderSessionComparison();
            return;
        }
        SetChatStatus(state.CurrentInteractions.Get("projectCatalogStale").ValueKind == JsonValueKind.True
            ? "Catálogo de proyectos pendiente de actualizar." : null);
        SyncWindowMode(state);

        if (state.SelectedChatBlockSession != session.Reference)
        {
            state.SelectedChatBlockSession = session.Reference;
            state.SelectedChatBlock = null;
            state.ChatBlocksPage = 0;
            state.PromptsPage = 0;
            state.PromptDetailOpen = false;
        }

        var questions = InteractionFilter.SelectedIndex != 1;
        var allTurns = state.CurrentInteractions.Rows("turns").ToArray();
        var typedTurns = allTurns.Where(turn => (turn.Text("kind") == "question") == questions).ToArray();
        RenderSessionQuota(state, state.CurrentInteractions.Get("sessionQuotaHistory"), typedTurns);

        var activeBlock = state.SelectedChatBlock;
        var (pool, minutes) = activeBlock is not null
            ? (activeProvider == ProviderKind.Codex ? (string?)null : activeBlock.Pool, activeBlock.Minutes)
            : SelectedQuotaBucket();
        var query = SearchBox.Text?.Trim();
        var selected = (InteractionsGrid.SelectedItem as InteractionRow)?.Key;

        var filteredTurns = activeBlock is not null
            ? typedTurns.Where(t => TurnMatchesChatBlock(t, activeBlock, activeProvider))
            : typedTurns;

        var rawRows = filteredTurns.SelectMany(turn => SessionRows(turn, minutes, pool, questions));

        if (!string.IsNullOrEmpty(query))
        {
            rawRows = rawRows.Where(row =>
                row.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Model.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var allRows = OrderInteractions(rawRows);
        var totalPromptPages = Math.Max(1, (int)Math.Ceiling(allRows.Count / (double)ChatPromptsPerPage));
        state.PromptsPage = Math.Clamp(state.PromptsPage, 0, totalPromptPages - 1);
        var pageRows = allRows.Skip(state.PromptsPage * ChatPromptsPerPage).Take(ChatPromptsPerPage).ToList();

        suppressPromptSelection = true;
        try
        {
            InteractionsGrid.ItemsSource = pageRows;
            if (state.PromptDetailOpen && selected is not null && pageRows.Find(r => r.Key == selected) is { } match)
                InteractionsGrid.SelectedItem = match;
            else
            {
                InteractionsGrid.SelectedItem = null;
                if (state.PromptDetailOpen && selected is not null && !pageRows.Any(r => r.Key == selected))
                    state.PromptDetailOpen = false;
            }
        }
        finally { suppressPromptSelection = false; }

        UpdateSelectedInteractionDetail();
        ShowInteractionSort();

        // Update Top & Bottom Paginators (ZERO nested vertical scrollbar!)
        PromptsPagerTop.Children.Clear();
        PromptsPagerBottom.Children.Clear();
        if (totalPromptPages > 1)
        {
            var surfaceAlt = (Brush)Application.Current.Resources["BgSurfaceAlt"];
            var border = (Brush)Application.Current.Resources["BorderSubtle"];
            var primary = (Brush)Application.Current.Resources["TextPrimary"];
            var muted = (Brush)Application.Current.Resources["TextMuted"];
            PromptsPagerTop.Children.Add(HierarchyRenderer.BuildPager(state.PromptsPage, totalPromptPages,
                () => { state.PromptsPage--; state.PromptDetailOpen = false; RenderInteractions(preserveScroll: false); },
                () => { state.PromptsPage++; state.PromptDetailOpen = false; RenderInteractions(preserveScroll: false); },
                surfaceAlt, border, primary, muted));
            PromptsPagerBottom.Children.Add(HierarchyRenderer.BuildPager(state.PromptsPage, totalPromptPages,
                () => { state.PromptsPage--; state.PromptDetailOpen = false; RenderInteractions(preserveScroll: false); },
                () => { state.PromptsPage++; state.PromptDetailOpen = false; RenderInteractions(preserveScroll: false); },
                surfaceAlt, border, primary, muted));
        }

        var count = allRows.Count;
        var startIdx = count == 0 ? 0 : state.PromptsPage * ChatPromptsPerPage + 1;
        var endIdx = Math.Min(count, startIdx + pageRows.Count - 1);
        PromptsPageHint.Text = count > 0
            ? $"Mostrando {startIdx}–{endIdx} de {Number(count)} · Hacé clic en una fila para desplegar u ocultar su detalle."
            : "No hay prompts que coincidan con este filtro.";

        var chatCost = allRows.Where(r => r.CostUsd.HasValue).Sum(r => r.CostUsd!.Value);
        if (ChatPromptsHeading is not null)
            ChatPromptsHeading.Text = activeBlock is not null
                ? $"Prompts del bloque · {activeBlock.Label}"
                : "Todos los prompts de este chat";
        if (ClearBlockFilterBtn is not null)
            ClearBlockFilterBtn.Visibility = activeBlock is not null ? Visibility.Visible : Visibility.Collapsed;
        InteractionCoverage.Text = $"{Number(count)} {(questions ? count == 1 ? "prompt" : "prompts" : count == 1 ? "ejecución automática" : "ejecuciones automáticas")}"
            + (activeBlock is not null ? $" de {Number(typedTurns.Length)} en el chat" : "")
            + (session.Partial ? " · Parcial" : "");
        InteractionCoverage.ToolTip = chatCost > 0 ? $"Costo API de las filas visibles · {Money(chatCost)}" : null;
        RenderSessionComparison();
    }

    private void SetChatStatus(string? message)
    {
        ChatState.Text = message ?? "";
        ChatState.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool TurnMatchesChatBlock(JsonElement turn, ChatBlockSelection block, ProviderKind provider)
    {
        if (provider == ProviderKind.Antigravity && !string.IsNullOrEmpty(block.Pool))
        {
            var turnPools = turn.Rows("quota").Select(q => q.Text("pool")).Where(p => !string.IsNullOrEmpty(p)).Distinct().ToArray();
            if (turnPools.Length > 0 && !turnPools.Contains(block.Pool, StringComparer.OrdinalIgnoreCase))
                return false;
        }
        if (block.ResetsAt is { } targetReset)
        {
            var matchedReset = turn.Rows("quota").Any(q =>
                q.Count("minutes") == block.Minutes
                && (provider == ProviderKind.Codex || string.Equals(q.Text("pool"), block.Pool, StringComparison.OrdinalIgnoreCase))
                && q.Date("resetsAt") is { } qr
                && Math.Abs((qr - targetReset).TotalSeconds) <= 2.5);
            if (matchedReset) return true;
        }
        var tStart = turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("firstRequestAt");
        var tEnd = turn.Date("endedAt") ?? turn.Date("lastRequestAt") ?? tStart;
        if (!tStart.HasValue || !tEnd.HasValue) return false;
        return tEnd.Value >= block.Start && tStart.Value < block.End;
    }

    private void RenderSessionQuota(ProviderState state, JsonElement summary, JsonElement[] typedTurns)
    {
        if (ChatBlocksGrid is null) return;
        ChatBlocksGrid.Children.Clear();
        ChatBlocksPager.Children.Clear();

        var weeklyOnly = IsWeeklyOnly(state);
        var useWeekly = weeklyOnly || chatBlocksGranularity == 10080;
        var sourceRows = (useWeekly ? summary.Rows("weeks") : summary.Rows("blocks")).ToArray();

        if (!useWeekly && sourceRows.Length == 0 && summary.Rows("weeks").Any())
        {
            useWeekly = true;
            sourceRows = summary.Rows("weeks").ToArray();
        }

        SessionBlocksTitle.Text = useWeekly ? "Semanas de cuota de este chat" : "Bloques de 5 horas de este chat";
        SessionBlocksHint.Text = sourceRows.Length > 0
            ? $"{sourceRows.Length} {(useWeekly ? (sourceRows.Length == 1 ? "semana" : "semanas") : (sourceRows.Length == 1 ? "bloque" : "bloques"))} registrados · hacé clic en cualquiera para filtrar sus prompts abajo."
            : "Todavía no hay bloques de cuota medidos para este chat; abajo ves todos los prompts registrados.";

        var surfaceAlt = (Brush)Application.Current.Resources["BgSurfaceAlt"];
        var surfaceTint = (Brush)Application.Current.Resources["BgSurfaceTint"];
        var trackBg = (Brush)Application.Current.Resources["TrackBg"];
        var border = (Brush)Application.Current.Resources["BorderSubtle"];
        var accent = (Brush)Application.Current.Resources["AccentPrimary"];
        var teal = (Brush)Application.Current.Resources["AccentSecondary"];
        var purple = (Brush)Application.Current.Resources["AccentPurple"];
        var warn = (Brush)Application.Current.Resources["AccentAmber"];
        var danger = (Brush)Application.Current.Resources["AccentDanger"];
        var primary = (Brush)Application.Current.Resources["TextPrimary"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];

        var entries = new List<(ChatBlockSelection Sel, bool Active, double? DropVal, string DropText, string? SecondaryText, string CoverageText, int PromptCount)>();
        foreach (var item in sourceRows)
        {
            if (item.Date("startsAt") is not { } start || item.Date("endsAt") is not { } end) continue;
            var pool = item.Text("pool") ?? "codex";
            var resetsAt = item.Date("resetsAt");
            var mins = useWeekly ? 10080 : 300;
            var label = SessionQuotaRange(item).Replace(" · En curso", "");
            var key = $"{pool}|{mins}|{start.ToUnixTimeSeconds()}|{end.ToUnixTimeSeconds()}";
            var sel = new ChatBlockSelection(key, label, pool, mins, start, end, resetsAt);
            var active = item.Get("active").ValueKind == JsonValueKind.True;
            var matchedCount = typedTurns.Count(t => TurnMatchesChatBlock(t, sel, state.Kind));

            double? dropVal;
            string dropText;
            string? secText = null;
            string covText;
            if (useWeekly)
            {
                dropVal = item.Number("deltaPp");
                dropText = SessionQuotaDrop(item);
                covText = SessionQuotaCoverage(item);
            }
            else
            {
                var shortWin = item.Get("short");
                var weekly = item.Rows("weekly").ToArray();
                dropVal = shortWin.Number("deltaPp");
                dropText = SessionQuotaDrop(shortWin);
                if (weekly.Length > 0)
                {
                    var wParts = weekly.Select(w => w.Number("deltaPp") is { } d ? Percent(d) : null).Where(s => s is not null).ToArray();
                    if (wParts.Length > 0) secText = "sem. -" + string.Join(" / ", wParts);
                }
                covText = SessionQuotaCoverage(shortWin);
            }
            entries.Add((sel, active, dropVal, dropText, secText, covText, matchedCount));
        }

        if (state.SelectedChatBlock is { } currentSel && !entries.Any(e => e.Sel.Key == currentSel.Key))
            state.SelectedChatBlock = null;

        // Style "Todo el chat" toggle button clearly
        var allSelected = state.SelectedChatBlock is null;
        AllBlocksPillBtn.Content = $"Todo el chat ({Number(typedTurns.Length)})";
        AllBlocksPillBtn.Background = allSelected ? accent : surfaceAlt;
        AllBlocksPillBtn.Foreground = allSelected ? Brushes.White : primary;
        AllBlocksPillBtn.BorderBrush = allSelected ? accent : border;

        var totalPages = Math.Max(1, (int)Math.Ceiling(entries.Count / (double)ChatBlocksPerPage));
        state.ChatBlocksPage = Math.Clamp(state.ChatBlocksPage, 0, totalPages - 1);
        var paged = entries.Skip(state.ChatBlocksPage * ChatBlocksPerPage).Take(ChatBlocksPerPage).ToArray();

        if (totalPages > 1)
        {
            ChatBlocksPager.Children.Add(HierarchyRenderer.BuildPager(state.ChatBlocksPage, totalPages,
                () => { state.ChatBlocksPage--; RenderInteractions(); },
                () => { state.ChatBlocksPage++; RenderInteractions(); },
                surfaceAlt, border, primary, muted));
        }

        ChatBlocksGrid.Columns = Math.Min(3, Math.Max(1, paged.Length));
        ChatBlocksGrid.Visibility = paged.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var entry in paged)
        {
            var isSel = state.SelectedChatBlock?.Key == entry.Sel.Key;
            var baseAccent = useWeekly ? teal : (entry.Sel.Pool == "claude_gpt" ? purple : accent);
            var barColor = HierarchyRenderer.PctBrush(entry.DropVal, baseAccent, warn, danger);

            var card = new Border
            {
                Background = isSel ? surfaceTint : surfaceAlt,
                BorderBrush = isSel ? accent : border,
                BorderThickness = new Thickness(isSel ? 1.8 : 1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(13, 10, 13, 10),
                Margin = new Thickness(5, 4, 5, 6),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"{entry.Sel.Label}\n{entry.CoverageText}\nHacé clic para ver sus prompts abajo.",
            };
            var captured = entry.Sel;
            card.MouseLeftButtonUp += (_, _) =>
            {
                state.SelectedChatBlock = state.SelectedChatBlock?.Key == captured.Key ? null : captured;
                state.PromptsPage = 0;
                state.PromptDetailOpen = false;
                RenderInteractions();
            };

            var st = new StackPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            if (entry.Active)
            {
                var badge = new Border
                {
                    Background = accent,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1.5, 6, 1.5),
                    Margin = new Thickness(6, 0, 0, 0),
                    Child = new TextBlock { Text = "EN CURSO", Foreground = Brushes.White, FontSize = 8.5, FontWeight = FontWeights.Bold },
                };
                DockPanel.SetDock(badge, Dock.Right);
                top.Children.Add(badge);
            }
            else if (state.Kind == ProviderKind.Antigravity)
            {
                var poolTag = new TextBlock { Text = entry.Sel.Pool == "claude_gpt" ? "Claude/GPT" : "Gemini", Foreground = muted, FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) };
                DockPanel.SetDock(poolTag, Dock.Right);
                top.Children.Add(poolTag);
            }
            var rangeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            rangeRow.Children.Add(UiIcons.Make(useWeekly ? UiIcons.Calendar : UiIcons.Clock, 12, muted, 1.5, new Thickness(0, 0, 5, 0)));
            rangeRow.Children.Add(new TextBlock { Text = entry.Sel.Label, Foreground = primary, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            top.Children.Add(rangeRow);
            st.Children.Add(top);

            var mid = new DockPanel { Margin = new Thickness(0, 1, 0, 6) };
            if (entry.SecondaryText is not null)
            {
                var sec = new TextBlock { Text = entry.SecondaryText, Foreground = muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 2) };
                DockPanel.SetDock(sec, Dock.Right);
                mid.Children.Add(sec);
            }
            mid.Children.Add(new TextBlock { Text = entry.DropText, Foreground = entry.DropVal is > 0 ? barColor : muted, FontSize = 17, FontWeight = FontWeights.Bold });
            st.Children.Add(mid);

            st.Children.Add(HierarchyRenderer.BuildMiniBar(entry.DropVal ?? 0, barColor, trackBg, height: 5));

            st.Children.Add(new TextBlock
            {
                Text = $"{Number(entry.PromptCount)} {(entry.PromptCount == 1 ? "prompt" : "prompts")} · {entry.CoverageText}",
                Foreground = muted,
                FontSize = 10.5,
                Margin = new Thickness(0, 6, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            card.Child = st;
            ChatBlocksGrid.Children.Add(card);
        }

        SessionQuotaBlocksEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionQuotaCard.Visibility = Visibility.Visible;
    }

    private static string SessionQuotaRange(JsonElement period)
    {
        if (period.Date("startsAt") is not { } start || period.Date("endsAt") is not { } end) return "—";
        var endLabel = start.ToLocalTime().Date == end.ToLocalTime().Date
            ? end.ToLocalTime().ToString("HH:mm", Locale) : LocalTime(end);
        var status = period.Get("active").ValueKind == JsonValueKind.True ? " · En curso" : "";
        return $"{LocalTime(start)} → {endLabel}{status}";
    }

    private static string SessionQuotaPool(JsonElement period) => period.Text("pool") switch
    {
        "gemini" => "Gemini",
        "claude_gpt" => "Claude/GPT",
        _ => "Codex",
    };

    private static string SessionQuotaDrop(JsonElement total) => total.Number("deltaPp") switch
    {
        null => "—",
        0 => "0 %",
        double delta => $"Bajó {Percent(delta)}",
    };

    private static string SessionQuotaCoverage(JsonElement total)
    {
        var activities = total.Count("activities") ?? 0;
        if (activities == 0) return "Sin actividad";
        var partial = total.Count("partial") ?? 0;
        return $"{Number(total.Count("measured") ?? 0)} de {Number(activities)} medidas"
            + (partial > 0 ? $" · {Number(partial)} {(partial == 1 ? "parcial" : "parciales")}" : "");
    }

    private static IEnumerable<InteractionRow> SessionRows(JsonElement turn, int minutes, string? pool, bool questions)
    {
        var reference = turn.Text("reference") ?? "";
        var impact = Impact(turn, minutes, pool);
        var messages = questions ? turn.Rows("messages").ToArray() : [];
        var combined = messages.Length > 1;
        var before = impact.Get("before");
        var after = impact.Get("after");
        var measurement = impact.Text("status") switch
        {
            "observed" => "Observada",
            "shared" => "Compartida",
            "partial" => "Parcial",
            "discontinuity" => "Sin comparar",
            _ => "Sin lectura",
        };
        var model = Labels(turn, "configuredModels");
        var efforts = turn.Rows("reasoningEfforts").Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()).ToArray();
        var effort = efforts.Length == 0 ? "—" : string.Join(", ", efforts.Select(EffortLabel));
        var effortRank = efforts.Select(EffortOrder).Max();
        var calls = turn.Count("observedRequests");

        var totalTokens = turn.Count("tokensObserved") ?? 0;
        var tokenSamples = turn.Count("tokenSamples") ?? 0;
        var tokensShort = tokenSamples == 0 ? "—" : ShortNumber(totalTokens) + (tokenSamples < calls ? " · parcial" : "");

        var apiCost = turn.Get("apiCost");
        var costUsd = apiCost.Number("usd");
        string? costHint = null;
        if (costUsd.HasValue)
        {
            var bd = apiCost.Get("breakdown");
            var longCtx = apiCost.Count("longContextRequests") ?? 0;
            var maxCtx = apiCost.Count("maxContextTokens") ?? 0;
            costHint = $"Entrada: {Money(bd.Number("inputUsd"))} · Caché: {Money(bd.Number("cacheReadUsd"))} · Salida: {Money(bd.Number("outputUsd"))}"
                + (maxCtx > 0 ? $"\nContexto máx.: {ShortNumber(maxCtx)} tokens" : "")
                + (longCtx > 0 ? $" ({longCtx} pasos en contexto largo)" : "");
        }

        for (var index = 0; index < Math.Max(1, messages.Length); index++)
        {
            var isFollowupInSameTurn = combined && index > 0;
            var message = messages.Length > 0 ? messages[index] : default;
            var time = message.Date("sentAt") ?? turn.Date("sentAt") ?? turn.Date("lastRequestAt");
            var baseLabel = questions ? CleanPromptPreview(message.Text("preview") ?? turn.Text("promptPreview"))
                : "Actividad automática del agente";
            var label = isFollowupInSameTurn ? $"↳ {baseLabel}" : baseLabel;
            var beforeConfirmed = impact.Get("hasStart").ValueKind == JsonValueKind.True;
            var beforeValue = !isFollowupInSameTurn ? AvailableValue(before) : null;
            var afterValue = !isFollowupInSameTurn ? AvailableValue(after) : null;
            var dropValue = isFollowupInSameTurn || (impact.Count("otherTurns") ?? 0) > 0 ? null : impact.Number("deltaPp");
            var isRunning = turn.Text("status") == "end-unobserved";
            var measurementLabel = isFollowupInSameTurn
                ? "Mismo turno"
                : combined
                    ? (isRunning ? $"En curso ({messages.Length} env.)" : $"{measurement} ({messages.Length} env.)")
                    : (isRunning && measurement == "Sin lectura" ? "En curso" : measurement);
            var measurementHint = isFollowupInSameTurn
                ? "Mensaje enviado durante el turno activo anterior. El consumo total figura en el primer envío y en el detalle."
                : measurement switch
                {
                    "Compartida" => "Hubo otra actividad en el intervalo.",
                    "Parcial" => (impact.Count("otherTurns") ?? 0) > 0
                        ? "Lectura parcial con otra actividad en el intervalo."
                        : "La baja corresponde al tramo con lecturas disponibles.",
                    "Sin comparar" => "Las lecturas corresponden a ventanas distintas o incompatibles.",
                    "Sin lectura" => isRunning ? "Turno activo en curso; esperando cierre y lecturas." : "Faltan dos lecturas comparables para calcular la baja.",
                    _ => null,
                };
            if (combined && !isFollowupInSameTurn)
                measurementHint = $"Turno con {messages.Length} mensajes enviados mientras estaba activo. Los valores muestran el total del turno."
                    + (measurementHint is null ? "" : "\n" + measurementHint);
            if (!isFollowupInSameTurn && impact.Get("fluctuated").ValueKind == JsonValueKind.True)
                measurementHint = (measurementHint is null ? "" : measurementHint + " ")
                    + "La cuota fluctuó entre lecturas. Se muestra la baja neta.";
            yield return new InteractionRow(
                $"{reference}:{index}", time, time is { } stamp ? LocalTime(stamp) : "—", label, model, effort,
                isFollowupInSameTurn ? null : calls,
                isFollowupInSameTurn ? "—" : tokensShort, isFollowupInSameTurn ? 0 : totalTokens,
                isFollowupInSameTurn ? "—" : Money(costUsd), isFollowupInSameTurn ? null : costUsd,
                isFollowupInSameTurn ? "Incluido en el total del turno." : costHint,
                Percent(beforeValue), Percent(afterValue), Percent(dropValue),
                isFollowupInSameTurn ? "—" : Number(calls),
                measurementLabel,
                !isFollowupInSameTurn ? SnapshotHint(before, beforeConfirmed ? "Antes de enviar el prompt" : "Durante la ejecución") : null,
                !isFollowupInSameTurn ? SnapshotHint(after, impact.Get("hasEnd").ValueKind == JsonValueKind.True ? "Al terminar la respuesta" : "Última lectura") : null,
                measurementHint,
                beforeValue, afterValue, dropValue, effortRank, turn);
        }
    }

    private static double? AvailableValue(JsonElement point) =>
        point.Number("usedPercent") is { } used ? 100 - used : null;

    private void SortInteractions(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var column = e.Column.SortMemberPath;
        interactionSortDirection = interactionSortColumn == column
            ? interactionSortDirection == ListSortDirection.Descending ? ListSortDirection.Ascending : ListSortDirection.Descending
            : column is nameof(InteractionRow.At) or nameof(InteractionRow.CostUsd) or nameof(InteractionRow.Before) or nameof(InteractionRow.After)
                or nameof(InteractionRow.Drop) or nameof(InteractionRow.Calls) or nameof(InteractionRow.TotalTokens)
                ? ListSortDirection.Descending : ListSortDirection.Ascending;
        interactionSortColumn = column;
        RenderInteractions(preserveScroll: false);
    }

    private void ResetInteractionSort(object sender, RoutedEventArgs e)
    {
        interactionSortColumn = nameof(InteractionRow.At);
        interactionSortDirection = ListSortDirection.Descending;
        RenderInteractions(preserveScroll: false);
    }

    private void ShowInteractionSort()
    {
        foreach (var column in InteractionsGrid.Columns)
        {
            var selected = column.SortMemberPath == interactionSortColumn;
            column.SortDirection = selected ? interactionSortDirection : null;
            if (column.Header is not string text) continue;
            var name = text.TrimEnd(' ', '↑', '↓');
            var header = selected ? $"{name} {(interactionSortDirection == ListSortDirection.Descending ? "↓" : "↑")}" : name;
            if (text != header) column.Header = header;
        }
        var direction = interactionSortDirection == ListSortDirection.Descending;
        var byDate = interactionSortColumn == nameof(InteractionRow.At);
        ResetInteractionSortButton.Visibility = byDate && direction ? Visibility.Collapsed : Visibility.Visible;
    }

    private List<InteractionRow> OrderInteractions(IEnumerable<InteractionRow> rows) => interactionSortColumn switch
    {
        nameof(InteractionRow.Label) => SortRows(rows, row => row.Label, TextOrder),
        nameof(InteractionRow.Model) => SortRows(rows, row => row.Model == "—" ? null : row.Model, TextOrder),
        nameof(InteractionRow.CostUsd) => SortRows(rows, row => row.CostUsd),
        nameof(InteractionRow.Before) => SortRows(rows, row => row.BeforeValue),
        nameof(InteractionRow.After) => SortRows(rows, row => row.AfterValue),
        nameof(InteractionRow.Drop) => SortRows(rows, row => row.DropValue),
        nameof(InteractionRow.Calls) => SortRows(rows, row => row.Calls == "—" ? null : row.Count),
        nameof(InteractionRow.TotalTokens) => SortRows(rows, row => row.TokensShort == "—" ? (long?)null : row.TotalTokens),
        nameof(InteractionRow.Measurement) => SortRows(rows, row => row.Measurement, TextOrder),
        _ => SortRows(rows, row => row.At),
    };

    private List<InteractionRow> SortRows<T>(IEnumerable<InteractionRow> rows, Func<InteractionRow, T> key,
        IComparer<T>? comparer = null)
    {
        var presentFirst = rows.Select(row => (Row: row, Key: key(row))).OrderBy(item => item.Key is null);
        var ranked = interactionSortDirection == ListSortDirection.Descending
            ? presentFirst.ThenByDescending(item => item.Key, comparer)
            : presentFirst.ThenBy(item => item.Key, comparer);
        return ranked.ThenByDescending(item => item.Row.At).Select(item => item.Row).ToList();
    }

    private static string? SnapshotHint(JsonElement point, string interval) =>
        point.Date("at") is { } time
            ? $"{interval} · {time.ToLocalTime().ToString("dd/MM HH:mm:ss", Locale)}" : null;

    private void SelectInteraction(object sender, SelectionChangedEventArgs e)
    {
        if (suppressPromptSelection) return;
        if (InteractionsGrid.SelectedItem is InteractionRow row)
        {
            Current.PromptDetailOpen = true;
            lastOpenedPromptKey = row.Key;
        }
        UpdateSelectedInteractionDetail();
    }

    private void ClickInteractionRow(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Clicking the already-open selected row toggles the detail drawer closed cleanly
        var dep = e.OriginalSource as DependencyObject;
        while (dep is not null and not DataGridRow) dep = VisualTreeHelper.GetParent(dep);
        if (dep is DataGridRow { Item: InteractionRow clicked } && Current.PromptDetailOpen && clicked.Key == lastOpenedPromptKey)
        {
            CloseInteractionDetail(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void CloseInteractionDetail(object sender, RoutedEventArgs e)
    {
        Current.PromptDetailOpen = false;
        lastOpenedPromptKey = null;
        suppressPromptSelection = true;
        try { InteractionsGrid.SelectedItem = null; }
        finally { suppressPromptSelection = false; }
        if (InteractionDetail is not null) InteractionDetail.Visibility = Visibility.Collapsed;
    }

    private void UpdateSelectedInteractionDetail()
    {
        if (InteractionDetail is null) return;
        if (!Current.PromptDetailOpen || InteractionsGrid.SelectedItem is not InteractionRow row)
        {
            InteractionDetail.Visibility = Visibility.Collapsed;
            return;
        }

        var turn = row.Raw;
        var duration = turn.Count("durationMs");
        var elapsed = duration is { } ms && ms >= 0 && ms <= TimeSpan.MaxValue.TotalMilliseconds
            ? TimeSpan.FromMilliseconds(ms).ToString(@"mm\:ss") : "—";

        var question = turn.Text("kind") == "question";
        BenchmarkUsePrompt.IsEnabled = question && turn.Date("sentAt").HasValue && turn.Date("endedAt").HasValue;
        var sent = turn.Date("sentAt");
        var finished = turn.Date("endedAt");
        var steps = turn.Count("observedRequests") ?? 0;
        var turnTotalTokens = turn.Count("tokensObserved") ?? 0;
        var messages = turn.Rows("messages").ToArray();

        InteractionDetail.Visibility = Visibility.Visible;
        InteractionTitle.Text = question ? (turn.Text("promptPreview") ?? row.Label.TrimStart('↳', ' ')) : $"Ejecución automática · {row.Time}";

        InteractionChips.Children.Clear();
        AddChip("Modelo", row.Model);
        if (row.Effort != "—") AddChip("Esfuerzo", row.Effort);
        AddChip("Duración", elapsed);
        if (sent is { } sTime) AddChip("Horario", ClockTime(sTime) + (finished is { } eTime ? $" → {ClockTime(eTime)}" : " → en curso"));
        var apiCost = turn.Get("apiCost");
        var maxCtxTok = apiCost.Count("maxContextTokens") ?? 0;
        if (maxCtxTok > 0) AddChip("Contexto máx.", ShortNumber(maxCtxTok));
        AddChip("Pasos del modelo", Number(steps));
        if (messages.Length > 1) AddChip("Mensajes en el turno", Number(messages.Length));

        TurnMessagesPanel.Children.Clear();
        if (messages.Length > 1)
        {
            TurnMessagesPanel.Children.Add(new TextBlock
            {
                Text = $"Mensajes enviados en este turno ({messages.Length})",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["TextMuted"],
                Margin = new Thickness(0, 0, 0, 4),
            });
            for (var i = 0; i < messages.Length; i++)
            {
                var msgTime = messages[i].Date("sentAt") is { } mt ? ClockTime(mt) : "—";
                var msgText = messages[i].Text("preview") ?? "Sin vista previa";
                TurnMessagesPanel.Children.Add(new TextBlock
                {
                    Text = $"{i + 1}. [{msgTime}]  {msgText}",
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 1, 0, 2),
                });
            }
            TurnMessagesBox.Visibility = Visibility.Visible;
        }
        else
        {
            TurnMessagesBox.Visibility = Visibility.Collapsed;
        }

        var counts = turn.Get("observedCounts");
        var counted = turn.Count("tokenSamples") ?? 0;
        InteractionTokens.Text = counted == 0 ? "Sin total de tokens" :
            $"{ShortNumber(turnTotalTokens)} tokens" + (counted < steps ? " · parcial" : "");
        InteractionTokens.ToolTip = $"{Number(counted)} de {Number(steps)} pasos con total"
            + $"\nEntrada {Number(counts.Count("input_tokens"))} · Caché {Number(counts.Count("cached_input_tokens"))}"
            + $"\nSalida {Number(counts.Count("output_tokens"))} · Razonamiento {Number(counts.Count("reasoning_output_tokens"))}";

        var vCache = Math.Max(0, counts.Count("cached_input_tokens") ?? 0);
        var vIn = Math.Max(0, (counts.Count("input_tokens") ?? 0) - (activeProvider == ProviderKind.Codex ? vCache : 0));
        var vReason = Math.Max(0, counts.Count("reasoning_output_tokens") ?? 0);
        var vOut = Math.Max(0, (counts.Count("output_tokens") ?? 0) - vReason);
        if (vIn + vCache + vOut + vReason > 0)
        {
            BarInputCol.Width = new GridLength(vIn, GridUnitType.Star);
            BarCacheCol.Width = new GridLength(vCache, GridUnitType.Star);
            BarOutputCol.Width = new GridLength(vOut, GridUnitType.Star);
            BarReasonCol.Width = new GridLength(vReason, GridUnitType.Star);
        }
        else
        {
            BarInputCol.Width = BarCacheCol.Width = BarOutputCol.Width = BarReasonCol.Width = new GridLength(0);
        }

        var turnUsd = apiCost.Number("usd");
        var longCtxReqs = apiCost.Count("longContextRequests") ?? 0;
        var savedUsd = apiCost.Number("cacheSavingsUsd");
        if (turnUsd.HasValue)
        {
            var bd = apiCost.Get("breakdown");
            InteractionApiCost.Text = $"Equivalente API: {Money(turnUsd)} · {Number(apiCost.Count("pricedRequests"))}/{Number(apiCost.Count("totalRequests"))} llamadas"
                + (savedUsd is > 0 ? $"  (ahorro caché: {Money(savedUsd)})" : "");
            var parts = new List<string>
            {
                $"Entrada {Money(bd.Number("inputUsd"))}",
                $"Caché {Money(bd.Number("cacheReadUsd"))}",
                $"Salida {Money(bd.Number("outputUsd"))}",
            };
            if (bd.Number("cacheWriteUsd") is > 0) parts.Insert(2, $"Esc. caché {Money(bd.Number("cacheWriteUsd"))}");
            if (longCtxReqs > 0) parts.Add($"{longCtxReqs} pasos en tarifa contexto largo");
            InteractionCostBreakdown.Text = string.Join("  ·  ", parts);
        }
        else
        {
            InteractionApiCost.Text = "Equivalente API: Sin tarifa publicada";
            InteractionCostBreakdown.Text = "";
        }

        var (activePool, _) = SelectedQuotaBucket();
        if (activeProvider == ProviderKind.Antigravity &&
            !turn.Rows("quota").Any(row => row.Text("pool") == activePool))
            activePool = turn.Rows("quota").FirstOrDefault().Text("pool") ?? activePool;
        var poolTitle = activePool == "claude_gpt" ? "Claude / GPT" : activeProvider == ProviderKind.Antigravity ? "Gemini" : null;
        ShortImpactTitle.Text = poolTitle is null ? "Ventana de 5 horas" : $"{poolTitle} · 5 horas";
        WeekImpactTitle.Text = poolTitle is null ? "Ventana semanal" : $"{poolTitle} · Semanal";

        var hideShortImpact = IsWeeklyOnly(Current);
        ShortImpactCard.Visibility = hideShortImpact ? Visibility.Collapsed : Visibility.Visible;
        ShortImpactCol.Width = hideShortImpact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        ImpactSpacerCol.Width = hideShortImpact ? new GridLength(0) : new GridLength(12);

        SetImpact(Impact(turn, 300, activePool), turn.Text("status") == "end-unobserved", ShortImpact, ShortReadings, ShortExplanation);
        SetImpact(Impact(turn, 10080, activePool), turn.Text("status") == "end-unobserved", WeekImpact, WeekReadings, WeekExplanation);

        var requests = turn.Rows("requests").ToList();
        var actors = turn.Rows("activity").ToArray();
        var tools = turn.Rows("toolCalls").ToArray();
        var toolCount = turn.Count("observedTools") ?? 0;
        InteractionTools.Visibility = tools.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        InteractionTools.Header = toolCount > tools.Length
            ? $"Últimas {Number(tools.Length)} de {Number(toolCount)} herramientas registradas"
            : $"Herramientas registradas · {Number(toolCount)}";
        InteractionToolGrid.ItemsSource = tools.Select(tool => new
        {
            Time = tool.Date("at") is { } at ? ClockTime(at) : "—",
            Actor = tool.Text("actor"),
            Name = tool.Text("name"),
        }).ToArray();
        var calls = turn.Count("observedRequests") ?? requests.Count;
        var subagents = actors.Count(actor => actor.Text("kind") == "subagent");
        var delegated = turn.Count("childRequests") ?? 0;
        InteractionActivity.Text = $"{Number(calls)} llamadas registradas · {Number(calls - delegated)} propias · {Number(delegated)} vinculadas"
            + (subagents > 0 ? $" · {Number(subagents)} subagentes identificados" : "")
            + (delegated > 0 ? "\nLa cuota de los pasos que usan el mismo grupo se mide en conjunto." : "")
            + (toolCount > 0 ? "\nLos eventos de herramientas no incluyen cuota individual." : "")
            + "\nLas lecturas son de la cuenta. Puede haber uso en otro dispositivo que el monitor no pueda identificar.";
        InteractionActors.Visibility = actors.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        InteractionActors.ItemsSource = actors.Select(actor =>
        {
            var first = actor.Date("firstAt");
            var last = actor.Date("lastAt");
            var tokens = actor.Get("tokens");
            var pricedWindows = actor.Rows("quota").Select(impact =>
                $"{WindowName(impact.Count("minutes"))} · {Percent(impact.Number("deltaPp"))} observado");
            return new
            {
                Actor = actor.Text("label"),
                Models = Labels(actor, "models"),
                Time = first is null ? "—" : first == last || last is null
                    ? ClockTime(first.Value) : $"{ClockTime(first.Value)} → {ClockTime(last.Value)}",
                Calls = Number(actor.Count("calls")),
                Tokens = tokens.Count("tokenSamples") is > 0 ? ShortNumber(tokens.Count("tokensObserved")) : "—",
                Quota = actor.Rows("quota").Any() ? string.Join(" · ", pricedWindows) : "—",
            };
        }).ToArray();
        CallsExpander.Header = calls > requests.Count
            ? $"Últimas {Number(requests.Count)} de {Number(calls)} llamadas"
            : "Ver llamadas al modelo";
        RequestsGrid.ItemsSource = requests.Select(request =>
        {
            var usage = request.Get("usage");
            var ctx = request.Count("contextTokens");
            var isLong = request.Text("tier") == "long-context";
            var rawKind = request.Text("kind");
            return new
            {
                Time = request.Date("at")?.ToLocalTime().ToString("HH:mm:ss", Locale) ?? "—",
                Model = request.Text("model") ?? "—",
                Kind = request.Text("actor") ?? (rawKind switch
                {
                    "first" => "1.º paso",
                    "followup" => "Iteración",
                    "related" => "Subagente",
                    _ => "Paso",
                }),
                KindHint = rawKind switch
                {
                    "first" => "Primera ida al modelo al recibir tu prompt.",
                    "followup" => "Vuelta extra al modelo tras leer archivos, ejecutar comandos o editar código.",
                    "related" => "Llamada vinculada a este mensaje por los registros locales.",
                    _ => "Ida al modelo registrada para este prompt.",
                },
                Context = ctx is > 0 ? ShortNumber(ctx) + (isLong ? " (largo)" : "") : "—",
                Input = Number(usage.Count("input_tokens")),
                Cache = Number(usage.Count("cached_input_tokens")),
                Output = Number(usage.Count("output_tokens")),
                Reasoning = Number(usage.Count("reasoning_output_tokens")),
                Cost = Money(request.Number("costUsd")),
            };
        }).ToList();
    }

    private void AddChip(string label, string value)
    {
        var border = new Border
        {
            Background = (Brush)Application.Current.Resources["BgSurfaceAlt"],
            BorderBrush = (Brush)Application.Current.Resources["BorderSubtle"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 6, 6),
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = label + ": ", FontSize = 11, Foreground = (Brush)Application.Current.Resources["TextMuted"] });
        sp.Children.Add(new TextBlock { Text = value, FontSize = 11, FontWeight = FontWeights.SemiBold });
        border.Child = sp;
        InteractionChips.Children.Add(border);
    }

    private static JsonElement Impact(JsonElement turn, int minutes, string? pool = null) =>
        turn.Rows("quota").FirstOrDefault(row =>
            row.Count("minutes") == minutes && (pool is null || row.Text("pool") == pool));

    private static void SetImpact(JsonElement impact, bool endUnobserved, TextBlock amount, TextBlock readings, TextBlock explanation)
    {
        var before = impact.Get("before");
        var after = impact.Get("after");
        var others = impact.Count("otherTurns") ?? 0;
        var status = impact.Text("status");
        var delta = impact.Number("deltaPp");
        amount.Text = others > 0 ? $"La cuenta bajó {Percent(delta)} · compartida" : delta switch
        {
            null => "Sin medición",
            0 => "0 % observado",
            double change => $"Bajó {Percent(change)}",
        };

        var first = AvailableReading(before);
        var last = AvailableReading(after);
        readings.Text = (first, last) switch
        {
            (not null, not null) => $"{first} → {last}",
            (not null, null) => $"Única lectura: {first}",
            (null, not null) => $"Única lectura: {last}",
            _ => "",
        };
        if (before.Date("at") is { } bt && after.Date("at") is { } at)
            readings.Text += $"  ({ClockTime(bt)} → {ClockTime(at)})";
        readings.Visibility = string.IsNullOrEmpty(readings.Text) ? Visibility.Collapsed : Visibility.Visible;

        explanation.Text = status switch
        {
            "discontinuity" => "Ventana reiniciada o incomparable.",
            "unavailable" or null => "Faltan lecturas antes y después del prompt.",
            "shared" => $"Coincide con {others} {(others == 1 ? "otra ejecución local" : "otras ejecuciones locales")}. El reparto no se puede medir.",
            "partial" when others > 0 => "Lecturas parciales con actividad simultánea.",
            "partial" => endUnobserved ? "Prompt en curso o lectura parcial." : "Medición parcial del tramo.",
            _ when delta == 0 => "Mismo porcentaje en ambas lecturas.",
            _ => "Baja observada entre las lecturas que rodean el mensaje.",
        };
        if (impact.Get("fluctuated").ValueKind == JsonValueKind.True)
            explanation.Text += " La cuota fluctuó entre lecturas. Se muestra la baja neta.";
    }

    private static string? AvailableReading(JsonElement point) =>
        point.Number("usedPercent") is { } used ? Percent(100 - used) : null;

    private static string Labels(JsonElement turn, string field)
    {
        var values = turn.Rows(field).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()).ToArray();
        return values.Length == 0 ? "—" : string.Join(", ", values);
    }

    private static void SetQuota(QuotaSample sample, int minutes, string? pool, TextBlock text, ProgressBar bar, TextBlock reset, string defaultBrushKey)
    {
        var left = sample.Left(minutes, pool);
        text.Text = Percent(left);
        bar.Value = left ?? 0;
        var brushKey = left is < 15 ? "AccentDanger" : left is < 30 ? "AccentAmber" : defaultBrushKey;
        bar.SetResourceReference(ProgressBar.ForegroundProperty, brushKey);
        if (sample.Window(minutes, pool).Date("resetsAt") is { } time)
        {
            reset.Text = FormatCountdown(time);
            reset.ToolTip = $"Reinicio exacto: {LocalTime(time)}";
        }
        else
        {
            reset.Text = "Sin datos de reinicio";
            reset.ToolTip = null;
        }
    }

    private void AddSample(ProviderState state, QuotaSample sample)
    {
        if (state.Kind == ProviderKind.Antigravity && !sample.Quota.Rows("windows").Any()) return;
        state.Samples.Add(sample with { Root = JsonSerializer.SerializeToElement(new { quota = sample.Quota }) });
        if (state.Samples.Count > 500) state.Samples.RemoveRange(0, state.Samples.Count - 500);
        state.HistoryDirty = true;
        if (state.Kind == overviewChartProvider)
        {
            RefreshHistoryIfVisible();
            if (OverviewPanel.Visibility == Visibility.Visible)
                ChartRenderer.DrawQuotaChart(OverviewChart, OverviewEmpty, state);
        }
    }

    private void RefreshHistoryIfVisible()
    {
        var state = providers[overviewChartProvider];
        if (OverviewPanel.Visibility != Visibility.Visible || !state.HistoryDirty) return;
        state.HistoryDirty = false;
        UpdateOverviewChartButtons();
        var isCodex = state.Kind == ProviderKind.Codex;
        var weeklyOnly = IsWeeklyOnly(state);
        var ordered = state.Samples.OrderBy(s => s.At).ToList();
        var rows = new List<object>(ordered.Count);
        double? prevTracked = null;

        foreach (var sample in ordered)
        {
            var shortVal = isCodex ? sample.Left(300) : sample.Left(300, "gemini");
            var weekVal = isCodex ? sample.Left(10080) : sample.Left(10080, "gemini");
            var tracked = weeklyOnly ? weekVal : (shortVal ?? weekVal);
            string deltaStr = "—";
            if (tracked.HasValue && prevTracked.HasValue)
            {
                var diff = tracked.Value - prevTracked.Value;
                deltaStr = Math.Abs(diff) < 0.005 ? "0 %" : diff.ToString("+0.##;-0.##;0", Locale) + " %";
            }
            prevTracked = tracked;
            rows.Add(new
            {
                Time = LocalTime(sample.At),
                Short = Percent(shortVal),
                Delta = deltaStr,
                Week = Percent(weekVal),
                Storage = isCodex
                    ? (sample.Saved ? "Codex · Grabación local" : "Solo esta sesión")
                    : (sample.Quota.Text("source") == "agy-cli" ? "agy CLI · Grabación local" : "Manual"),
            });
        }
        rows.Reverse();
        HistoryGrid.ItemsSource = rows;
    }

    private void Navigate(object sender, RoutedEventArgs e) => SelectPage((string)((Button)sender).Tag);

    private void SelectPage(string mode)
    {
        if (mode is "interactions" or "analytics") mode = "activity";
        activePage = mode;
        PageTitle.Text = mode switch
        {
            "overview" => "Resumen",
            "activity" => "Chats y análisis",
            "benchmarks" => "Benchmarks & Versus",
            _ => "Resumen",
        };
        OverviewPanel.Visibility = mode == "overview" ? Visibility.Visible : Visibility.Collapsed;
        ActivityPanel.Visibility = mode == "activity" ? Visibility.Visible : Visibility.Collapsed;
        BenchmarksPanel.Visibility = mode == "benchmarks" ? Visibility.Visible : Visibility.Collapsed;

        foreach (var button in new[] { OverviewNav, ActivityNav, BenchmarksNav })
        {
            var selected = Equals(button.Tag, mode);
            button.Background = selected ? FrozenBrush("#1E2A45") : Brushes.Transparent;
            button.BorderBrush = selected ? FrozenBrush("#3B4D7A") : Brushes.Transparent;
            button.Foreground = selected ? Brushes.White : FrozenBrush("#9FB0CC");
        }
        UpdateProviderChrome();
        UpdateButtons();
        RefreshTopStatus();
        MainScroll.ScrollToTop();
        if (mode == "overview")
        {
            foreach (var p in providers.Values)
                if (p.LatestSample is { } s) RenderOverviewProvider(p, s);
            RefreshHistoryIfVisible();
        }
        if (mode == "activity")
        {
            UpdateActivityChrome();
            SyncWindowMode(Current);
            SyncActivityScopeVisibility();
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
        if (mode == "benchmarks")
        {
            RenderBenchmarks();
            if (BenchmarksTabControl.SelectedIndex == 1) RenderVersus();
        }
        DrawVisibleCharts();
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
        if (CostBarChart.IsVisible)
        {
            var trendKey = activePeriod == "24h" ? "7d" : activePeriod;
            var trendPeriod = Current.CurrentAnalytics.Get("periods").Get(trendKey);
            if (trendPeriod.ValueKind == JsonValueKind.Object)
                ChartRenderer.DrawCostBarChart(CostBarChart, CostBarEmpty, trendPeriod);
        }
        if (ActivityPanel.Visibility == Visibility.Visible && ActivityAggregateView.Visibility == Visibility.Visible)
        {
            var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
            if (period.ValueKind == JsonValueKind.Object)
            {
                if (QuotaBlocksChart.IsVisible)
                {
                    var activeMinutes = IsWeeklyOnly(Current) ? 10080 : analyticsBlockMinutes;
                    var blockRows = GetScopedQuotaBlocks(period, activeMinutes, SelectedProjectFilter());
                    ChartRenderer.DrawQuotaBlocksChart(QuotaBlocksChart, QuotaBlocksEmpty, QuotaBlocksSubtitle, blockRows, activeMinutes,
                        block => SelectBlockFromChart(block, activeMinutes));
                }
                if (ContextImpactChart.IsVisible)
                    ChartRenderer.DrawContextImpactChart(ContextImpactChart, ContextImpactEmpty, ContextImpactInsight, period.Rows("contextBuckets"));
                if (EffortImpactChart.IsVisible)
                    ChartRenderer.DrawEffortComparisonChart(EffortImpactChart, EffortImpactEmpty, EffortImpactInsight, period.Rows("byEffort"));
                if (ModelComparisonChart.IsVisible)
                    ChartRenderer.DrawModelComparisonChart(ModelComparisonChart, ModelComparisonEmpty, period.Rows("byModelEffort"), activeComparisonMetric);
            }
        }
        if (SessionCompChart.IsVisible)
        {
            var comp = Current.CurrentInteractions.Rows("sessionModelComparison");
            ChartRenderer.DrawModelComparisonChart(SessionCompChart, SessionCompEmpty, comp,
                IsWeeklyOnly(Current) ? "dropWeek" : "drop5h");
        }
        DrawVisibleCharts();
    }

    private void DrawVisibleCharts()
    {
        if (OverviewPanel.Visibility == Visibility.Visible)
            ChartRenderer.DrawQuotaChart(OverviewChart, OverviewEmpty, providers[overviewChartProvider]);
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

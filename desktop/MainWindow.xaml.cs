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

    private ProviderKind activeProvider = ProviderKind.Codex;
    private ProviderKind overviewChartProvider = ProviderKind.Codex;
    private string activePage = "overview";
    private int chatBlocksGranularity = 300;
    private string activePeriod = "30d";
    private int analyticsBlockMinutes = 300;
    private string analyticsRankMode = "chats";
    private long sessionSelectionSequence;
    private long turnDetailSequence;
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
        RefreshHistoryTable();
        if (IsVersusVisible) RenderVersus();
        if (BenchmarksPanel.Visibility == Visibility.Visible) RenderBenchmarks();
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

    private Task InitializeProviderAsync(ProviderState state) =>
        state.Busy || state.Collector is not null ? Task.CompletedTask : CollectAsync(state, watch: true);

    private void SwitchProvider(object sender, RoutedEventArgs e)
    {
        var tag = (string)((Button)sender).Tag;
        var next = tag == "antigravity" ? ProviderKind.Antigravity : ProviderKind.Codex;
        if (benchmarkSuiteRunning) return;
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
        state.ChatBlocksPager.Reset();
        state.PromptsPager.Reset();
        state.ToolsPager.Reset();
        state.RequestsPager.Reset();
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
        Current.ChatBlocksPager.Reset();
        Current.PromptsPager.Reset();
        UpdateActivityChrome();
        RenderInteractions();
    }

    private void ClearChatBlockFilter(object sender, RoutedEventArgs e)
    {
        if (Current.SelectedChatBlock is null) return;
        Current.SelectedChatBlock = null;
        Current.PromptsPager.Reset();
        RenderInteractions();
    }

    private void UpdateActivityChrome()
    {
        if (ActProvCodexBtn is null) return;
        var activeBg = (Brush)Application.Current.Resources["AccentPrimary"];
        var surface = (Brush)Application.Current.Resources["BgSurface"];
        var surfaceTint = (Brush)Application.Current.Resources["BgSurfaceTint"];
        var surfaceMint = (Brush)Application.Current.Resources["BgSurfaceMint"];
        var border = (Brush)Application.Current.Resources["BorderSubtle"];
        var accent = (Brush)Application.Current.Resources["AccentPrimary"];
        var teal = (Brush)Application.Current.Resources["AccentSecondary"];
        var mutedFg = (Brush)Application.Current.Resources["TextMuted"];

        var isCodex = activeProvider == ProviderKind.Codex;

        ActProvCodexBtn.Background = isCodex ? surfaceTint : surface;
        ActProvCodexBtn.BorderBrush = isCodex ? accent : border;
        ActProvCodexBtn.BorderThickness = new Thickness(isCodex ? 2 : 1.2);
        ActProvCodexActivePill.Visibility = isCodex ? Visibility.Visible : Visibility.Collapsed;

        ActProvAgBtn.Background = !isCodex ? surfaceMint : surface;
        ActProvAgBtn.BorderBrush = !isCodex ? teal : border;
        ActProvAgBtn.BorderThickness = new Thickness(!isCodex ? 2 : 1.2);
        ActProvAgActivePill.Visibility = !isCodex ? Visibility.Visible : Visibility.Collapsed;
        ActProvAgActivePill.Background = teal;

        if (BmProvCodexBtn is not null && BmProvAgBtn is not null)
        {
            foreach (var btn in new[] { BmProvCodexBtn, BmProvAgBtn })
            {
                var isCodexBtn = Equals(btn.Tag, "codex");
                var selected = isCodexBtn == isCodex;
                btn.Background = selected ? activeBg : Brushes.Transparent;
                btn.Foreground = selected ? Brushes.White : mutedFg;
            }
        }

        SyncActivityScopeVisibility();

        if (ActCodexPlanText is not null && providers[ProviderKind.Codex].LatestSample is { } cs)
            ActCodexPlanText.Text = FormatPlanLabel(cs.Quota.Text("plan"), cs.IsWeeklyOnly, ProviderKind.Codex);
        if (ActAgPlanText is not null && providers[ProviderKind.Antigravity].LatestSample is { } ags)
            ActAgPlanText.Text = ags.IsWeeklyOnly ? "Solo semanal" : "Gemini & Claude/GPT";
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
        RenderInteractionIndex(state);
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
        else if (activePage == "benchmarks")
        {
            RenderBenchmarks();
        }
    }

    private void UpdateProviderChrome() => UpdateActivityChrome();

    private void UpdateProviderLabels()
    {
        ChatQuotaPoolBox.Visibility = activeProvider == ProviderKind.Antigravity ? Visibility.Visible : Visibility.Collapsed;
        SyncWindowMode(Current);
    }

    private void SyncWindowMode(ProviderState state)
    {
        if (state.Kind != activeProvider) return;
        var weeklyOnly = IsWeeklyOnly(state);
        var isCodex = state.Kind == ProviderKind.Codex;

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
        Current.RankingPager.Reset();
        Current.ModelEffortPager.Reset();
        hierarchySelections[activeProvider].ResetAll();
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
        Current.RankingPager.Reset();
        hierarchySelections[activeProvider].ResetAll();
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
        Current.RankingPager.Reset();
        UpdateUsageRankingModeButtons();
        RenderUsageRanking();
    }

    private void ClickUsageRankingRow(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var dep = e.OriginalSource as DependencyObject;
        while (dep is not null and not DataGridRow) dep = VisualTreeHelper.GetParent(dep);
        if (dep is DataGridRow { Item: RankingRow row } && !string.IsNullOrEmpty(row.Session))
            OpenChatFromExplorer(row.Session);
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
        if (!state.WatchProcess || state.Active is not { } process)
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
            await SendMonitorCommandAsync(state, process, "sample");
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
        var resume = !targets.Any(state => state.Recording && state.Active is not null);
        await Task.WhenAll(targets.Select(state =>
        {
            if (state.WatchProcess && state.Active is { } process)
                return SetAutomaticCollectionAsync(state, process, resume);
            return resume && !state.Busy ? CollectAsync(state, watch: true) : Task.CompletedTask;
        }));
    }

    private async Task SetAutomaticCollectionAsync(ProviderState state, Process process, bool resume)
    {
        if (state.Stopping || state.Recording == resume) return;
        state.Recording = resume;
        if (!resume) state.ManualRefreshPending = false;
        UpdateButtons();
        SetProviderStatus(state, resume ? "Conectando…" : "En pausa", MutedDot);
        if (state.LatestSample is { } last) RenderOverviewProvider(state, last);
        try { await SendMonitorCommandAsync(state, process, resume ? "resume" : "pause"); }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            if (state.Active != process || state.Recording != resume) return;
            state.Recording = !resume;
            UpdateButtons();
            SetProviderStatus(state, "Error al cambiar el monitoreo", Amber);
        }
    }

    private static async Task SendMonitorCommandAsync(ProviderState state, Process process, string command)
    {
        await state.CommandLock.WaitAsync();
        try
        {
            if (state.Active != process || state.Stopping) throw new IOException("El colector ya no está disponible.");
            await process.StandardInput.WriteLineAsync(command);
            await process.StandardInput.FlushAsync();
        }
        finally { state.CommandLock.Release(); }
    }

    private async Task CollectAsync(ProviderState state, bool watch)
    {
        if (closing || state.Active is not null) return;
        state.Busy = true;
        state.Recording = watch;
        state.WatchProcess = watch;
        state.Stopping = false;
        state.LatestSucceeded = false;
        state.QuotaRevision = 0;
        state.AnalyticsRevision = 0;
        state.ChatRevision = 0;
        state.TurnDetailRequest = null;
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
            using var inbox = new MonitorInbox();
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (await Task.Run(() => inbox.Read(line)) is { } message)
                    await ReceiveMonitorEvent(state, watch, message);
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
            state.WatchProcess = false;
            state.ManualRefreshPending = false;
            state.Stopping = false;
            UpdateButtons();
            CheckCloseComplete();
        }
    }

    private async Task ReceiveMonitorEvent(ProviderState state, bool watch, MonitorEvent message)
    {
        if (closing) return;
        var body = message.Body;
        if (message.Type is "sample" or "collection-error")
        {
            if (message.Revision <= state.QuotaRevision) return;
            state.QuotaRevision = message.Revision;
            state.ManualRefreshPending = false;
            var sample = QuotaSample.From(body, watch, state.Kind);
            if (body.Get("accountScope").ValueKind != JsonValueKind.Undefined && body.Text("accountScope") != state.AccountScope)
                await ChangeQuotaAccountAsync(state, body.Text("accountScope"), sample?.At ?? DateTimeOffset.UtcNow);
            if (sample is not null)
            {
                state.LatestSucceeded = true;
                state.LatestSample = sample;
                AddSample(state, sample);
                UpdateProviderLiveBadges(state, sample);
                RenderOverviewProvider(state, sample);
                if (!state.Stopping)
                    SetProviderStatus(state, state.Recording ? "En vivo" : watch ? "En pausa" : "Actualizado",
                        watch && !state.Recording ? MutedDot : Online);
            }
            else if (!state.Stopping)
            {
                state.LatestSucceeded = false;
                SetProviderStatus(state, state.LatestSample is null ? "Esperando lectura" : "Lectura anterior", Amber);
                if (state.LatestSample is { } last) RenderOverviewProvider(state, last);
            }
            if (state.Kind == activeProvider && ActivityAggregateView.IsVisible && SelectedProjectFilter() is null)
                RenderAccountQuotaKpi(IsWeeklyOnly(state) ? 10080 : analyticsBlockMinutes);
            UpdateButtons();
            return;
        }
        if (message.Type == "turn-detail")
        {
            if (state.TurnDetailRequest is not { } request || request.Revision != message.Revision ||
                request.Id != body.Text("requestId") || request.Key != body.Text("reference")) return;
            state.TurnDetailRequest = null;
            state.TurnDetail = body.Get("turn");
            state.TurnDetailRevision = message.Revision;
            state.TurnDetailError = state.TurnDetail.ValueKind == JsonValueKind.Object ? null : request.Key;
            if (state.Kind == activeProvider) UpdateSelectedInteractionDetail();
            return;
        }
        if (message.Type == "report-error" && body.Text("kind") == "turn-detail")
        {
            if (state.TurnDetailRequest is not { } request || request.Revision != message.Revision) return;
            state.TurnDetailRequest = null;
            state.TurnDetailError = request.Key;
            if (state.Kind == activeProvider) UpdateSelectedInteractionDetail();
            return;
        }
        if (message.Revision != state.QuotaRevision) return;

        switch (message.Type)
        {
            case "interaction-index":
                StoreInteractionIndex(state, body, message.Revision);
                break;
            case "analytics":
                state.CurrentAnalytics = body.Get("analytics");
                state.AnalyticsRevision = message.Revision;
                state.SourceEvidence = body;
                if (state.LatestSample is { } latest)
                {
                    RenderOverviewProvider(state, latest);
                    UpdateSourcesView(state, latest);
                }
                if (state.Kind == activeProvider && ActivityPanel.IsVisible && ActivityAggregateView.IsVisible)
                {
                    RenderCostAnalytics();
                    RenderAnalyticsPage();
                }
                if (IsVersusVisible) RenderVersus();
                break;
            case "analysis-error":
            case "report-error":
                if (body.Text("kind") != "analytics") state.PendingSession = null;
                if (state.Kind == activeProvider)
                    SetChatStatus("El análisis no se actualizó. La lectura de cuota se actualiza por separado.");
                break;
        }
    }

    private async Task ChangeQuotaAccountAsync(ProviderState state, string? scope, DateTimeOffset before)
    {
        state.AccountScope = scope;
        state.LatestSample = null;
        state.LatestSucceeded = false;
        state.Samples.Clear();
        state.CurrentInteractions = default;
        state.CurrentAnalytics = default;
        state.AnalyticsRevision = 0;
        state.SourceEvidence = default;
        state.AvailableSessions = [];
        state.PendingSession = null;
        state.SelectedProject = "*";
        state.SelectedChatFilter = "*";
        state.SelectedChatBlock = null;
        state.PromptDetailOpen = false;
        state.ChatRevision = 0;
        state.TurnDetail = default;
        state.TurnDetailRequest = null;
        state.TurnDetailError = null;
        hierarchySelections[state.Kind].ResetAll();
        if (state.Kind == activeProvider)
        {
            updatingSessionPicker = true;
            try
            {
                ProjectPicker.ItemsSource = null;
                SessionPicker.ItemsSource = null;
            }
            finally { updatingSessionPicker = false; }
            SyncActivityScopeVisibility();
            RenderInteractions();
            RenderAnalyticsPage();
        }
        if (scope is not null)
        {
            try
            {
                var saved = await Collector.LoadSavedAsync(state.Kind, scope);
                state.Samples.AddRange(saved.Where(s => s.At < before).DistinctBy(s => s.At));
                state.LatestSample = state.Samples.LastOrDefault();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A live reading is usable even when saved readings cannot be loaded.
            }
        }
        var visible = state.LatestSample ?? new QuotaSample(default, default, false, state.Kind);
        UpdateProviderLiveBadges(state, visible);
        RenderOverviewProvider(state, visible);
        state.HistoryDirty = true;
        if (state.Kind == overviewChartProvider)
        {
            RefreshHistoryIfVisible();
            if (OverviewPanel.IsVisible) ChartRenderer.DrawQuotaChart(OverviewChart, OverviewEmpty, state);
        }
    }

    private void UpdateProviderLiveBadges(ProviderState state, QuotaSample sample)
    {
        if (state.Kind == ProviderKind.Codex)
        {
            var left5h = sample.Left(300);
            var leftWeek = sample.Left(10080);
            state.SubLabel = left5h.HasValue
                ? $"{Percent(left5h)} disp. (5 h)" + (leftWeek.HasValue ? $" · {Percent(leftWeek)} sem." : "")
                : leftWeek.HasValue ? $"{Percent(leftWeek)} disp. (semanal)"
                : "Conectado";
            if (ActProvCodexSub is not null) ActProvCodexSub.Text = state.SubLabel;
            if (ActCodexPlanText is not null)
                ActCodexPlanText.Text = FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, ProviderKind.Codex);
        }
        else
        {
            var gem5h = sample.Left(300, "gemini");
            var gemW = sample.Left(10080, "gemini");
            var alt5h = sample.Left(300, "claude_gpt");
            var reqs = sample.Root.Get("tokenRecords").Get("sameAccount").Count("observedRequests");
            state.SubLabel = gem5h.HasValue
                ? $"Gemini {Percent(gem5h)} disp. (5 h)" + (alt5h.HasValue ? $" · Claude/GPT {Percent(alt5h)}" : "")
                : gemW.HasValue ? $"Gemini {Percent(gemW)} disp. (sem.)"
                : $"{Number(reqs)} pasos (24 h)";
            if (ActProvAgSub is not null) ActProvAgSub.Text = state.SubLabel;
            if (ActAgPlanText is not null)
                ActAgPlanText.Text = sample.IsWeeklyOnly ? "Solo semanal" : "Gemini & Claude/GPT";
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
        foreach (var state in running) state.Stopping = true;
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
        ProjectPicker.IsEnabled = SessionPicker.IsEnabled = state.WatchProcess && state.Active is not null && !state.Stopping && !closing;
        if (activePage == "overview")
        {
            var all = providers.Values.ToArray();
            var anyStopping = all.Any(s => s.Stopping);
            var anyRecording = all.Any(s => s.Recording);
            var canRefresh = all.Any(s => !s.Stopping && !s.ManualRefreshPending && (!s.Busy || (s.WatchProcess && s.Active is not null)));
            var canToggle = all.Any(s => !s.Stopping && (!s.Busy || (s.WatchProcess && s.Active is not null)));
            RefreshButton.IsEnabled = !closing && canRefresh;
            RecordButton.IsEnabled = !closing && canToggle;
            RecordButton.Content = anyStopping ? "Cerrando…" : anyRecording ? "Pausar" : "Reanudar";
        }
        else
        {
            RefreshButton.IsEnabled = !closing && !state.Stopping && !state.ManualRefreshPending && (!state.Busy || (state.WatchProcess && state.Active is not null));
            RecordButton.IsEnabled = !closing && !state.Stopping && (!state.Busy || (state.WatchProcess && state.Active is not null));
            RecordButton.Content = state.Stopping ? "Cerrando…" : state.Recording ? "Pausar" : "Reanudar";
        }
    }

    private void SetProviderStatus(ProviderState state, string message, Brush color)
    {
        state.StatusMessage = message;
        state.StatusColor = color;
        if (state.Kind == ProviderKind.Codex)
        {
            if (ActProvCodexDot is not null) ActProvCodexDot.Fill = color;
            if (OvCodexDot is not null) OvCodexDot.Fill = color;
            if (OvCodexMeta is not null)
                OvCodexMeta.Text = state.LatestSample is { } cs ? $"{message} · {ClockTime(cs.At)}" : message;
        }
        else
        {
            if (ActProvAgDot is not null) ActProvAgDot.Fill = color;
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
        var profiles = state.LatestSucceeded && state.QuotaRevision == state.AnalyticsRevision &&
            (!state.WatchProcess || state.Recording) && sample.AccountScope is not null &&
            sample.At >= DateTimeOffset.UtcNow.AddSeconds(-2 * Collector.IntervalSeconds)
            ? state.CurrentAnalytics.Rows("promptQuota").ToArray() : [];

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
    }

    private static void SetAutonomyEstimate(JsonElement[] profiles, string pool, int minutes, QuotaSample sample, TextBlock text)
    {
        var profile = profiles.FirstOrDefault(row => row.Text("pool") == pool && row.Count("minutes") == minutes);
        var count = profile.Count("count") ?? 0;
        var left = sample.Left(minutes, pool == "codex" ? null : pool);
        var low = profile.Number("low");
        var high = profile.Number("high");
        text.Visibility = left.HasValue && profiles.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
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
            text.Text = "Sin rango estimable";
            text.ToolTip = $"El cuartil inferior de {Number(count)} prompts medidos es 0 %. Se necesita más resolución para acotar la estimación." + validationText;
            return;
        }
        var more = (long)Math.Floor(left.Value / low.Value);
        text.Text = fewer == more ? $"≈ {Number(fewer)} prompts restantes" : $"≈ {Number(fewer)}–{Number(more)} prompts restantes";
        text.ToolTip = $"Baja típica por prompt: {Percent(profile.Number("typical"))}. Rango basado en el 50 % central de {Number(count)} prompts aislados con lecturas comparables (últimos 30 días). Si aplican ambas ventanas, rige la que se agote primero." + validationText;
    }

    private void UpdateSourcesView(ProviderState state, QuotaSample sample)
    {
        var isCodex = state.Kind == ProviderKind.Codex;
        var evidence = state.SourceEvidence;
        var coverage = evidence.Get("historyCoverage");
        var read = coverage.Count("scannedFiles");
        var discovered = coverage.Count("discoveredFiles");
        var tokenRecords = evidence.Get("tokenRecords");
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
                + (sample.AccountScope is null ? "Cuenta sin verificar. La cuota disponible corresponde a la lectura indicada.\n" : "")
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
        QuotaBlocksChartTitle.Text = projectFilter is not null
            ? $"¿Cuándo consumiste más en «{projectFilter}»?"
            : "¿Cuándo consumiste más?";

        if (analyticsRankMode == "tree")
        {
            UsageRankingTitle.Text = projectFilter is not null
                ? $"Desglose por ventanas · {projectFilter}"
                : "Desglose por ventanas de cuota";
            UsageRankingHint.Text = "";
            UsageRankingHint.Visibility = Visibility.Collapsed;
            UsageRankingTableWrap.Visibility = Visibility.Collapsed;
            UsageHierarchyContainer.Visibility = Visibility.Visible;
            var weekly = minutes == 10080;
            var weeks = HierarchyRenderer.VisibleWeeks(period.Rows("quotaHierarchy"), projectFilter, weekly);
            var sel = hierarchySelections[activeProvider];
            HierarchyRenderer.Render(UsageHierarchyPanel, UsageHierarchyEmpty, weeks, sel,
                showPool: activeProvider == ProviderKind.Antigravity,
                onSelectionChanged: RenderUsageRanking,
                weekly: weekly,
                projectFilter: projectFilter,
                onOpenChat: OpenChatFromExplorer);
            DrawUsageQuotaChart(period, minutes, projectFilter);
            return;
        }

        UsageHierarchyContainer.Visibility = Visibility.Collapsed;
        UsageRankingHint.Visibility = Visibility.Visible;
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
        var isAntigravity = activeProvider == ProviderKind.Antigravity;
        UsageRankingTitle.Text = (isChats ? $"Chats con mayor consumo ({winLabel})" : $"Prompts que más bajaron la cuota ({winLabel})")
            + (projectFilter is not null ? $" · {projectFilter}" : "");
        UsageRankingTitleCol.Header = isChats ? "Chat" : "Prompt";
        UsageRankingProjectCol.Visibility = projectFilter is null ? Visibility.Visible : Visibility.Collapsed;
        UsageRankingPoolCol.Visibility = isAntigravity ? Visibility.Visible : Visibility.Collapsed;
        UsageRankingDrop.Header = isChats ? "Pico en 1 ventana" : "Bajó";
        UsageRankingPromptsCol.Visibility = isChats ? Visibility.Visible : Visibility.Collapsed;
        UsageRankingDetailCol.Header = isChats ? "Ventanas usadas" : "Modelo";
        UsageRankingDate.Header = isChats ? "Última actividad" : "Enviado";
        UsageRankingTableWrap.Visibility = allRows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UsageRankingHint.Text = allRows.Length == 0
            ? $"Todavía no hay bajas medibles en la ventana {winLabel} para este filtro."
            : isChats
                ? "Ordenado por el mayor consumo dentro de una única ventana real (0–100 %, sin sumar reinicios). Hacé clic en cualquier chat para abrirlo."
                : "Prompts individuales con mayor baja aislada observada. Hacé clic en una fila para abrir su chat.";

        var (pagedRows, _, _, _) = Current.RankingPager.Slice(allRows);
        UsageRankingGrid.ItemsSource = pagedRows.Select(row =>
        {
            var prmCount = row.Count("prompts") ?? 0;
            string detail;
            string? detailHint = null;
            if (isChats)
            {
                var wins = row.Count("blocks") ?? 1;
                var avgWin = row.Number("avgBlockDrop");
                detail = wins > 1
                    ? $"{wins} {(minutes == 10080 ? "semanas" : "ventanas")} · prom. {Percent(avgWin)}"
                    : (minutes == 10080 ? "1 semana" : "1 ventana");
                detailHint = minutes == 10080
                    ? "Cantidad de semanas distintas en las que usaste este chat (solo 1 está en curso ahora)."
                    : "Cantidad de ventanas históricas de 5 h distintas en las que usaste este chat (solo 1 está en curso ahora).";
            }
            else
            {
                detail = row.Text("model") ?? "—";
            }
            return new RankingRow(
                row.Text("session"),
                isChats ? (row.Text("title") ?? "—") : CleanPromptPreview(row.Text("title")),
                row.Text("project") ?? "Sin proyecto",
                SessionQuotaPool(row),
                Percent(row.Number("drop")),
                isChats ? Number(prmCount) : "—",
                detail,
                detailHint,
                row.Date("at") is { } at ? LocalTime(at) : "—");
        }).ToArray();

        Paginator.RenderBar(UsageRankingPagerBar, UsageRankingPager, UsageRankingPageInfo,
            allRows.Length, Current.RankingPager, Paginator.TableSizes, RenderUsageRanking,
            allRows.Length > 0 ? "Hacé clic en una fila para abrir el chat." : null);
        DrawUsageQuotaChart(period, minutes, projectFilter);
    }

    private IEnumerable<JsonElement> GetScopedQuotaBlocks(JsonElement period, int minutes, string? projectFilter)
    {
        if (projectFilter is null)
            return period.Rows("quotaBlocks").FirstOrDefault(row => row.Count("minutes") == minutes).Rows("blocks");

        var weekly = minutes == 10080;
        var weeks = HierarchyRenderer.VisibleWeeks(period.Rows("quotaHierarchy"), projectFilter, weekly);
        var windows = weekly ? weeks.Where(w => w.Get("hasOfficialWeek").ValueKind == JsonValueKind.True)
            : weeks.SelectMany(w => HierarchyRenderer.VisibleBlocks(w, projectFilter));
        var metric = weekly ? "dropWeek" : "drop5h";
        var rows = windows.SelectMany(w => (weekly ? HierarchyRenderer.WeekProjects(w, projectFilter)
            : w.Rows("projects").Where(p => string.Equals(p.Text("project"), projectFilter, StringComparison.OrdinalIgnoreCase)))
            .Select(p => new
            {
                pool = w.Text("pool"), startsAt = w.Text("startsAt"), endsAt = w.Text("endsAt"), resetsAt = w.Text("resetsAt"),
                windowId = w.Text("windowId"),
                active = HierarchyRenderer.IsCurrent(w),
                usedPct = p.Number(metric), accountUsedPct = w.Number("usedPct"), prompts = p.Count("prompts"),
                exactPp = p.Number(weekly ? "exactWeekPp" : "exact5hPp"),
                partialPp = p.Number(weekly ? "partialWeekPp" : "partial5hPp"),
                chats = p.Rows("chats").Select(c => new { title = c.Text("title"), drop = c.Number(metric), prompts = c.Count("prompts") })
                    .Where(c => c.drop.HasValue).Take(6),
            }));
        return JsonSerializer.SerializeToElement(rows).EnumerateArray().ToArray();
    }

    private void DrawUsageQuotaChart(JsonElement period, int minutes, string? projectFilter)
    {
        if (!QuotaBlocksChart.IsVisible) return;
        var selection = hierarchySelections[activeProvider];
        var key = analyticsRankMode == "tree" ? (minutes == 10080 ? selection.WeekKey : selection.BlockKey) : null;
        ChartRenderer.DrawQuotaBlocksChart(QuotaBlocksChart, QuotaBlocksEmpty, QuotaBlocksSubtitle,
            GetScopedQuotaBlocks(period, minutes, projectFilter), minutes, key, projectFilter is not null,
            block => SelectBlockFromChart(block, minutes));
    }

    private void RenderAnalyticsPage()
    {
        RenderUsageRanking();
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        if (period.ValueKind != JsonValueKind.Object)
        {
            KpiPeakValue.Text = KpiPromptValue.Text = KpiActivityValue.Text = "—";
            KpiPeakSub.Text = KpiPromptSub.Text = KpiActivitySub.Text = "";
            if (SelectedProjectFilter() is null)
                RenderAccountQuotaKpi(IsWeeklyOnly(Current) ? 10080 : analyticsBlockMinutes);
            else
            {
                KpiLiveTitle.Text = "Cuota del proyecto";
                KpiLiveValue.Text = "—";
                KpiLiveSub.Text = "Esperando análisis";
            }
            ModelEffortGrid.ItemsSource = null;
            ModelEffortPagerBar.Visibility = Visibility.Collapsed;
            QuotaBlocksChart.Children.Clear();
            QuotaBlocksEmpty.Visibility = Visibility.Visible;
            ModelComparisonChart.Children.Clear();
            ContextImpactChart.Children.Clear();
            EffortImpactChart.Children.Clear();
            return;
        }

        var weeklyOnly = IsWeeklyOnly(Current);
        var activeMinutes = weeklyOnly ? 10080 : analyticsBlockMinutes;
        var winWord = activeMinutes == 10080 ? "semana" : "ventana de 5 h";
        var winWordPlural = activeMinutes == 10080 ? "semanas" : "ventanas";
        var projectFilter = SelectedProjectFilter();
        var qa = period.Get("quotaAverages");
        var blockRows = GetScopedQuotaBlocks(period, activeMinutes, projectFilter).ToArray();
        var blockUsed = blockRows.Select(b => b.Number("usedPct") ?? 0).Where(v => v > 0).ToArray();

        // KPI 1: Current Active Window (live status or this project's usage in the live window)
        var liveBlock = blockRows.FirstOrDefault(b => b.Get("active").ValueKind == JsonValueKind.True);
        if (projectFilter is not null)
        {
            KpiLiveTitle.Text = activeMinutes == 10080 ? "Semana en curso (proyecto)" : "Ventana en curso (proyecto)";
            if (liveBlock.ValueKind == JsonValueKind.Object)
            {
                var used = liveBlock.Number("usedPct");
                var prm = liveBlock.Count("prompts") ?? 0;
                KpiLiveValue.Text = used.HasValue ? Percent(used) : "Sin baja medida";
                KpiLiveSub.Text = prm > 0
                    ? $"{Number(prm)} {(prm == 1 ? "prompt" : "prompts")} en la ventana actual"
                    : "Sin consumo atribuido ahora";
            }
            else
            {
                KpiLiveValue.Text = "—";
                KpiLiveSub.Text = "Sin actividad en la ventana actual";
            }
        }
        else RenderAccountQuotaKpi(activeMinutes);

        // KPI 2: Peak in 1 real window + average across observed windows
        KpiPeakTitle.Text = projectFilter is not null
            ? $"Pico de «{projectFilter}»"
            : $"Pico en 1 {winWord}";
        if (blockUsed.Length > 0)
        {
            KpiPeakValue.Text = Percent(blockUsed.Max());
            KpiPeakSub.Text = $"Prom. {Percent(blockUsed.Average())} en {blockUsed.Length} {(blockUsed.Length == 1 ? winWord : winWordPlural)}";
        }
        else
        {
            KpiPeakValue.Text = "—";
            KpiPeakSub.Text = $"Sin {winWordPlural} con consumo medido";
        }

        // KPI 3: Typical cost per prompt (plain, actionable)
        if (projectFilter is not null)
        {
            var weeks = period.Rows("quotaHierarchy").ToArray();
            var projTurns = (activeMinutes == 10080
                    ? weeks.SelectMany(w => HierarchyRenderer.WeekProjects(w, projectFilter))
                    : weeks.SelectMany(w => w.Rows("blocks5h").SelectMany(b => b.Rows("projects"))))
                .Where(p => string.Equals(p.Text("project") ?? "Sin proyecto", projectFilter, StringComparison.OrdinalIgnoreCase))
                .SelectMany(p => p.Rows("chats")).SelectMany(c => c.Rows("items")).ToArray();
            var drops = projTurns.Where(t => t.Text(activeMinutes == 10080 ? "statusWeek" : "status5h") == "observed")
                .Select(t => activeMinutes == 10080 ? t.Number("dropWeek") : t.Number("drop5h"))
                .Where(d => d.HasValue).Select(d => d!.Value).ToArray();
            KpiPromptTitle.Text = activeMinutes == 10080 ? "Promedio / prompt (sem.)" : "Promedio / prompt (5 h)";
            KpiPromptValue.Text = drops.Length > 0 ? Percent(drops.Average()) : "—";
            KpiPromptSub.Text = drops.Length > 0
                ? $"Medido en {Number(drops.Length)} {(drops.Length == 1 ? "prompt" : "prompts")}"
                : "Sin bajas aisladas en este proyecto";
        }
        else
        {
            var avg5hTurn = qa.Number("avg5hPerTurnPp");
            var m5hTurns = qa.Count("measured5hTurns") ?? 0;
            var avgWTurn = qa.Number("avgWeekPerTurnPp");
            var mWTurns = qa.Count("measuredWeekTurns") ?? 0;
            var useWeek = weeklyOnly || activeMinutes == 10080;
            KpiPromptTitle.Text = useWeek ? "Promedio / prompt (sem.)" : "Promedio / prompt (5 h)";
            var mainAvg = useWeek ? avgWTurn : avg5hTurn;
            var mainCount = useWeek ? mWTurns : m5hTurns;
            KpiPromptValue.Text = mainAvg.HasValue ? Percent(mainAvg) : "—";
            KpiPromptSub.Text = mainCount > 0
                ? $"{Number(mainCount)} prompts medidos" + (!useWeek && avgWTurn.HasValue ? $" · {Percent(avgWTurn)} sem." : "")
                : "Dejá el monitor abierto para medir";
        }

        // KPI 4: Period activity (chats, prompts, tokens / cache / API equiv)
        var rows = period.Rows("byModelEffort").ToList();
        if (projectFilter is not null)
        {
            var projSessions = Current.AvailableSessions
                .Count(s => s.ProjectReference == ((ProjectPicker.SelectedItem as ProjectOption)?.Reference ?? "*"));
            var projPrompts = blockRows.Sum(b => b.Count("prompts") ?? 0);
            KpiActivityTitle.Text = $"Actividad · {projectFilter}";
            KpiActivityValue.Text = $"{Number(projSessions)} {(projSessions == 1 ? "chat" : "chats")}";
            KpiActivitySub.Text = projPrompts > 0
                ? $"{Number(projPrompts)} prompts en {blockRows.Length} {(blockRows.Length == 1 ? winWord : winWordPlural)}"
                : "Elegí un chat arriba para ver sus prompts";
        }
        else
        {
            var chatCount = qa.Count("sessionCount") ?? 0;
            var promptCount = period.Count("observedQuestions") ?? 0;
            var measuredTokens = period.Count("tokenSamples") ?? 0;
            var tokensText = measuredTokens == 0 ? "Sin tokens" : $"{ShortNumber(period.Count("tokensObserved"))} tok";
            var hitRate = period.Get("apiCost").Number("cacheHitRatePct");
            KpiActivityTitle.Text = "Actividad del período";
            KpiActivityValue.Text = $"{Number(chatCount)} chats · {Number(promptCount)} pr.";
            KpiActivitySub.Text = tokensText + (hitRate.HasValue ? $" · caché {hitRate.Value.ToString("0.#", Locale)} %" : "");
        }

        var formattedModels = FormatComparisonRows(rows);
        var (pagedModels, _, _, _) = Current.ModelEffortPager.Slice(formattedModels);
        ModelEffortGrid.ItemsSource = pagedModels;
        Paginator.RenderBar(ModelEffortPagerBar, ModelEffortPager, ModelEffortPageInfo,
            formattedModels.Count, Current.ModelEffortPager, Paginator.CompactTableSizes, RenderAnalyticsPage);

        if (ContextImpactChart.IsVisible)
            ChartRenderer.DrawContextImpactChart(ContextImpactChart, ContextImpactEmpty, ContextImpactInsight, period.Rows("contextBuckets"));
        if (EffortImpactChart.IsVisible)
            ChartRenderer.DrawEffortComparisonChart(EffortImpactChart, EffortImpactEmpty, EffortImpactInsight, period.Rows("byEffort"));
        if (ModelComparisonChart.IsVisible)
            ChartRenderer.DrawModelComparisonChart(ModelComparisonChart, ModelComparisonEmpty, rows, activeComparisonMetric);
    }

    private void RenderAccountQuotaKpi(int minutes)
    {
        var sample = Current.LatestSample;
        var pool = activeProvider == ProviderKind.Antigravity ? "gemini" : null;
        var left = sample?.Left(minutes, pool);
        var duration = minutes == 10080 ? "Semanal" : "5 h";
        var group = pool is null ? "" : "Gemini · ";
        KpiLiveTitle.Text = group + duration;
        if (left is null)
        {
            KpiLiveValue.Text = "—";
            KpiLiveSub.Text = "Esperando lectura";
            return;
        }
        KpiLiveValue.Text = $"{Percent(Math.Clamp(100 - left.Value, 0, 100))} usado";
        var reset = sample?.Window(minutes, pool).Date("resetsAt");
        KpiLiveSub.Text = !Current.LatestSucceeded || (sample is not null && sample.At.AddSeconds(2 * Collector.IntervalSeconds) < DateTimeOffset.UtcNow)
            ? $"Lectura anterior · {ClockTime(sample!.At)}"
            : $"{Percent(left)} disp." + (reset.HasValue ? $" · {FormatCountdown(reset.Value)}" : "");
    }

    private void SelectBlockFromChart(JsonElement clickedBlock, int minutes)
    {
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        if (period.ValueKind != JsonValueKind.Object) return;
        var project = SelectedProjectFilter();
        var weekly = minutes == 10080;
        var weeks = HierarchyRenderer.VisibleWeeks(period.Rows("quotaHierarchy"), project, weekly);
        var selection = hierarchySelections[activeProvider];
        selection.WeekPager.PageSize = activeProvider == ProviderKind.Antigravity ? 2 : 3;
        var key = HierarchyRenderer.WindowKey(clickedBlock, minutes);
        for (var w = 0; w < weeks.Length; w++)
        {
            var week = weeks[w];
            var blockIndex = weekly ? -1 : Array.FindIndex(HierarchyRenderer.VisibleBlocks(week, project),
                block => HierarchyRenderer.WindowKey(block, minutes) == key);
            if (weekly ? HierarchyRenderer.WindowKey(week, minutes) != key : blockIndex < 0) continue;

            selection.WeekKey = HierarchyRenderer.WindowKey(week, 10080);
            selection.WeekPager.Page = w / selection.WeekPager.PageSize;
            selection.BlockKey = weekly ? null : key;
            selection.BlockPager.Page = weekly ? 0 : blockIndex / selection.BlockPager.PageSize;
            selection.ChatFilterKey = null;
            selection.PromptPager.Reset();
            analyticsRankMode = "tree";
            RenderUsageRanking();
            return;
        }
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
        var formattedComp = FormatComparisonRows(compRows);
        var (pagedComp, _, _, _) = Current.SessionCompPager.Slice(formattedComp);
        SessionCompGrid.ItemsSource = pagedComp;
        Paginator.RenderBar(SessionCompPagerBar, SessionCompPager, SessionCompPageInfo,
            formattedComp.Count, Current.SessionCompPager, Paginator.CompactTableSizes, RenderSessionComparison);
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

    private void StoreInteractionIndex(ProviderState state, JsonElement details, long revision)
    {
        if (state.SessionSelectionId != details.Text("selectionId")) return;
        state.PendingSession = null;
        state.ChatRevision = revision;
        state.TurnDetailError = null;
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
        if (state.Kind == activeProvider) RenderInteractionIndex(state);
    }

    private void RenderInteractionIndex(ProviderState state)
    {
        var details = state.CurrentInteractions;
        if (details.ValueKind != JsonValueKind.Object) return;
        var actual = details.Text("selectedSession");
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
            state.WatchProcess && state.Active is not null && !state.Stopping && !closing)
            _ = RequestSession(state, session);
        else if (IsSingleChatSelected())
            RenderInteractions();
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
        state.RankingPager.Reset();
        state.ModelEffortPager.Reset();
        hierarchySelections[activeProvider].ResetAll();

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
        state.ChatBlocksPager.Reset();
        state.PromptsPager.Reset();
        state.ToolsPager.Reset();
        state.RequestsPager.Reset();
        state.SessionCompPager.Reset();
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
        if (!state.WatchProcess || state.Stopping || state.Active is not { } process) return;
        var previousSelectionId = state.SessionSelectionId;
        var selectionId = (++sessionSelectionSequence).ToString(System.Globalization.CultureInfo.InvariantCulture);
        state.SessionSelectionId = selectionId;
        state.PendingSession = session.Reference;
        state.TurnDetail = default;
        state.TurnDetailRequest = null;
        state.TurnDetailError = null;
        SetChatStatus("Cargando chat…");
        InteractionCoverage.Text = "";
        InteractionsGrid.ItemsSource = null;
        SessionQuotaCard.Visibility = Visibility.Collapsed;
        RenderSessionComparison();
        try
        {
            await SendMonitorCommandAsync(state, process, $"session {session.Reference} {selectionId}");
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
            if (sender == InteractionFilter) Current.ChatBlocksPager.Reset();
            Current.PromptsPager.Reset();
            RenderInteractions();
        }
    }

    private void SearchInteractions(object sender, TextChangedEventArgs e)
    {
        if (InteractionsGrid is not null && Current.PendingSession is null)
        {
            Current.PromptsPager.Reset();
            RenderInteractions();
        }
    }

    private string? SelectedChatQuotaPool() => activeProvider == ProviderKind.Codex ? null
        : ChatQuotaPoolPicker.SelectedIndex == 1 ? "claude_gpt" : "gemini";

    private void ChangeChatQuotaPool(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSessionPicker || InteractionsGrid is null || Current.PendingSession is not null) return;
        Current.SelectedChatBlock = null;
        Current.ChatBlocksPager.Reset();
        Current.PromptDetailOpen = false;
        FilterInteractions(sender, e);
    }

    private static IEnumerable<string> ChatTurnPools(JsonElement turn)
    {
        var measured = turn.Rows("quota").Select(q => q.Text("pool")).OfType<string>().Distinct().ToArray();
        if (measured.Length > 0) return measured;
        return turn.Rows("configuredModels").Where(m => m.ValueKind == JsonValueKind.String)
            .Select(m => m.GetString()!).Select(model =>
                model.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ? "gemini" :
                model.Contains("Claude", StringComparison.OrdinalIgnoreCase) ||
                model.Contains("GPT", StringComparison.OrdinalIgnoreCase) ? "claude_gpt" : null)
            .OfType<string>().Distinct();
    }

    private void RenderInteractions()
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
        SetChatStatus(state.Kind == ProviderKind.Antigravity && state.LatestSample?.AccountScope is null
            ? "Cuenta sin verificar. La cuota disponible se muestra en Resumen."
            : state.CurrentInteractions.Get("projectCatalogStale").ValueKind == JsonValueKind.True
                ? "Catálogo de proyectos pendiente de actualizar." : null);
        SyncWindowMode(state);
        var allTurns = state.CurrentInteractions.Rows("turns").ToArray();

        if (state.SelectedChatBlockSession != session.Reference)
        {
            state.SelectedChatBlockSession = session.Reference;
            state.SelectedChatBlock = null;
            state.ChatBlocksPager.Reset();
            state.PromptsPager.Reset();
            state.ToolsPager.Reset();
            state.RequestsPager.Reset();
            state.SessionCompPager.Reset();
            state.PromptDetailOpen = false;
            if (state.Kind == ProviderKind.Antigravity)
            {
                var preferredPool = allTurns.SelectMany(ChatTurnPools).FirstOrDefault();
                var wasUpdating = updatingSessionPicker;
                updatingSessionPicker = true;
                try { ChatQuotaPoolPicker.SelectedIndex = preferredPool == "claude_gpt" ? 1 : 0; }
                finally { updatingSessionPicker = wasUpdating; }
            }
        }

        var questions = InteractionFilter.SelectedIndex != 1;
        var pool = SelectedChatQuotaPool();
        var scopedTurns = allTurns.Where(turn =>
            {
                if (pool is null) return true;
                var groups = ChatTurnPools(turn).ToArray();
                return groups.Length == 0 || groups.Contains(pool);
            }).ToArray();
        var typedTurns = scopedTurns.Where(turn => (turn.Text("kind") == "question") == questions).ToArray();
        var quotaHistory = state.CurrentInteractions.Get("sessionQuotaHistory");
        var showShort = !IsWeeklyOnly(state) || quotaHistory.Rows("blocks").Any(b => pool is null || b.Text("pool") == pool);
        RenderChatSummaryStrip(state, scopedTurns, quotaHistory, pool, showShort);
        PromptDrop5hColumn.Visibility = showShort ? Visibility.Visible : Visibility.Collapsed;
        if (!showShort && interactionSortColumn == nameof(InteractionRow.ShortQuota))
        {
            interactionSortColumn = nameof(InteractionRow.At);
            interactionSortDirection = ListSortDirection.Descending;
        }
        var block = RenderSessionQuota(state, quotaHistory, typedTurns.Length, questions, pool, showShort);

        var activeBlock = state.SelectedChatBlock;
        var query = SearchBox.Text?.Trim();
        var selected = (InteractionsGrid.SelectedItem as InteractionRow)?.Key;
        var shortTurns = WindowTurns(block.Get("short"));
        var weekWindows = activeBlock?.Minutes == 10080 ? new[] { block } : block.Rows("weekly").ToArray();
        var weeklyTurns = weekWindows.SelectMany(w => w.Rows("turns").Select(turn => (
            Turn: turn, Reset: w.Date("resetsAt")))).ToLookup(r => r.Turn.Text("reference") ?? "");

        var filteredTurns = activeBlock is not null
            ? typedTurns.Where(t => t.Text("reference") is { } id &&
                (activeBlock.Minutes == 300 ? shortTurns.ContainsKey(id) : weeklyTurns.Contains(id)))
            : typedTurns;

        var rawRows = filteredTurns.Select(turn =>
        {
            var id = turn.Text("reference") ?? "";
            return SessionRow(turn, pool, questions, showShort, activeBlock is not null,
                shortTurns.GetValueOrDefault(id), weeklyTurns[id].ToArray());
        });

        if (!string.IsNullOrEmpty(query))
        {
            rawRows = rawRows.Where(row =>
                row.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Model.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Raw.Rows("messages").Any(m => m.Text("preview")?.Contains(query, StringComparison.OrdinalIgnoreCase) == true));
        }

        var allRows = OrderInteractions(rawRows);
        var (pageRowsArr, totalPromptPages, _, _) = state.PromptsPager.Slice(allRows);
        var pageRows = pageRowsArr.ToList();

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

        // Unified coherent pagination (compact page numbers on top + full range & 20/50/100 selector at bottom)
        PromptsPagerTop.Children.Clear();
        if (totalPromptPages > 1)
        {
            PromptsPagerTop.Children.Add(Paginator.BuildCompact(state.PromptsPager.Page, totalPromptPages, p =>
            {
                state.PromptsPager.Page = p;
                state.PromptDetailOpen = false;
                RenderInteractions();
            }));
        }
        Paginator.RenderBar(PromptsPagerBottomBar, PromptsPagerBottom, PromptsPageHint,
            allRows.Count, state.PromptsPager, Paginator.LargeTableSizes,
            () => { state.PromptDetailOpen = false; RenderInteractions(); },
            allRows.Count > 0 ? null : "El filtro no tiene resultados.");

        var count = allRows.Count;
        var chatCost = allRows.Where(r => r.CostUsd.HasValue).Sum(r => r.CostUsd!.Value);
        if (ChatPromptsHeading is not null)
            ChatPromptsHeading.Text = activeBlock is null
                ? (questions ? "Prompts del chat" : "Actividad automática del chat")
                : (questions ? "Prompts de la ventana" : "Actividad automática de la ventana");
        if (ClearBlockFilterBtn is not null)
            ClearBlockFilterBtn.Visibility = activeBlock is not null ? Visibility.Visible : Visibility.Collapsed;
        InteractionCoverage.Text = $"{Number(count)} {(questions ? count == 1 ? "prompt" : "prompts" : count == 1 ? "ejecución automática" : "ejecuciones automáticas")}"
            + (activeBlock is not null ? $" · {activeBlock.Label}" : "")
            + (session.Partial ? " · Parcial" : "");
        InteractionCoverage.ToolTip = chatCost > 0 ? $"Costo API de las filas visibles · {Money(chatCost)}" : null;
        RenderSessionComparison();
    }

    private void RenderChatSummaryStrip(ProviderState state, JsonElement[] allTurns, JsonElement quotaHistory,
        string? pool, bool showShort)
    {
        if (ChatSumPromptsVal is null) return;
        var questionTurns = allTurns.Where(t => t.Text("kind") == "question").ToArray();
        var totalSteps = allTurns.Sum(t => t.Count("observedRequests") ?? 0);
        var totalTokens = allTurns.Sum(t => t.Count("tokensObserved") ?? 0);
        var totalIn = allTurns.Sum(t => t.Get("observedCounts").Count("input_tokens") ?? 0);
        var totalCache = allTurns.Sum(t => t.Get("observedCounts").Count("cached_input_tokens") ?? 0);
        var inputPool = state.Kind == ProviderKind.Codex ? totalIn : (totalIn + totalCache);
        var cachePct = inputPool > 0 ? (double?)Math.Round(100.0 * totalCache / inputPool, 1) : null;
        var totalUsd = allTurns.Select(t => t.Get("apiCost").Number("usd")).Where(u => u.HasValue).Sum(u => u!.Value);
        var hasUsd = allTurns.Any(t => t.Get("apiCost").Number("usd").HasValue);
        var models = allTurns.SelectMany(t => t.Rows("configuredModels").Where(m => m.ValueKind == JsonValueKind.String).Select(m => m.GetString()!))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        ChatSumPromptsVal.Text = Number(questionTurns.Length);
        ChatSumPromptsSub.Text = totalSteps > 0 ? $"{Number(totalSteps)} pasos totales al modelo" : "Sin pasos registrados";

        var weeklyOnly = !showShort;
        var blocks = (weeklyOnly ? quotaHistory.Rows("weeks") : quotaHistory.Rows("blocks"))
            .Where(b => pool is null || b.Text("pool") == pool)
            .Select(b => (weeklyOnly ? b : b.Get("short")).Get("questions"))
            .Where(q => q.Count("activities") is > 0).ToArray();
        var drops = blocks.Select(b => b.Number("deltaPp"))
            .Where(d => d.HasValue && d.Value > 0).Select(d => d!.Value).ToArray();
        ChatSumPeakVal.Text = drops.Length > 0 ? Percent(drops.Max()) : "—";
        ChatSumPeakSub.Text = blocks.Length > 0
            ? $"{blocks.Length} {(weeklyOnly ? (blocks.Length == 1 ? "semana" : "semanas") : (blocks.Length == 1 ? "ventana 5 h" : "ventanas 5 h"))} con actividad"
            : "Sin ventanas con baja medida";

        ChatSumTokensVal.Text = totalTokens > 0 ? ShortNumber(totalTokens) : "—";
        ChatSumTokensSub.Text = cachePct.HasValue ? $"Caché: {cachePct.Value.ToString("0.#", Locale)} %" : "Tokens acumulados";

        ChatSumApiVal.Text = hasUsd ? Money(totalUsd) : "—";
        ChatSumApiSub.Text = models.Length > 0
            ? (models.Length == 1 ? models[0] : $"{models[0]} (+{models.Length - 1})")
            : "Sin modelos detectados";
    }

    private void SetChatStatus(string? message)
    {
        ChatState.Text = message ?? "";
        ChatState.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private sealed record ChatQuotaEntry(ChatBlockSelection Selection, JsonElement Window, JsonElement Total)
    {
        public bool Active => Window.Get("active").ValueKind == JsonValueKind.True;
    }

    private static Dictionary<string, JsonElement> WindowTurns(JsonElement window) =>
        window.Rows("turns").ToDictionary(t => t.Text("reference") ?? "");

    private JsonElement RenderSessionQuota(ProviderState state, JsonElement summary, int turnCount,
        bool questions, string? pool, bool showShort)
    {
        ChatCurrentWindows.Children.Clear();
        ChatWindowHistory.Children.Clear();
        ChatBlocksModeBox.Visibility = showShort ? Visibility.Visible : Visibility.Collapsed;

        var useWeekly = !showShort || chatBlocksGranularity == 10080;
        var accent = (Brush)Application.Current.Resources["AccentPrimary"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        foreach (var button in new[] { ChatBlocks5hBtn, ChatBlocksWeekBtn })
        {
            var selected = (button == ChatBlocksWeekBtn) == useWeekly;
            button.Background = selected ? accent : Brushes.Transparent;
            button.Foreground = selected ? Brushes.White : muted;
        }

        SessionBlocksTitle.Text = (useWeekly ? "Uso semanal del chat" : "Uso del chat por ventana de 5 h")
            + (pool is null ? "" : pool == "gemini" ? " · Gemini" : " · Claude/GPT");
        var windows = useWeekly ? summary.Rows("weeks") : summary.Rows("blocks").Concat(summary.Rows("current"));
        var entries = windows.Where(w => pool is null || w.Text("pool") == pool)
            .Select(w =>
            {
                var total = (useWeekly ? w : w.Get("short")).Get(questions ? "questions" : "automatic");
                var label = useWeekly
                    ? HierarchyRenderer.FormatShortWeekRange(w.Date("startsAt"), w.Date("endsAt"))
                    : HierarchyRenderer.Format5hRange(w.Date("startsAt"), w.Date("endsAt"));
                var minutes = useWeekly ? 10080 : 300;
                var key = HierarchyRenderer.WindowKey(w, minutes);
                return new ChatQuotaEntry(new ChatBlockSelection(key, label, minutes), w, total);
            })
            .Where(entry => entry.Active || entry.Total.Count("activities") is > 0)
            .OrderByDescending(entry => entry.Window.Date("startsAt"))
            .ToArray();
        var selectedEntry = entries.FirstOrDefault(e => e.Selection.Key == state.SelectedChatBlock?.Key);
        if (state.SelectedChatBlock is not null && selectedEntry is null)
        {
            state.SelectedChatBlock = null;
            state.PromptsPager.Reset();
        }
        else if (selectedEntry is not null)
            state.SelectedChatBlock = selectedEntry.Selection;

        var surface = (Brush)Application.Current.Resources["BgSurfaceAlt"];
        var border = (Brush)Application.Current.Resources["BorderSubtle"];
        var primary = (Brush)Application.Current.Resources["TextPrimary"];
        var allSelected = state.SelectedChatBlock is null;
        AllBlocksPillBtn.Content = $"Todo el chat ({Number(turnCount)})";
        AllBlocksPillBtn.Background = allSelected ? accent : surface;
        AllBlocksPillBtn.Foreground = allSelected ? Brushes.White : primary;
        AllBlocksPillBtn.BorderBrush = allSelected ? accent : border;

        foreach (var entry in entries.Where(entry => entry.Active))
            ChatCurrentWindows.Children.Add(BuildChatWindow(entry, state, useWeekly, questions));

        var history = entries.Where(entry => !entry.Active).ToArray();
        var (page, _, _, _) = state.ChatBlocksPager.Slice(history);
        if (page.Length > 0)
        {
            ChatWindowHistory.Children.Add(new TextBlock
            {
                Text = "Historial · más reciente primero", Foreground = muted,
                FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(1, 5, 0, 5),
            });
            foreach (var entry in page)
                ChatWindowHistory.Children.Add(BuildChatWindow(entry, state, useWeekly, questions));
        }

        Paginator.RenderBar(ChatBlocksPagerBar, ChatBlocksPager, ChatBlocksPageInfo,
            history.Length, state.ChatBlocksPager, Paginator.BlockListSizes, () => RenderInteractions());
        SessionQuotaBlocksEmpty.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionQuotaCard.Visibility = Visibility.Visible;
        return selectedEntry?.Window ?? default;
    }

    private Button BuildChatWindow(ChatQuotaEntry entry, ProviderState state, bool weekly, bool questions)
    {
        var selected = state.SelectedChatBlock?.Key == entry.Selection.Key;
        var surface = (Brush)Application.Current.Resources[entry.Active || selected ? "BgSurfaceTint" : "BgSurfaceAlt"];
        var accent = (Brush)Application.Current.Resources[weekly ? "AccentSecondary" : "AccentPrimary"];
        var border = selected ? accent : (Brush)Application.Current.Resources[entry.Active ? "BorderTint" : "BorderSubtle"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var primary = (Brush)Application.Current.Resources["TextPrimary"];
        var total = entry.Total;
        var drop = total.Number("deltaPp");
        var used = total.Number("usedPct");
        var count = total.Count("activities") ?? 0;
        var measured = total.Count("measured") ?? 0;
        var partial = total.Count("partial") ?? 0;

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var dateColumn = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var dateLine = new StackPanel { Orientation = Orientation.Horizontal };
        dateLine.Children.Add(new TextBlock
        {
            Text = entry.Selection.Label, Foreground = primary, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (entry.Active) dateLine.Children.Add(HierarchyRenderer.CurrentBadge());
        dateColumn.Children.Add(dateLine);
        dateColumn.Children.Add(new TextBlock
        {
            Text = questions ? $"{Number(count)} {(count == 1 ? "prompt" : "prompts")}"
                : $"{Number(count)} {(count == 1 ? "ejecución" : "ejecuciones")}",
            Foreground = muted, FontSize = 11, Margin = new Thickness(0, 2, 0, 0),
        });
        header.Children.Add(dateColumn);

        var chatColumn = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        chatColumn.Children.Add(new TextBlock
        {
            Text = drop is > 0 ? $"Bajó {Percent(drop)} · este chat"
                : drop == 0 ? "0 % observado · este chat" : "Sin baja medida",
            Foreground = drop is > 0 ? accent : muted,
            FontSize = drop is > 0 ? 14 : 11.5, FontWeight = FontWeights.SemiBold,
        });
        if (!weekly)
        {
            var weeklyDrops = entry.Window.Rows("weekly").Select(p => p.Get(questions ? "questions" : "automatic").Number("deltaPp"))
                .Where(d => d.HasValue).ToArray();
            if (weeklyDrops.Length > 0)
                chatColumn.Children.Add(new TextBlock
                {
                    Text = weeklyDrops.Length == 1 ? $"Semanal · {Percent(weeklyDrops[0])}"
                        : $"Semanal · {string.Join(" / ", weeklyDrops.Select(Percent))}",
                    Foreground = muted, FontSize = 11, Margin = new Thickness(0, 2, 0, 0),
                    ToolTip = weeklyDrops.Length > 1 ? "La ventana de 5 h coincide con dos semanas de cuota." : null,
                });
        }
        Grid.SetColumn(chatColumn, 1);
        header.Children.Add(chatColumn);

        var account = new TextBlock
        {
            Text = used.HasValue ? $"{Percent(used)} usado en la cuenta" : "Cuenta sin lectura",
            Foreground = muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 0, 0),
        };
        Grid.SetColumn(account, 2);
        header.Children.Add(account);

        var body = new StackPanel();
        body.Children.Add(header);
        if ((entry.Active || selected) && used is > 0)
            body.Children.Add(HierarchyRenderer.QuotaBreakdown(total, "Baja medida de los turnos visibles de este chat. El resto incluye otros chats y actividad sin aislar."));

        var card = new Button
        {
            Content = body, Background = surface, BorderBrush = border, Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(0, 0, 0, 5), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = $"{Number(measured)} de {Number(count)} con baja medida" +
                (partial > 0 ? $" · {Number(partial)} {(partial == 1 ? "parcial" : "parciales")}" : "") +
                "\nElegí este período para filtrar los turnos de abajo.",
        };
        System.Windows.Automation.AutomationProperties.SetName(card, entry.Selection.Label + (entry.Active ? " · actual" : ""));
        card.Click += (_, _) =>
        {
            state.SelectedChatBlock = selected ? null : entry.Selection;
            state.PromptsPager.Reset();
            state.PromptDetailOpen = false;
            RenderInteractions();
        };
        return card;
    }

    private static string SessionQuotaPool(JsonElement period) => period.Text("pool") switch
    {
        "gemini" => "Gemini",
        "claude_gpt" => "Claude/GPT",
        _ => "Codex",
    };

    private static InteractionRow SessionRow(JsonElement turn, string? pool, bool questions, bool showShort, bool filtered,
        JsonElement shortSlice, (JsonElement Turn, DateTimeOffset? Reset)[] weekSlices)
    {
        var time = turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("lastRequestAt");
        var label = questions ? CleanPromptPreview(turn.Text("promptPreview")) : "Actividad automática del agente";
        var extra = questions ? Math.Max(0, (turn.Count("messageCount") ?? turn.Rows("messages").Count()) - 1) : 0;
        var suffix = extra > 0 ? $"[+{Number(extra)}]" : "";
        var effort = turn.Rows("reasoningEfforts").Where(v => v.ValueKind == JsonValueKind.String)
            .Select(v => EffortLabel(v.GetString())).ToArray();
        var calls = turn.Count("observedRequests");
        var totalTokens = turn.Count("tokensObserved") ?? 0;
        var tokenSamples = turn.Count("tokenSamples") ?? 0;
        var tokens = tokenSamples == 0 ? "—" : ShortNumber(totalTokens) + (tokenSamples < calls ? " · parcial" : "");
        var running = turn.Text("status") == "end-unobserved";

        var shortQuota = shortSlice.ValueKind == JsonValueKind.Object
            ? QuotaCell(shortSlice, running, "5 h · tramo de la ventana elegida")
            : QuotaCell(Impact(turn, 300, pool), running, "5 h");
        var measuredWeeks = weekSlices.Where(slice => slice.Turn.Number("deltaPp").HasValue).ToArray();
        var weeklyImpact = measuredWeeks.Length > 0 ? measuredWeeks[0].Turn
            : weekSlices.FirstOrDefault().Turn;
        var weeklyQuota = filtered ? QuotaCell(weeklyImpact, running, "Semanal · tramo de la ventana elegida")
            : QuotaCell(Impact(turn, 10080, pool), running, "Semanal");
        if (measuredWeeks.Length > 1)
            weeklyQuota = new PromptQuotaCell(null, $"{measuredWeeks.Length} tramos", "Parcial",
                "Semanal · el turno abarcó más de una semana de cuota.\n" + string.Join("\n", measuredWeeks.Select(slice =>
                    $"{Percent(slice.Turn.Number("deltaPp"))} · reinicio {slice.Reset?.ToLocalTime():dd/MM HH:mm}")));

        var statuses = showShort ? new[] { shortQuota.Status, weeklyQuota.Status } : [weeklyQuota.Status];
        var measurement = statuses.Contains("Compartida") ? "Compartida"
            : statuses.All(s => s == "Exacta") ? "Exacta"
            : statuses.Any(s => s is "Exacta" or "Parcial") ? "Parcial" : "Sin lectura";
        var hint = showShort ? shortQuota.Hint + "\n\n" + weeklyQuota.Hint : weeklyQuota.Hint;

        return new InteractionRow(
            turn.Text("reference") ?? "", time, time is { } stamp ? LocalTime(stamp) : "—",
            label, suffix, Labels(turn, "configuredModels"), effort.Length == 0 ? "—" : string.Join(", ", effort),
            calls, tokens, totalTokens, turn.Get("apiCost").Number("usd"), shortQuota, weeklyQuota,
            Number(calls), measurement, hint, turn);
    }

    private static PromptQuotaCell QuotaCell(JsonElement impact, bool running, string window)
    {
        var shared = impact.Text("status") == "shared" || impact.Count("otherTurns") is > 0;
        var delta = shared ? null : impact.Number("deltaPp");
        var fluctuated = impact.Get("fluctuated").ValueKind == JsonValueKind.True;
        var status = shared ? "Compartida" : impact.Text("status") switch
        {
            "observed" when !fluctuated => "Exacta",
            "observed" or "partial" => "Parcial",
            _ => "Sin lectura",
        };
        var explanation = status switch
        {
            "Exacta" => "Dos lecturas comparables rodean el turno sin otra actividad local detectada.",
            "Compartida" => "La baja de la cuenta coincidió con otra actividad o con lecturas que se superponen.",
            "Parcial" when fluctuated => "La cuota fluctuó. Se muestra la baja neta del tramo con lecturas.",
            "Parcial" => "Se pudo medir un tramo del turno.",
            _ when impact.Text("status") == "coverage-incomplete" => "Faltan registros locales en ese tramo para atribuir la baja.",
            _ when impact.Text("status") == "discontinuity" => "Las lecturas cruzan un reinicio o corresponden a ventanas incompatibles.",
            _ when running => "El turno sigue en curso y faltan lecturas comparables.",
            _ => "Faltan dos lecturas comparables para calcular la baja.",
        };

        var before = AvailableReading(impact.Get("before"));
        var after = AvailableReading(impact.Get("after"));
        var readings = before is not null && after is not null ? $"\nCuota disponible · {before} → {after}" : "";
        return new PromptQuotaCell(delta, Percent(delta), status, $"{window} · {status}\n{explanation}{readings}");
    }

    private void SortInteractions(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var column = e.Column.SortMemberPath;
        interactionSortDirection = interactionSortColumn == column
            ? interactionSortDirection == ListSortDirection.Descending ? ListSortDirection.Ascending : ListSortDirection.Descending
            : column is nameof(InteractionRow.At) or nameof(InteractionRow.ShortQuota) or nameof(InteractionRow.WeeklyQuota)
                or nameof(InteractionRow.Calls) or nameof(InteractionRow.TotalTokens)
                ? ListSortDirection.Descending : ListSortDirection.Ascending;
        interactionSortColumn = column;
        RenderInteractions();
    }

    private void ResetInteractionSort(object sender, RoutedEventArgs e)
    {
        interactionSortColumn = nameof(InteractionRow.At);
        interactionSortDirection = ListSortDirection.Descending;
        RenderInteractions();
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
        nameof(InteractionRow.ShortQuota) => SortRows(rows, row => row.ShortQuota.Value),
        nameof(InteractionRow.WeeklyQuota) => SortRows(rows, row => row.WeeklyQuota.Value),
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


    private void SelectInteraction(object sender, SelectionChangedEventArgs e)
    {
        if (suppressPromptSelection) return;
        if (InteractionsGrid.SelectedItem is InteractionRow row)
        {
            Current.PromptDetailOpen = true;
            if (lastOpenedPromptKey != row.Key)
            {
                Current.ToolsPager.Reset();
                Current.RequestsPager.Reset();
                Current.TurnDetailError = null;
            }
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
        Current.TurnDetailRequest = null;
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

        var state = Current;
        var detail = state.TurnDetail;
        var matchesRow = detail.Text("reference") == row.Key &&
            detail.Text("lastRequestAt") == row.Raw.Text("lastRequestAt") &&
            detail.Text("endedAt") == row.Raw.Text("endedAt") &&
            detail.Count("observedRequests") == row.Count;
        var turn = matchesRow ? detail : row.Raw;
        var hasDetails = turn.Get("requests").ValueKind == JsonValueKind.Array;
        TurnDetailStatus.Visibility = hasDetails ? Visibility.Collapsed : Visibility.Visible;
        CallsExpander.Visibility = hasDetails ? Visibility.Visible : Visibility.Collapsed;
        if (!hasDetails)
        {
            TurnDetailStatus.Text = state.TurnDetailError == row.Key ? "No se pudo cargar el detalle de llamadas."
                : state.Active is null || state.Stopping ? "Reanudá el monitor para consultar las llamadas."
                : "Cargando llamadas y herramientas…";
            if (state.TurnDetailError != row.Key) _ = RequestTurnDetailAsync(state, row.Key);
        }
        else if (matchesRow && state.TurnDetailRevision != state.ChatRevision && state.TurnDetailError != row.Key)
            _ = RequestTurnDetailAsync(state, row.Key);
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
        InteractionTitle.Text = question ? row.Label : $"Ejecución automática · {row.Time}";

        InteractionChips.Children.Clear();
        AddChip("Modelo", row.Model);
        if (row.Effort != "—") AddChip("Esfuerzo", row.Effort);
        AddChip("Duración", elapsed);
        if (sent is { } sTime) AddChip("Horario", ClockTime(sTime) + (finished is { } eTime ? $" → {ClockTime(eTime)}" : " → en curso"));
        var apiCost = turn.Get("apiCost");
        var maxCtxTok = apiCost.Count("maxContextTokens") ?? 0;
        if (maxCtxTok > 0) AddChip("Contexto máx.", ShortNumber(maxCtxTok));
        AddChip("Pasos del modelo", Number(steps));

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

        var activePool = SelectedChatQuotaPool();
        var poolTitle = activePool == "claude_gpt" ? "Claude / GPT" : activeProvider == ProviderKind.Antigravity ? "Gemini" : null;
        ShortImpactTitle.Text = poolTitle is null ? "Ventana de 5 horas" : $"{poolTitle} · 5 horas";
        WeekImpactTitle.Text = poolTitle is null ? "Ventana semanal" : $"{poolTitle} · Semanal";

        var hideShortImpact = PromptDrop5hColumn.Visibility == Visibility.Collapsed;
        ShortImpactCard.Visibility = hideShortImpact ? Visibility.Collapsed : Visibility.Visible;
        ShortImpactCol.Width = hideShortImpact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        ImpactSpacerCol.Width = hideShortImpact ? new GridLength(0) : new GridLength(12);

        SetImpact(Impact(row.Raw, 300, activePool), row.Raw.Text("status") == "end-unobserved", ShortImpact, ShortReadings, ShortExplanation);
        SetImpact(Impact(row.Raw, 10080, activePool), row.Raw.Text("status") == "end-unobserved", WeekImpact, WeekReadings, WeekExplanation);

        var requests = turn.Rows("requests").ToList();
        var actors = turn.Rows("activity").ToArray();
        var tools = turn.Rows("toolCalls").ToArray();
        var toolCount = turn.Count("observedTools") ?? 0;
        InteractionTools.Visibility = tools.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        InteractionTools.Header = toolCount > tools.Length
            ? $"Últimas {Number(tools.Length)} de {Number(toolCount)} herramientas registradas"
            : $"Herramientas registradas · {Number(toolCount)}";
        var allTools = tools.Select(tool => (object)new
        {
            Time = tool.Date("at") is { } at ? ClockTime(at) : "—",
            Actor = tool.Text("actor"),
            Name = tool.Text("name"),
        }).ToArray();
        var (toolsPage, _, _, _) = Current.ToolsPager.Slice(allTools);
        InteractionToolGrid.ItemsSource = toolsPage;
        Paginator.RenderBar(ToolsPagerBar, ToolsPager, ToolsPageInfo,
            allTools.Length, Current.ToolsPager, Paginator.TableSizes, UpdateSelectedInteractionDetail);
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
        var allReqs = requests.Select(request =>
        {
            var usage = request.Get("usage");
            var ctx = request.Count("contextTokens");
            var isLong = request.Text("tier") == "long-context";
            var rawKind = request.Text("kind");
            return (object)new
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
        var (reqsPage, _, _, _) = Current.RequestsPager.Slice(allReqs);
        RequestsGrid.ItemsSource = reqsPage;
        Paginator.RenderBar(RequestsPagerBar, RequestsPager, RequestsPageInfo,
            allReqs.Count, Current.RequestsPager, Paginator.TableSizes, UpdateSelectedInteractionDetail);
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

    private async Task RequestTurnDetailAsync(ProviderState state, string key)
    {
        if (state.ChatRevision <= 0 || state.Stopping || state.Active is not { } process ||
            (state.TurnDetailRequest is { } pending && pending.Key == key && pending.Revision == state.ChatRevision)) return;
        var id = (++turnDetailSequence).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var revision = state.ChatRevision;
        state.TurnDetailRequest = (key, id, revision);
        try
        {
            await SendMonitorCommandAsync(state, process, FormattableString.Invariant($"turn {key} {id} {revision}"));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            if (state.TurnDetailRequest?.Id != id) return;
            state.TurnDetailRequest = null;
            state.TurnDetailError = key;
            if (state.Kind == activeProvider) UpdateSelectedInteractionDetail();
        }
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
            "coverage-incomplete" => "Faltan registros locales en ese tramo para atribuir la baja.",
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
        if (sample.AccountScope is null) state.Samples.Clear();
        state.Samples.Add(sample with { Root = JsonSerializer.SerializeToElement(new
            { quota = sample.Quota, accountScope = sample.AccountScope }) });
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
        RefreshHistoryTable();
    }

    private void RefreshHistoryTable()
    {
        if (HistoryGrid is null) return;
        var state = providers[overviewChartProvider];
        UpdateOverviewChartButtons();
        var isCodex = state.Kind == ProviderKind.Codex;
        var weeklyOnly = IsWeeklyOnly(state);
        var ordered = state.Samples.OrderBy(s => s.At).ToList();
        var rows = new List<object>(ordered.Count);
        var minutes = weeklyOnly ? 10080 : 300;
        var pool = isCodex ? "codex" : "gemini";
        QuotaSample? previous = null;
        double? prevTracked = null;

        foreach (var sample in ordered)
        {
            var shortVal = isCodex ? sample.Left(300) : sample.Left(300, "gemini");
            var weekVal = isCodex ? sample.Left(10080) : sample.Left(10080, "gemini");
            var tracked = sample.Left(minutes, pool);
            string deltaStr = "—";
            if (tracked.HasValue && prevTracked.HasValue && previous?.IsComparableTo(sample, minutes, pool) == true)
            {
                var diff = tracked.Value - prevTracked.Value;
                deltaStr = Math.Abs(diff) < 0.005 ? "0 %" : diff.ToString("+0.##;-0.##;0", Locale) + " %";
            }
            prevTracked = tracked;
            previous = sample;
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
        var (pagedHistory, _, _, _) = state.HistoryPager.Slice(rows);
        HistoryGrid.ItemsSource = pagedHistory;
        Paginator.RenderBar(HistoryPagerBar, HistoryPager, HistoryPageInfo,
            rows.Count, state.HistoryPager, Paginator.TableSizes, RefreshHistoryTable);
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
                    DrawUsageQuotaChart(period, activeMinutes, SelectedProjectFilter());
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

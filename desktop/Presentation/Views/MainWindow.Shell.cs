using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
    private SettingsView SettingsUi => SettingsPanel;
    private bool SettingsOpen => SettingsUi.Visibility == Visibility.Visible;
    private IInputElement? settingsReturnFocus;

    public static readonly DependencyProperty IsSidebarCompactProperty =
        DependencyProperty.Register(nameof(IsSidebarCompact), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    public bool IsSidebarCompact
    {
        get => (bool)GetValue(IsSidebarCompactProperty);
        private set => SetValue(IsSidebarCompactProperty, value);
    }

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
    private string activePage = "overview";
    private string activityWindowScale = "5h";
    private bool pickedActivityWindow;
    private long sessionSelectionSequence;
    private long turnDetailSequence;
    private bool isDarkTheme;
    private string activeThemeId = ThemeManager.DefaultThemeId;
    private bool closing;
    private bool closeReady;
    private bool updatingSessionPicker;
    private string interactionSortColumn = nameof(InteractionRow.At);
    private ListSortDirection interactionSortDirection = ListSortDirection.Descending;

    private int ActivityWindowMinutes =>
        activityWindowScale == "week" || (!HasCurrentSession && AggregateWeeklyOnly) ? 10080 : 300;

    internal ProviderState Current => providers[activeProvider];

    public MainWindow()
    {
        InitializeComponent();
        ClampWindowToWorkArea();
        WireChildViews();

        SettingsUi.VersionText.Text = $"v{AppUpdates.CurrentVersion}" + (System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "build.ps1")) ? " · Local" : "");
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
            if (IsSingleChatSelected() && Current.PendingSession is null)
            {
                Current.PromptsPager.Reset();
                RenderInteractions();
            }
        };

        var savedSettings = AppSettings.Load();
        InitializeExplorer();
        SetSidebarCompact(savedSettings.SidebarCollapsed, remember: false);
        InitializeChatPoolPicker();
        activeThemeId = ThemeManager.Resolve(savedSettings.ThemeId).Id;
        ApplyTheme(savedSettings.DarkTheme ?? ThemeManager.DetectSystemDarkTheme(), activeThemeId);
        InitializeTrayAndPreferences();
        ShowInteractionSort();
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
        if (SettingsOpen)
        {
            if (e.Key == Key.Escape && Keyboard.FocusedElement is not ComboBox { IsDropDownOpen: true })
            {
                CloseSettings();
                e.Handled = true;
            }
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.OemComma)
        {
            OpenSettings();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.K or Key.D1 or Key.D2 or Key.D3)
        {
            if (e.Key == Key.K)
            {
                CloseInteractionDetail(this, new RoutedEventArgs());
                FindActivityProject();
            }
            else
            {
                var target = e.Key switch { Key.D1 => "overview", Key.D3 => "benchmarks", _ => "activity" };
                if (activePage != target || PromptDetailModal.IsVisible) SelectPage(target);
            }
            e.Handled = true;
            return;
        }
        if (PromptDetailModal?.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                CloseInteractionDetail(sender, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (Keyboard.FocusedElement is not TextBox && !PromptDetailModal.DetailTabs.IsKeyboardFocusWithin)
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
        else if (ProjectExplorer.HasQuery && e.Key == Key.Escape)
        {
            CloseExplorerSearch();
            e.Handled = true;
        }
        else if (activePage == "activity")
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (Keyboard.Modifiers != ModifierKeys.Alt || key is not (Key.Left or Key.Right or Key.Up)) return;
            CloseExplorerSearch();
            if (key == Key.Up) NavigateUp();
            else NavigateHistory(key == Key.Right);
            e.Handled = true;
        }
    }

    private void HandleWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
        if (SettingsOpen)
        {
            if (e.ChangedButton == MouseButton.XButton1) CloseSettings();
            e.Handled = true;
            return;
        }
        if (PromptDetailModal?.Visibility == Visibility.Visible)
        {
            if (e.ChangedButton == MouseButton.XButton1) CloseInteractionDetail(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (activePage == "activity")
        {
            CloseExplorerSearch();
            NavigateHistory(e.ChangedButton == MouseButton.XButton2);
            e.Handled = true;
        }
    }

    private void WireChildViews()
    {
        BenchmarksPanel.Preparing += WireBenchmarkViews;
        TitleBarUi.RefreshRequested += Refresh;
        TitleBarUi.ToggleRecordingRequested += ToggleRecording;
        TitleBarUi.ToggleThemeRequested += ToggleTheme;
        TitleBarUi.MinimizeRequested += (_, _) => WindowState = WindowState.Minimized;
        TitleBarUi.MaximizeRestoreRequested += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        TitleBarUi.CloseRequested += (_, _) => Close();

        SettingsUi.CloseRequested += (_, _) => CloseSettings();
        SettingsUi.SettingsTabs.SelectionChanged += (_, args) =>
        {
            if (SettingsOpen && args.OriginalSource == SettingsUi.SettingsTabs) RefreshSettingsSection();
        };
        SettingsUi.PaletteChosen += SelectThemePreset;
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

        OverviewUi.OpenPlanValue.Click += (_, _) =>
        {
            if (selectedOverviewGroup is { } group) valueProvider = group.Provider;
            ShowOverviewPlan(true);
        };
        BackToOverview.Click += (_, _) => ShowOverviewPlan(false);
        OverviewUi.CodexSetupButton.Click += LocateCodex;
        OverviewUi.ProviderLocateCodexButton.Click += LocateCodex;
        OverviewUi.ProviderLocateAgyButton.Click += LocateAgy;
        OverviewUi.ProviderLocateClaudeButton.Click += LocateClaude;
        OverviewUi.AntigravitySetupButton.Click += SetupAntigravity;
        OverviewUi.AntigravityLocateButton.Click += LocateAgy;
        OverviewUi.ClaudeSetupButton.Click += SetupClaude;
        OverviewUi.ClaudeLocateButton.Click += LocateClaude;
        OverviewUi.JumpToProviderActivityRequested += JumpToProviderActivity;
        WireOverviewInteractions();

        AgentNavigation.AgentRequested += SwitchProvider;


        ChatUi.HistoryRequested += ToggleChatHistory;
        AggregateUi.AccountPeriods.ParentProject.Click += (_, _) => NavigateUp();
        ChatUi.ChatPeriods.ParentProject.Click += (_, _) => NavigateUp();
        ChatUi.ResetInteractionSortRequested += ResetInteractionSort;
        ChatUi.UseBenchmarkChatRequested += UseBenchmarkChat;
        ChatUi.PromptRequested += () =>
        {
            if (ChatUi.InteractionsGrid.SelectedItem is InteractionRow row) InspectPrompt(row);
        };
        ChatUi.Inspector.Previous.Click += (_, _) => MoveInspector(-1);
        ChatUi.Inspector.Next.Click += (_, _) => MoveInspector(1);
        ChatUi.Inspector.FullDetail.Click += (_, _) =>
        {
            if (promptRows.Find(r => r.Key == ChatUi.InspectedKey) is { } prompt) OpenPromptModalFromChatRow(prompt);
        };
        ChatUi.SortInteractionsRequested += SortInteractions;
        ChatUi.SearchInteractionsRequested += SearchInteractions;
        ChatUi.ClearSkill.Click += (_, _) => FilterBySkill(null);

        PromptDetailModal.CloseInteractionDetailRequested += CloseInteractionDetail;
        PromptDetailModal.UseBenchmarkPromptRequested += UseBenchmarkPrompt;
        PromptDetailModal.NavigatePrevPromptRequested += NavigatePrevPrompt;
        PromptDetailModal.NavigateNextPromptRequested += NavigateNextPrompt;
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
        ApplyTheme(!isDarkTheme, activeThemeId);
        AppSettings.SaveTheme(isDarkTheme, activeThemeId);
        RefreshAfterThemeChange();
    }

    private void SelectThemePreset(string themeId)
    {
        var resolved = ThemeManager.Resolve(themeId).Id;
        if (string.Equals(resolved, activeThemeId, StringComparison.OrdinalIgnoreCase)) return;
        ApplyTheme(isDarkTheme, resolved);
        AppSettings.SaveTheme(isDarkTheme, activeThemeId);
        RefreshAfterThemeChange();
    }

    private void SelectSettingsColorMode(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { IsChecked: bool dark }) return;
        if (dark == isDarkTheme) return;
        ApplyTheme(dark, activeThemeId);
        AppSettings.SaveTheme(isDarkTheme, activeThemeId);
        RefreshAfterThemeChange();
    }

    private void ApplyTheme(bool dark, string? themeId = null)
    {
        isDarkTheme = dark;
        activeThemeId = ThemeManager.Resolve(themeId ?? activeThemeId).Id;
        ThemeManager.Apply(activeThemeId, dark);

        // Rentora-style Sun (when dark -> switch to light) / Moon (when light -> switch to dark)
        TitleBarUi.ThemeIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, dark ? "IconSunGeo" : "IconMoonGeo");
        TitleBarUi.ThemeButton.ToolTip = dark ? "Cambiar a tema claro" : "Cambiar a tema oscuro";

    }

    private void RefreshAfterThemeChange()
    {
        InvalidateLeaderboardFilters();
        RenderActivityScopeTree(Current);

        switch (activePage)
        {
            case "overview":
                DrawVisibleCharts();
                break;
            case "activity":
                RenderActivityContent();
                break;
            case "benchmarks":
                RenderBenchmarkWorkspace();
                break;
        }
        if (SettingsOpen)
        {
            SettingsUi.ShowAppearance(isDarkTheme, activeThemeId);
            if (SettingsUi.AgentsTab.IsSelected) RenderProviderDiagnostics();
        }
    }

    private void SwitchProvider(string tag)
    {
        var next = ProviderKindExtensions.FromTag(tag);
        if (benchmarkSuiteRunning || next == activeProvider || !providers[next].Detected) return;
        SelectProvider(next, refreshView: true);
    }

    private void JumpToProviderActivity(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || sender is not Button button) return;
        var provider = ProviderKindExtensions.FromTag(button.Tag as string);
        if (!providers[provider].Detected) return;
        var pool = button.CommandParameter as string ?? provider.DefaultPool();
        var limits = providers[provider].QuotaFor(pool);
        var minutes = limits.HasFiveHours ? 300 : 10080;
        OpenQuotaWindow(provider, pool, minutes);
    }

    private void SelectProvider(ProviderKind kind, bool refreshView)
    {
        ProjectExplorer.ClearSearch();
        CloseInteractionDetail(this, new RoutedEventArgs());
        activeProvider = kind;
        pickedActivityWindow = false;
        UpdateProviderLabels();
        UpdateActivityChrome();
        UpdateButtons();

        if (!refreshView) return;

        var state = Current;
        RefreshTopStatus();
        if (state.LatestSample is { } latest)
        {
            RefreshOverview();
            UpdateSourcesView(state, latest);
        }
        else
        {
            ClearProviderView();
        }
        RenderInteractionIndex(state, renderContent: false);
        if (activePage == "activity")
        {
            RenderActivityScopeTree(state, reveal: true);
            RenderActivityContent();
            _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
        }
        else if (activePage == "benchmarks")
        {
            RenderBenchmarkWorkspace();
        }
    }

    private void UpdateProviderLabels()
    {
        SyncWindowMode(Current);
    }

    private void OpenSettingsClicked(object sender, RoutedEventArgs e) => OpenSettings();

    private void OpenSettings()
    {
        if (SettingsOpen) return;
        settingsReturnFocus = Keyboard.FocusedElement;
        SettingsUi.Visibility = Visibility.Visible;
        RenderSettingsPreferences();
        SettingsUi.CloseDialogButton.Focus();
        Motion.RevealView(SettingsUi.DialogSurface, offsetY: 3, durationMs: 120);
    }

    private void CloseSettings()
    {
        if (!SettingsOpen) return;
        SettingsUi.Visibility = Visibility.Collapsed;
        if (settingsReturnFocus is UIElement { IsVisible: true, IsEnabled: true, Focusable: true } previous)
            Keyboard.Focus(previous);
        else if (SettingsNav.IsVisible) SettingsNav.Focus();
        else SidebarToggle.Focus();
        settingsReturnFocus = null;
    }

    private void SetSidebarCompact(bool compact, bool remember = true)
    {
        IsSidebarCompact = compact;
        WorkspaceSidebar.Width = compact ? 54 : 166;
        SidebarBrand.Visibility = VisibleWhen(!compact);
        SidebarToggle.ToolTip = compact ? "Expandir barra lateral" : "Contraer barra lateral";
        System.Windows.Automation.AutomationProperties.SetName(SidebarToggle, (string)SidebarToggle.ToolTip);
        if (remember) AppSettings.Update(s => s.SidebarCollapsed = compact);
    }

    private void ToggleSidebar(object sender, RoutedEventArgs e) => SetSidebarCompact(!IsSidebarCompact);

    private void UpdateChatAgents()
    {
        AgentNavigation.Visibility = VisibleWhen(activePage == "activity" && providers.Values.Any(state => state.Detected));
        foreach (var state in providers.Values)
            AgentNavigation.For(state.Kind.Tag()).Button.Visibility = VisibleWhen(state.Detected);
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        var target = (string)((Button)sender).Tag;
        CloseExplorerSearch();
        if (target != "activity" || activePage != target) SelectPage(target);
    }

    private void SelectPage(string mode, bool animate = true)
    {
        CloseInteractionDetail(this, new RoutedEventArgs());
        var changed = !string.Equals(activePage, mode, StringComparison.Ordinal);
        if (mode == "benchmarks") BenchmarksPanel.Open();
        activePage = mode;
        UpdateBenchmarkBadge();
        PlanPanel.Visibility = Visibility.Collapsed;
        OverviewPanel.Visibility = mode == "overview" ? Visibility.Visible : Visibility.Collapsed;
        ProjectExplorer.Visibility = ActivityPanel.Visibility = VisibleWhen(mode == "activity");
        UpdateChatAgents();
        ProjectExplorer.ClearSearch();
        explorerSearchTimer.Stop();
        BenchmarksPanel.Visibility = mode == "benchmarks" ? Visibility.Visible : Visibility.Collapsed;
        MainScroll.Visibility = VisibleWhen(mode == "overview");

        foreach (var destination in new[] { OverviewNav, ActivityNav, BenchmarksNav })
        {
            var current = Equals(destination.Tag, mode);
            Selector.SetIsSelected(destination, current);
            System.Windows.Automation.AutomationProperties.SetItemStatus(destination, current ? "Página actual" : "");
        }
        UpdateActivityChrome();
        UpdateButtons();
        RefreshTopStatus();
        if (mode == "activity") ActivityUi.ActivityScroll.ScrollToTop();
        else MainScroll.ScrollToTop();

        FrameworkElement activePanel = mode switch
        {
            "activity" => ActivityPanel,
            "benchmarks" => BenchmarksPanel,
            _ => OverviewPanel,
        };
        if (animate && changed) Motion.RevealView(activePanel, offsetY: 2, durationMs: 130);

        if (mode == "overview")
        {
            RefreshOverview();
            DrawVisibleCharts();
        }
        else if (mode == "activity")
        {
            RenderActivityScopeTree(Current, reveal: changed);
            SyncWindowMode(Current);
            RenderActivityContent();
            _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
        }
        else if (mode == "benchmarks")
        {
            RenderBenchmarkWorkspace();
            _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
        }
    }

    private void ChartSizeChanged(object sender, SizeChangedEventArgs e)
    {
        resizeDebounce.Stop();
        resizeDebounce.Start();
    }

    private void RedrawActiveCharts()
    {
        if (MountedBenchmarks?.ResultsTab.BenchmarkScatterChart.IsVisible == true)
            RedrawBenchmarkScatter();
        DrawVisibleCharts();
    }

    internal void NotifyRecoverableError()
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

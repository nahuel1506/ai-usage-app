using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Shape = System.Windows.Shapes.Shape;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Collector;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private CollectorChartRefresh? collectorCharts;

    private async void LoadDashboard(object sender, RoutedEventArgs e)
    {
        try
        {
            RecoverBenchmarkAttempts();
            StartAppUpdateChecks();
            await DetectProvidersAsync();
            await Task.WhenAll(DetectedProviders().Select(InitializeProviderAsync));
        }
        catch (Exception error)
        {
            App.LogCrash("LoadDashboard", error);
            NotifyRecoverableError();
        }
    }

    private Task InitializeProviderAsync(ProviderState state) =>
        state.Busy || state.Collector is not null ? Task.CompletedTask : CollectAsync(state, watch: true);

    private async void Refresh(object sender, RoutedEventArgs e)
    {
        try
        {
            await DetectProvidersAsync();
            await Task.WhenAll(CollectionTargets().Select(RefreshProviderAsync));
        }
        catch (Exception error)
        {
            App.LogCrash("Refresh", error);
            NotifyRecoverableError();
        }
    }

    private async Task RefreshProviderAsync(ProviderState state)
    {
        if (!state.WatchProcess || state.Active is not { } process)
        {
            if (!state.Busy)
            {
                state.ReconnectAttempts = 0;
                await CollectAsync(state, watch: true);
            }
            return;
        }
        if (state.ManualRefreshPending || state.Stopping) return;
        state.ManualRefreshPending = true;
        UpdateButtons();
        SetProviderStatus(state, "Actualizando…", ProviderStatusLevel.Neutral);
        try
        {
            await SendMonitorCommandAsync(state, process, "sample");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            state.ManualRefreshPending = false;
            UpdateButtons();
            SetProviderStatus(state, "Error al refrescar", ProviderStatusLevel.Warning);
        }
    }

    private async void ToggleRecording(object sender, RoutedEventArgs e)
    {
        try
        {
            var targets = CollectionTargets();
            var resume = !targets.Any(state => state.Recording && state.Active is not null);
            await Task.WhenAll(targets.Select(state =>
            {
                if (state.WatchProcess && state.Active is { } process)
                    return SetAutomaticCollectionAsync(state, process, resume);
                if (resume && !state.Busy)
                {
                    state.ReconnectAttempts = 0;
                    return CollectAsync(state, watch: true);
                }
                return Task.CompletedTask;
            }));
        }
        catch (Exception error)
        {
            App.LogCrash("ToggleRecording", error);
            NotifyRecoverableError();
        }
    }

    private async Task SetAutomaticCollectionAsync(ProviderState state, Process process, bool resume)
    {
        if (state.Stopping || state.Recording == resume) return;
        state.Recording = resume;
        if (!resume) state.ManualRefreshPending = false;
        UpdateButtons();
        SetProviderStatus(state, resume ? "Conectando…" : "En pausa", ProviderStatusLevel.Neutral);
        if (state.LatestSample is not null) RefreshLiveBalances();
        try { await SendMonitorCommandAsync(state, process, resume ? "resume" : "pause"); }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            if (state.Active != process || state.Recording != resume) return;
            state.Recording = !resume;
            UpdateButtons();
            SetProviderStatus(state, "Error al cambiar el monitoreo", ProviderStatusLevel.Warning);
            RefreshLiveBalances();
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
        if (closing || lifetime.IsCancellationRequested || !state.Detected || state.Active is not null) return;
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
        var shouldAutoReconnect = false;
        var providerName = state.Kind.DisplayName();
        SetProviderStatus(state, watch ? "Conectando…" : "Consultando…", ProviderStatusLevel.Neutral);
        try
        {
            state.Collector ??= new Collector(state.Kind);
            using var process = await state.Collector.StartAsync(watch);
            state.Active = process;
            UpdateButtons();
            if (closing) await Collector.StopAsync(process);
            var errorTask = process.StandardError.ReadToEndAsync();
            try
            {
                await Task.Run(() => MonitorInbox.ReadAllAsync(process.StandardOutput, message =>
                    Dispatcher.InvokeAsync(() => ReceiveMonitorEvent(state, watch, message)).Task.Unwrap()));
            }
            catch (OperationCanceledException) when (closing || lifetime.IsCancellationRequested)
            {
            }
            await process.WaitForExitAsync();
            var errors = await errorTask;
            if (state.Stopping) SetProviderStatus(state, "En pausa", ProviderStatusLevel.Neutral);
            else if (watch && !closing)
            {
                if (state.ReconnectAttempts < AppConfig.Current.Collector.ReconnectBackoffSeconds.Length)
                {
                    shouldAutoReconnect = true;
                    SetProviderStatus(state, "Reconectando…", ProviderStatusLevel.Warning);
                }
                else
                {
                    SetProviderStatus(state, !state.LatestSucceeded ? FriendlyError(state.Kind, errors) : "Detenido", ProviderStatusLevel.Warning);
                }
            }
            else if (!state.LatestSucceeded && (state.QuotaRevision == 0 || process.ExitCode != 0))
                SetProviderStatus(state, FriendlyError(state.Kind, errors), ProviderStatusLevel.Warning);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            SetProviderStatus(state, error is Win32Exception ? "Node.js 24 requerido" : $"Error en {providerName}", ProviderStatusLevel.Warning);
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
        if (shouldAutoReconnect && !closing)
        {
            var delaySec = AppConfig.Current.ReconnectDelaySeconds(state.ReconnectAttempts);
            state.ReconnectAttempts++;
            await Task.Delay(TimeSpan.FromSeconds(delaySec));
            if (!closing && !state.Busy && state.Active is null)
            {
                try { await CollectAsync(state, watch: true); }
                catch (Exception error) { App.LogCrash("CollectAutoReconnect", error); }
            }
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
            var previousAccount = state.AccountScope;
            var previousPlan = state.LatestSample?.Quota.Text("plan");
            var previousQuota = state.QuotaFor();
            var previousGemini = state.QuotaFor("gemini");
            var previousOther = state.QuotaFor("claude_gpt");
            var sample = QuotaSample.From(body, saved: false, state.Kind);
            var scope = body.Text("accountScope");
            var accountChanged = body.Get("accountScope").ValueKind != JsonValueKind.Undefined && scope != state.AccountScope;
            if (accountChanged)
            {
                await ChangeQuotaAccountAsync(state, scope, sample?.At ?? DateTimeOffset.UtcNow);
                if (state.AccountScope != scope) return;
            }
            state.LatestSucceeded = sample is not null;
            if (state.Kind == ProviderKind.ClaudeCode)
                state.ClaudeUsageStatus = body.Text("usageStatus");
            state.RecordReaderResult(state.LatestSucceeded, body.Text("reason"), body.Date("lastReportAt"));
            UpdateProviderSetup(state.Kind);
            if (sample is not null)
            {
                state.ReconnectAttempts = 0;
                state.LatestSample = sample;
                AddSample(state, sample);
                ProcessQuotaAlertsAndTray(sample);
                if (!state.Stopping)
                {
                    var paused = watch && !state.Recording;
                    var status = paused ? "En pausa" : state.HasPassiveReading(DateTimeOffset.UtcNow)
                        ? "Último informe" : state.Recording ? "En vivo" : "Actualizado";
                    SetProviderStatus(state, status, paused ? ProviderStatusLevel.Neutral : ProviderStatusLevel.Live);
                }
            }
            else if (!state.Stopping)
            {
                var (label, level) = QuotaNotice(state);
                SetProviderStatus(state, label, level);
                RefreshTrayTooltip();
            }
            if (sample is not null || accountChanged)
            {
                var visible = state.LatestSample ?? new QuotaSample(default, default, false, state.Kind);
                UpdateProviderLiveBadges(state, visible);
                RefreshOverview();
                if (activePage == "overview")
                {
                    collectorCharts ??= new CollectorChartRefresh(this, DrawVisibleCharts);
                    collectorCharts.Request(state.Kind, selectedOverviewGroup?.Provider);
                }
            }
            else if (!state.Stopping && state.LatestSample is not null) RefreshOverview();
            var scopeChanged = previousAccount != state.AccountScope || previousPlan != state.LatestSample?.Quota.Text("plan") ||
                previousQuota != state.QuotaFor() || previousGemini != state.QuotaFor("gemini") ||
                previousOther != state.QuotaFor("claude_gpt");
            if (scopeChanged)
            {
                SyncWindowMode(state);
                if (activePage == "activity" && state.Kind == activeProvider)
                {
                    RenderActivityContent();
                }
            }
            if (state.Kind == activeProvider && AggregateUi.IsVisible && SelectedProjectFilter() is null && activityWindowScale != "api")
                RenderAccountQuotaKpi(ActivityWindowMinutes);
            RefreshBenchmarkData(state.Kind, scopeChanged ? BenchmarkChange.Scope : BenchmarkChange.Reading);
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
                QueueMiniViewRefresh(state.Kind);
                StoreInteractionIndex(state, body, message.Revision, message.Metadata.Date("through"));
                if (activePage == "overview" && !IsPlanVisible && selectedOverviewGroup?.Provider == state.Kind)
                    RefreshRecentChats(SelectedOverviewBalance);
                break;
            case "analytics":
                QueueMiniViewRefresh(state.Kind);
                state.CurrentAnalytics = body.Get("analytics");
                if (ActivityPanel.IsVisible && state.Kind == activeProvider) RenderActivityScopeTree(state);
                state.AnalyticsRevision = message.Revision;
                state.SourceEvidence = message.Metadata;
                if (state.LatestSample is not null || (activePage == "overview" && state.Detected))
                {
                    RefreshOverview();
                    if (activePage == "overview" && selectedOverviewGroup?.Provider == state.Kind)
                    {
                        shortHistoryController?.RefreshNavigation();
                        weekHistoryController?.RefreshNavigation();
                    }
                }
                if (AgentsOpen) RefreshSourceCards();
                if (state.Kind == activeProvider && ActivityPanel.IsVisible && AggregateUi.IsVisible)
                {
                    RenderChatDirectoryPage();
                }
                RefreshBenchmarkData(state.Kind, BenchmarkChange.Analytics);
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
        if (benchmarkCandidate?.IsProvider(state.Kind) == true)
        {
            benchmarkCandidate = null;
            captureScope = default;
        }
        var history = state.Balances = new();
        state.AccountScope = scope;
        ForgetModelCatalog(state.Kind);
        state.LatestSample = null;
        state.QuotaFailure = null;
        state.LatestSucceeded = false;
        state.Samples.Clear();
        state.CurrentInteractions = default;
        state.InteractionsThrough = null;
        state.CurrentAnalytics = default;
        state.AnalyticsRevision = 0;
        state.SourceEvidence = default;
        state.AvailableProjects = [];
        state.AvailableSessions = [];
        ForgetActivityContext(state.Kind);
        state.SelectedChatBlockSession = null;
        state.SelectLatestChatWindow = true;
        RestoreExplorerFolders(state);
        if (state.Kind == activeProvider) ProjectExplorer.ClearSearch();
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
            CloseInteractionDetail(this, new RoutedEventArgs());
            RenderActivityScopeTree(state);
            SyncActivityScopeVisibility();
            RenderInteractions();
            RenderChatDirectoryPage();
        }
        if (scope is not null)
        {
            try
            {
                var saved = await QuotaArchive.LoadSavedAsync(state.Kind, scope);
                if (state.Balances != history) return;
                state.Samples.AddRange(saved.Where(s => s.At < before).DistinctBy(s => s.At));
                foreach (var prior in state.Samples.Where(s => s.AccountScope == scope)) history.Record(BalanceFrame.From(prior));
                state.LatestSample = state.Samples.LastOrDefault();
                _ = RestoreBalanceWeekAsync(state, scope, before, history);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A live reading is usable even when saved readings cannot be loaded.
            }
        }
    }

    private async Task RestoreBalanceWeekAsync(ProviderState state, string scope, DateTimeOffset before, BalanceHistory target)
    {
        try
        {
            var saved = await QuotaArchive.ReadBalanceWeekAsync(state.Kind, scope, before);
            if (state.Balances != target || state.AccountScope != scope) return;
            target.Import(saved);
            if (activePage == "overview")
            {
                collectorCharts ??= new CollectorChartRefresh(this, DrawVisibleCharts);
                collectorCharts.Request(state.Kind, selectedOverviewGroup?.Provider);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Live readings remain available when the archive cannot be opened.
        }
    }

    private void UpdateProviderLiveBadges(ProviderState state, QuotaSample sample)
    {
        QueueMiniViewRefresh(state.Kind);
        var button = AgentNavigation.For(state.Kind.Tag()).Button;
        var plan = state.Kind == ProviderKind.Antigravity ? AntigravityQuotaLabel(sample)
            : FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, state.Kind);
        var lines = new List<string> { state.Kind.DisplayName(), plan };
        var now = DateTimeOffset.UtcNow;
        foreach (var group in OverviewPools.Where(p => p.Provider == state.Kind))
        {
            var balance = new List<string>();
            if (sample.Left(300, group.Pool, now) is { } shortLeft) balance.Add($"{Percent(shortLeft)} en 5 h");
            if (sample.Left(10080, group.Pool, now) is { } weekLeft) balance.Add($"{Percent(weekLeft)} semanal");
            if (balance.Count > 0) lines.Add($"{group.Label} · Disponible {string.Join(" · ", balance)}");
        }
        if (state.LatestSample is not null) lines.Add($"Última lectura {LocalTime(sample.At)}");
        button.ToolTip = string.Join(Environment.NewLine, lines);
    }

    private static string FriendlyError(ProviderKind kind, string errors)
    {
        if (errors.Contains("node:sqlite", StringComparison.Ordinal) || errors.Contains("zstdDecompressSync", StringComparison.Ordinal))
            return "Node.js 24 requerido";
        if (kind == ProviderKind.Antigravity) return "No se pudo iniciar el colector de Antigravity";
        if (kind == ProviderKind.ClaudeCode) return "No se pudo iniciar el colector de Claude Code";
        if (errors.Contains("cuenta ChatGPT", StringComparison.Ordinal)) return "Iniciá sesión en Codex";
        if (errors.Contains("iniciar Codex", StringComparison.Ordinal)) return "Codex no encontrado";
        return "Error de conexión";
    }

    private async void CloseDashboard(object? sender, CancelEventArgs e)
    {
        if (HandleMinimizeToTrayOnClose())
        {
            e.Cancel = true;
            return;
        }
        if (labEditor?.IsRunning == true)
        {
            e.Cancel = true;
            SelectPage("benchmarks");
            BenchmarksUi.BenchmarksTabControl.SelectedItem = BenchmarksUi.BmLabTab;
            labEditor.Cancel();
            return;
        }
        if (benchmarkSuiteRunning)
        {
            e.Cancel = true;
            SelectPage("benchmarks");
            StopBenchmarkSuite(sender ?? this, new RoutedEventArgs());
            return;
        }
        resizeDebounce.Stop();
        searchDebounce.Stop();
        benchmarkRecoveryTimer?.Stop();
        var running = providers.Values.Where(p => p.Busy || p.Active is not null).ToList();
        if (closeReady || running.Count == 0) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        foreach (var state in running) state.Stopping = true;
        UpdateButtons();
        try
        {
            var stopTasks = running.Where(p => p.Active is not null).Select(p => StopSafeAsync(p.Active!)).ToList();
            if (stopTasks.Count > 0)
                await Task.WhenAny(Task.WhenAll(stopTasks), Task.Delay(3500));
        }
        catch (Exception error)
        {
            App.LogCrash("CloseDashboard", error);
        }
        CheckCloseComplete();
        if (!closeReady)
        {
            closeReady = true;
            Close();
        }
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

    private (string Label, ProviderStatusLevel Level) QuotaNotice(ProviderState state) => state.QuotaFailure switch
    {
        _ when state.ClaudeUsageStatus == "missing" => ("Falta la CLI", ProviderStatusLevel.Warning),
        _ when state.ClaudeUsageStatus == "login" => ("Iniciá sesión", ProviderStatusLevel.Warning),
        _ when state.ClaudeUsageStatus == "unsupported" => ("Actualizá Claude Code", ProviderStatusLevel.Warning),
        _ when state.ClaudeUsageStatus is "unavailable" or "changed" => ("Esperando cuota", ProviderStatusLevel.Neutral),
        "claude-statusline-required" when !claudeStatusLineBridgeInstalled => ("Falta el lector", ProviderStatusLevel.Warning),
        "claude-statusline-required" or "claude-desktop-waiting" or "claude-account-changed"
            => ("Esperando cuota", ProviderStatusLevel.Neutral),
        "claude-desktop-stale" => ("Informe anterior", ProviderStatusLevel.Neutral),
        "claude-desktop-unreadable" => ("Informe inválido", ProviderStatusLevel.Warning),
        "claude-account-mismatch" => ("Otra cuenta", ProviderStatusLevel.Warning),
        "agy-missing" or "codex-missing" or "claude-missing" => ("Falta la CLI", ProviderStatusLevel.Warning),
        "agy-sign-in-required" or "codex-sign-in-required" or "claude-sign-in-required"
            => ("Iniciá sesión", ProviderStatusLevel.Warning),
        "agy-timeout" or "codex-timeout" or "claude-timeout" => ("Sin respuesta", ProviderStatusLevel.Warning),
        "agy-unavailable" or "codex-unavailable" or "claude-unavailable" => ("No disponible", ProviderStatusLevel.Warning),
        "agy-no-windows" => ("Sin ventanas", ProviderStatusLevel.Warning),
        _ => ("Sin lectura", ProviderStatusLevel.Warning),
    };

    private bool CanRefreshQuota(ProviderState state) =>
        !closing && !detectingProviders && !state.Stopping && !state.ManualRefreshPending &&
        (!state.Busy || state.WatchProcess && state.Active is not null);

    private void UpdateButtons()
    {
        var state = Current;
        if (AgentsOpen && SettingsUi.AgentInfo.Selected is { } selected)
            SettingsUi.AgentInfo.RefreshQuota.IsEnabled = CanRefreshQuota(providers[selected.Provider]);
        if (activePage == "overview")
        {
            var all = DetectedProviders();
            var anyStopping = all.Any(s => s.Stopping);
            var anyRecording = all.Any(s => s.Recording);
            var canRefresh = all.Any(CanRefreshQuota);
            var canToggle = all.Any(s => !s.Stopping && (!s.Busy || (s.WatchProcess && s.Active is not null)));
            TitleBarUi.RefreshButton.IsEnabled = !closing && !detectingProviders && (canRefresh || all.Length == 0);
            TitleBarUi.RecordButton.Visibility = VisibleWhen(all.Length > 0);
            TitleBarUi.RecordButton.IsEnabled = !closing && canToggle;
            UpdateRecordingAction(anyStopping, anyRecording);
        }
        else
        {
            TitleBarUi.RefreshButton.IsEnabled = CanRefreshQuota(state);
            TitleBarUi.RecordButton.Visibility = VisibleWhen(state.Detected);
            TitleBarUi.RecordButton.IsEnabled = !closing && state.Detected && !state.Stopping && (!state.Busy || (state.WatchProcess && state.Active is not null));
            UpdateRecordingAction(state.Stopping, state.Recording);
        }
    }

    private void UpdateRecordingAction(bool stopping, bool recording)
    {
        TitleBarUi.RecordButton.SetResourceReference(FrameworkElement.TagProperty, stopping || recording ? "IconPauseGeo" : "IconPlayGeo");
        TitleBarUi.RecordButton.ToolTip = stopping ? "Cerrando el monitoreo"
            : recording ? "Pausar el monitoreo automático" : "Reanudar el monitoreo automático";
        trayIcon.SetRecordingState(recording);
    }

    private void SetProviderStatus(ProviderState state, string message, ProviderStatusLevel level)
    {
        QueueMiniViewRefresh(state.Kind);
        state.StatusMessage = message;
        state.StatusLevel = level;
        var (agentButton, agentDot) = AgentNavigation.For(state.Kind.Tag());
        var brushKey = ThemeManager.StatusBrushKey(level);
        agentDot.SetResourceReference(Shape.FillProperty, brushKey);
        agentDot.ToolTip = message;
        System.Windows.Automation.AutomationProperties.SetHelpText(agentButton, message);
        if (AgentsOpen) RefreshSourceCards();
        RefreshOverviewRows();
        RefreshTopStatus();
    }

    private static string ProviderNotice(ProviderState state) => state.StatusLevel switch
    {
        ProviderStatusLevel.Live => "",
        ProviderStatusLevel.Neutral when state.StaleDesktopAt is { } previous && !state.ManualRefreshPending =>
            $"{state.StatusMessage} · {ShortLocalTime(previous, DateTimeOffset.Now)}",
        ProviderStatusLevel.Warning when state.AccountBalance is { } sample =>
            $"{state.StatusMessage} · {LocalTime(sample.At)}",
        _ => state.StatusMessage,
    };

    private ProviderKind? statusProvider;

    private void RefreshTopStatus()
    {
        ProviderState[] states = activePage == "activity" ? [Current] : DetectedProviders();
        if (states.Length == 0)
        {
            statusProvider = null;
            SetStatusDisplay(providersChecked ? "Sin agentes" : "Buscando agentes…", ProviderStatusLevel.Neutral, "Buscando…");
            return;
        }

        // Never present a fresh reading from one provider as the time of a failed one.
        var affected = states.FirstOrDefault(s => s.StatusLevel == ProviderStatusLevel.Warning)
            ?? states.FirstOrDefault(s => s.StatusLevel != ProviderStatusLevel.Live);
        statusProvider = affected?.Kind ?? states.FirstOrDefault(s => s.Kind == activeProvider)?.Kind ?? states[0].Kind;
        var headline = affected is null
            ? (states.Length == 1 ? states[0].StatusMessage : states.All(s => s.StatusMessage == "En vivo") ? "En vivo" : "Actualizado")
            : states.Length == 1 ? ProviderNotice(affected)
            : states.All(s => s.StatusMessage == "En pausa") ? "En pausa"
            : $"{affected.Kind.DisplayName()} · {ProviderNotice(affected)}";
        SetStatusDisplay(headline, affected?.StatusLevel ?? ProviderStatusLevel.Live, affected?.StatusMessage);
        var details = states.Select(s => $"{s.Kind.DisplayName()} · {s.StatusMessage}" +
            (s.LastReportAt is { } last ? $" · Última lectura {LocalTime(last)}" : "")).ToList();
        if (states.Any(s => s.Recording)) details.Add($"Consulta automática cada {Collector.IntervalSeconds} s");
        details.Add("Abrir diagnóstico de agentes");
        TitleBarUi.MonitorStatus.ToolTip = string.Join(Environment.NewLine, details);
    }

    private void SetStatusDisplay(string message, ProviderStatusLevel level, string? compact = null)
    {
        var shortStatus = compact is { Length: <= 16 } ? compact : level == ProviderStatusLevel.Warning ? "Ver diagnóstico" : "En espera";
        TitleBarUi.ShowStatus(message, shortStatus);
        TitleBarUi.MonitorStatus.ToolTip = message;
        TitleBarUi.StatusDot.SetResourceReference(Shape.FillProperty, ThemeManager.StatusBrushKey(level));
    }

    private static void AddSample(ProviderState state, QuotaSample sample)
    {
        if (sample.AccountScope is null)
        {
            state.Samples.Clear();
            state.Balances = new();
        }
        state.Balances.Record(BalanceFrame.From(sample));
        state.Samples.Add(sample);
        if (state.Samples.Count > 500) state.Samples.RemoveRange(0, state.Samples.Count - 500);
    }
}

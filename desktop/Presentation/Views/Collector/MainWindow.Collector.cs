using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Shape = System.Windows.Shapes.Shape;
using AIUsage.Core.Config;
using AIUsage.Core.Json;
using AIUsage.Core.Models;
using AIUsage.Modules.Collection;
using AIUsage.Presentation.Charts;
using AIUsage.Presentation.Shared;
using static AIUsage.Core.Formatting.Formatters;

namespace AIUsage;

public partial class MainWindow
{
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
            NotifyRecoverableError(error);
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
            NotifyRecoverableError(error);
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
            NotifyRecoverableError(error);
        }
    }

    private async Task SetAutomaticCollectionAsync(ProviderState state, Process process, bool resume)
    {
        if (state.Stopping || state.Recording == resume) return;
        state.Recording = resume;
        if (!resume) state.ManualRefreshPending = false;
        UpdateButtons();
        SetProviderStatus(state, resume ? "Conectando…" : "En pausa", ProviderStatusLevel.Neutral);
        if (state.LatestSample is { } last) RenderOverviewProvider(state, last);
        try { await SendMonitorCommandAsync(state, process, resume ? "resume" : "pause"); }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            if (state.Active != process || state.Recording != resume) return;
            state.Recording = !resume;
            UpdateButtons();
            SetProviderStatus(state, "Error al cambiar el monitoreo", ProviderStatusLevel.Warning);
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
        var providerName = state.Kind == ProviderKind.Codex ? "Codex" : "Antigravity";
        SetProviderStatus(state, watch ? "Conectando…" : "Consultando…", ProviderStatusLevel.Neutral);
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
            else if (!state.LatestSucceeded) SetProviderStatus(state, FriendlyError(state.Kind, errors), ProviderStatusLevel.Warning);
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
            var previousQuota = state.QuotaFor();
            var previousGemini = state.QuotaFor("gemini");
            var previousOther = state.QuotaFor("claude_gpt");
            var sample = QuotaSample.From(body, watch, state.Kind);
            if (state.Kind == ProviderKind.Codex)
            {
                codexQuotaFailure = sample is null ? body.Text("reason") : null;
                if (codexQuotaFailure == "codex-missing")
                {
                    detectedCodexPath = null;
                    Collector.InvalidateCodexPath();
                }
                if (sample is not null) codexSetupError = null;
                UpdateCodexSetup();
            }
            else if (state.Kind == ProviderKind.Antigravity)
            {
                antigravityQuotaFailure = sample is null ? body.Text("reason") : null;
                if (sample is not null)
                {
                    agyAvailable = true;
                    antigravitySetupError = null;
                }
                UpdateAntigravitySetup();
            }
            if (body.Get("accountScope").ValueKind != JsonValueKind.Undefined && body.Text("accountScope") != state.AccountScope)
                await ChangeQuotaAccountAsync(state, body.Text("accountScope"), sample?.At ?? DateTimeOffset.UtcNow);
            if (sample is not null)
            {
                state.LatestSucceeded = true;
                state.ReconnectAttempts = 0;
                state.LatestSample = sample;
                AddSample(state, sample);
                UpdateProviderLiveBadges(state, sample);
                RenderOverviewProvider(state, sample);
                if (!state.Stopping)
                    SetProviderStatus(state, state.Recording ? "En vivo" : watch ? "En pausa" : "Actualizado",
                        watch && !state.Recording ? ProviderStatusLevel.Neutral : ProviderStatusLevel.Live);
            }
            else if (!state.Stopping)
            {
                state.LatestSucceeded = false;
                var unavailable = body.Text("reason") switch
                {
                    "agy-missing" => "Falta el lector de cuota",
                    "agy-sign-in-required" => "Iniciá sesión en Antigravity",
                    "agy-no-windows" => "Sin ventanas de cuota reportadas",
                    "agy-timeout" => "La consulta de cuota tardó demasiado",
                    "agy-unavailable" => "No se pudo consultar la cuota",
                    "codex-missing" => "No se encontró codex.exe",
                    "codex-sign-in-required" => "Iniciá sesión en Codex con ChatGPT",
                    "codex-timeout" => "La consulta de Codex tardó demasiado",
                    "codex-unavailable" => "No se pudo iniciar Codex",
                    _ => "Esperando lectura",
                };
                SetProviderStatus(state, state.LatestSample is null ? unavailable : "Lectura anterior", ProviderStatusLevel.Warning);
                if (state.LatestSample is { } last) RenderOverviewProvider(state, last);
            }
            if (previousQuota != state.QuotaFor() || previousGemini != state.QuotaFor("gemini") ||
                previousOther != state.QuotaFor("claude_gpt"))
            {
                SyncWindowMode(state);
                if (activePage == "benchmarks")
                {
                    RenderBenchmarks();
                    if (IsVersusVisible) RenderVersus();
                }
                else if (activePage == "activity" && state.Kind == activeProvider)
                {
                    if (IsSingleChatSelected()) RenderInteractions();
                    else RenderAnalyticsPage();
                }
            }
            if (state.Kind == activeProvider && AggregateUi.IsVisible && SelectedProjectFilter() is null)
                RenderAccountQuotaKpi(IsWeeklyOnly(state) ? 10080 : analyticsBlockMinutes);
            if (IsValueTabVisible && state.Kind == valueProvider) RenderBenchmarkValueTab();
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
                if (state.Kind == activeProvider && ActivityPanel.IsVisible && AggregateUi.IsVisible)
                {
                    RenderCostAnalytics();
                    RenderAnalyticsPage();
                }
                if (IsVersusVisible) RenderVersus();
                if (IsValueTabVisible && state.Kind == valueProvider) RenderBenchmarkValueTab();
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
                ActivityUi.ProjectPicker.ItemsSource = null;
                ActivityUi.SessionPicker.ItemsSource = null;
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
            if (OverviewPanel.IsVisible) ChartRenderer.DrawQuotaChart(OverviewUi.OverviewChart, OverviewUi.OverviewEmpty, state);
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
            if (ActivityUi.ActProvCodexSub is not null) ActivityUi.ActProvCodexSub.Text = state.SubLabel;
            if (ActivityUi.ActCodexPlanText is not null)
                ActivityUi.ActCodexPlanText.Text = FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, ProviderKind.Codex);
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
            if (ActivityUi.ActProvAgSub is not null) ActivityUi.ActProvAgSub.Text = state.SubLabel;
            if (ActivityUi.ActAgPlanText is not null)
                ActivityUi.ActAgPlanText.Text = AntigravityQuotaLabel(sample);
        }
    }

    private static string FriendlyError(ProviderKind kind, string errors)
    {
        if (errors.Contains("node:sqlite", StringComparison.Ordinal) || errors.Contains("zstdDecompressSync", StringComparison.Ordinal))
            return "Node.js 24 requerido";
        if (kind == ProviderKind.Antigravity) return "No se pudo iniciar el colector de Antigravity";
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

    private void UpdateButtons()
    {
        var state = Current;
        ActivityUi.ProjectPicker.IsEnabled = ActivityUi.SessionPicker.IsEnabled = state.WatchProcess && state.Active is not null && !state.Stopping && !closing;
        if (activePage == "overview")
        {
            var all = DetectedProviders();
            var anyStopping = all.Any(s => s.Stopping);
            var anyRecording = all.Any(s => s.Recording);
            var canRefresh = all.Any(s => !s.Stopping && !s.ManualRefreshPending && (!s.Busy || (s.WatchProcess && s.Active is not null)));
            var canToggle = all.Any(s => !s.Stopping && (!s.Busy || (s.WatchProcess && s.Active is not null)));
            RefreshButton.IsEnabled = !closing && !detectingProviders && (canRefresh || all.Length == 0);
            RecordButton.Visibility = VisibleWhen(all.Length > 0);
            RecordButton.IsEnabled = !closing && canToggle;
            UpdateRecordingAction(anyStopping, anyRecording);
        }
        else
        {
            RefreshButton.IsEnabled = !closing && !detectingProviders && !state.Stopping && !state.ManualRefreshPending && (!state.Busy || (state.WatchProcess && state.Active is not null));
            RecordButton.Visibility = VisibleWhen(state.Detected);
            RecordButton.IsEnabled = !closing && state.Detected && !state.Stopping && (!state.Busy || (state.WatchProcess && state.Active is not null));
            UpdateRecordingAction(state.Stopping, state.Recording);
        }
    }

    private void UpdateRecordingAction(bool stopping, bool recording)
    {
        RecordButton.Content = stopping ? "Cerrando…" : recording ? "Pausar" : "Reanudar";
        RecordButton.SetResourceReference(FrameworkElement.TagProperty, stopping || recording ? "IconPauseGeo" : "IconPlayGeo");
        RecordButton.ToolTip = stopping ? "Cerrando el monitoreo"
            : recording ? "Pausar el monitoreo automático" : "Reanudar el monitoreo automático";
    }

    private void SetProviderStatus(ProviderState state, string message, ProviderStatusLevel level)
    {
        state.StatusMessage = message;
        state.StatusLevel = level;
        var brushKey = ThemeManager.StatusBrushKey(level);
        if (state.Kind == ProviderKind.Codex)
        {
            ActivityUi.ActProvCodexSub.Text = state.LatestSample is not null ? state.SubLabel : message;
            if (ActivityUi.ActProvCodexDot is not null) ActivityUi.ActProvCodexDot.SetResourceReference(Shape.FillProperty, brushKey);
            if (OverviewUi.OvCodexDot is not null) OverviewUi.OvCodexDot.SetResourceReference(Shape.FillProperty, brushKey);
            if (OverviewUi.OvCodexMeta is not null)
                OverviewUi.OvCodexMeta.Text = state.LatestSample is { } cs ? $"{message} · {ClockTime(cs.At)}" : message;
        }
        else
        {
            ActivityUi.ActProvAgSub.Text = state.LatestSample is not null ? state.SubLabel : message;
            if (ActivityUi.ActProvAgDot is not null) ActivityUi.ActProvAgDot.SetResourceReference(Shape.FillProperty, brushKey);
            if (OverviewUi.OvAgDot is not null) OverviewUi.OvAgDot.SetResourceReference(Shape.FillProperty, brushKey);
            if (OverviewUi.OvAgMeta is not null)
                OverviewUi.OvAgMeta.Text = state.LatestSample is { } ags ? $"{message} · {ClockTime(ags.At)}" : message;
        }
        RefreshTopStatus();
    }

    private void RefreshTopStatus()
    {
        if (activePage is "overview" or "benchmarks")
        {
            var c = providers[ProviderKind.Codex];
            var a = providers[ProviderKind.Antigravity];
            if (!c.Detected || !a.Detected)
            {
                var only = c.Detected ? c : a.Detected ? a : null;
                SetStatusDisplay(only?.StatusMessage ?? (providersChecked ? "Sin agentes detectados" : "Buscando agentes…"),
                    only?.StatusLevel ?? ProviderStatusLevel.Neutral);
                ProviderDetail.Text = only?.LatestSample is { } sample ? $" · {ClockTime(sample.At)}" : "";
                ProviderDetail.ToolTip = only?.LatestSample is { } latest ? $"Última lectura {LocalTime(latest.At)}" : null;
                return;
            }
            var bothLive = c.StatusLevel == ProviderStatusLevel.Live && a.StatusLevel == ProviderStatusLevel.Live;
            var anyLive = c.StatusLevel == ProviderStatusLevel.Live || a.StatusLevel == ProviderStatusLevel.Live;
            var statusLevel = anyLive ? ProviderStatusLevel.Live
                : c.StatusLevel == ProviderStatusLevel.Warning || a.StatusLevel == ProviderStatusLevel.Warning
                    ? ProviderStatusLevel.Warning : ProviderStatusLevel.Neutral;
            var msg = bothLive ? "Codex y Antigravity en vivo"
                : c.StatusLevel == ProviderStatusLevel.Live ? $"Codex en vivo · Antigravity: {a.StatusMessage}"
                : a.StatusLevel == ProviderStatusLevel.Live ? $"Antigravity en vivo · Codex: {c.StatusMessage}"
                : $"Codex: {c.StatusMessage} · Antigravity: {a.StatusMessage}";
            SetStatusDisplay(msg, statusLevel);
            var latestAt = new[] { c.LatestSample?.At, a.LatestSample?.At }.Where(t => t.HasValue).Max();
            ProviderDetail.Text = latestAt.HasValue ? $" · {ClockTime(latestAt.Value)}" : "";
            ProviderDetail.ToolTip = latestAt.HasValue ? $"Última lectura {LocalTime(latestAt.Value)}" : null;
        }
        else
        {
            var state = Current;
            SetStatusDisplay(state.StatusMessage, state.StatusLevel);
            if (state.LatestSample is { } sample)
            {
                var planLabel = FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, state.Kind);
                ProviderDetail.Text = $" · {planLabel} · {ClockTime(sample.At)}";
                ProviderDetail.ToolTip = $"{planLabel} · Última lectura {LocalTime(sample.At)}";
            }
            else
            {
                ProviderDetail.Text = "";
                ProviderDetail.ToolTip = null;
            }
        }
    }

    private void SetStatusDisplay(string message, ProviderStatusLevel level)
    {
        Status.Text = message;
        Status.ToolTip = message.Contains("en vivo", StringComparison.OrdinalIgnoreCase)
            ? $"Consulta automática cada {Collector.IntervalSeconds} s" : null;
        StatusDot.SetResourceReference(Shape.FillProperty, ThemeManager.StatusBrushKey(level));
    }

    private void AddSample(ProviderState state, QuotaSample sample)
    {
        if (sample.AccountScope is null) state.Samples.Clear();
        state.Samples.Add(sample with
        {
            Root = JsonSerializer.SerializeToElement(new { quota = sample.Quota, accountScope = sample.AccountScope }),
        });
        if (state.Samples.Count > 500) state.Samples.RemoveRange(0, state.Samples.Count - 500);
        state.HistoryDirty = true;
        if (state.Kind == overviewChartProvider)
        {
            RefreshHistoryIfVisible();
            if (OverviewPanel.Visibility == Visibility.Visible)
                ChartRenderer.DrawQuotaChart(OverviewUi.OverviewChart, OverviewUi.OverviewEmpty, state);
        }
    }
}

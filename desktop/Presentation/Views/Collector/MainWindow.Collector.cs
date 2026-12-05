using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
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
            await Task.WhenAll(
                InitializeProviderAsync(providers[ProviderKind.Codex]),
                InitializeProviderAsync(providers[ProviderKind.Antigravity]));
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
            var targets = activePage == "overview" ? providers.Values.ToArray() : [Current];
            await Task.WhenAll(targets.Select(RefreshProviderAsync));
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
        try
        {
            var targets = activePage == "overview" ? providers.Values.ToArray() : [Current];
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
        var shouldAutoReconnect = false;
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
            else if (watch && !closing)
            {
                if (state.ReconnectAttempts < AppConfig.Current.Collector.ReconnectBackoffSeconds.Length)
                {
                    shouldAutoReconnect = true;
                    SetProviderStatus(state, "Reconectando…", Amber);
                }
                else
                {
                    SetProviderStatus(state, !state.LatestSucceeded ? FriendlyError(state.Kind, errors) : "Detenido", Amber);
                }
            }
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
            var sample = QuotaSample.From(body, watch, state.Kind);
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
                        watch && !state.Recording ? MutedDot : Online);
            }
            else if (!state.Stopping)
            {
                state.LatestSucceeded = false;
                SetProviderStatus(state, state.LatestSample is null ? "Esperando lectura" : "Lectura anterior", Amber);
                if (state.LatestSample is { } last) RenderOverviewProvider(state, last);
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
                ActivityUi.ActAgPlanText.Text = sample.IsWeeklyOnly ? "Solo semanal" : "Gemini & Claude/GPT";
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
        state.StatusLevel = color == Online ? ProviderStatusLevel.Live
            : color == Amber ? ProviderStatusLevel.Warning
            : ProviderStatusLevel.Neutral;
        if (state.Kind == ProviderKind.Codex)
        {
            if (ActivityUi.ActProvCodexDot is not null) ActivityUi.ActProvCodexDot.Fill = color;
            if (OverviewUi.OvCodexDot is not null) OverviewUi.OvCodexDot.Fill = color;
            if (OverviewUi.OvCodexMeta is not null)
                OverviewUi.OvCodexMeta.Text = state.LatestSample is { } cs ? $"{message} · {ClockTime(cs.At)}" : message;
        }
        else
        {
            if (ActivityUi.ActProvAgDot is not null) ActivityUi.ActProvAgDot.Fill = color;
            if (OverviewUi.OvAgDot is not null) OverviewUi.OvAgDot.Fill = color;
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
            var bothLive = c.StatusLevel == ProviderStatusLevel.Live && a.StatusLevel == ProviderStatusLevel.Live;
            var anyLive = c.StatusLevel == ProviderStatusLevel.Live || a.StatusLevel == ProviderStatusLevel.Live;
            var dot = bothLive || anyLive ? Online
                : (c.StatusLevel == ProviderStatusLevel.Warning || a.StatusLevel == ProviderStatusLevel.Warning ? Amber : MutedDot);
            var msg = bothLive ? "Codex y Antigravity en vivo"
                : c.StatusLevel == ProviderStatusLevel.Live ? $"Codex en vivo · Antigravity: {a.StatusMessage}"
                : a.StatusLevel == ProviderStatusLevel.Live ? $"Antigravity en vivo · Codex: {c.StatusMessage}"
                : $"Codex: {c.StatusMessage} · Antigravity: {a.StatusMessage}";
            SetStatusDisplay(msg, dot);
            var latestAt = new[] { c.LatestSample?.At, a.LatestSample?.At }.Where(t => t.HasValue).Max();
            ProviderDetail.Text = latestAt.HasValue ? $"· {ClockTime(latestAt.Value)}" : "";
            ProviderDetail.ToolTip = latestAt.HasValue ? $"Última lectura {LocalTime(latestAt.Value)}" : null;
        }
        else
        {
            var state = Current;
            SetStatusDisplay(state.StatusMessage, ThemeManager.StatusBrush(state.StatusLevel));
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

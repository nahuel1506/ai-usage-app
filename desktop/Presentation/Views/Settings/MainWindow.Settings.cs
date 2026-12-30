using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Modules.Updates;
using QuotaLab.Modules.Pricing;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Settings;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private SettingsView SettingsUi => (SettingsView)SettingsOverlay.Child;
    private bool SettingsOpen => SettingsOverlay.Child?.Visibility == Visibility.Visible;
    private bool AgentsOpen => SettingsOpen && SettingsUi.AgentsTab.IsSelected;
    private IInputElement? settingsReturnFocus;
    private JsonElement refreshedCatalog;

    private void MountSettings()
    {
        SettingsOverlay.Child = new SettingsView { Visibility = Visibility.Collapsed };
        SettingsUi.VersionText.Text = $"v{AppUpdates.CurrentVersion}" + (System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "build.ps1")) ? " · Local" : "");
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
        SettingsUi.AgentInfo.SelectedAgentChanged += () =>
        {
            SettingsUi.AgentInfo.CopyDiagnostic.Content = "Copiar diagnóstico";
            ShowSourceDetails();
            RenderProviderDiagnostics();
        };
        SettingsUi.AgentInfo.RefreshQuota.Click += RefreshSelectedQuota;
        var log = SettingsUi.AgentInfo.QuotaLog;
        log.Expanded += async (_, args) =>
        {
            if (args.OriginalSource != log) return;
            log.Content = new QuotaDiagnosticView();
            ShowSourceDetails();
            if (!IsLoaded) return;
            log.BringIntoView();
            await RefreshActivityHistoryAsync();
            if (!closing && AgentsOpen && log.IsExpanded) ShowSourceDetails();
        };
        log.Collapsed += (_, args) =>
        {
            if (args.OriginalSource == log) log.Content = null;
        };
        SettingsUi.AgentInfo.AutoClaudeUsage.Click += ChangeClaudeUsage;
        SettingsUi.AgentInfo.CopyDiagnostic.Click += CopyAgentDiagnostic;
        SettingsUi.AgentInfo.RefreshPricing.Click += RefreshPricingClicked;
        SettingsUi.RuntimeTools.Expanded += (_, _) => _ = RefreshRuntimeDiagnosticsAsync(forceRefresh: false);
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
    }

    private void OpenSettingsClicked(object sender, RoutedEventArgs e) => OpenSettings();

    private void OpenAgentDiagnostics(ProviderKind? selected = null)
    {
        OpenSettings();
        SettingsUi.AgentsTab.IsSelected = true;
        if ((selected ?? statusProvider) is { } provider)
            SettingsUi.AgentInfo.Sources.SelectedValue = provider;
    }

    private void OpenQuotaDiagnostic(ProviderKind provider, string? pool)
    {
        OpenAgentDiagnostics(provider);
        var log = SettingsUi.AgentInfo.QuotaLog;
        log.IsExpanded = true;
        if (log.Content is QuotaDiagnosticView diagnostic) diagnostic.Controller.SelectPool(pool);
        Dispatcher.InvokeAsync(() =>
        {
            if (AgentsOpen && log.IsExpanded) log.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OpenSettings()
    {
        if (SettingsOpen) return;
        ActivityDialogs.Close();
        if (SettingsOverlay.Child is null) MountSettings();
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
        ScheduleBalanceExpiry();
        if (settingsReturnFocus is UIElement { IsVisible: true, IsEnabled: true, Focusable: true } previous)
            Keyboard.Focus(previous);
        else if (SettingsNav.IsVisible) SettingsNav.Focus();
        else SidebarToggle.Focus();
        settingsReturnFocus = null;
    }

    private void RefreshSourceCards()
    {
        var view = SettingsUi.AgentInfo;
        var now = DateTimeOffset.Now;
        view.SetSources(providers.Values.OrderBy(s => s.Kind).Select(s => AgentSourceRow.For(s, now)).ToArray());
        ShowSourceDetails();
        var catalog = DetectedProviders().Select(s => s.CurrentAnalytics.Get("catalog"))
            .Append(refreshedCatalog)
            .Where(c => c.ValueKind == JsonValueKind.Object)
            .OrderByDescending(c => c.Date("syncedAt")).FirstOrDefault();
        view.PricingSourceDetail.Text = DescribePricing(catalog);
        ScheduleBalanceExpiry();
    }

    private async void RefreshSelectedQuota(object sender, RoutedEventArgs e)
    {
        if (SettingsUi.AgentInfo.Selected is not { } selected) return;
        var state = providers[selected.Provider];
        if (!state.Detected || !CanRefreshQuota(state)) return;
        SettingsUi.AgentInfo.CopyDiagnostic.Content = "Copiar diagnóstico";
        try { await RefreshProviderAsync(state); }
        catch (Exception error)
        {
            App.LogCrash("RefreshSelectedQuota", error);
            NotifyRecoverableError();
        }
    }

    private void ChangeClaudeUsage(object sender, RoutedEventArgs e)
    {
        if (SettingsUi.AgentInfo.Selected?.Provider != ProviderKind.ClaudeCode) return;
        var state = providers[ProviderKind.ClaudeCode];
        var view = SettingsUi.AgentInfo;
        var enabled = view.AutoClaudeUsage.IsChecked == true;
        AppSettings.Update(settings => settings.ClaudeAutoUsage = enabled);
        if (AppSettings.Load().ClaudeAutoUsage != enabled)
        {
            view.AutoClaudeUsage.IsChecked = !enabled;
            view.ClaudeUsageHint.Text = "No se pudo guardar el cambio. Revisá los permisos de la carpeta de datos.";
            return;
        }
        view.CopyDiagnostic.Content = "Copiar diagnóstico";
        state.ClaudeUsageStatus = null;
        RefreshSourceCards();
        UpdateClaudeSetup();
        if (enabled && state.Recording && state.Active is not null) RefreshSelectedQuota(sender, e);
    }

    private void CopyAgentDiagnostic(object sender, RoutedEventArgs e)
    {
        var view = SettingsUi.AgentInfo;
        if (view.Selected is not { } selected) return;
        try
        {
            Clipboard.SetText(AgentDiagnostic(providers[selected.Provider]));
            view.CopyDiagnostic.Content = "Diagnóstico copiado";
        }
        catch (System.Runtime.InteropServices.ExternalException) { view.CopyDiagnostic.Content = "Reintentar copia"; }
    }

    // Build from known labels only. The expanded panel also contains local
    // paths, model names and provider output which should never be shared.
    internal string AgentDiagnostic(ProviderState state)
    {
        var row = AgentSourceRow.For(state, DateTimeOffset.Now);
        var lines = new List<string>
        {
            $"QuotaLab v{AppUpdates.CurrentVersion} · {row.Name}",
            $"Cuota · {row.Quota.Label} · Chats · {row.Chats.Label}",
            $"CLI · {(state.CliPath is null ? "Sin detectar" : "Detectada")}",
        };
        if (state.Kind == ProviderKind.ClaudeCode)
        {
            lines.Add($"statusLine · {(claudeStatusLineBridgeInstalled ? "Configurado" : "Sin configurar")}");
            if (AppSettings.Load().ClaudeAutoUsage)
                lines.Add("Consulta /usage · Automática · " + (ClaudeUsageHelp(state.ClaudeUsageStatus) ?? "Activada"));
        }
        if (state.QuotaFailure is { } reason)
        {
            var label = state.ClaudeUsageStatus is not null ? QuotaNotice(state).Label : reason switch
            {
                "claude-desktop-waiting" => "Claude Desktop aún sin informe",
                "claude-account-changed" => "Cambio de cuenta",
                "claude-statusline-required" => "Sin informe de la terminal",
                _ => QuotaNotice(state).Label,
            };
            lines.Add($"Motivo · {label}");
        }
        if (state.LastReportAt is { } last)
        {
            var source = state.StaleDesktopAt is not null ? "Claude Desktop" : state.AccountBalance?.Quota.Text("source") switch
            {
                "claude-desktop" => "Claude Desktop",
                "claude-usage" => "Claude Code /usage",
                "claude-cache" => "Caché de la CLI",
                "claude-jsonl" => "Registro de sesión",
                "claude-statusline" => "statusLine",
                _ => row.Name,
            };
            lines.Add($"Última lectura · {last.LocalDateTime:dd/MM/yyyy HH:mm} · {source}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private async void RefreshPricingClicked(object sender, RoutedEventArgs e)
    {
        var view = SettingsUi.AgentInfo;
        if (!view.RefreshPricing.IsEnabled || closing) return;
        view.RefreshPricing.IsEnabled = false;
        view.RefreshPricing.Content = "Actualizando…";
        view.ShowPricingResult("");
        try
        {
            var result = await Task.Run(() => PlanValueEngine.RefreshPricingAsync(lifetime.Token));
            if (closing) return;
            if (result.Get("updated").ValueKind != JsonValueKind.True)
            {
                view.ShowPricingResult("No se pudo actualizar el catálogo. Se conservan las tarifas anteriores.");
                return;
            }
            // The local catalog is ready even when all collectors are paused.
            refreshedCatalog = result;
            view.PricingSourceDetail.Text = DescribePricing(result);
            var waiting = false;
            foreach (var state in DetectedProviders())
            {
                if (!state.WatchProcess || state.Active is not { } process || state.Stopping) continue;
                try { await SendMonitorCommandAsync(state, process, "reload-pricing"); }
                catch (Exception error) when (error is System.IO.IOException or InvalidOperationException)
                {
                    waiting = true;
                }
            }
            if (closing) return;
            if (pricedSnapshot is { Length: > 0 } runs) _ = EnsureBenchmarkApiCostsAsync(runs);
            view.ShowPricingResult(waiting
                ? "Catálogo actualizado. Algún agente necesita reconectarse para aplicar las tarifas."
                : "Catálogo actualizado. Los equivalentes se recalculan con la próxima lectura de cada agente.");
        }
        catch (Exception error)
        {
            if (closing) return;
            App.LogCrash("RefreshPricing", error);
            view.ShowPricingResult("No se pudieron actualizar las tarifas. Revisá la conexión y la instalación de Node.js.");
        }
        finally
        {
            view.RefreshPricing.IsEnabled = true;
            view.RefreshPricing.Content = "Actualizar tarifas";
        }
    }

    private void ShowSourceDetails()
    {
        var view = SettingsUi.AgentInfo;
        if (view.Selected is not { } selected) return;
        var state = providers[selected.Provider];
        var showUsage = selected.Provider == ProviderKind.ClaudeCode && state.Detected;
        view.ClaudeUsageOptions.Visibility = VisibleWhen(showUsage);
        if (showUsage)
        {
            var enabled = AppSettings.Load().ClaudeAutoUsage;
            view.AutoClaudeUsage.IsChecked = enabled;
            view.ClaudeUsageHint.Text = enabled && !state.Recording ? "La consulta se reanuda con el monitoreo."
                : enabled && ClaudeUsageHelp(state.ClaudeUsageStatus) is { } hint && state.LatestSucceeded ? hint
                : enabled ? "Usa /usage de Claude Code sin enviar una consigna al modelo."
                : "Usa /usage de la terminal. Iniciá sesión con la misma cuenta que en Claude Desktop.";
        }
        view.RefreshQuota.Visibility = VisibleWhen(state.Detected);
        view.RefreshQuota.IsEnabled = CanRefreshQuota(state);
        view.RefreshQuota.Content = state.ManualRefreshPending ? "Consultando…" : "Consultar cuota";
        view.QuotaLog.Visibility = VisibleWhen(state.Detected);
        if (!state.Detected) view.QuotaLog.IsExpanded = false;
        if (view.QuotaLog.Content is QuotaDiagnosticView diagnostic)
            diagnostic.Controller.Show(state, activityRuns);
        view.SourceStatus.Text = !state.Detected ? "" : state.LastReportAt is { } last
            ? $"Última lectura {LocalTime(last)} · {state.StatusMessage}" : state.StatusMessage;
        view.SourceDetail.Text = state.Detected ? DescribeSource(state, selected.Models) : "";
    }

    internal static string DescribePricing(JsonElement catalog)
    {
        var version = catalog.Text("builtInVersion");
        var label = DateOnly.TryParseExact(version, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? $"Tarifas base del {date.ToString("dd/MM/yyyy", Locale)}"
            : string.IsNullOrWhiteSpace(version) ? "Tarifas de referencia" : $"Tarifas base · {version}";
        if (catalog.Date("syncedAt") is not { } at) return $"{label} · Actualización diaria.";
        var coverage = catalog.Count("externalModels") switch
        {
            long count when count > 0 => $" · Precios externos para {CountLabel(count, "modelo")}",
            0 => " · Sin precios externos",
            _ => ""
        };
        return $"{label}{coverage} · Última sincronización {LocalTime(at)}";
    }

    internal static string DescribeSource(ProviderState state, AgentModelCoverage? models = null)
    {
        var lines = new List<string>();
        if (state.StaleDesktopAt is not null)
            lines.Add("Informe vencido de Claude Desktop · Excluido del saldo actual");
        else if (state.AccountBalance is { } sample)
        {
            var plan = FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, state.Kind);
            var latency = sample.Quota.Count("readMs") is { } ms ? $" · Consulta en {Number(ms)} ms" : "";
            lines.Add(state.Kind switch
            {
                ProviderKind.Antigravity when sample.Quota.Text("source") == "agy-cli" =>
                    "Cuota vía agy /usage" + latency + (sample.AccountScope is null ? " · Cuenta sin verificar" : ""),
                ProviderKind.Antigravity => "Esperando la lectura de cuota de Antigravity.",
                ProviderKind.ClaudeCode => plan + " · " + (sample.Quota.Text("source") switch
                {
                    "claude-desktop" => "Informe local de Claude Desktop · Sin horario de reinicio",
                    "claude-usage" => "Cuota vía Claude Code /usage" + latency,
                    "claude-cache" => "Cuota guardada por Claude Code",
                    "claude-jsonl" => "Cuota informada en el chat",
                    "claude-statusline" => "Cuota vía statusLine",
                    _ => "Cuota local",
                }),
                _ => plan + latency,
            });
        }

        var evidence = state.SourceEvidence;
        var coverage = evidence.Get("historyCoverage");
        if (coverage.Count("scannedFiles") is { } read && coverage.Count("discoveredFiles") is { } found)
        {
            var records = evidence.Get("tokenRecords");
            var steps = records.Get("sameAccount").Count("observedRequests");
            var unverified = records.Get("unverifiedAccount").Count("observedRequests");
            lines.Add($"Archivos leídos · {Number(read)} de {Number(found)}"
                + (steps is { } calls ? $" · {CountLabel(calls, "llamada")} en 24 h" : "")
                + (unverified > 0 ? $" · {Number(unverified)} sin cuenta verificada" : ""));
        }

        models ??= AgentModelCoverage.Read(state.CurrentAnalytics.Get("periods").Get("30d"));
        if (models.Names.Length > 0) lines.Add($"Modelos en tus chats (30 días) · {models.Names}");
        if (models.Missing.Length > 0) lines.Add($"Sin equivalente API en algunas llamadas · {models.Missing}");
        if (models.Unidentified) lines.Add("Hay llamadas sin modelo identificado.");
        return string.Join(Environment.NewLine, lines);
    }
}

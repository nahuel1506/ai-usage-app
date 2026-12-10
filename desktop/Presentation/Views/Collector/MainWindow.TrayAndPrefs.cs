using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private readonly TrayIconService trayIcon = new();
    private readonly QuotaAlertTracker alertTracker = new();
    private readonly DispatcherTimer prefsSavedTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private AppSettings.State userPrefs = new();
    private bool forceExit;
    private bool loadingSettingsUi;
    private RuntimeDiagnostic[]? cachedRuntimeDiagnostics;
    private bool loadingRuntimeDiagnostics;
    private string? installingRuntimeId;
    private string? runtimeInstallProgressText;

    private void InitializeTrayAndPreferences()
    {
        userPrefs = AppSettings.Load();
        prefsSavedTimer.Tick += (_, _) =>
        {
            prefsSavedTimer.Stop();
            if (SettingsUi?.PrefsSavedText is not null)
                SettingsUi.PrefsSavedText.Visibility = Visibility.Collapsed;
        };
        trayIcon.Initialize(
            openAction: () => Dispatcher.InvokeAsync(RestoreFromTray),
            toggleRecordingAction: () => Dispatcher.InvokeAsync(() => ToggleRecording(this, new RoutedEventArgs())),
            openPreferencesAction: () => Dispatcher.InvokeAsync(() =>
            {
                RestoreFromTray();
                OpenSettings();
            }),
            exitAction: () => Dispatcher.InvokeAsync(ExitApplicationFromTray));
        Closed += (_, _) =>
        {
            prefsSavedTimer.Stop();
            trayIcon.Dispose();
        };
    }

    internal void StartMinimizedToTray()
    {
        ShowInTaskbar = false;
        WindowState = WindowState.Minimized;
        Show();
        Hide();
    }

    private void RestoreFromTray()
    {
        ShowInTaskbar = true;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitApplicationFromTray()
    {
        forceExit = true;
        if (!IsVisible) RestoreFromTray();
        Close();
    }

    private bool HandleMinimizeToTrayOnClose()
    {
        if (forceExit || applyingUpdate || benchmarkSuiteRunning || !userPrefs.MinimizeToTray)
            return false;

        ShowInTaskbar = false;
        Hide();
        if (!userPrefs.TrayCloseHintShown)
        {
            userPrefs.TrayCloseHintShown = true;
            AppSettings.Update(s => s.TrayCloseHintShown = true);
            trayIcon.ShowNotification(
                "QuotaLab sigue en segundo plano",
                "Seguimos registrando tu cuota en la bandeja del sistema. Hacé clic derecho en el ícono para salir.",
                warning: false,
                silent: true);
        }
        return true;
    }

    private void ProcessQuotaAlertsAndTray(QuotaSample sample)
    {
        var alerts = alertTracker.Evaluate(
            sample,
            notifyLow: userPrefs.NotifyLowQuota,
            lowThresholdPct: userPrefs.LowQuotaThresholdPct,
            notifyReset: userPrefs.NotifyQuotaReset);
        foreach (var alert in alerts)
        {
            trayIcon.ShowNotification(
                alert.Title,
                alert.Message,
                warning: alert.Kind == QuotaAlertKind.LowQuota);
        }
        RefreshTrayTooltip();
    }

    private void RefreshTrayTooltip()
    {
        var detected = DetectedProviders();
        var anyRecording = detected.Any(p => p.Recording);
        trayIcon.SetRecordingState(anyRecording);

        if (detected.Length == 0)
        {
            trayIcon.UpdateTooltip("QuotaLab · Sin agentes detectados");
            return;
        }
        var lines = new List<string> { "QuotaLab" };
        foreach (var state in detected)
        {
            if (state.LatestSample is not { } sample)
            {
                lines.Add($"{state.Kind.DisplayName()}: {state.StatusMessage}");
                continue;
            }
            var pool = state.PrimaryQuotaPool;
            var left5h = sample.Left(300, pool);
            var leftW = sample.Left(10080, pool);
            var parts = new List<string>();
            if (left5h.HasValue) parts.Add($"{Percent(left5h)} 5h");
            if (leftW.HasValue) parts.Add($"{Percent(leftW)} sem");
            lines.Add($"{state.Kind.DisplayName()}: {(parts.Count > 0 ? string.Join(" · ", parts) : state.StatusMessage)}");
        }
        trayIcon.UpdateTooltip(string.Join("\n", lines));
    }

    private void NotifyBenchmarkSuiteFinished(int done, int total, int passed, bool cancelled)
    {
        if (!userPrefs.NotifyBenchmarkDone || done == 0) return;
        var title = cancelled ? "Benchmarks detenidos" : "Serie de benchmarks finalizada";
        var msg = $"{done} de {total} corridas completadas · {passed} aprobadas.";
        trayIcon.ShowNotification(title, msg, warning: false);
    }


    private void RenderSettingsPreferences()
    {
        userPrefs = AppSettings.Load();
        var startupNow = WindowsStartup.IsEnabled();

        loadingSettingsUi = true;
        try
        {
            SettingsUi.ShowAppearance(isDarkTheme, activeThemeId);

            SettingsUi.MinimizeToTrayCheck.IsChecked = userPrefs.MinimizeToTray;
            SettingsUi.StartWithWindowsCheck.IsChecked = startupNow;
            SettingsUi.NotifyLowQuotaCheck.IsChecked = userPrefs.NotifyLowQuota;
            SettingsUi.NotifyQuotaResetCheck.IsChecked = userPrefs.NotifyQuotaReset;
            SettingsUi.NotifyBenchmarkDoneCheck.IsChecked = userPrefs.NotifyBenchmarkDone;

            SettingsUi.SetThreshold(userPrefs.LowQuotaThresholdPct);

            RefreshSettingsSection();
        }
        finally
        {
            loadingSettingsUi = false;
        }
    }

    private void RefreshSettingsSection()
    {
        if (SettingsUi.AgentsTab.IsSelected)
        {
            RenderProviderDiagnostics();
            _ = RefreshRuntimeDiagnosticsAsync(forceRefresh: false);
        }
        else if (SettingsUi.DataTab.IsSelected)
        {
            RefreshStorageSectionAsync();
            UpdateAppUpdateButton();
        }
    }

    private async void RefreshStorageSectionAsync()
    {
        if (SettingsUi?.DataDirPathText is null) return;
        var dir = AppConfig.Current.DataDir;
        SettingsUi.DataDirPathText.Text = dir;
        SettingsUi.DataDirPathText.ToolTip = dir;
        SettingsUi.ResetDataDirBtn.Visibility = VisibleWhen(AppConfig.HasCustomDataDirOverride());
        var locked = benchmarkSuiteRunning;
        SettingsUi.ChangeDataDirBtn.IsEnabled = SettingsUi.ResetDataDirBtn.IsEnabled =
            SettingsUi.ClearRecordingsBtn.IsEnabled = SettingsUi.ClearArtifactsBtn.IsEnabled =
            SettingsUi.ClearBenchmarksBtn.IsEnabled = !locked;

        try
        {
            var stats = await Task.Run(() => DataStorageService.ComputeStats(dir));
            if (closing || SettingsUi?.StorageRecordingsStat is null) return;
            SettingsUi.StorageRecordingsStat.Text = stats.RecordingFiles > 0
                ? $"{DataStorageService.FormatBytes(stats.RecordingBytes)} · {Number(stats.RecordingFiles)} arch."
                : "Vacío";
            SettingsUi.StorageArtifactsStat.Text = stats.ArtifactItems > 0
                ? $"{DataStorageService.FormatBytes(stats.ArtifactBytes)} · {Number(stats.ArtifactItems)} arch."
                : "Vacío";
            SettingsUi.StorageBenchmarksStat.Text = stats.BenchmarkCount > 0
                ? $"{Number(stats.BenchmarkCount)} corridas · {DataStorageService.FormatBytes(stats.BenchmarkBytes)}"
                : "Sin corridas";
        }
        catch { /* ignore transient I/O errors while scanning stats */ }
    }

    private void ShowStorageStatus(string message, bool showRestart = false)
    {
        SettingsUi.StorageActionStatusText.Text = message;
        SettingsUi.RestartAppBtn.Visibility = VisibleWhen(showRestart);
        SettingsUi.StorageActionBanner.Visibility = Visibility.Visible;
    }

    private async void OnExportDataBackupClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportar respaldo de QuotaLab",
            Filter = "Archivo ZIP (*.zip)|*.zip",
            FileName = $"QuotaLab-backup-{DateTime.Now:yyyyMMdd-HHmm}.zip",
        };
        if (dialog.ShowDialog(this) != true) return;
        SettingsUi.ExportBackupBtn.IsEnabled = false;
        try
        {
            var count = await Task.Run(() => DataStorageService.ExportBackupZip(AppConfig.Current.DataDir, dialog.FileName));
            ShowStorageStatus($"Respaldo exportado ({Number(count)} archivos) en {dialog.FileName}.");
        }
        catch (Exception error)
        {
            ShowStorageStatus("No se pudo exportar el respaldo: " + error.Message);
        }
        finally
        {
            SettingsUi.ExportBackupBtn.IsEnabled = true;
        }
    }

    private async void OnChangeDataDirectoryClicked(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Elegí la nueva carpeta de datos para QuotaLab",
            InitialDirectory = Directory.Exists(AppConfig.Current.DataDir) ? AppConfig.Current.DataDir : null,
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;
        var target = System.IO.Path.GetFullPath(dialog.FolderName);
        if (string.Equals(target.TrimEnd('\\', '/'), AppConfig.Current.DataDir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return;

        var copyPrompt = MessageBox.Show(
            $"¿Querés copiar tus datos actuales (configuración, grabaciones y benchmarks) a:\n{target}?",
            "Cambiar carpeta de datos",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);
        if (copyPrompt == MessageBoxResult.Cancel) return;

        try
        {
            if (copyPrompt == MessageBoxResult.Yes)
                await Task.Run(() => DataStorageService.CopyDataContents(AppConfig.Current.DataDir, target));
            AppConfig.SaveCustomDataDir(target);
            SettingsUi.DataDirPathText.Text = target;
            SettingsUi.ResetDataDirBtn.Visibility = VisibleWhen(AppConfig.HasCustomDataDirOverride());
            ShowStorageStatus($"Carpeta actualizada a {target}. Reiniciá QuotaLab para aplicar el cambio en todos los procesos.", showRestart: true);
        }
        catch (Exception error)
        {
            ShowStorageStatus("No se pudo cambiar la carpeta de datos: " + error.Message);
        }
    }

    private void OnResetDataDirectoryClicked(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        AppConfig.SaveCustomDataDir(null);
        SettingsUi.ResetDataDirBtn.Visibility = Visibility.Collapsed;
        ShowStorageStatus($"Se restauró la ruta por defecto ({AppConfig.CanonicalDefaultDataDir()}). Reiniciá QuotaLab para aplicar.", showRestart: true);
    }

    private async void OnClearQuotaRecordingsClicked(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        if (MessageBox.Show(
                "¿Eliminar todas las grabaciones locales de historial de cuota?\nTu configuración y tus benchmarks se conservan intactos.",
                "Limpiar grabaciones de cuota",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var deleted = await Task.Run(() => DataStorageService.ClearRecordings(AppConfig.Current.DataDir));
        foreach (var state in providers.Values)
        {
            state.Samples.Clear();
            state.Balances = new();
        }
        DrawVisibleCharts();
        RefreshStorageSectionAsync();
        ShowStorageStatus($"Se eliminaron {Number(deleted)} archivos de grabaciones de cuota.");
    }

    private async void OnClearBenchmarkArtifactsClicked(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        if (MessageBox.Show(
                "¿Eliminar los artefactos de código y registros temporales de benchmarks?\nTodos los resultados, puntajes y tablas del leaderboard se mantienen.",
                "Limpiar artefactos de benchmarks",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var deleted = await Task.Run(() => DataStorageService.ClearBenchmarkArtifacts(AppConfig.Current.DataDir));
        RefreshStorageSectionAsync();
        ShowStorageStatus($"Se liberaron {Number(deleted)} elementos de artefactos y registros.");
    }

    private async void OnClearBenchmarkHistoryClicked(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        if (MessageBox.Show(
                "¿Borrar los resultados de benchmarks, sus registros y archivos temporales?\nSe conservan las lecturas de cuota y la configuración. Esta acción no se puede deshacer.",
                "Borrar historial de benchmarks",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await Task.Run(() =>
        {
            BenchmarkStore.ClearAll();
            DataStorageService.ClearBenchmarkArtifacts(AppConfig.Current.DataDir);
        });
        if (MountedBenchmarks is not null)
        {
            ResetClearedBenchmarkResults();
            RenderBenchmarkWorkspace();
        }
        RefreshStorageSectionAsync();
        ShowStorageStatus("Se borró el historial completo de benchmarks.");
    }

    private void OnRestartApplicationClicked(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch { }
        ExitApplicationFromTray();
    }

    private void RenderProviderDiagnostics()
    {
        SettingsUi.CodexDiagnostics.Child = SettingsUi.AntigravityDiagnostics.Child = SettingsUi.ClaudeDiagnostics.Child = null;

        foreach (var diag in GetProviderDiagnostics())
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var kind = diag.Kind;

            if (kind == ProviderKind.Antigravity && string.IsNullOrWhiteSpace(diag.CliPath))
            {
                var installAgyBtn = DiagnosticAction(installingAntigravityReader ? "Instalando…" : "Instalar CLI", emphasized: true);
                installAgyBtn.Margin = new Thickness(0, 0, 6, 0);
                installAgyBtn.IsEnabled = !installingAntigravityReader;
                installAgyBtn.ToolTip = "Descarga e instala el CLI oficial de Google Antigravity (agy.exe) con verificación SHA-512.";
                installAgyBtn.Click += (s, e) => SetupAntigravity(s, e);
                actions.Children.Add(installAgyBtn);
            }
            if (kind == ProviderKind.ClaudeCode && diag.Detected)
            {
                var slBtn = DiagnosticAction(
                    claudeStatusLineBridgeInstalled ? "Reinstalar statusLine" : "Activar statusLine",
                    emphasized: !claudeStatusLineBridgeInstalled);
                slBtn.Margin = new Thickness(0, 0, 6, 0);
                slBtn.ToolTip = "Configura el puente oficial statusLine en ~/.claude/settings.json para leer la cuota 5 h y semanal sin tocar credenciales.";
                slBtn.Click += (s, e) => InstallClaudeStatusLine(s, e);
                actions.Children.Add(slBtn);
            }

            var locateBtn = DiagnosticAction("Ubicar CLI…");
            System.Windows.Automation.AutomationProperties.SetName(locateBtn, $"Ubicar CLI de {diag.Name}");
            locateBtn.Click += async (_, _) =>
            {
                var ok = kind switch
                {
                    ProviderKind.Codex => await LocateCodexInteractiveAsync(),
                    ProviderKind.Antigravity => await LocateAgyInteractiveAsync(),
                    ProviderKind.ClaudeCode => await LocateClaudeInteractiveAsync(),
                    _ => false,
                };
                if (ok && SettingsOpen) RenderProviderDiagnostics();
            };
            actions.Children.Add(locateBtn);

            var missingCli = string.IsNullOrWhiteSpace(diag.CliPath);
            var statusLabel = !diag.Detected ? "Sin detectar" : missingCli ? "Sin ejecutable" : "Detectado";
            var (content, details) = DiagnosticRow(diag.Name, statusLabel, diag.Detected && missingCli, actions);
            if (!missingCli) AddDiagnosticDetail(details, $"Ejecutable · {diag.CliPath}");
            if (diag.Detected && !string.IsNullOrWhiteSpace(diag.HomePath))
                AddDiagnosticDetail(details, $"Datos · {diag.HomePath}");
            if (kind == ProviderKind.ClaudeCode && diag.Detected)
                AddDiagnosticDetail(details, claudeStatusLineBridgeInstalled
                    ? "Puente statusLine · Activo (la cuota se actualiza con cada turno de Claude Code)"
                    : "Puente statusLine · Inactivo (activalo para leer cuota 5 h y semanal)");

            var row = kind switch
            {
                ProviderKind.Codex => SettingsUi.CodexDiagnostics,
                ProviderKind.Antigravity => SettingsUi.AntigravityDiagnostics,
                _ => SettingsUi.ClaudeDiagnostics,
            };
            row.Child = content;
        }
    }

    private void OnSettingsPreferenceChanged(object sender, RoutedEventArgs e)
    {
        if (loadingSettingsUi) return;

        var minTray = SettingsUi.MinimizeToTrayCheck.IsChecked == true;
        var startWin = SettingsUi.StartWithWindowsCheck.IsChecked == true;
        var nLow = SettingsUi.NotifyLowQuotaCheck.IsChecked == true;
        var nReset = SettingsUi.NotifyQuotaResetCheck.IsChecked == true;
        var nBench = SettingsUi.NotifyBenchmarkDoneCheck.IsChecked == true;
        var thresh = SettingsUi.LowQuotaThreshold;
        var startupChanged = sender == SettingsUi.StartWithWindowsCheck;
        if (startupChanged && !WindowsStartup.SetEnabled(startWin))
        {
            loadingSettingsUi = true;
            try { SettingsUi.StartWithWindowsCheck.IsChecked = WindowsStartup.IsEnabled(); }
            finally { loadingSettingsUi = false; }
            prefsSavedTimer.Stop();
            SettingsUi.PrefsSavedText.Text = "No se pudo cambiar el inicio con Windows.";
            SettingsUi.PrefsSavedText.Visibility = Visibility.Visible;
            return;
        }
        AppSettings.Update(s =>
        {
            s.MinimizeToTray = minTray;
            if (startupChanged) s.StartWithWindows = startWin;
            s.NotifyLowQuota = nLow;
            s.LowQuotaThresholdPct = thresh;
            s.NotifyQuotaReset = nReset;
            s.NotifyBenchmarkDone = nBench;
        });
        userPrefs = AppSettings.Load();

        SettingsUi.PrefsSavedText.Text = "Guardado";
        SettingsUi.PrefsSavedText.Visibility = Visibility.Visible;
        prefsSavedTimer.Stop();
        prefsSavedTimer.Start();
    }

    private void OnTestNotificationClicked(object sender, RoutedEventArgs e) =>
        trayIcon.ShowNotification("QuotaLab", "Las notificaciones de escritorio están activas.");

    private async void OnRescanProvidersClicked(object sender, RoutedEventArgs e)
    {
        SettingsUi.RescanProvidersButton.IsEnabled = false;
        try
        {
            Collector.InvalidateCodexPath();
            Collector.InvalidateAgyPath();
            Collector.InvalidateClaudePath();
            await DetectProvidersAsync();
            await Task.WhenAll(DetectedProviders().Select(InitializeProviderAsync));
            if (SettingsOpen) RenderProviderDiagnostics();
        }
        finally
        {
            SettingsUi.RescanProvidersButton.IsEnabled = true;
        }
    }

    private async Task RefreshRuntimeDiagnosticsAsync(bool forceRefresh)
    {
        if (loadingRuntimeDiagnostics || closing) return;
        loadingRuntimeDiagnostics = true;
        try
        {
            var list = await RuntimeManager.InspectAllAsync(forceRefresh);
            if (closing) return;
            cachedRuntimeDiagnostics = list;
            if (SettingsOpen) RenderRuntimeDiagnostics();
            UpdateBenchmarkControls();
        }
        catch { /* ignore transient scan errors */ }
        finally
        {
            loadingRuntimeDiagnostics = false;
        }
    }

    private void RenderRuntimeDiagnostics()
    {
        if (SettingsUi?.RuntimeDiagnosticsPanel is null) return;
        var host = SettingsUi.RuntimeDiagnosticsPanel;
        host.Children.Clear();

        if (cachedRuntimeDiagnostics is null)
        {
            AddDiagnosticDetail(host, "Escaneando discos y entornos instalados…");
            return;
        }

        var codexDetected = providers[ProviderKind.Codex].Detected;
        foreach (var diag in cachedRuntimeDiagnostics)
        {
            var needsCodexFix = diag.NeedsCodexPortableFix && codexDetected;
            var isInstallingThis = string.Equals(installingRuntimeId, diag.Id, StringComparison.OrdinalIgnoreCase);
            var anyInstalling = installingRuntimeId is not null;
            var actions = new StackPanel { Orientation = Orientation.Horizontal };

            if (diag.CanInstallPortable)
            {
                var installLabel = isInstallingThis ? "Instalando…" : diag.Detected && !needsCodexFix
                    ? "Reinstalar portable" : "Instalar portable";
                var installBtn = DiagnosticAction(installLabel, emphasized: !diag.Detected || needsCodexFix);
                System.Windows.Automation.AutomationProperties.SetName(installBtn, $"{installLabel} · {diag.Name}");
                installBtn.Margin = new Thickness(0, 0, 6, 0);
                installBtn.IsEnabled = !anyInstalling && !benchmarkSuiteRunning;
                installBtn.ToolTip = diag.Id == "python"
                    ? "Instala Python 3.12 standalone oficial (~21 MB, SHA-256) aislado para QuotaLab y compatible con el sandbox de Codex, sin tocar tu Python del sistema."
                    : diag.Id == "node"
                        ? "Instala Node.js LTS oficial (~30 MB, SHA-256) aislado para QuotaLab y compatible con el sandbox de Codex."
                        : "Instala uv / uvx oficial (~15 MB, SHA-256) aislado para QuotaLab.";
                var id = diag.Id;
                installBtn.Click += async (_, _) => await InstallPortableRuntimeInteractiveAsync(id);
                actions.Children.Add(installBtn);
            }

            var locateBtn = DiagnosticAction("Ubicar…");
            System.Windows.Automation.AutomationProperties.SetName(locateBtn, $"Ubicar {diag.Name}");
            locateBtn.IsEnabled = !anyInstalling && !benchmarkSuiteRunning;
            locateBtn.ToolTip = "Elegí el ejecutable manualmente desde cualquier disco o carpeta.";
            var locId = diag.Id;
            locateBtn.Click += async (_, _) => await LocateRuntimeInteractiveAsync(locId);
            actions.Children.Add(locateBtn);

            if (diag.HasManualOverride)
            {
                var resetBtn = DiagnosticAction("Restablecer ruta");
                System.Windows.Automation.AutomationProperties.SetName(resetBtn, $"Volver a la detección automática de {diag.Name}");
                resetBtn.Margin = new Thickness(6, 0, 0, 0);
                resetBtn.IsEnabled = !anyInstalling && !benchmarkSuiteRunning;
                resetBtn.ToolTip = "Quitar ruta manual y volver a detección automática.";
                resetBtn.Click += async (_, _) =>
                {
                    RuntimeManager.ClearManualOverride(locId);
                    await RefreshRuntimeDiagnosticsAsync(forceRefresh: true);
                };
                actions.Children.Add(resetBtn);
            }

            var status = isInstallingThis ? "Instalando"
                : needsCodexFix ? "Restringido en el sandbox de Codex"
                : diag.Detected ? $"Listo · {diag.Source}"
                : diag.IsOptional ? "Opcional · no encontrado" : "Faltante";
            var title = string.IsNullOrWhiteSpace(diag.Version) ? diag.Name : $"{diag.Name} ({diag.Version})";
            var needsAttention = !isInstallingThis && (needsCodexFix || !diag.Detected && !diag.IsOptional);
            var (content, details) = DiagnosticRow(title, status, needsAttention, actions);

            var detailLine = isInstallingThis && !string.IsNullOrWhiteSpace(runtimeInstallProgressText)
                ? runtimeInstallProgressText
                : needsCodexFix
                    ? $"Ruta actual: {diag.ExecutablePath} (sin permiso de lectura para CodexSandboxUsers)"
                    : diag.ExecutablePath ?? diag.StatusSummary;
            AddDiagnosticDetail(details, detailLine);

            host.Children.Add(new Border
            {
                Style = Ui.FindStyle("FlatGroup"),
                Padding = new Thickness(0, 8, 0, 8),
                Child = content,
            });
        }
    }

    private Button DiagnosticAction(string label, bool emphasized = false) => new()
    {
        Content = label,
        Padding = new Thickness(8, 4, 8, 4),
        FontSize = 12,
        Style = emphasized ? (Style)SettingsUi.FindResource("SettingsAction") : Ui.FindStyle("SegmentButton"),
    };

    private static (DockPanel Content, StackPanel Details) DiagnosticRow(string title, string status, bool needsAttention, Panel actions)
    {
        actions.VerticalAlignment = VerticalAlignment.Top;
        actions.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(actions, Dock.Right);

        var heading = new WrapPanel();
        var name = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 0, 8, 0) };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        heading.Children.Add(name);
        var state = new TextBlock { Text = status, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        state.SetResourceReference(TextBlock.ForegroundProperty, needsAttention ? "AccentAmber" : "TextMuted");
        heading.Children.Add(state);

        var details = new StackPanel();
        details.Children.Add(heading);
        return (new DockPanel { Children = { actions, details } }, details);
    }

    private static void AddDiagnosticDetail(Panel details, string text)
    {
        details.Children.Add(new TextBlock
        {
            Text = text,
            Style = Ui.FindStyle("Meta"),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = text,
            Margin = new Thickness(0, 3, 0, 0),
        });
    }

    private void ShowRuntimeActionStatus(string message, bool isError = false)
    {
        if (SettingsUi?.RuntimeActionStatusText is null) return;
        SettingsUi.RuntimeActionStatusText.Text = message;
        SettingsUi.RuntimeActionStatusText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "AccentDanger" : "TextMuted");
        SettingsUi.RuntimeActionStatusText.Visibility = Visibility.Visible;
    }

    private async Task<bool> InstallPortableRuntimeInteractiveAsync(string runtimeId)
    {
        if (installingRuntimeId is not null || benchmarkSuiteRunning || lifetime.IsCancellationRequested)
            return false;
        installingRuntimeId = runtimeId;
        runtimeInstallProgressText = "Iniciando descarga oficial…";
        if (SettingsOpen) RenderRuntimeDiagnostics();
        UpdateBenchmarkControls();
        try
        {
            var progress = new Progress<string>(msg =>
            {
                runtimeInstallProgressText = msg;
                if (SettingsOpen) RenderRuntimeDiagnostics();
                if (MountedBenchmarks?.RunTab.BenchmarkDepsBanner.Visibility == Visibility.Visible)
                    RunUi.BenchmarkDepsDetail.Text = msg;
            });
            var installed = await RuntimeManager.InstallPortableAsync(runtimeId, progress, lifetime.Token);
            cachedRuntimeDiagnostics = await RuntimeManager.InspectAllAsync(forceRefresh: true);
            ShowRuntimeActionStatus($"{installed.Name} ({installed.Version ?? "portable"}) instalado y verificado en {installed.ExecutablePath}.");
            return true;
        }
        catch (OperationCanceledException)
        {
            ShowRuntimeActionStatus("Instalación cancelada.", isError: true);
            return false;
        }
        catch (Exception error)
        {
            App.LogCrash("InstallPortableRuntime:" + runtimeId, error);
            ShowRuntimeActionStatus($"No se pudo instalar {runtimeId}: {error.Message}", isError: true);
            if (MountedBenchmarks?.RunTab.BenchmarkDepsBanner.Visibility == Visibility.Visible)
                RunUi.BenchmarkDepsDetail.Text = $"Error al instalar: {error.Message}";
            return false;
        }
        finally
        {
            installingRuntimeId = null;
            runtimeInstallProgressText = null;
            if (SettingsOpen) RenderRuntimeDiagnostics();
            UpdateBenchmarkControls();
        }
    }

    private async Task<bool> LocateRuntimeInteractiveAsync(string runtimeId)
    {
        var (title, filter) = runtimeId.ToLowerInvariant() switch
        {
            "python" => ("Seleccioná python.exe", "Python (python.exe)|python.exe|Ejecutables (*.exe)|*.exe"),
            "node" => ("Seleccioná node.exe", "Node.js (node.exe)|node.exe|Ejecutables (*.exe)|*.exe"),
            "uv" => ("Seleccioná uvx.exe o uv.exe", "uv / uvx (uvx.exe;uv.exe)|uvx.exe;uv.exe|Ejecutables (*.exe)|*.exe"),
            "docker" => ("Seleccioná docker.exe", "Docker (docker.exe)|docker.exe|Ejecutables (*.exe)|*.exe"),
            _ => ("Seleccioná el ejecutable", "Ejecutables (*.exe)|*.exe"),
        };
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return false;

        var (valid, _, msg) = await Task.Run(() => RuntimeManager.ValidateAndSaveManualPath(runtimeId, dialog.FileName));
        ShowRuntimeActionStatus(msg, isError: !valid);
        await RefreshRuntimeDiagnosticsAsync(forceRefresh: true);
        return valid;
    }

    private async void OnRescanRuntimesClicked(object sender, RoutedEventArgs e)
    {
        if (SettingsUi?.RescanRuntimesButton is null) return;
        SettingsUi.RescanRuntimesButton.IsEnabled = false;
        try
        {
            await RefreshRuntimeDiagnosticsAsync(forceRefresh: true);
            ShowRuntimeActionStatus("Escaneo completado en todos los discos y fuentes del sistema.");
        }
        finally
        {
            SettingsUi.RescanRuntimesButton.IsEnabled = true;
        }
    }
}

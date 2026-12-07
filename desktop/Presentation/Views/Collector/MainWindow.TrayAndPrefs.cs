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
                SelectPage("settings");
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

    private void OpenPreferences(object sender, RoutedEventArgs e) => SelectPage("settings");

    private void RenderSettingsPage()
    {
        userPrefs = AppSettings.Load();
        var startupNow = WindowsStartup.IsEnabled();

        loadingSettingsUi = true;
        try
        {
            Ui.ApplySegmentedSelection(isDarkTheme ? "dark" : "light", SettingsUi.ModeDarkBtn, SettingsUi.ModeLightBtn);
            RenderThemeCards();

            SettingsUi.MinimizeToTrayCheck.IsChecked = userPrefs.MinimizeToTray;
            SettingsUi.StartWithWindowsCheck.IsChecked = startupNow || userPrefs.StartWithWindows;
            SettingsUi.NotifyLowQuotaCheck.IsChecked = userPrefs.NotifyLowQuota;
            SettingsUi.NotifyQuotaResetCheck.IsChecked = userPrefs.NotifyQuotaReset;
            SettingsUi.NotifyBenchmarkDoneCheck.IsChecked = userPrefs.NotifyBenchmarkDone;

            var thresholdTag = userPrefs.LowQuotaThresholdPct.ToString();
            var matchIdx = 1;
            for (var i = 0; i < SettingsUi.LowQuotaThresholdBox.Items.Count; i++)
            {
                if (SettingsUi.LowQuotaThresholdBox.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), thresholdTag, StringComparison.Ordinal))
                {
                    matchIdx = i;
                    break;
                }
            }
            SettingsUi.LowQuotaThresholdBox.SelectedIndex = matchIdx;
            SettingsUi.LowQuotaThresholdBox.IsEnabled = userPrefs.NotifyLowQuota;

            RenderProviderDiagnostics();
            _ = RefreshRuntimeDiagnosticsAsync(forceRefresh: false);
            RefreshStorageSectionAsync();
            UpdateAppUpdateButton();
        }
        finally
        {
            loadingSettingsUi = false;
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
        foreach (var state in providers.Values) state.Samples.Clear();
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
                "¿Borrar TODO el historial de benchmarks y sus artefactos asociados? Esta acción no se puede deshacer.",
                "Borrar historial de benchmarks",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await Task.Run(() =>
        {
            BenchmarkStore.ClearAll();
            DataStorageService.ClearBenchmarkArtifacts(AppConfig.Current.DataDir);
        });
        RenderBenchmarks();
        if (IsVersusVisible) RenderVersus();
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

    private void RenderThemeCards()
    {
        var panel = SettingsUi.ThemeCardsPanel;
        panel.Children.Clear();

        var selectedBg = Ui.Theme("BgSelected");
        var borderSubtle = Ui.Theme("BorderSubtle");
        var accent = Ui.Theme("AccentPrimary");
        var textPrimary = Ui.Theme("TextPrimary");
        var textMuted = Ui.Theme("TextMuted");

        foreach (var preset in ThemeManager.Presets)
        {
            var isSelected = string.Equals(preset.Id, activeThemeId, StringComparison.OrdinalIgnoreCase);
            var swatches = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var hex in new[] { preset.SwatchBase, preset.SwatchPrimary, preset.SwatchAccent })
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                swatches.Children.Add(new Ellipse
                {
                    Width = 13,
                    Height = 13,
                    Fill = brush,
                    Stroke = borderSubtle,
                    StrokeThickness = 1,
                    Margin = new Thickness(0, 0, 5, 0),
                });
            }

            var headerRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            if (isSelected)
            {
                var badge = Ui.BuildBadge("Activo");
                DockPanel.SetDock(badge, Dock.Right);
                headerRow.Children.Add(badge);
            }
            headerRow.Children.Add(swatches);

            var content = new StackPanel();
            content.Children.Add(headerRow);
            content.Children.Add(new TextBlock
            {
                Text = preset.Name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = textPrimary,
            });
            content.Children.Add(new TextBlock
            {
                Text = preset.Subtitle,
                FontSize = 11.5,
                Foreground = textMuted,
                Margin = new Thickness(0, 2, 0, 0),
            });

            var card = new Border
            {
                Style = Ui.FindStyle("InteractiveCard"),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(6, 0, 6, 10),
                Child = content,
            };
            if (isSelected)
            {
                card.Background = selectedBg;
                card.BorderBrush = accent;
                card.BorderThickness = new Thickness(1.6);
            }
            var id = preset.Id;
            card.MouseLeftButtonUp += (_, _) => SelectThemePreset(id);
            panel.Children.Add(card);
        }
    }

    private void RenderProviderDiagnostics()
    {
        var host = SettingsUi.ProviderDiagnosticsPanel;
        host.Children.Clear();

        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var borderSubtle = Ui.Theme("BorderSubtle");
        var textMuted = Ui.Theme("TextMuted");
        var success = Ui.Theme("AccentSuccess");

        foreach (var diag in GetProviderDiagnostics())
        {
            var dp = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            var kind = diag.Kind;

            if (kind == ProviderKind.Antigravity && string.IsNullOrWhiteSpace(diag.CliPath))
            {
                var installAgyBtn = new Button
                {
                    Content = installingAntigravityReader ? "Instalando…" : "Instalar CLI",
                    Style = Ui.FindStyle("SubtleAccentButton"),
                    Padding = new Thickness(9, 4, 9, 4),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 6, 0),
                    IsEnabled = !installingAntigravityReader,
                    ToolTip = "Descarga e instala el CLI oficial de Google Antigravity (agy.exe) con verificación SHA-512.",
                };
                installAgyBtn.Click += (s, e) => SetupAntigravity(s, e);
                actions.Children.Add(installAgyBtn);
            }

            var locateBtn = new Button
            {
                Content = "Ubicar CLI…",
                Padding = new Thickness(9, 4, 9, 4),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            locateBtn.Click += async (_, _) =>
            {
                var ok = kind switch
                {
                    ProviderKind.Codex => await LocateCodexInteractiveAsync(),
                    ProviderKind.Antigravity => await LocateAgyInteractiveAsync(),
                    ProviderKind.ClaudeCode => await LocateClaudeInteractiveAsync(),
                    _ => false,
                };
                if (ok && activePage == "settings") RenderProviderDiagnostics();
            };
            actions.Children.Add(locateBtn);
            DockPanel.SetDock(actions, Dock.Right);
            dp.Children.Add(actions);

            var info = new StackPanel();
            var statusLabel = diag.Detected ? "Detectado" : "No instalado";
            info.Children.Add(new TextBlock
            {
                Text = $"{diag.Name}  ·  {statusLabel}",
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
                Foreground = diag.Detected ? success : textMuted,
            });
            info.Children.Add(new TextBlock
            {
                Text = $"CLI: {diag.CliPath ?? "No encontrado"}",
                Foreground = textMuted,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = diag.CliPath ?? "No encontrado",
                Margin = new Thickness(0, 2, 0, 0),
            });
            info.Children.Add(new TextBlock
            {
                Text = $"Datos: {diag.HomePath ?? "No encontrado"}",
                Foreground = textMuted,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = diag.HomePath ?? "No encontrado",
            });
            dp.Children.Add(info);

            host.Children.Add(new Border
            {
                Background = surfaceAlt,
                BorderBrush = borderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7),
                Child = dp,
            });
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
        var thresh = SettingsUi.LowQuotaThresholdBox.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out var parsed) ? parsed : 15;

        SettingsUi.LowQuotaThresholdBox.IsEnabled = nLow;
        WindowsStartup.SetEnabled(startWin);
        AppSettings.Update(s =>
        {
            s.MinimizeToTray = minTray;
            s.StartWithWindows = startWin;
            s.NotifyLowQuota = nLow;
            s.LowQuotaThresholdPct = thresh;
            s.NotifyQuotaReset = nReset;
            s.NotifyBenchmarkDone = nBench;
        });
        userPrefs = AppSettings.Load();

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
            if (activePage == "settings") RenderProviderDiagnostics();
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
            if (activePage == "settings") RenderRuntimeDiagnostics();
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

        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var borderSubtle = Ui.Theme("BorderSubtle");
        var textMuted = Ui.Theme("TextMuted");
        var success = Ui.Theme("AccentSuccess");
        var amber = Ui.Theme("AccentAmber");

        if (cachedRuntimeDiagnostics is null)
        {
            host.Children.Add(new TextBlock
            {
                Text = "Escaneando discos y entornos instalados…",
                Foreground = textMuted,
                FontSize = 11.5,
                Margin = new Thickness(2, 2, 0, 4),
            });
            return;
        }

        var codexDetected = providers[ProviderKind.Codex].Detected;
        foreach (var diag in cachedRuntimeDiagnostics)
        {
            var needsCodexFix = diag.NeedsCodexPortableFix && codexDetected;
            var isInstallingThis = string.Equals(installingRuntimeId, diag.Id, StringComparison.OrdinalIgnoreCase);
            var anyInstalling = installingRuntimeId is not null;
            var dp = new DockPanel();
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };

            if (diag.CanInstallPortable)
            {
                var needsHighlight = !diag.Detected || needsCodexFix;
                var installBtn = new Button
                {
                    Content = isInstallingThis ? "Instalando…" : needsCodexFix ? "Instalar portable (sandbox)" : diag.Detected ? "Reinstalar portable" : "Instalar portable",
                    Style = Ui.FindStyle(needsHighlight ? "PrimaryButton" : "SubtleAccentButton"),
                    Padding = new Thickness(9, 4, 9, 4),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 6, 0),
                    IsEnabled = !anyInstalling && !benchmarkSuiteRunning,
                    ToolTip = diag.Id == "python"
                        ? "Instala Python 3.12 standalone oficial (~21 MB, SHA-256) aislado para QuotaLab y compatible con el sandbox de Codex, sin tocar tu Python del sistema."
                        : diag.Id == "node"
                            ? "Instala Node.js LTS oficial (~30 MB, SHA-256) aislado para QuotaLab y compatible con el sandbox de Codex."
                            : "Instala uv / uvx oficial (~15 MB, SHA-256) aislado para QuotaLab.",
                };
                var id = diag.Id;
                installBtn.Click += async (_, _) => await InstallPortableRuntimeInteractiveAsync(id);
                actions.Children.Add(installBtn);
            }

            var locateBtn = new Button
            {
                Content = "Ubicar…",
                Padding = new Thickness(9, 4, 9, 4),
                FontSize = 11.5,
                IsEnabled = !anyInstalling && !benchmarkSuiteRunning,
                ToolTip = "Elegí el ejecutable manualmente desde cualquier disco o carpeta.",
            };
            var locId = diag.Id;
            locateBtn.Click += async (_, _) => await LocateRuntimeInteractiveAsync(locId);
            actions.Children.Add(locateBtn);

            if (diag.HasManualOverride)
            {
                var resetBtn = new Button
                {
                    Content = "Auto",
                    Style = Ui.FindStyle("WarningButton"),
                    Padding = new Thickness(8, 4, 8, 4),
                    FontSize = 11,
                    Margin = new Thickness(6, 0, 0, 0),
                    IsEnabled = !anyInstalling && !benchmarkSuiteRunning,
                    ToolTip = "Quitar ruta manual y volver a detección automática.",
                };
                resetBtn.Click += async (_, _) =>
                {
                    RuntimeManager.ClearManualOverride(locId);
                    await RefreshRuntimeDiagnosticsAsync(forceRefresh: true);
                };
                actions.Children.Add(resetBtn);
            }

            DockPanel.SetDock(actions, Dock.Right);
            dp.Children.Add(actions);

            var info = new StackPanel();
            var (badgeText, statusBrush) = diag.Detected
                ? needsCodexFix
                    ? ("Restringido en sandbox de Codex", amber)
                    : ($"Listo · {diag.Source}", success)
                : (diag.IsOptional ? "Opcional · no encontrado" : "Faltante", diag.IsOptional ? textMuted : amber);

            var headerText = string.IsNullOrWhiteSpace(diag.Version)
                ? $"{diag.Name}  ·  {badgeText}"
                : $"{diag.Name} ({diag.Version})  ·  {badgeText}";
            info.Children.Add(new TextBlock
            {
                Text = headerText,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.2,
                Foreground = statusBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var detailLine = isInstallingThis && !string.IsNullOrWhiteSpace(runtimeInstallProgressText)
                ? runtimeInstallProgressText
                : needsCodexFix
                    ? $"Ruta actual: {diag.ExecutablePath} (sin permiso de lectura para CodexSandboxUsers)"
                    : diag.ExecutablePath ?? diag.StatusSummary;
            info.Children.Add(new TextBlock
            {
                Text = detailLine,
                Foreground = textMuted,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = diag.ExecutablePath ?? diag.StatusSummary,
                Margin = new Thickness(0, 2, 0, 0),
            });
            dp.Children.Add(info);

            host.Children.Add(new Border
            {
                Background = surfaceAlt,
                BorderBrush = needsCodexFix ? amber : borderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7),
                Child = dp,
            });
        }
    }

    private void ShowRuntimeActionStatus(string message, bool isError = false)
    {
        if (SettingsUi?.RuntimeActionStatusText is null) return;
        SettingsUi.RuntimeActionStatusText.Text = message;
        SettingsUi.RuntimeActionStatusText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "AccentDanger" : "AccentSuccess");
        SettingsUi.RuntimeActionStatusText.Visibility = Visibility.Visible;
    }

    private async Task<bool> InstallPortableRuntimeInteractiveAsync(string runtimeId)
    {
        if (installingRuntimeId is not null || benchmarkSuiteRunning || lifetime.IsCancellationRequested)
            return false;
        installingRuntimeId = runtimeId;
        runtimeInstallProgressText = "Iniciando descarga oficial…";
        if (activePage == "settings") RenderRuntimeDiagnostics();
        UpdateBenchmarkControls();
        try
        {
            var progress = new Progress<string>(msg =>
            {
                runtimeInstallProgressText = msg;
                if (activePage == "settings") RenderRuntimeDiagnostics();
                if (RunUi?.BenchmarkDepsBanner?.Visibility == Visibility.Visible && RunUi.BenchmarkDepsDetail is not null)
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
            if (RunUi?.BenchmarkDepsBanner?.Visibility == Visibility.Visible && RunUi.BenchmarkDepsDetail is not null)
                RunUi.BenchmarkDepsDetail.Text = $"Error al instalar: {error.Message}";
            return false;
        }
        finally
        {
            installingRuntimeId = null;
            runtimeInstallProgressText = null;
            if (activePage == "settings") RenderRuntimeDiagnostics();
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

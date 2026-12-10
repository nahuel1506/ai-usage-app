using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Updates;

namespace QuotaLab;

public partial class MainWindow
{
    private static readonly TimeSpan AutoUpdatePollInterval = TimeSpan.FromMinutes(Math.Clamp(AppConfig.Current.Updates.AutoCheckIntervalMinutes, 5, 1440));
    private static readonly TimeSpan FocusRecheckCooldown = AutoUpdatePollInterval;

    private readonly DispatcherTimer appUpdateTimer = new() { Interval = AutoUpdatePollInterval };
    private readonly DispatcherTimer updateFeedbackTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private PreparedUpdate? readyUpdate;
    private ReleaseAsset? pendingReleaseAsset;
    private Version? downloadingVersion;
    private Version? dismissedBannerVersion;
    private int downloadProgressPercent;
    private bool checkingUpdate;
    private bool manualCheckInProgress;
    private bool applyingUpdate;
    private bool downloadingUpdate;
    private bool recentManualUpToDate;
    private string? appUpdateStatus;
    private string appUpdateStatusBrush = "TextMuted";
    private string? appUpdateHint;
    private DateTimeOffset lastUpdateCheckAt = DateTimeOffset.MinValue;

    private void StartAppUpdateChecks()
    {
        if (!PortableRuntime.IsPortable || appUpdateTimer.IsEnabled) return;
        SettingsUi.AppUpdateButton.Visibility = Visibility.Visible;
        SettingsUi.AppUpdateStatusText.Visibility = Visibility.Visible;
        appUpdateStatus = $"v{AppUpdates.CurrentVersion}";
        appUpdateTimer.Tick += CheckUpdateTick;
        updateFeedbackTimer.Tick += ClearTransientUpdateFeedback;
        Activated += CheckUpdateOnWindowActivated;
        Closed += (_, _) =>
        {
            appUpdateTimer.Stop();
            updateFeedbackTimer.Stop();
        };
        appUpdateTimer.Start();
        UpdateAppUpdateButton();
        _ = CheckAppUpdateAsync(manual: false);
    }

    private async void CheckUpdateTick(object? sender, EventArgs e) => await CheckAppUpdateAsync(manual: false);

    private async void CheckUpdateOnWindowActivated(object? sender, EventArgs e)
    {
        if (readyUpdate is not null || checkingUpdate || downloadingUpdate || applyingUpdate || closing) return;
        if (DateTimeOffset.UtcNow - lastUpdateCheckAt < FocusRecheckCooldown) return;
        await CheckAppUpdateAsync(manual: false);
    }

    private void ClearTransientUpdateFeedback(object? sender, EventArgs e)
    {
        updateFeedbackTimer.Stop();
        recentManualUpToDate = false;
        if (readyUpdate is null && !checkingUpdate && !downloadingUpdate && !applyingUpdate)
        {
            appUpdateStatus = lastUpdateCheckAt != DateTimeOffset.MinValue
                ? $"v{AppUpdates.CurrentVersion} · Al día ({lastUpdateCheckAt.ToLocalTime().ToString("HH:mm", Core.Formatting.Formatters.Locale)})"
                : $"v{AppUpdates.CurrentVersion} · Auto";
            appUpdateStatusBrush = "TextMuted";
            UpdateAppUpdateButton();
        }
    }

    private void DismissUpdateBanner(object sender, RoutedEventArgs e)
    {
        dismissedBannerVersion = readyUpdate?.Asset.Version ?? downloadingVersion;
        UpdateAppUpdateButton();
    }

    private void ShowUpdateNotes(object sender, RoutedEventArgs e)
    {
        var asset = readyUpdate?.Asset ?? pendingReleaseAsset;
        if (asset is null) return;
        var notes = string.IsNullOrWhiteSpace(asset.ReleaseNotes)
            ? "Esta versión incluye mejoras y correcciones publicadas en GitHub Releases."
            : asset.ReleaseNotes;

        var wa = SystemParameters.WorkArea;
        var dlgW = Math.Min(560, Math.Max(360, wa.Width - 48));
        var dlgH = Math.Min(460, Math.Max(280, wa.Height - 48));
        var dialog = new Window
        {
            Title = $"Novedades · v{asset.Version}",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = dlgW,
            Height = dlgH,
            MinWidth = Math.Min(420, dlgW),
            MinHeight = Math.Min(320, dlgH),
            Background = Presentation.Shared.Ui.Theme("BgCanvas"),
            Foreground = Presentation.Shared.Ui.Theme("TextPrimary"),
            FontFamily = FontFamily,
            FontSize = 13,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };

        var root = new System.Windows.Controls.DockPanel { Margin = new Thickness(18) };

        var header = new System.Windows.Controls.StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        header.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = $"QuotaLab v{asset.Version}",
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
        });
        header.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = $"Tu versión actual: v{AppUpdates.CurrentVersion}",
            FontSize = 11.5,
            Foreground = Presentation.Shared.Ui.Theme("TextMuted"),
            Margin = new Thickness(0, 2, 0, 0),
        });
        System.Windows.Controls.DockPanel.SetDock(header, System.Windows.Controls.Dock.Top);
        root.Children.Add(header);

        var footer = new System.Windows.Controls.DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var rightBtns = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        if (readyUpdate is not null && !benchmarkSuiteRunning && !installingAntigravityReader && !applyingUpdate)
        {
            var applyBtn = new System.Windows.Controls.Button
            {
                Content = "Actualizar y reiniciar",
                Style = Presentation.Shared.Ui.FindStyle("PrimaryButton"),
                Padding = new Thickness(13, 6, 13, 6),
                Margin = new Thickness(0, 0, 8, 0),
            };
            applyBtn.Click += (_, _) =>
            {
                dialog.Close();
                UpdateApplication(sender, e);
            };
            rightBtns.Children.Add(applyBtn);
        }
        var closeBtn = new System.Windows.Controls.Button { Content = "Cerrar", Padding = new Thickness(12, 6, 12, 6), IsCancel = true };
        closeBtn.Click += (_, _) => dialog.Close();
        rightBtns.Children.Add(closeBtn);
        System.Windows.Controls.DockPanel.SetDock(rightBtns, System.Windows.Controls.Dock.Right);
        footer.Children.Add(rightBtns);

        if (asset.ReleasePageUrl is { } url)
        {
            var linkBtn = new System.Windows.Controls.Button { Content = "Abrir en GitHub ↗", Padding = new Thickness(10, 6, 10, 6) };
            linkBtn.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
                catch { }
            };
            footer.Children.Add(linkBtn);
        }

        System.Windows.Controls.DockPanel.SetDock(footer, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(footer);

        var boxBorder = new System.Windows.Controls.Border
        {
            Background = Presentation.Shared.Ui.Theme("BgSurface"),
            BorderBrush = Presentation.Shared.Ui.Theme("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12),
        };
        boxBorder.Child = new System.Windows.Controls.TextBox
        {
            Text = notes,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            Background = System.Windows.Media.Brushes.Transparent,
            Foreground = Presentation.Shared.Ui.Theme("TextPrimary"),
            BorderThickness = new Thickness(0),
            FontSize = 12.5,
        };
        root.Children.Add(boxBorder);

        dialog.Content = root;
        dialog.ShowDialog();
    }

    private void UpdateAppUpdateButton()
    {
        var busyWithOtherOp = benchmarkSuiteRunning || installingAntigravityReader;
        var activeVersion = readyUpdate?.Asset.Version ?? downloadingVersion;
        var updateBtn = SettingsUi.AppUpdateButton;
        var statusText = SettingsUi.AppUpdateStatusText;

        if (applyingUpdate)
        {
            updateBtn.Content = "Reiniciando…";
            appUpdateStatus = activeVersion is not null ? $"Aplicando v{activeVersion}…" : "Aplicando actualización…";
            appUpdateStatusBrush = "AccentPrimary";
        }
        else if (downloadingUpdate)
        {
            updateBtn.Content = downloadProgressPercent > 0 ? $"Descargando {downloadProgressPercent}%" : "Descargando…";
        }
        else if (manualCheckInProgress)
        {
            updateBtn.Content = "Buscando…";
        }
        else if (readyUpdate is { } ready)
        {
            updateBtn.Content = $"Instalar v{ready.Asset.Version}";
        }
        else if (recentManualUpToDate)
        {
            updateBtn.Content = "Al día";
        }
        else
        {
            updateBtn.Content = "Buscar actualización";
        }

        updateBtn.IsEnabled = !manualCheckInProgress && !downloadingUpdate && !applyingUpdate && !closing &&
            (readyUpdate is null || !busyWithOtherOp);
        statusText.Text = appUpdateStatus ?? $"v{AppUpdates.CurrentVersion}";
        statusText.SetResourceReference(ForegroundProperty, appUpdateStatusBrush);
        updateBtn.ToolTip = readyUpdate is { } readyInfo
            ? busyWithOtherOp
                ? $"v{readyInfo.Asset.Version} lista. Podés aplicarla cuando termine la tarea en curso."
                : $"v{readyInfo.Asset.Version} lista para instalar y reiniciar."
            : appUpdateHint ?? $"v{AppUpdates.CurrentVersion} · Comprobación automática cada 30 min";

        // Keep Settings update button always accessible in portable builds (whether checking, downloading, or ready).
        var pending = PortableRuntime.IsPortable && (downloadingUpdate || readyUpdate is not null || applyingUpdate);
        var showBanner = pending && activeVersion is not null && dismissedBannerVersion != activeVersion;
        var showSidebarShortcut = pending && !showBanner;
        SidebarUpdateButton.Visibility = VisibleWhen(showSidebarShortcut);
        updateBtn.Visibility = VisibleWhen(PortableRuntime.IsPortable);
        statusText.Visibility = VisibleWhen(PortableRuntime.IsPortable);
        SettingsUi.VersionText.Visibility = Visibility.Visible;
        if (TryFindResource(readyUpdate is not null ? "IconDownloadGeo" : "IconRefreshGeo") is System.Windows.Media.Geometry iconGeo)
            Presentation.Shared.Ui.SetHeaderIcon(updateBtn, iconGeo);
        if (showSidebarShortcut)
        {
            SidebarUpdateButton.Content = applyingUpdate ? "Reiniciando…"
                : downloadingUpdate ? $"Bajando {downloadProgressPercent}%"
                : $"Actualizar v{readyUpdate!.Asset.Version}";
            SidebarUpdateButton.SetResourceReference(ForegroundProperty, "AccentPrimary");
            SidebarUpdateButton.IsEnabled = updateBtn.IsEnabled;
        }

        var wasHidden = UpdateBanner.Visibility != Visibility.Visible;
        UpdateBanner.Visibility = showBanner ? Visibility.Visible : Visibility.Collapsed;
        if (!showBanner) return;
        if (wasHidden) Presentation.Shared.Motion.RevealView(UpdateBanner, offsetY: -4, durationMs: 145);

        var activeAsset = readyUpdate?.Asset ?? pendingReleaseAsset;
        var hasNotes = !string.IsNullOrWhiteSpace(activeAsset?.ReleaseNotes);
        UpdateBanner.NotesButton.Visibility = hasNotes && !applyingUpdate ? Visibility.Visible : Visibility.Collapsed;

        UpdateBanner.ActionButton.Visibility = VisibleWhen(!applyingUpdate && !downloadingUpdate);
        if (applyingUpdate)
        {
            UpdateBanner.StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentPrimary");
            UpdateBanner.TitleText.Text = $"Instalando v{activeVersion}…";
            UpdateBanner.DetailText.Text = "QuotaLab se reiniciará en unos segundos.";
            UpdateBanner.ActionButton.IsEnabled = false;
            UpdateBanner.DismissButton.Visibility = Visibility.Collapsed;
        }
        else if (downloadingUpdate)
        {
            UpdateBanner.StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentPrimary");
            UpdateBanner.TitleText.Text = $"Descargando v{activeVersion} ({downloadProgressPercent}%)";
            UpdateBanner.DetailText.Text = $"Versión actual v{AppUpdates.CurrentVersion}.";
            UpdateBanner.ActionButton.IsEnabled = false;
            UpdateBanner.DismissButton.Visibility = Visibility.Visible;
        }
        else if (readyUpdate is { } readyBanner)
        {
            UpdateBanner.StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, busyWithOtherOp ? "AccentAmber" : "AccentSuccess");
            UpdateBanner.TitleText.Text = $"v{readyBanner.Asset.Version} lista para instalar";
            UpdateBanner.DetailText.Text = busyWithOtherOp
                ? "Disponible apenas termine la operación en curso."
                : $"Actual: v{AppUpdates.CurrentVersion}.";
            UpdateBanner.ActionButton.Content = "Actualizar y reiniciar";
            UpdateBanner.ActionButton.IsEnabled = !busyWithOtherOp && !closing;
            UpdateBanner.DismissButton.Visibility = Visibility.Visible;
        }
    }

    private async Task CheckAppUpdateAsync(bool manual)
    {
        if (checkingUpdate || applyingUpdate || lifetime.IsCancellationRequested) return;
        var token = lifetime.Token;
        checkingUpdate = true;
        manualCheckInProgress = manual;
        updateFeedbackTimer.Stop();
        recentManualUpToDate = false;
        if (manual)
        {
            dismissedBannerVersion = null;
            appUpdateStatus = $"Comprobando v{AppUpdates.CurrentVersion}…";
            appUpdateStatusBrush = "TextMuted";
            UpdateAppUpdateButton();
        }
        try
        {
            await Task.Run(AppUpdates.RemoveOldHelpers, token);
            var check = await AppUpdates.CheckAsync(token);
            lastUpdateCheckAt = DateTimeOffset.UtcNow;

            if (check.Status == UpdateCheckStatus.Error)
            {
                appUpdateHint = check.ErrorMessage ?? "No se pudo consultar si hay actualizaciones.";
                if (manual)
                {
                    appUpdateStatus = check.ErrorMessage ?? "No se pudo comprobar · Reintentá";
                    appUpdateStatusBrush = "AccentAmber";
                }
                return;
            }

            if (check.Status == UpdateCheckStatus.UpToDate || check.Asset is null)
            {
                readyUpdate = null;
                downloadingVersion = null;
                var hhmm = lastUpdateCheckAt.ToLocalTime().ToString("HH:mm");
                appUpdateHint = $"Versión v{AppUpdates.CurrentVersion} · Ya tenés la última versión (revisado {hhmm})";
                if (manual)
                {
                    recentManualUpToDate = true;
                    appUpdateStatus = $"Ya tenés la última (v{AppUpdates.CurrentVersion})";
                    appUpdateStatusBrush = "AccentSuccess";
                    updateFeedbackTimer.Start();
                }
                else
                {
                    appUpdateStatus = $"v{AppUpdates.CurrentVersion} · Al día ({hhmm})";
                    appUpdateStatusBrush = "TextMuted";
                }
                return;
            }

            var release = check.Asset;
            pendingReleaseAsset = release;
            if (release == readyUpdate?.Asset)
            {
                appUpdateStatus = $"v{release.Version} lista para instalar";
                appUpdateStatusBrush = "AccentSuccess";
                return;
            }

            readyUpdate = null;
            downloadingVersion = release.Version;
            downloadProgressPercent = 0;
            downloadingUpdate = true;
            appUpdateStatus = $"Descargando v{release.Version}…";
            appUpdateStatusBrush = "AccentPrimary";
            UpdateAppUpdateButton();

            var progress = new Progress<int>(pct =>
            {
                if (!downloadingUpdate || pct == downloadProgressPercent) return;
                downloadProgressPercent = pct;
                appUpdateStatus = $"Descargando v{release.Version} ({pct}%)";
                UpdateAppUpdateButton();
            });
            readyUpdate = await AppUpdates.PrepareAsync(release, token, progress);
            appUpdateStatus = $"v{release.Version} lista para instalar";
            appUpdateStatusBrush = "AccentSuccess";
            appUpdateHint = $"Versión v{release.Version} lista para aplicar.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or
            OperationCanceledException or JsonException or InvalidOperationException)
        {
            downloadingVersion = null;
            appUpdateHint = "No se pudo preparar la actualización. Podés volver a buscarla.";
            if (manual)
            {
                appUpdateStatus = "Error al descargar · Reintentá";
                appUpdateStatusBrush = "AccentAmber";
            }
        }
        finally
        {
            downloadingUpdate = checkingUpdate = manualCheckInProgress = false;
            UpdateAppUpdateButton();
        }
    }

    private async void UpdateApplication(object sender, RoutedEventArgs e)
    {
        if (readyUpdate is not { } update)
        {
            await CheckAppUpdateAsync(manual: true);
            return;
        }
        if (applyingUpdate || closing || benchmarkSuiteRunning || installingAntigravityReader) return;
        applyingUpdate = true;
        UpdateAppUpdateButton();
        UpdateBenchmarkControls();
        try
        {
            await AppUpdates.LaunchInstallerAsync(update, lifetime.Token);
            forceExit = true;
            Close();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            if (error is InvalidDataException or FileNotFoundException) readyUpdate = null;
            appUpdateHint = "No se pudo aplicar la actualización desde esta carpeta.";
            appUpdateStatus = "Error al aplicar actualización";
            appUpdateStatusBrush = "AccentDanger";
            MessageBox.Show(appUpdateHint, "QuotaLab", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            applyingUpdate = false;
            UpdateAppUpdateButton();
            UpdateBenchmarkControls();
        }
    }
}

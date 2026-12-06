using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AIUsage.Core.Config;
using AIUsage.Modules.Updates;

namespace AIUsage;

public partial class MainWindow
{
    private static readonly TimeSpan AutoUpdatePollInterval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FocusRecheckCooldown = TimeSpan.FromMinutes(30);

    private readonly DispatcherTimer appUpdateTimer = new() { Interval = AutoUpdatePollInterval };
    private readonly DispatcherTimer updateFeedbackTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private PreparedUpdate? readyUpdate;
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
        AppUpdateButton.Visibility = Visibility.Visible;
        AppUpdateStatusText.Visibility = Visibility.Visible;
        appUpdateStatus = $"v{AppUpdates.CurrentVersion} · Auto";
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
                ? $"v{AppUpdates.CurrentVersion} · Al día ({lastUpdateCheckAt.ToLocalTime():HH:mm})"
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

    private void UpdateAppUpdateButton()
    {
        var busyWithOtherOp = benchmarkSuiteRunning || installingAntigravityReader;
        var activeVersion = readyUpdate?.Asset.Version ?? downloadingVersion;

        if (applyingUpdate)
        {
            AppUpdateButton.Content = "Reiniciando…";
            AppUpdateButton.SetResourceReference(ForegroundProperty, "AccentPrimary");
            AppUpdateButton.FontWeight = FontWeights.SemiBold;
            appUpdateStatus = activeVersion is not null ? $"Aplicando v{activeVersion}…" : "Aplicando actualización…";
            appUpdateStatusBrush = "AccentPrimary";
        }
        else if (downloadingUpdate)
        {
            AppUpdateButton.Content = downloadProgressPercent > 0
                ? $"Descargando… {downloadProgressPercent}%"
                : "Descargando…";
            AppUpdateButton.SetResourceReference(ForegroundProperty, "AccentPrimary");
            AppUpdateButton.FontWeight = FontWeights.SemiBold;
        }
        else if (manualCheckInProgress)
        {
            AppUpdateButton.Content = "Buscando…";
            AppUpdateButton.SetResourceReference(ForegroundProperty, "TextMuted");
            AppUpdateButton.FontWeight = FontWeights.Normal;
        }
        else if (readyUpdate is { } ready)
        {
            AppUpdateButton.Content = $"Actualizar a v{ready.Asset.Version}";
            AppUpdateButton.SetResourceReference(ForegroundProperty, "AccentPrimary");
            AppUpdateButton.FontWeight = FontWeights.SemiBold;
        }
        else if (recentManualUpToDate)
        {
            AppUpdateButton.Content = "Al día";
            AppUpdateButton.SetResourceReference(ForegroundProperty, "AccentSuccess");
            AppUpdateButton.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            AppUpdateButton.Content = "Buscar actualización";
            AppUpdateButton.SetResourceReference(ForegroundProperty, "TextMuted");
            AppUpdateButton.FontWeight = FontWeights.Normal;
        }

        AppUpdateButton.IsEnabled = !manualCheckInProgress && !downloadingUpdate && !applyingUpdate && !closing &&
            (readyUpdate is null || !busyWithOtherOp);

        AppUpdateStatusText.Text = appUpdateStatus ?? $"v{AppUpdates.CurrentVersion}";
        AppUpdateStatusText.SetResourceReference(ForegroundProperty, appUpdateStatusBrush);

        AppUpdateButton.ToolTip = readyUpdate is { } readyInfo
            ? busyWithOtherOp
                ? $"Versión v{readyInfo.Asset.Version} descargada. Podés aplicarla cuando termine la operación en curso."
                : $"Versión v{readyInfo.Asset.Version} descargada y verificada. Al hacer clic la app se reinicia actualizada."
            : appUpdateHint ?? $"Versión actual v{AppUpdates.CurrentVersion} · Revisa automáticamente cada 30 min";

        var showBanner = PortableRuntime.IsPortable &&
            activeVersion is not null &&
            (downloadingUpdate || readyUpdate is not null || applyingUpdate) &&
            dismissedBannerVersion != activeVersion;
        AppUpdateBanner.Visibility = showBanner ? Visibility.Visible : Visibility.Collapsed;
        if (!showBanner) return;

        if (applyingUpdate)
        {
            AppUpdateBannerDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentPrimary");
            AppUpdateBannerTitle.Text = $"Instalando actualización v{activeVersion}…";
            AppUpdateBannerDetail.Text = "La aplicación se cerrará y volverá a abrir automáticamente en unos segundos.";
            AppUpdateBannerAction.Content = "Reiniciando…";
            AppUpdateBannerAction.IsEnabled = false;
            AppUpdateBannerDismiss.Visibility = Visibility.Collapsed;
        }
        else if (downloadingUpdate)
        {
            AppUpdateBannerDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentPrimary");
            AppUpdateBannerTitle.Text = $"Nueva versión v{activeVersion} detectada · Descargando ({downloadProgressPercent}%)";
            AppUpdateBannerDetail.Text = $"Versión actual v{AppUpdates.CurrentVersion}. Se prepara automáticamente en segundo plano.";
            AppUpdateBannerAction.Content = $"Descargando {downloadProgressPercent}%";
            AppUpdateBannerAction.IsEnabled = false;
            AppUpdateBannerDismiss.Visibility = Visibility.Visible;
        }
        else if (readyUpdate is { } readyBanner)
        {
            AppUpdateBannerDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, busyWithOtherOp ? "AccentAmber" : "AccentSuccess");
            AppUpdateBannerTitle.Text = $"Nueva versión v{readyBanner.Asset.Version} lista para instalar";
            AppUpdateBannerDetail.Text = busyWithOtherOp
                ? $"Actual: v{AppUpdates.CurrentVersion}. Podés actualizar apenas termine el benchmark o la instalación en curso."
                : $"Actual: v{AppUpdates.CurrentVersion}. Descarga verificada (SHA-256). La app se reiniciará al actualizar.";
            AppUpdateBannerAction.Content = "Actualizar y reiniciar";
            AppUpdateBannerAction.IsEnabled = !busyWithOtherOp && !closing;
            AppUpdateBannerDismiss.Visibility = Visibility.Visible;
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
            Close();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            if (error is InvalidDataException or FileNotFoundException) readyUpdate = null;
            appUpdateHint = "No se pudo aplicar la actualización desde esta carpeta.";
            appUpdateStatus = "Error al aplicar actualización";
            appUpdateStatusBrush = "AccentDanger";
            MessageBox.Show(appUpdateHint, "AI Usage Intelligence", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            applyingUpdate = false;
            UpdateAppUpdateButton();
            UpdateBenchmarkControls();
        }
    }
}

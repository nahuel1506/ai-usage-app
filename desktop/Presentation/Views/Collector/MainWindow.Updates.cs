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
    private readonly DispatcherTimer appUpdateTimer = new() { Interval = TimeSpan.FromHours(1) };
    private PreparedUpdate? readyUpdate;
    private bool checkingUpdate;
    private bool applyingUpdate;
    private bool downloadingUpdate;
    private string? appUpdateHint;

    private void StartAppUpdateChecks()
    {
        if (!PortableRuntime.IsPortable || appUpdateTimer.IsEnabled) return;
        AppUpdateButton.Visibility = Visibility.Visible;
        appUpdateTimer.Tick += CheckUpdateTick;
        Closed += (_, _) => appUpdateTimer.Stop();
        appUpdateTimer.Start();
        _ = CheckAppUpdateAsync();
    }

    private async void CheckUpdateTick(object? sender, EventArgs e) => await CheckAppUpdateAsync();

    private void UpdateAppUpdateButton()
    {
        AppUpdateButton.Content = applyingUpdate ? "Reiniciando…"
            : downloadingUpdate ? "Descargando…"
            : checkingUpdate ? "Buscando…"
            : readyUpdate is not null ? "Actualizar app" : "Buscar actualización";
        AppUpdateButton.SetResourceReference(ForegroundProperty, readyUpdate is null ? "TextMuted" : "AccentPrimary");
        AppUpdateButton.IsEnabled = !checkingUpdate && !applyingUpdate && !closing &&
            (readyUpdate is null || (!benchmarkSuiteRunning && !installingAntigravityReader));
        AppUpdateButton.ToolTip = readyUpdate is { } ready
            ? benchmarkSuiteRunning || installingAntigravityReader
                ? $"Versión {ready.Asset.Version} lista. Podés aplicarla cuando termine la operación en curso."
                : $"Versión {ready.Asset.Version} lista. La app se va a reiniciar."
            : appUpdateHint ?? $"Versión {AppUpdates.CurrentVersion} · Busca versiones nuevas cada hora";
    }

    private async Task CheckAppUpdateAsync()
    {
        if (checkingUpdate || applyingUpdate || lifetime.IsCancellationRequested) return;
        var token = lifetime.Token;
        checkingUpdate = true;
        appUpdateHint = null;
        UpdateAppUpdateButton();
        try
        {
            await Task.Run(AppUpdates.RemoveOldHelpers, token);
            var release = await AppUpdates.CheckAsync(token);
            if (release is null)
            {
                readyUpdate = null;
                appUpdateHint = $"Versión {AppUpdates.CurrentVersion} · Sin actualizaciones disponibles";
                return;
            }
            if (release == readyUpdate?.Asset) return;
            readyUpdate = null;
            downloadingUpdate = true;
            UpdateAppUpdateButton();
            readyUpdate = await AppUpdates.PrepareAsync(release, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or
            OperationCanceledException or JsonException or InvalidOperationException)
        {
            appUpdateHint = "No se pudo preparar una actualización. Podés volver a buscarla.";
        }
        finally
        {
            downloadingUpdate = checkingUpdate = false;
            UpdateAppUpdateButton();
        }
    }

    private async void UpdateApplication(object sender, RoutedEventArgs e)
    {
        if (readyUpdate is not { } update)
        {
            await CheckAppUpdateAsync();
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

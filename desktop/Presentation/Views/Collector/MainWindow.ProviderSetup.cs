using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using AIUsage.Core.Config;
using AIUsage.Core.Models;
using AIUsage.Modules.Collection;

namespace AIUsage;

public partial class MainWindow
{
    private readonly CancellationTokenSource lifetime = new();
    private bool detectingProviders;
    private bool providersChecked;
    private bool installingAntigravityReader;
    private string? antigravityInstallProgress;
    private string? antigravitySetupError;
    private string? antigravityQuotaFailure;
    private string? codexSetupError;
    private string? codexQuotaFailure;
    private bool agyAvailable;
    private string? detectedCodexPath;

    private ProviderState[] DetectedProviders() => providers.Values.Where(state => state.Detected).ToArray();

    private ProviderState[] CollectionTargets() =>
        activePage == "overview" ? DetectedProviders() : Current.Detected ? [Current] : [];

    private static Visibility VisibleWhen(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    private static bool HasLocalCodexHome()
    {
        try
        {
            var authPath = AppConfig.Current.ResolveCodexAuthPath();
            if (File.Exists(authPath)) return true;
            var homeDir = Path.GetDirectoryName(authPath);
            return homeDir is not null && Directory.Exists(Path.Combine(homeDir, "sessions"));
        }
        catch { return false; }
    }

    private async Task DetectProvidersAsync()
    {
        if (detectingProviders || benchmarkSuiteRunning || lifetime.IsCancellationRequested) return;
        detectingProviders = true;
        UpdateButtons();
        try
        {
            var codex = Collector.GetCodexPathAsync();
            var antigravityDesktop = await Task.Run(AntigravitySetup.FindDesktop);
            var codexPath = await codex;
            var hasCodex = codexPath is not null || HasLocalCodexHome();
            if (lifetime.IsCancellationRequested) return;

            var codexPathChanged = !string.Equals(codexPath, detectedCodexPath, StringComparison.OrdinalIgnoreCase);
            detectedCodexPath = codexPath;
            if (codexPathChanged && codexPath is not null && providers[ProviderKind.Codex].Active is { } staleCodex)
            {
                providers[ProviderKind.Codex].Stopping = true;
                await StopSafeAsync(staleCodex);
            }

            var wasAgyAvailable = agyAvailable;
            agyAvailable = AppConfig.Current.ResolveAgy() is not null;
            var hasAntigravity = agyAvailable || antigravityDesktop is not null;
            var changed = hasCodex != providers[ProviderKind.Codex].Detected ||
                          hasAntigravity != providers[ProviderKind.Antigravity].Detected || wasAgyAvailable != agyAvailable;
            providers[ProviderKind.Codex].Detected = hasCodex;
            providers[ProviderKind.Antigravity].Detected = hasAntigravity;
            providersChecked = true;
            if (changed) requestedVersusCatalogs = false;

            foreach (var removed in providers.Values.Where(state => !state.Detected && state.Active is not null))
            {
                removed.Stopping = true;
                await StopSafeAsync(removed.Active!);
            }
            ApplyProviderAvailability();
        }
        finally
        {
            detectingProviders = false;
            UpdateButtons();
        }
    }

    private void ApplyProviderAvailability()
    {
        var codex = providers[ProviderKind.Codex].Detected;
        var antigravity = providers[ProviderKind.Antigravity].Detected;
        var any = codex || antigravity;
        var both = codex && antigravity;
        var fallback = codex ? ProviderKind.Codex : ProviderKind.Antigravity;
        OverviewUi.CodexOverviewCard.Visibility = OverviewUi.CodexSourceCard.Visibility = VisibleWhen(codex);
        OverviewUi.AntigravityOverviewCard.Visibility = OverviewUi.AntigravitySourceCard.Visibility = VisibleWhen(antigravity);
        OverviewUi.QuotaEvolutionCard.Visibility = OverviewUi.QuotaHistoryCard.Visibility = VisibleWhen(any);
        OverviewUi.OverviewProviderPicker.Visibility = VisibleWhen(both);
        OverviewUi.ProviderDiscoveryCard.Visibility = VisibleWhen(!any);
        OverviewUi.ProviderDiscoveryTitle.Text = providersChecked ? "No se detectaron agentes" : "Buscando agentes…";
        OverviewUi.ProviderDiscoveryHint.Visibility = VisibleWhen(providersChecked && !any);
        OverviewUi.ProviderLocateCodexButton.Visibility = VisibleWhen(providersChecked && !any);
        ActivityUi.ActProvCodexBtn.Visibility = VisibleWhen(codex);
        ActivityUi.ActProvAgBtn.Visibility = VisibleWhen(antigravity);
        ActivityUi.CodexColumn.Width = new GridLength(codex ? 1 : 0, GridUnitType.Star);
        ActivityUi.AntigravityColumn.Width = new GridLength(antigravity ? 1 : 0, GridUnitType.Star);
        ActivityUi.ProviderGap.Width = new GridLength(both ? 12 : 0);
        ActivityNav.Visibility = VisibleWhen(any);
        ValueUi.ValueProviderPicker.Visibility = VisibleWhen(both);
        BenchmarksUi.BmValueTab.Visibility = VisibleWhen(any);
        ResultsUi.CodexLeaderboardFilter.Visibility = VisibleWhen(codex);
        ResultsUi.AntigravityLeaderboardFilter.Visibility = VisibleWhen(antigravity);

        if (!any && activePage == "activity") SelectPage("overview");
        if (!any && IsValueTabVisible) BenchmarksUi.BenchmarksTabControl.SelectedItem = BenchmarksUi.BmResultsTab;
        if (any && !providers[overviewChartProvider].Detected)
        {
            overviewChartProvider = fallback;
            providers[fallback].HistoryDirty = true;
        }
        if (any && !providers[valueProvider].Detected) valueProvider = fallback;
        if (any && !Current.Detected) SelectProvider(fallback, refreshView: true);
        UpdateOverviewChartButtons();
        RefreshHistoryIfVisible();
        DrawVisibleCharts();
        if (activePage == "benchmarks")
        {
            RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
        }
        UpdateCodexSetup();
        UpdateAntigravitySetup();
        RefreshTopStatus();
    }

    private void UpdateCodexSetup()
    {
        if (OverviewUi.CodexSetupRow is null) return;
        var missing = detectedCodexPath is null || codexQuotaFailure == "codex-missing";
        var offer = providers[ProviderKind.Codex].Detected && (missing || codexSetupError is not null);
        OverviewUi.CodexSetupRow.Visibility = VisibleWhen(offer);
        OverviewUi.CodexSetupHint.Text = codexSetupError ??
            "No se encontró codex.exe automáticamente. Elegí el archivo codex.exe (o Codex.exe / codex.cmd) donde está instalado.";
        if (!providers[ProviderKind.Codex].Detected && codexSetupError is not null && OverviewUi.ProviderDiscoveryHint is not null)
        {
            OverviewUi.ProviderDiscoveryHint.Text = codexSetupError;
            OverviewUi.ProviderDiscoveryHint.Visibility = Visibility.Visible;
        }
    }

    private async void LocateCodex(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Seleccioná codex.exe (o Codex.exe / codex.cmd)",
                Filter = "Codex (codex.exe;codex.cmd)|codex.exe;codex.cmd|Todos los ejecutables (*.exe;*.cmd)|*.exe;*.cmd",
                CheckFileExists = true,
            };
            if (dialog.ShowDialog(this) != true) return;
            var resolved = Collector.ResolveCodexCliFromCandidate(dialog.FileName);
            if (resolved is null)
            {
                codexSetupError = "Ese archivo no contiene un ejecutable CLI de Codex válido. Buscá codex.exe (por ejemplo en resources\\codex.exe).";
                UpdateCodexSetup();
                return;
            }
            codexSetupError = null;
            codexQuotaFailure = null;
            AppSettings.SaveCodexExecutablePath(resolved);
            Collector.SetCodexPath(resolved);
            await DetectProvidersAsync();
            await RefreshProviderAsync(providers[ProviderKind.Codex]);
        }
        catch (Exception error)
        {
            App.LogCrash("LocateCodex", error);
            codexSetupError = "No se pudo configurar la ruta de Codex. Probá de nuevo.";
            UpdateCodexSetup();
        }
    }

    private void UpdateAntigravitySetup()
    {
        var signIn = antigravityQuotaFailure == "agy-sign-in-required";
        var missing = !agyAvailable || antigravityQuotaFailure == "agy-missing";
        var offerSetup = installingAntigravityReader || missing || signIn || antigravitySetupError is not null;
        OverviewUi.AntigravitySetupRow.Visibility = VisibleWhen(offerSetup);
        OverviewUi.AntigravitySetupButton.Content = installingAntigravityReader ? "Instalando…" : missing ? "Instalar lector de cuota" : "Iniciar sesión";
        OverviewUi.AntigravitySetupButton.IsEnabled = !installingAntigravityReader;
        OverviewUi.AntigravitySetupHint.Text = antigravitySetupError ?? (installingAntigravityReader
            ? (antigravityInstallProgress ?? "Descargando la herramienta oficial de Google…")
            : missing ? "Para leer tu cuota hace falta la herramienta oficial de Antigravity."
            : "Iniciá sesión en Antigravity y volvé a consultar la cuota.");
    }

    private async void SetupAntigravity(object sender, RoutedEventArgs e)
    {
        if (installingAntigravityReader || lifetime.IsCancellationRequested) return;
        var token = lifetime.Token;
        antigravitySetupError = null;
        try
        {
            if (AppConfig.Current.ResolveAgy() is { } cli)
            {
                Process.Start(new ProcessStartInfo(cli) { UseShellExecute = true })?.Dispose();
                SetProviderStatus(providers[ProviderKind.Antigravity], "Volvé a consultar después de iniciar sesión", ProviderStatusLevel.Neutral);
                return;
            }
            installingAntigravityReader = true;
            antigravityInstallProgress = "Descargando la herramienta oficial de Google…";
            UpdateAntigravitySetup();
            UpdateAppUpdateButton();
            var progress = new Progress<string>(status =>
            {
                if (!installingAntigravityReader || lifetime.IsCancellationRequested) return;
                antigravityInstallProgress = status;
                UpdateAntigravitySetup();
            });
            await AntigravitySetup.InstallCliAsync(token, progress);
            token.ThrowIfCancellationRequested();
            agyAvailable = AppConfig.Current.ResolveAgy() is not null;
            antigravityQuotaFailure = null;
            requestedVersusCatalogs = false;
            _ = RefreshProviderAsync(providers[ProviderKind.Antigravity]);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or
            OperationCanceledException or Win32Exception or InvalidOperationException or JsonException)
        {
            App.LogCrash("SetupAntigravity", error);
            antigravitySetupError = error switch
            {
                InvalidDataException => error.Message,
                OperationCanceledException => "Se agotó el tiempo de descarga. Revisá tu conexión y probá de nuevo.",
                HttpRequestException => "No se pudo descargar desde Google. Revisá tu conexión y probá de nuevo.",
                UnauthorizedAccessException => "Sin permisos para guardar en la carpeta local del usuario.",
                _ => "No se pudo preparar el lector de cuota. Revisá crash.log y probá de nuevo.",
            };
        }
        finally
        {
            installingAntigravityReader = false;
            antigravityInstallProgress = null;
            UpdateAntigravitySetup();
            UpdateAppUpdateButton();
        }
    }
}

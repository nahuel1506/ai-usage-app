using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;

namespace QuotaLab;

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
    private string? claudeSetupError;
    private string? claudeQuotaFailure;
    private bool agyAvailable;
    private string? detectedCodexPath;
    private string? detectedAgyPath;
    private string? detectedClaudePath;

    internal sealed record ProviderDiagnostic(
        ProviderKind Kind,
        string Name,
        bool Detected,
        string? CliPath,
        string? HomePath,
        string StatusDetail);

    private ProviderState[] DetectedProviders() => providers.Values.Where(state => state.Detected).ToArray();

    private ProviderState[] CollectionTargets() =>
        activePage == "overview" ? DetectedProviders() : Current.Detected ? [Current] : [];

    private static Visibility VisibleWhen(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    private static bool HasLocalCodexHome() => CodexLocator.HasCodexData(CodexLocator.FindCodexHome());
    private static bool HasLocalAntigravityHome() => AntigravityLocator.HasAntigravityData(AntigravityLocator.FindAntigravityHome());
    private static bool HasLocalClaudeHome() => ClaudeLocator.HasClaudeData(ClaudeLocator.FindClaudeHome());

    internal ProviderDiagnostic[] GetProviderDiagnostics() =>
    [
        new(ProviderKind.Codex, "Codex", providers[ProviderKind.Codex].Detected,
            detectedCodexPath, CodexLocator.FindCodexHome(), providers[ProviderKind.Codex].StatusMessage),
        new(ProviderKind.Antigravity, "Antigravity", providers[ProviderKind.Antigravity].Detected,
            detectedAgyPath, AntigravityLocator.FindAntigravityHome(), providers[ProviderKind.Antigravity].StatusMessage),
        new(ProviderKind.ClaudeCode, "Claude Code", providers[ProviderKind.ClaudeCode].Detected,
            detectedClaudePath, ClaudeLocator.FindClaudeHome(), providers[ProviderKind.ClaudeCode].StatusMessage),
    ];

    private async Task DetectProvidersAsync()
    {
        if (detectingProviders || benchmarkSuiteRunning || lifetime.IsCancellationRequested) return;
        detectingProviders = true;
        UpdateButtons();
        try
        {
            var codexTask = Collector.GetCodexPathAsync();
            var agyTask = Collector.GetAgyPathAsync();
            var claudeTask = Collector.GetClaudePathAsync();
            var agDesktopTask = Task.Run(AntigravityLocator.FindDesktop);
            var homesTask = Task.Run(() => (
                Codex: HasLocalCodexHome(),
                Antigravity: HasLocalAntigravityHome(),
                Claude: HasLocalClaudeHome(),
                ClaudeBridge: ClaudeSetup.IsStatusLineBridgeInstalled()));

            await Task.WhenAll(codexTask, agyTask, claudeTask, agDesktopTask, homesTask);
            var codexPath = codexTask.Result;
            var agyPath = agyTask.Result;
            var claudePath = claudeTask.Result;
            var antigravityDesktop = agDesktopTask.Result;
            var homes = homesTask.Result;
            claudeStatusLineBridgeInstalled = homes.ClaudeBridge;
            if (lifetime.IsCancellationRequested) return;

            var hasCodex = codexPath is not null || homes.Codex;
            var hasAntigravity = agyPath is not null || antigravityDesktop is not null || homes.Antigravity;
            var hasClaude = claudePath is not null || homes.Claude;

            await RestartCollectorIfPathChangedAsync(ProviderKind.Codex, codexPath, detectedCodexPath);
            await RestartCollectorIfPathChangedAsync(ProviderKind.Antigravity, agyPath, detectedAgyPath);
            await RestartCollectorIfPathChangedAsync(ProviderKind.ClaudeCode, claudePath, detectedClaudePath);

            detectedCodexPath = codexPath;
            detectedAgyPath = agyPath;
            detectedClaudePath = claudePath;

            var wasAgyAvailable = agyAvailable;
            agyAvailable = agyPath is not null;

            var changed = hasCodex != providers[ProviderKind.Codex].Detected ||
                          hasAntigravity != providers[ProviderKind.Antigravity].Detected ||
                          hasClaude != providers[ProviderKind.ClaudeCode].Detected ||
                          wasAgyAvailable != agyAvailable;

            providers[ProviderKind.Codex].Detected = hasCodex;
            providers[ProviderKind.Antigravity].Detected = hasAntigravity;
            providers[ProviderKind.ClaudeCode].Detected = hasClaude;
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

    private async Task RestartCollectorIfPathChangedAsync(ProviderKind kind, string? newPath, string? oldPath)
    {
        if (newPath is null || string.Equals(newPath, oldPath, StringComparison.OrdinalIgnoreCase)) return;
        if (providers[kind].Active is { } stale)
        {
            providers[kind].Stopping = true;
            await StopSafeAsync(stale);
        }
    }

    private void ApplyProviderAvailability()
    {
        var codex = providers[ProviderKind.Codex].Detected;
        var antigravity = providers[ProviderKind.Antigravity].Detected;
        var claude = providers[ProviderKind.ClaudeCode].Detected;
        var detectedCount = (codex ? 1 : 0) + (antigravity ? 1 : 0) + (claude ? 1 : 0);
        var any = detectedCount > 0;
        var multi = detectedCount > 1;
        var fallback = codex ? ProviderKind.Codex
            : antigravity ? ProviderKind.Antigravity
            : ProviderKind.ClaudeCode;

        OverviewUi.CodexOverviewCard.Visibility = SettingsUi.CodexSourceCard.Visibility = VisibleWhen(codex);
        OverviewUi.AntigravityOverviewCard.Visibility = SettingsUi.AntigravitySourceCard.Visibility = VisibleWhen(antigravity);
        OverviewUi.ClaudeOverviewCard.Visibility = SettingsUi.ClaudeSourceCard.Visibility = VisibleWhen(claude);
        OverviewUi.QuotaEvolutionCard.Visibility = VisibleWhen(any);
        OverviewUi.OverviewProviderPicker.Visibility = VisibleWhen(multi);
        OverviewUi.OvChartAllBtn.Visibility = VisibleWhen(multi);
        OverviewUi.OvChartCodexBtn.Visibility = VisibleWhen(codex);
        OverviewUi.OvChartAgBtn.Visibility = VisibleWhen(antigravity);
        OverviewUi.OvChartClaudeBtn.Visibility = VisibleWhen(claude);

        OverviewUi.ProviderDiscoveryCard.Visibility = VisibleWhen(!any);
        OverviewUi.ProviderDiscoveryTitle.Text = providersChecked ? "No se detectaron agentes" : "Buscando agentes…";
        OverviewUi.ProviderDiscoveryHint.Visibility = VisibleWhen(providersChecked && !any);
        OverviewUi.ProviderLocateButtons.Visibility = VisibleWhen(providersChecked && !any);

        ActivityUi.ActProvCodexBtn.Visibility = VisibleWhen(codex);
        ActivityUi.ActProvAgBtn.Visibility = VisibleWhen(antigravity);
        ActivityUi.ActProvClaudeBtn.Visibility = VisibleWhen(claude);
        ActivityUi.ActivityProvidersGrid.Columns = Math.Max(1, detectedCount);

        ActivityNav.Visibility = VisibleWhen(any);
        ValueUi.ValueProviderPicker.Visibility = VisibleWhen(multi);
        ValueUi.ValProvCodexBtn.Visibility = VisibleWhen(codex);
        ValueUi.ValProvAgBtn.Visibility = VisibleWhen(antigravity);
        ValueUi.ValProvClaudeBtn.Visibility = VisibleWhen(claude);
        BenchmarksUi.BmValueTab.Visibility = VisibleWhen(any);
        ResultsUi.CodexLeaderboardFilter.Visibility = VisibleWhen(codex);
        ResultsUi.AntigravityLeaderboardFilter.Visibility = VisibleWhen(antigravity);
        ResultsUi.ClaudeLeaderboardFilter.Visibility = VisibleWhen(claude);

        if (!any && activePage == "activity") SelectPage("overview");
        if (!any && IsValueTabVisible) BenchmarksUi.BenchmarksTabControl.SelectedItem = BenchmarksUi.BmResultsTab;
        if (any && !multi)
        {
            overviewChartProvider = fallback;
            providers[fallback].HistoryDirty = true;
        }
        else if (any && overviewChartProvider is { } selProv && !providers[selProv].Detected)
        {
            overviewChartProvider = null;
        }
        if (any && !providers[valueProvider].Detected) valueProvider = fallback;
        if (any && !Current.Detected) SelectProvider(fallback, refreshView: true);

        UpdateOverviewChartButtons();
        UpdateValueProviderButtons();
        RefreshHistoryIfVisible();
        DrawVisibleCharts();
        if (activePage == "benchmarks")
        {
            RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
        }
        UpdateCodexSetup();
        UpdateAntigravitySetup();
        UpdateClaudeSetup();
        RefreshTopStatus();
        RefreshTrayTooltip();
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

    private async void LocateCodex(object sender, RoutedEventArgs e) => await LocateCodexInteractiveAsync();

    internal async Task<bool> LocateCodexInteractiveAsync()
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Seleccioná codex.exe (o Codex.exe / codex.cmd)",
                Filter = "Codex (codex.exe;codex.cmd)|codex.exe;codex.cmd|Todos los ejecutables (*.exe;*.cmd)|*.exe;*.cmd",
                CheckFileExists = true,
            };
            if (dialog.ShowDialog(this) != true) return false;
            var resolved = Collector.ResolveCodexCliFromCandidate(dialog.FileName);
            if (resolved is null)
            {
                codexSetupError = "Ese archivo no contiene un ejecutable CLI de Codex válido. Buscá codex.exe (por ejemplo en resources\\codex.exe).";
                UpdateCodexSetup();
                return false;
            }
            codexSetupError = null;
            codexQuotaFailure = null;
            AppSettings.SaveCodexExecutablePath(resolved);
            Collector.SetCodexPath(resolved);
            await DetectProvidersAsync();
            await RefreshProviderAsync(providers[ProviderKind.Codex]);
            return true;
        }
        catch (Exception error)
        {
            App.LogCrash("LocateCodex", error);
            codexSetupError = "No se pudo configurar la ruta de Codex. Probá de nuevo.";
            UpdateCodexSetup();
            return false;
        }
    }

    private async void LocateAgy(object sender, RoutedEventArgs e) => await LocateAgyInteractiveAsync();

    internal async Task<bool> LocateAgyInteractiveAsync()
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Seleccioná agy.exe (o Antigravity.exe)",
                Filter = "Antigravity (agy.exe;Antigravity.exe)|agy.exe;Antigravity.exe|Todos los ejecutables (*.exe)|*.exe",
                CheckFileExists = true,
            };
            if (dialog.ShowDialog(this) != true) return false;
            var resolved = Collector.ResolveAgyCliFromCandidate(dialog.FileName);
            if (resolved is null)
            {
                antigravitySetupError = "Ese archivo no corresponde a agy.exe. Podés elegir agy.exe o usar 'Instalar lector de cuota'.";
                UpdateAntigravitySetup();
                return false;
            }
            antigravitySetupError = null;
            antigravityQuotaFailure = null;
            AppSettings.SaveAgyExecutablePath(resolved);
            Collector.SetAgyPath(resolved);
            await DetectProvidersAsync();
            await RefreshProviderAsync(providers[ProviderKind.Antigravity]);
            return true;
        }
        catch (Exception error)
        {
            App.LogCrash("LocateAgy", error);
            antigravitySetupError = "No se pudo configurar la ruta de Antigravity CLI. Probá de nuevo.";
            UpdateAntigravitySetup();
            return false;
        }
    }

    private async void LocateClaude(object sender, RoutedEventArgs e) => await LocateClaudeInteractiveAsync();

    internal async Task<bool> LocateClaudeInteractiveAsync()
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Seleccioná claude.exe (o claude.cmd)",
                Filter = "Claude Code (claude.exe;claude.cmd;claude.bat)|claude.exe;claude.cmd;claude.bat|Todos los ejecutables (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat",
                CheckFileExists = true,
            };
            if (dialog.ShowDialog(this) != true) return false;
            var resolved = Collector.ResolveClaudeCliFromCandidate(dialog.FileName);
            if (resolved is null)
            {
                claudeSetupError = "Ese archivo no corresponde al CLI de Claude Code (evitá el ejecutable de escritorio Electron). Buscá claude.exe en .local\\bin o claude.cmd en npm.";
                UpdateClaudeSetup();
                return false;
            }
            claudeSetupError = null;
            claudeQuotaFailure = null;
            AppSettings.SaveClaudeExecutablePath(resolved);
            Collector.SetClaudePath(resolved);
            await DetectProvidersAsync();
            await RefreshProviderAsync(providers[ProviderKind.ClaudeCode]);
            return true;
        }
        catch (Exception error)
        {
            App.LogCrash("LocateClaude", error);
            claudeSetupError = "No se pudo configurar la ruta de Claude Code. Probá de nuevo.";
            UpdateClaudeSetup();
            return false;
        }
    }

    private void UpdateAntigravitySetup()
    {
        if (OverviewUi.AntigravitySetupRow is null) return;
        var signIn = antigravityQuotaFailure == "agy-sign-in-required";
        var missing = !agyAvailable || antigravityQuotaFailure == "agy-missing";
        var offerSetup = providers[ProviderKind.Antigravity].Detected &&
            (installingAntigravityReader || missing || signIn || antigravitySetupError is not null);
        OverviewUi.AntigravitySetupRow.Visibility = VisibleWhen(offerSetup);
        OverviewUi.AntigravitySetupButton.Content = installingAntigravityReader ? "Instalando…" : missing ? "Instalar lector de cuota" : "Iniciar sesión";
        OverviewUi.AntigravitySetupButton.IsEnabled = !installingAntigravityReader;
        OverviewUi.AntigravityLocateButton.Visibility = VisibleWhen(missing && !installingAntigravityReader);
        OverviewUi.AntigravitySetupHint.Text = antigravitySetupError ?? (installingAntigravityReader
            ? (antigravityInstallProgress ?? "Descargando la herramienta oficial de Google…")
            : missing ? "Para leer tu cuota hace falta la herramienta oficial de Antigravity (agy.exe)."
            : "Iniciá sesión en Antigravity y volvé a consultar la cuota.");
    }

    private async void SetupAntigravity(object sender, RoutedEventArgs e)
    {
        if (installingAntigravityReader || lifetime.IsCancellationRequested) return;
        var token = lifetime.Token;
        antigravitySetupError = null;
        try
        {
            if (await Collector.GetAgyPathAsync() is { } cli)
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
            Collector.InvalidateAgyPath();
            detectedAgyPath = await Collector.GetAgyPathAsync();
            agyAvailable = detectedAgyPath is not null;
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

    private bool claudeStatusLineBridgeInstalled;

    private void UpdateClaudeSetup()
    {
        if (OverviewUi.ClaudeSetupRow is null) return;
        var detected = providers[ProviderKind.ClaudeCode].Detected;
        var missing = detectedClaudePath is null || claudeQuotaFailure == "claude-missing";
        var signIn = claudeQuotaFailure == "claude-sign-in-required";
        var statusLinePending = claudeQuotaFailure == "claude-statusline-required";
        var needsBridge = statusLinePending && !claudeStatusLineBridgeInstalled;
        var waitingFirstTurn = statusLinePending && claudeStatusLineBridgeInstalled;
        var offer = detected && (missing || signIn || needsBridge || waitingFirstTurn || claudeSetupError is not null);
        OverviewUi.ClaudeSetupRow.Visibility = VisibleWhen(offer);
        OverviewUi.ClaudeLocateButton.Visibility = VisibleWhen(missing);
        OverviewUi.ClaudeSetupButton.Visibility = VisibleWhen(!missing && !waitingFirstTurn);
        OverviewUi.ClaudeSetupButton.Content = signIn ? "Abrir Claude Code" : "Activar lector oficial (statusLine)";
        OverviewUi.ClaudeSetupHint.Text = claudeSetupError ?? (missing
            ? "No se encontró claude.exe automáticamente. Ubicalo manualmente."
            : signIn
                ? "Iniciá sesión en Claude Code (`claude`) y volvé a consultar."
                : waitingFirstTurn
                    ? "Puente statusLine activo · la cuota aparecerá tras tu próxima respuesta en Claude Code."
                    : "Chats y costos locales activos. Activá el puente oficial statusLine para leer la cuota 5 h y semanal.");
    }

    private async void SetupClaude(object sender, RoutedEventArgs e)
    {
        claudeSetupError = null;
        try
        {
            if (claudeQuotaFailure == "claude-sign-in-required" && await Collector.GetClaudePathAsync() is { } cli)
            {
                Process.Start(new ProcessStartInfo(cli) { UseShellExecute = true })?.Dispose();
                SetProviderStatus(providers[ProviderKind.ClaudeCode], "Volvé a consultar tras iniciar sesión", ProviderStatusLevel.Neutral);
                return;
            }
            await Task.Run(() => ClaudeSetup.InstallStatusLineBridge());
            claudeStatusLineBridgeInstalled = true;
            UpdateClaudeSetup();
            SetProviderStatus(providers[ProviderKind.ClaudeCode], "Lector statusLine listo · esperando turno", ProviderStatusLevel.Neutral);
            await RefreshProviderAsync(providers[ProviderKind.ClaudeCode]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or Win32Exception)
        {
            App.LogCrash("SetupClaude", error);
            claudeSetupError = "No se pudo configurar el puente statusLine en ~/.claude/settings.json.";
            UpdateClaudeSetup();
        }
    }
}

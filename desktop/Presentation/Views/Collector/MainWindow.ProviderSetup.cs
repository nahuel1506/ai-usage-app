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

    internal sealed record ProviderDiagnostic(
        ProviderKind Kind,
        string Name,
        bool Detected,
        string? CliPath,
        string? HomePath);

    private ProviderState[] DetectedProviders() => providers.Values.Where(state => state.Detected).ToArray();

    private ProviderState[] CollectionTargets() =>
        activePage == "overview" ? DetectedProviders() : Current.Detected ? [Current] : [];

    private static Visibility VisibleWhen(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    internal ProviderDiagnostic[] GetProviderDiagnostics() =>
        providers.Values.Select(state => new ProviderDiagnostic(state.Kind, state.Kind.DisplayName(), state.Detected,
            state.CliPath, ProviderCli.For(state.Kind).FindHome())).ToArray();

    private async Task DetectProvidersAsync()
    {
        if (detectingProviders || benchmarkSuiteRunning || lifetime.IsCancellationRequested) return;
        detectingProviders = true;
        UpdateButtons();
        try
        {
            var scan = Task.WhenAll(providers.Keys.Select(ProviderCli.DetectAsync));
            var bridgeCheck = Task.Run(() =>
            {
                var installed = ClaudeSetup.IsStatusLineBridgeInstalled();
                if (installed) ClaudeSetup.RefreshStatusLineBridgeIfStale();
                return installed;
            });
            await Task.WhenAll(scan, bridgeCheck);
            if (lifetime.IsCancellationRequested) return;
            claudeStatusLineBridgeInstalled = bridgeCheck.Result;

            var changed = false;
            foreach (var installation in scan.Result)
            {
                var state = providers[installation.Kind];
                await RestartCollectorIfPathChangedAsync(state, installation.CliPath);
                changed |= state.Detected != installation.Detected
                    || state.ReaderAvailable != (installation.CliPath is not null)
                    || !string.Equals(installation.CliPath, state.CliPath, StringComparison.OrdinalIgnoreCase);
                state.Detected = installation.Detected;
                state.SetCliPath(installation.CliPath);
            }
            providersChecked = true;
            if (changed) ForgetModelCatalog();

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

    private async Task RestartCollectorIfPathChangedAsync(ProviderState state, string? newPath)
    {
        if (newPath is null || string.Equals(newPath, state.CliPath, StringComparison.OrdinalIgnoreCase)) return;
        if (state.Active is { } stale)
        {
            state.Stopping = true;
            await StopSafeAsync(stale);
        }
    }

    private void ApplyProviderAvailability()
    {
        var fallback = providers.Values.FirstOrDefault(state => state.Detected);
        var any = fallback is not null;
        TitleBarUi.MiniButton.IsEnabled = any;
        QueueMiniViewRefresh();
        if (AgentsOpen) RefreshSourceCards();

        OverviewUi.ProviderDiscoveryCard.Visibility = VisibleWhen(!any);
        OverviewUi.ProviderDiscoveryTitle.Text = providersChecked ? "No se detectaron agentes" : "Buscando agentes…";
        OverviewUi.ProviderDiscoveryHint.Visibility = VisibleWhen(providersChecked && !any);
        OverviewUi.ProviderLocateButtons.Visibility = VisibleWhen(providersChecked && !any);

        UpdateChatAgents();

        if (!any && activePage == "activity") RenderActivityContent();
        if (fallback is not null && !Current.Detected) SelectProvider(fallback.Kind, refreshView: true);
        UpdateActivityPath();

        RefreshOverview();
        if (IsPlanVisible) RefreshPlan();
        SyncBenchmarkProviders(MountedBenchmarks);
        DrawVisibleCharts();
        if (activePage == "benchmarks") RenderBenchmarkWorkspace();
        foreach (var kind in providers.Keys) UpdateProviderSetup(kind);
        RefreshTopStatus();
        RefreshTrayTooltip();
    }

    private void UpdateCodexSetup()
    {
        var state = providers[ProviderKind.Codex];
        if (OverviewUi.CodexSetupRow is null) return;
        var missing = state.NeedsReader;
        var offer = state.Detected && (missing || state.SetupError is not null);
        OverviewUi.CodexSetupRow.Visibility = VisibleWhen(offer);
        OverviewUi.CodexSetupHint.Text = state.SetupError ??
            "Elegí codex.exe o codex.cmd para consultar la cuota.";
        if (!state.Detected && state.SetupError is not null && OverviewUi.ProviderDiscoveryHint is not null)
        {
            OverviewUi.ProviderDiscoveryHint.Text = state.SetupError;
            OverviewUi.ProviderDiscoveryHint.Visibility = Visibility.Visible;
        }
    }

    private async void LocateCodex(object sender, RoutedEventArgs e) => await LocateProviderAsync(ProviderKind.Codex);
    private async void LocateAgy(object sender, RoutedEventArgs e) => await LocateProviderAsync(ProviderKind.Antigravity);
    private async void LocateClaude(object sender, RoutedEventArgs e) => await LocateProviderAsync(ProviderKind.ClaudeCode);

    private void UpdateProviderSetup(ProviderKind kind)
    {
        switch (kind)
        {
            case ProviderKind.Codex: UpdateCodexSetup(); break;
            case ProviderKind.Antigravity: UpdateAntigravitySetup(); break;
            case ProviderKind.ClaudeCode: UpdateClaudeSetup(); break;
        }
    }

    private async Task<bool> LocateProviderAsync(ProviderKind kind)
    {
        var state = providers[kind];
        var (title, filter, invalid, failure) = kind switch
        {
            ProviderKind.Codex => (
                "Seleccioná codex.exe (o Codex.exe / codex.cmd)",
                "Codex (codex.exe;codex.cmd)|codex.exe;codex.cmd|Todos los ejecutables (*.exe;*.cmd)|*.exe;*.cmd",
                "Ese archivo no contiene un ejecutable CLI de Codex válido. Buscá codex.exe (por ejemplo en resources\\codex.exe).",
                "No se pudo configurar la ruta de Codex. Probá de nuevo."),
            ProviderKind.Antigravity => (
                "Seleccioná agy.exe (o Antigravity.exe)",
                "Antigravity (agy.exe;Antigravity.exe)|agy.exe;Antigravity.exe|Todos los ejecutables (*.exe)|*.exe",
                "Ese archivo no corresponde a agy.exe. Podés elegir agy.exe o usar 'Instalar lector de cuota'.",
                "No se pudo configurar la ruta de Antigravity CLI. Probá de nuevo."),
            ProviderKind.ClaudeCode => (
                "Seleccioná claude.exe (o claude.cmd)",
                "Claude Code (claude.exe;claude.cmd;claude.bat)|claude.exe;claude.cmd;claude.bat|Todos los ejecutables (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat",
                "Ese archivo no corresponde al CLI de Claude Code (evitá el ejecutable de escritorio Electron). Buscá claude.exe en .local\\bin o claude.cmd en npm.",
                "No se pudo configurar la ruta de Claude Code. Probá de nuevo."),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return false;
            if (!ProviderCli.For(kind).TrySetExecutable(dialog.FileName))
            {
                state.SetupError = invalid;
                UpdateProviderSetup(kind);
                return false;
            }
            state.SetupError = null;
            state.QuotaFailure = null;
            await DetectProvidersAsync();
            await RefreshProviderAsync(state);
            return true;
        }
        catch (Exception error)
        {
            App.LogCrash($"Locate{kind}", error);
            state.SetupError = failure;
            UpdateProviderSetup(kind);
            return false;
        }
    }

    private void UpdateAntigravitySetup()
    {
        var state = providers[ProviderKind.Antigravity];
        if (OverviewUi.AntigravitySetupRow is null) return;
        var signIn = state.QuotaFailure == "agy-sign-in-required";
        var missing = state.NeedsReader;
        var offerSetup = state.Detected &&
            (installingAntigravityReader || missing || signIn || state.SetupError is not null);
        OverviewUi.AntigravitySetupRow.Visibility = VisibleWhen(offerSetup);
        OverviewUi.AntigravitySetupButton.Content = installingAntigravityReader ? "Instalando…" : missing ? "Instalar lector de cuota" : "Iniciar sesión";
        OverviewUi.AntigravitySetupButton.IsEnabled = !installingAntigravityReader;
        OverviewUi.AntigravityLocateButton.Visibility = VisibleWhen(missing && !installingAntigravityReader);
        OverviewUi.AntigravitySetupHint.Text = state.SetupError ?? (installingAntigravityReader
            ? (antigravityInstallProgress ?? "Descargando la herramienta oficial de Google…")
            : missing ? "Para leer tu cuota hace falta la herramienta oficial de Antigravity (agy.exe)."
            : "Iniciá sesión en Antigravity y volvé a consultar la cuota.");
    }

    private async void SetupAntigravity(object sender, RoutedEventArgs e)
    {
        var state = providers[ProviderKind.Antigravity];
        if (installingAntigravityReader || lifetime.IsCancellationRequested) return;
        var token = lifetime.Token;
        state.SetupError = null;
        try
        {
            if (await ProviderCli.For(ProviderKind.Antigravity).GetPathAsync() is { } cli)
            {
                Process.Start(new ProcessStartInfo(cli) { UseShellExecute = true })?.Dispose();
                SetProviderStatus(state, "Volvé a consultar después de iniciar sesión", ProviderStatusLevel.Neutral);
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
            ProviderCli.For(ProviderKind.Antigravity).Invalidate();
            state.SetCliPath(await ProviderCli.For(ProviderKind.Antigravity).GetPathAsync());
            state.QuotaFailure = null;
            ForgetModelCatalog(ProviderKind.Antigravity);
            _ = RefreshProviderAsync(state);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or
            OperationCanceledException or Win32Exception or InvalidOperationException or JsonException)
        {
            App.LogCrash("SetupAntigravity", error);
            state.SetupError = error switch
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

    private const string RefreshDesktopUsage =
        "En Claude Desktop, abrí Configuración → Uso o el panel de uso de la bandeja de Windows. Después tocá Consultar cuota en QuotaLab.";

    internal static string? ClaudeDesktopHelp(string? reason) => reason switch
    {
        "claude-desktop-waiting" => "Todavía no hay un informe de cuota. " + RefreshDesktopUsage,
        "claude-desktop-stale" => "El último informe tiene más de dos horas. " + RefreshDesktopUsage,
        "claude-desktop-unreadable" => "No se pudo leer el informe de cuota. " + RefreshDesktopUsage,
        "claude-account-changed" => "Cambió la cuenta detectada. " + RefreshDesktopUsage,
        "claude-account-mismatch" => "La cuota local corresponde a otra cuenta. Verificá que Claude Desktop y la terminal usen la misma cuenta y organización.",
        _ => null,
    };

    internal static string? ClaudeUsageHelp(string? status) => status switch
    {
        "missing" => "Ubicá el ejecutable de Claude Code para activar la consulta automática.",
        "login" => "Para consultar /usage, iniciá sesión en Claude Code con la misma suscripción que en Claude Desktop.",
        "unsupported" => "Actualizá Claude Code a la versión 2.1.300 o posterior para consultar /usage.",
        "changed" => "Cambió la cuenta durante la consulta. Verificá la sesión de Claude Code.",
        "unavailable" => "Claude Code no devolvió una cuota actual. QuotaLab volverá a intentarlo en 5 minutos.",
        _ => null,
    };

    private void UpdateClaudeSetup()
    {
        var state = providers[ProviderKind.ClaudeCode];
        if (OverviewUi.ClaudeSetupRow is null) return;
        var detected = state.Detected;
        var usageHelp = state.LatestSucceeded ? null : ClaudeUsageHelp(state.ClaudeUsageStatus);
        var desktopHelp = usageHelp ?? ClaudeDesktopHelp(state.QuotaFailure);
        var missing = !state.LatestSucceeded &&
            (state.ClaudeUsageStatus == "missing" || state.NeedsReader && desktopHelp is null);
        var signIn = !state.LatestSucceeded &&
            (state.QuotaFailure == "claude-sign-in-required" || state.ClaudeUsageStatus == "login");
        var statusLinePending = usageHelp is null && state.QuotaFailure == "claude-statusline-required";
        var needsBridge = statusLinePending && !claudeStatusLineBridgeInstalled;
        var waitingFirstTurn = statusLinePending && claudeStatusLineBridgeInstalled;
        var offer = detected && (missing || signIn || statusLinePending || desktopHelp is not null || state.SetupError is not null);
        OverviewUi.ClaudeSetupRow.Visibility = VisibleWhen(offer);
        OverviewUi.ClaudeLocateButton.Visibility = VisibleWhen(missing || signIn);
        OverviewUi.ClaudeSetupButton.Visibility = VisibleWhen(!missing && (signIn || needsBridge));
        OverviewUi.ClaudeSetupButton.Content = signIn ? "Abrir Claude Code" : "Activar lector oficial (statusLine)";
        OverviewUi.ClaudeSetupHint.Text = state.SetupError ?? desktopHelp ?? (missing
            ? "No se encontró claude.exe automáticamente. Ubicalo manualmente."
            : signIn
                ? "Claude Code informó sesión cerrada. Iniciá sesión en `claude` (o ubicá el ejecutable correcto) y volvé a consultar."
                : waitingFirstTurn
                    ? "statusLine está configurado para la terminal. Si usás Claude Desktop, revisá Uso y volvé a consultar."
                    : "En la terminal, activá statusLine para leer la cuota. En Claude Desktop se usa el informe local.");
    }

    private async void SetupClaude(object sender, RoutedEventArgs e)
    {
        var state = providers[ProviderKind.ClaudeCode];
        if (state.QuotaFailure == "claude-sign-in-required" || state.ClaudeUsageStatus == "login")
        {
            if (await ProviderCli.For(ProviderKind.ClaudeCode).GetPathAsync() is not { } cli)
            {
                state.SetupError = "Ubicá el ejecutable de Claude Code para iniciar sesión.";
                UpdateClaudeSetup();
                return;
            }
            state.SetupError = null;
            try
            {
                Process.Start(new ProcessStartInfo(cli) { UseShellExecute = true })?.Dispose();
                SetProviderStatus(state, "Volvé a consultar tras iniciar sesión", ProviderStatusLevel.Neutral);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
            {
                App.LogCrash("SetupClaude", error);
                state.SetupError = "No se pudo abrir Claude Code. Ejecutá `claude` desde PowerShell para iniciar sesión.";
                UpdateClaudeSetup();
                return;
            }
        }
        await InstallClaudeStatusLineAsync();
    }

    private async void InstallClaudeStatusLine(object sender, RoutedEventArgs e) => await InstallClaudeStatusLineAsync();

    private async Task InstallClaudeStatusLineAsync()
    {
        var state = providers[ProviderKind.ClaudeCode];
        state.SetupError = null;
        try
        {
            await Task.Run(() => ClaudeSetup.InstallStatusLineBridge());
            claudeStatusLineBridgeInstalled = true;
            UpdateClaudeSetup();
            if (AgentsOpen) RenderProviderDiagnostics();
            SetProviderStatus(state, "Lector statusLine listo · esperando turno", ProviderStatusLevel.Neutral);
            await RefreshProviderAsync(state);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or Win32Exception)
        {
            App.LogCrash("SetupClaude", error);
            state.SetupError = "No se pudo configurar el puente statusLine en ~/.claude/settings.json.";
            UpdateClaudeSetup();
            if (AgentsOpen) RenderProviderDiagnostics();
        }
    }
}

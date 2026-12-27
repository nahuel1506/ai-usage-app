using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;

namespace QuotaLab.Modules.Benchmarks.Execution;

internal sealed record BenchmarkAgentCli(
    string? Binary, string? Version, string? AuthPath = null, string? HostSkillsCache = null);

internal sealed record HarborStage(string Uvx, string TaskDirectory, string TaskRef);

internal sealed record BenchmarkPrereqs(
    IReadOnlyDictionary<ProviderKind, BenchmarkAgentCli> Agents,
    string? PythonBinary = null,
    string? NodeBinary = null,
    HarborStage? Harbor = null)
{
    private sealed record CachedVersionProbe(long LastWriteTicks, long FileLength, string Output);
    private static readonly ConcurrentDictionary<string, CachedVersionProbe> VersionProbeCache = new(StringComparer.OrdinalIgnoreCase);

    internal static async Task<BenchmarkPrereqs> PrepareAsync(
        IReadOnlySet<ProviderKind> providers, TaskTemplate template, string queueRoot, string stagedRoot,
        BenchmarkRunHooks hooks, CancellationToken token)
    {
        hooks.OnPhase("Verificando entornos y dependencias locales…");
        var runtimes = await RuntimeManager.InspectAllAsync(forceRefresh: true).ConfigureAwait(false);
        string? python = null, node = null;
        if (!template.UsesDocker)
            (python, node) = await PrepareNativeAsync(template, providers.Contains(ProviderKind.Codex), runtimes, token)
                .ConfigureAwait(false);

        var agents = new Dictionary<ProviderKind, BenchmarkAgentCli>();
        foreach (var provider in providers.Order())
            agents[provider] = await PrepareAgentAsync(provider, template.UsesDocker, queueRoot, token).ConfigureAwait(false);

        if (template.IsHard51)
        {
            hooks.OnPhase("HARD-51 · Preparando Docker y verificando archivos antes de medir la cuota…");
            var script = Collector.FindScript("native_benchmark_runner.py");
            var prep = await new BenchmarkCommand(python!, ["-B", script, "--prepare-hard51", template.NativeTask!, stagedRoot],
                TimeSpan.FromMinutes(30), Path.GetDirectoryName(script)).CaptureAsync(token).ConfigureAwait(false);
            if (prep.ExitCode != 0)
                throw new InvalidOperationException($"HARD-51 requiere Docker local en modo Linux y acceso a GitHub y GHCR. {prep.Output.Trim()}");
        }

        var harbor = template.UsesDocker
            ? await PrepareHarborAsync(template.HarborTask!, stagedRoot, runtimes, hooks, token).ConfigureAwait(false)
            : null;
        return new(agents, python, node, harbor);
    }

    private static async Task<(string Python, string? Node)> PrepareNativeAsync(
        TaskTemplate template, bool needsCodex, RuntimeDiagnostic[] runtimes, CancellationToken token)
    {
        var pythonDiag = runtimes.First(r => r.Id == "python");
        var nodeDiag = runtimes.First(r => r.Id == "node");
        string? Binary(RuntimeDiagnostic runtime) =>
            needsCodex ? runtime.SandboxReadyPath ?? runtime.ExecutablePath : runtime.ExecutablePath;
        var python = Binary(pythonDiag);
        var node = Binary(nodeDiag);
        if (string.IsNullOrWhiteSpace(python))
            throw new InvalidOperationException("Esta tarea requiere Python 3. Instalalo desde Configuración → Agentes.");
        if (template.RequiresPython && needsCodex && !pythonDiag.ReadyForCodexSandbox)
            throw new InvalidOperationException($"Codex no puede acceder a Python en {pythonDiag.ExecutablePath}. Instalá la versión portable desde Configuración → Agentes.");
        if (template.RequiresNode)
        {
            if (string.IsNullOrWhiteSpace(node))
                throw new InvalidOperationException("Esta tarea requiere Node.js. Instalalo desde Configuración → Agentes.");
            if (needsCodex && !nodeDiag.ReadyForCodexSandbox)
                throw new InvalidOperationException($"Codex no puede acceder a Node.js en {nodeDiag.ExecutablePath}. Instalá la versión portable desde Configuración → Agentes.");
        }

        // Verify the actual binaries before the first quota sample, including sandbox overrides.
        if ((await ProbeVersionAsync(python, token).ConfigureAwait(false)).ExitCode != 0)
            throw new InvalidOperationException($"Python ({python}) no respondió correctamente en la comprobación previa. Revisalo en Configuración → Agentes.");
        if (template.RequiresNode && (await ProbeVersionAsync(node!, token).ConfigureAwait(false)).ExitCode != 0)
            throw new InvalidOperationException($"Node.js ({node}) no respondió correctamente en la comprobación previa. Revisalo en Configuración → Agentes.");
        return (python, node);
    }

    private static async Task<BenchmarkAgentCli> PrepareAgentAsync(
        ProviderKind provider, bool usesDocker, string queueRoot, CancellationToken token)
    {
        var cfg = AppConfig.Current;
        string? binary, auth = null, cache = null;
        switch (provider)
        {
            case ProviderKind.Codex:
                auth = Path.Combine(CodexLocator.FindCodexHome() ?? cfg.ResolveCodexHome(), "auth.json");
                if (!File.Exists(auth))
                    throw new InvalidOperationException("Falta el inicio de sesión de Codex en ~/.codex/auth.json.");
                if (usesDocker) return new(null, null, auth);
                binary = await ProviderCli.For(provider).GetPathAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(binary) || !CodexLocator.IsUsableCodexPath(binary))
                    throw new InvalidOperationException("No se encontró codex.exe instalado en el sistema.");
                cache = Path.Combine(queueRoot, "codex-host-skills.json");
                break;
            case ProviderKind.Antigravity:
                binary = await ProviderCli.For(provider).GetPathAsync().ConfigureAwait(false) ?? cfg.ResolveAgy(requireExists: true);
                if (string.IsNullOrWhiteSpace(binary))
                    throw new InvalidOperationException("No se encontró la instalación local de Antigravity CLI (agy.exe).");
                break;
            case ProviderKind.ClaudeCode:
                if (usesDocker)
                    throw new InvalidOperationException("Claude Code solo se ejecuta en tareas [Nativo] o [Personalizado] (sin Docker).");
                binary = await ProviderCli.For(provider).GetPathAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(binary) || !WindowsDiscovery.IsUsableCliPath(binary))
                    throw new InvalidOperationException("No se encontró Claude Code CLI (claude.exe / claude.cmd) en el sistema.");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider));
        }

        var version = await ProbeVersionAsync(binary, token).ConfigureAwait(false);
        if (provider == ProviderKind.Antigravity && (version.ExitCode != 0 || !BenchmarkStore.IsSupportedAgyVersion(version.Output)))
            throw new InvalidOperationException($"Se requiere Antigravity CLI >= {cfg.Benchmarks.MinAgyVersion} (detectado: {version.Output}).");
        var label = version.ExitCode == 0 && !string.IsNullOrWhiteSpace(version.Output) ? version.Output : null;
        return new(binary, label, auth, cache);
    }

    private static async Task<HarborStage> PrepareHarborAsync(
        string task, string stagedRoot, RuntimeDiagnostic[] runtimes, BenchmarkRunHooks hooks, CancellationToken token)
    {
        var cfg = AppConfig.Current;
        var bm = cfg.Benchmarks;
        hooks.OnPhase($"Verificando Docker Desktop y {bm.HarborPackage}…");
        var docker = runtimes.First(r => r.Id == "docker").ExecutablePath ?? cfg.ResolveDocker(requireExists: true);
        if (string.IsNullOrWhiteSpace(docker))
            throw new InvalidOperationException("Las tareas Terminal-Bench requieren Docker Desktop. Usá una tarea [Nativo] o [Personalizado] para correr sin Docker.");
        var dockerInfo = await new BenchmarkCommand(docker, ["--context", bm.DockerContext, "info", "--format", "{{.OSType}}"],
            TimeSpan.FromSeconds(bm.CliVersionTimeoutSeconds)).CaptureAsync(token).ConfigureAwait(false);
        if (dockerInfo.ExitCode != 0 || dockerInfo.Output.Trim() != "linux")
            throw new InvalidOperationException("Abrí Docker Desktop en modo Linux para tareas Terminal-Bench (o elegí una tarea [Nativo] sin Docker).");

        var uvx = runtimes.First(r => r.Id == "uv").ExecutablePath ?? cfg.ResolveUvx();
        if (string.IsNullOrWhiteSpace(uvx) || (!File.Exists(uvx) && AppConfig.FindOnPath(uvx) is null))
            throw new InvalidOperationException("Las tareas Terminal-Bench requieren uv / uvx. Instalalo desde Configuración → Agentes.");
        var script = Collector.FindScript("benchmark_isolation.py");
        var directory = Path.Combine(stagedRoot, task);
        hooks.OnPhase($"Preparando tarea oficial de Terminal-Bench {bm.HarborTerminalBenchVersion}…");
        var prepared = await new BenchmarkCommand(uvx, ["--from", bm.HarborPackage, "python", "-B", script, task, directory],
            bm.HarborPrepareTimeout).CaptureAsync(token).ConfigureAwait(false);
        var taskRef = prepared.Output.Trim();
        if (prepared.ExitCode != 0 || !Regex.IsMatch(taskRef, "^sha256:[a-f0-9]{64}$"))
            throw new InvalidOperationException("No se pudo preparar la tarea oficial de Terminal-Bench.");
        return new(uvx, directory, taskRef);
    }

    private static async Task<(int ExitCode, string Output)> ProbeVersionAsync(string binary, CancellationToken token)
    {
        var command = new BenchmarkCommand(binary, ["--version"],
            TimeSpan.FromSeconds(AppConfig.Current.Benchmarks.CliVersionTimeoutSeconds));
        try
        {
            var info = new FileInfo(binary);
            if (info.Exists && VersionProbeCache.TryGetValue(info.FullName, out var cached)
                && cached.LastWriteTicks == info.LastWriteTimeUtc.Ticks && cached.FileLength == info.Length)
                return (0, cached.Output);

            var result = await command.CaptureAsync(token).ConfigureAwait(false);
            var output = result.Output.Trim();
            if (info.Exists && result.ExitCode == 0 && output.Length != 0)
                VersionProbeCache[info.FullName] = new(info.LastWriteTimeUtc.Ticks, info.Length, output);
            return (result.ExitCode, output);
        }
        catch (IOException)
        {
            var result = await command.CaptureAsync(token).ConfigureAwait(false);
            return (result.ExitCode, result.Output.Trim());
        }
    }
}

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Execution;

internal sealed record BenchmarkPrereqs(
    string? CodexBinary,
    string? CodexAuthPath,
    string? AgyBinary,
    string? AgyVersion,
    string? ClaudeBinary,
    string? UvxPath,
    string? HarborTaskDir,
    string? HarborTaskRef,
    string? PythonBinary = null,
    string? NodeBinary = null,
    string? CodexVersion = null,
    string? ClaudeVersion = null);

internal sealed record BenchmarkAttemptContext(
    ProviderKind Provider,
    string Pool,
    string ModelLabel,
    string EffortRaw,
    string EffortLabel,
    string VariantId,
    string ScopeLabel,
    TaskTemplate Template,
    CustomBenchmarkSpec? CustomSpec,
    string? SkillsDir,
    string SkillsLabel,
    string? SkillsHash,
    string CacheNonce,
    string StepTag,
    string StagedRoot,
    string? HarborTaskDir,
    string? HarborTaskRef,
    string? UvxPath,
    string? CodexBinary,
    string? CodexAuthPath,
    string? AgyBinary,
    string? AgyVersion,
    string? ClaudeBinary,
    string BatchId,
    string LogPrefix,
    BenchmarkTrial Trial,
    int AgentTimeoutSeconds,
    string? PauseFlagPath = null,
    string? PythonBinary = null,
    string? NodeBinary = null,
    string? CodexVersion = null,
    string? ClaudeVersion = null,
    string? CodexHostSkillsCachePath = null,
    BenchmarkForecastBasis? ForecastBasis = null,
    string? SkillsDigest = null);

internal sealed record BenchmarkRunHooks(
    Action<string, string?> OnLog,
    Action<string> OnPhase,
    Action OnAttemptStarted,
    Action<ProviderKind, QuotaSample> OnFreshQuota,
    Func<ProviderKind, DateTimeOffset, DateTimeOffset, bool> HasConcurrentActivity,
    Func<ProviderKind, Collector> GetCollector,
    Func<ProviderKind, DateTimeOffset, DateTimeOffset, IReadOnlyList<QuotaSample>>? GetWindowSamples = null);

/// <summary>
/// Pure non-UI service for benchmark orchestration: prerequisite resolution, native & Harbor process execution,
/// before/after quota verification, result parsing, attempt recovery, and manual capture synthesis.
/// All external tools, timeouts, and Harbor/Docker environment parameters come from AppConfig.
/// </summary>
internal static class BenchmarkExecutionService
{
    private sealed record SuiteGrade(
        BenchmarkEvaluation Evaluation,
        bool Passed,
        long? DurationMs,
        BenchmarkUsageTelemetry? Usage);

    private sealed record CachedVersionProbe(long LastWriteTicks, long FileLength, int ExitCode, string Output);

    private static readonly ConcurrentDictionary<string, CachedVersionProbe> VersionProbeCache = new(StringComparer.OrdinalIgnoreCase);

    internal static async Task<IReadOnlyDictionary<string, string>> ReadTaskDigestsAsync(string python, CancellationToken token)
    {
        var script = Collector.FindScript("native_benchmark_runner.py");
        var result = await RunProcessAsync(python, ["-B", script, "--task-digests"], captureOutput: true,
            TimeSpan.FromSeconds(AppConfig.Current.Benchmarks.CliVersionTimeoutSeconds), token, Path.GetDirectoryName(script))
            .ConfigureAwait(false);
        if (result.ExitCode != 0) throw new InvalidOperationException("No se pudo comprobar la versión de las tareas.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(result.Output) ?? [];
    }

    private static async Task<(int ExitCode, string Output)> ProbeBinaryVersionCachedAsync(
        string binaryPath,
        int timeoutSeconds,
        CancellationToken token,
        BenchmarkRunHooks hooks)
    {
        try
        {
            var fullPath = Path.GetFullPath(binaryPath);
            var info = new FileInfo(fullPath);
            if (info.Exists
                && VersionProbeCache.TryGetValue(fullPath, out var cached)
                && cached.LastWriteTicks == info.LastWriteTimeUtc.Ticks
                && cached.FileLength == info.Length)
            {
                return (cached.ExitCode, cached.Output);
            }

            var res = await RunProcessAsync(binaryPath, ["--version"], captureOutput: true,
                TimeSpan.FromSeconds(timeoutSeconds), token, hooks: hooks).ConfigureAwait(false);
            var trimmed = res.Output.Trim();
            if (info.Exists && res.ExitCode == 0 && !string.IsNullOrWhiteSpace(trimmed))
                VersionProbeCache[fullPath] = new CachedVersionProbe(info.LastWriteTimeUtc.Ticks, info.Length, res.ExitCode, trimmed);
            return (res.ExitCode, trimmed);
        }
        catch (IOException)
        {
            var res = await RunProcessAsync(binaryPath, ["--version"], captureOutput: true,
                TimeSpan.FromSeconds(timeoutSeconds), token, hooks: hooks).ConfigureAwait(false);
            return (res.ExitCode, res.Output.Trim());
        }
    }

    internal static async Task<BenchmarkPrereqs> PreparePrereqsAsync(
        bool needsCodex,
        bool needsAgy,
        bool needsClaude,
        TaskTemplate template,
        string stagedRoot,
        BenchmarkRunHooks hooks,
        CancellationToken token)
    {
        var cfg = AppConfig.Current;
        var bmCfg = cfg.Benchmarks;
        string? codexBin = null, codexAuth = null, codexVer = null, agyBin = null, agyVer = null, claudeBin = null, claudeVer = null, uvx = null, harborDir = null, harborRef = null, pythonBin = null, nodeBin = null;

        hooks.OnPhase("Verificando entornos y dependencias locales…");
        var runtimes = await RuntimeManager.InspectAllAsync(forceRefresh: true).ConfigureAwait(false);
        var pythonDiag = runtimes.First(r => r.Id == "python");
        var nodeDiag = runtimes.First(r => r.Id == "node");
        var uvDiag = runtimes.First(r => r.Id == "uv");
        var dockerDiag = runtimes.First(r => r.Id == "docker");

        if (!template.UsesDocker)
        {
            pythonBin = needsCodex
                ? (pythonDiag.SandboxReadyPath ?? pythonDiag.ExecutablePath)
                : pythonDiag.ExecutablePath;
            nodeBin = needsCodex
                ? (nodeDiag.SandboxReadyPath ?? nodeDiag.ExecutablePath)
                : nodeDiag.ExecutablePath;

            if (string.IsNullOrWhiteSpace(pythonBin))
                throw new InvalidOperationException("Falta Python 3 para ejecutar el runner nativo. Instalalo en 1 clic desde el aviso de Pruebas o en Configuración → Entornos y dependencias.");

            if (template.RequiresPython && needsCodex && !pythonDiag.ReadyForCodexSandbox)
                throw new InvalidOperationException($"Tu Python ({pythonDiag.ExecutablePath}) está en una carpeta restringida para el sandbox de Codex. Instalá Python portable de QuotaLab (1 clic, ~21 MB, sin tocar tu Python) desde el aviso de Pruebas o en Configuración → Entornos y dependencias.");

            if (template.RequiresNode)
            {
                if (string.IsNullOrWhiteSpace(nodeBin))
                    throw new InvalidOperationException("Esta tarea requiere Node.js. Instalalo en 1 clic desde el aviso de Pruebas o en Configuración → Entornos y dependencias.");
                if (needsCodex && !nodeDiag.ReadyForCodexSandbox)
                    throw new InvalidOperationException($"Tu Node.js ({nodeDiag.ExecutablePath}) está en una carpeta restringida para el sandbox de Codex. Instalá Node.js portable de QuotaLab (1 clic) desde Pruebas o Configuración → Entornos y dependencias.");
            }

            // Fast 0-token preflight: verify the resolved runtime binaries actually execute before spending quota.
            var pyProbe = await ProbeBinaryVersionCachedAsync(pythonBin, bmCfg.CliVersionTimeoutSeconds, token, hooks).ConfigureAwait(false);
            if (pyProbe.ExitCode != 0)
                throw new InvalidOperationException($"Python ({pythonBin}) no respondió correctamente en la comprobación previa. Revisalo en Configuración → Entornos y dependencias.");

            if (template.RequiresNode && !string.IsNullOrWhiteSpace(nodeBin))
            {
                var nodeProbe = await ProbeBinaryVersionCachedAsync(nodeBin, bmCfg.CliVersionTimeoutSeconds, token, hooks).ConfigureAwait(false);
                if (nodeProbe.ExitCode != 0)
                    throw new InvalidOperationException($"Node.js ({nodeBin}) no respondió correctamente en la comprobación previa. Revisalo en Configuración → Entornos y dependencias.");
            }
        }

        if (needsCodex)
        {
            var codexHome = CodexLocator.FindCodexHome() ?? cfg.ResolveCodexHome();
            codexAuth = Path.Combine(codexHome, "auth.json");
            if (!File.Exists(codexAuth))
                throw new InvalidOperationException("Falta el inicio de sesión de Codex en ~/.codex/auth.json.");
            if (!template.UsesDocker)
            {
                codexBin = await Collector.GetCodexPathAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(codexBin) || !CodexLocator.IsUsableCodexPath(codexBin))
                    throw new InvalidOperationException("No se encontró codex.exe instalado en el sistema.");
                var ver = await ProbeBinaryVersionCachedAsync(codexBin, bmCfg.CliVersionTimeoutSeconds, token, hooks).ConfigureAwait(false);
                if (ver.ExitCode == 0 && !string.IsNullOrWhiteSpace(ver.Output))
                    codexVer = ver.Output;
            }
        }

        if (needsAgy)
        {
            agyBin = await Collector.GetAgyPathAsync().ConfigureAwait(false) ?? cfg.ResolveAgy(requireExists: true);
            if (string.IsNullOrWhiteSpace(agyBin))
                throw new InvalidOperationException("No se encontró la instalación local de Antigravity CLI (agy.exe).");
            var ver = await ProbeBinaryVersionCachedAsync(agyBin, bmCfg.CliVersionTimeoutSeconds, token, hooks).ConfigureAwait(false);
            agyVer = ver.Output;
            if (ver.ExitCode != 0 || !BenchmarkStore.IsSupportedAgyVersion(agyVer))
                throw new InvalidOperationException($"Se requiere Antigravity CLI >= {bmCfg.MinAgyVersion} (detectado: {agyVer}).");
        }

        if (needsClaude)
        {
            if (template.UsesDocker)
                throw new InvalidOperationException("Claude Code solo se ejecuta en tareas [Nativo] o [Personalizado] (sin Docker).");
            claudeBin = await Collector.GetClaudePathAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(claudeBin) || !ClaudeLocator.IsUsableClaudePath(claudeBin))
                throw new InvalidOperationException("No se encontró Claude Code CLI (claude.exe / claude.cmd) en el sistema.");
            var ver = await ProbeBinaryVersionCachedAsync(claudeBin, bmCfg.CliVersionTimeoutSeconds, token, hooks).ConfigureAwait(false);
            if (ver.ExitCode == 0 && !string.IsNullOrWhiteSpace(ver.Output))
                claudeVer = ver.Output;
        }

        if (template.IsHard51)
        {
            hooks.OnPhase("HARD-51 · Preparando Docker y verificando archivos antes de medir la cuota…");
            var script = Collector.FindScript("native_benchmark_runner.py");
            var prep = await RunProcessAsync(pythonBin!, ["-B", script, "--prepare-hard51", template.NativeTask!, stagedRoot],
                captureOutput: true, TimeSpan.FromMinutes(30), token, Path.GetDirectoryName(script), hooks: hooks).ConfigureAwait(false);
            if (prep.ExitCode != 0)
                throw new InvalidOperationException($"HARD-51 requiere Docker local en modo Linux y acceso a GitHub y GHCR. {prep.Output.Trim()}");
        }

        if (template.UsesDocker && template.HarborTask is { } harborTask)
        {
            hooks.OnPhase($"Verificando Docker Desktop y {bmCfg.HarborPackage}…");
            var docker = dockerDiag.ExecutablePath ?? cfg.ResolveDocker(requireExists: true);
            if (string.IsNullOrWhiteSpace(docker))
                throw new InvalidOperationException("Las tareas Terminal-Bench requieren Docker Desktop. Usá una tarea [Nativo] o [Personalizado] para correr sin Docker.");
            var dockerInfo = await RunProcessAsync(docker, ["--context", bmCfg.DockerContext, "info", "--format", "{{.OSType}}"],
                captureOutput: true, TimeSpan.FromSeconds(bmCfg.CliVersionTimeoutSeconds), token, hooks: hooks).ConfigureAwait(false);
            if (dockerInfo.ExitCode != 0 || dockerInfo.Output.Trim() != "linux")
                throw new InvalidOperationException("Abrí Docker Desktop en modo Linux para tareas Terminal-Bench (o elegí una tarea [Nativo] sin Docker).");

            uvx = uvDiag.ExecutablePath ?? cfg.ResolveUvx();
            if (string.IsNullOrWhiteSpace(uvx) || (!File.Exists(uvx) && AppConfig.FindOnPath(uvx) is null))
                throw new InvalidOperationException("Las tareas Terminal-Bench requieren uv / uvx. Instalalo en 1 clic desde Configuración → Entornos y dependencias.");
            var isolationScript = Collector.FindScript("benchmark_isolation.py");
            harborDir = Path.Combine(stagedRoot, harborTask);
            hooks.OnPhase($"Preparando tarea oficial de Terminal-Bench {bmCfg.HarborTerminalBenchVersion}…");
            var prepared = await RunProcessAsync(uvx, ["--from", bmCfg.HarborPackage, "python", "-B", isolationScript, harborTask, harborDir],
                captureOutput: true, bmCfg.HarborPrepareTimeout, token, hooks: hooks).ConfigureAwait(false);
            if (prepared.ExitCode != 0 || !Regex.IsMatch(prepared.Output.Trim(), "^sha256:[a-f0-9]{64}$"))
                throw new InvalidOperationException("No se pudo preparar la tarea oficial de Terminal-Bench.");
            harborRef = prepared.Output.Trim();
        }

        return new BenchmarkPrereqs(codexBin, codexAuth, agyBin, agyVer, claudeBin, uvx, harborDir, harborRef, pythonBin, nodeBin, codexVer, claudeVer);
    }

    internal static async Task<BenchmarkRun> ExecuteSingleAttemptAsync(
        BenchmarkAttemptContext ctx,
        BenchmarkRunHooks hooks,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var isCodex = ctx.Provider == ProviderKind.Codex;
        var isClaude = ctx.Provider == ProviderKind.ClaudeCode;
        var taskId = ctx.CustomSpec?.TaskId ?? ctx.Template.Id;
        var runId = "quotalab-" + Guid.NewGuid().ToString("N");

        hooks.OnPhase($"{ctx.StepTag} · midiendo cuota inicial…");
        var before = await ReadQuotaAsync(ctx.Provider, hooks.GetCollector).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (before is null && !isClaude)
            throw new InvalidOperationException($"{ctx.Provider.DisplayName()} no devolvió la cuota de tu sesión. Revisá el inicio de sesión.");

        var start = DateTimeOffset.UtcNow;
        var execMode = ctx.Template.UsesDocker && !isCodex ? "One-shot" : "Agéntico";
        var detectedPlan = BenchmarkCandidate.ObservedPlan(before, ctx.Provider, ctx.Pool);
        var initial = new BenchmarkCandidate(
            start, start, ctx.Provider.ToString(), detectedPlan, ctx.Pool,
            ctx.ModelLabel, ctx.EffortLabel, 0, null,
            BenchmarkReading.Unavailable, BenchmarkReading.Unavailable, ctx.ScopeLabel,
            SkillsLabel: ctx.SkillsLabel, SkillsHash: ctx.SkillsHash,
            CliVersion: isCodex ? ctx.CodexVersion : isClaude ? ctx.ClaudeVersion : ctx.AgyVersion, CacheNonce: ctx.CacheNonce, ExecutionMode: execMode);
        using var owner = Process.GetCurrentProcess();
        var account = BenchmarkRun.LocalKey(before?.AccountScope);
        var pending = new BenchmarkRun(taskId, null, initial, null, runId, BenchmarkRun.Running, ctx.BatchId,
            BenchmarkProcess.Identify(owner), Trial: ctx.Trial,
            Origin: BenchmarkRun.Suite, AccountKey: account,
            Forecast: ctx.ForecastBasis?.Issue(taskId, initial, account),
            Protocol: CreateProtocol(ctx));
        BenchmarkStore.Store(pending);
        try
        {
            return await RunStoredAttemptAsync(ctx, pending, before, hooks, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            FinishInterruptedAttempt(pending, token.IsCancellationRequested ? "Cancelado" : "Tiempo agotado");
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or Win32Exception)
        {
            FinishInterruptedAttempt(pending, "Error de ejecución");
            throw;
        }
    }

    internal static BenchmarkProtocol? CreateProtocol(BenchmarkAttemptContext ctx)
    {
        if (ctx.CustomSpec is not null || ctx.Template.IsCustom) return null;
        var config = AppConfig.Current.Benchmarks;
        if (ctx.Template.UsesDocker && BenchmarkRun.IsTaskDigest(ctx.HarborTaskRef))
        {
            var outer = (int)config.HarborAttemptTimeout.TotalSeconds;
            int agent;
            try
            {
                using var limits = JsonDocument.Parse(File.ReadAllText(Path.Combine(ctx.StagedRoot, "agent-limits.json")));
                var key = ctx.Provider == ProviderKind.Codex ? "agent" : "one_shot";
                var seconds = limits.RootElement.Count(key);
                if (seconds is not (>= 0 and <= int.MaxValue)) return null;
                agent = (int)seconds.Value;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                // A legacy or unreadable sidecar must not prevent the local run.
                return null;
            }
            return new(BenchmarkProtocol.Fingerprint("harbor-docker-v1", config.HarborPackage,
                config.HarborTerminalBenchCommit, ctx.HarborTaskRef!, outer.ToString(CultureInfo.InvariantCulture)),
                ctx.VariantId, agent > 0 ? Math.Min(agent, outer) : outer, ctx.SkillsDigest, false);
        }
        if (ctx.Template.NativeTask is null) return null;
        var timeout = ctx.AgentTimeoutSeconds >= 0 ? ctx.AgentTimeoutSeconds : config.NativeAgentTimeoutSeconds;
        if (ctx.Template.IsHard51)
            return new(BenchmarkProtocol.Fingerprint("hard51-local-v1"), ctx.VariantId,
                timeout is <= 0 or > 3000 ? 3000 : timeout, ctx.SkillsDigest, false);
        var segment = timeout <= 0 ? 0 : Math.Max(30, timeout);
        if (ctx.Provider == ProviderKind.Antigravity)
        {
            // runner.py enforces the segment budget; drivers_antigravity.py also sets --print-timeout.
            var print = Math.Max(60, segment - 30);
            var effective = segment == 0 ? print : Math.Min(segment, print);
            return new(BenchmarkProtocol.Fingerprint("native-runner-v1", "agy-print-v1",
                segment.ToString(CultureInfo.InvariantCulture)), ctx.VariantId, effective, ctx.SkillsDigest, false);
        }
        return new(BenchmarkProtocol.Fingerprint("native-runner-v1"), ctx.VariantId, segment, ctx.SkillsDigest, false);
    }

    private static async Task<BenchmarkRun> RunStoredAttemptAsync(
        BenchmarkAttemptContext ctx,
        BenchmarkRun pending,
        QuotaSample? before,
        BenchmarkRunHooks hooks,
        CancellationToken token)
    {
        var cfg = AppConfig.Current;
        var bmCfg = cfg.Benchmarks;
        var isCodex = ctx.Provider == ProviderKind.Codex;
        var isClaude = ctx.Provider == ProviderKind.ClaudeCode;
        var runId = pending.RunId!;
        var initial = pending.Attempt;
        var start = initial.Sent;
        var logPath = BenchmarkStore.AttemptFile(runId, ".txt")!;

        void TrackRunner(Process process)
        {
            if (BenchmarkProcess.Identify(process) is { } identity)
                BenchmarkStore.Store(pending with { Runner = identity });
        }

        hooks.OnAttemptStarted();
        hooks.OnLog($"--- {ctx.StepTag} ({runId}) · {ctx.SkillsLabel} ---", ctx.LogPrefix);
        hooks.OnPhase($"{ctx.StepTag} · ejecutando en harness real…");

        if (ctx.Template.UsesDocker && ctx.Template.HarborTask is { } harborTask)
        {
            var isolationScript = Collector.FindScript("benchmark_isolation.py");
            var adapterDir = Path.GetDirectoryName(isolationScript)!;
            var nonceRes = await RunProcessAsync(ctx.UvxPath!,
                ["--from", bmCfg.HarborPackage, "python", "-B", isolationScript, "--nonce", ctx.HarborTaskDir!, ctx.CacheNonce],
                captureOutput: true, TimeSpan.FromSeconds(30), token, hooks: hooks).ConfigureAwait(false);
            if (nonceRes.ExitCode != 0)
                throw new InvalidOperationException("No se pudo aplicar el nonce anti-caché a la consigna.");

            var sharedArgs = new[]
            {
                "--from", bmCfg.HarborPackage, "harbor", "run", "--path", ctx.HarborTaskDir!,
                "--env", "docker", "--job-name", runId,
                "--extra-docker-compose", Path.Combine(ctx.StagedRoot, isCodex ? "sandbox-compose.json" : "offline-compose.json"),
                "--jobs-dir", BenchmarkStore.BenchmarkJobs, "--n-attempts", "1", "--n-concurrent", "1", "--max-retries", "0",
            };
            var agentArgs = isCodex
                ? new List<string>
                {
                    "--agent", "benchmark_isolation:IsolatedCodex", "--model", "openai/" + ctx.VariantId,
                    "--ak", "config=" + JsonSerializer.Serialize(new
                    {
                        model_reasoning_effort = ctx.EffortRaw is "default" or "unspecified" ? "medium" : ctx.EffortRaw,
                        approval_policy = "never",
                        sandbox_workspace_write = new { network_access = false },
                        web_search = "disabled",
                        features = new Dictionary<string, bool>
                        {
                            ["apps"] = false, ["in_app_browser"] = false, ["plugins"] = false,
                            ["multi_agent"] = false, ["multi_agent_v2"] = false, ["memories"] = false,
                        },
                    }),
                    "--ak", "web_search=disabled",
                    "--ae", "CODEX_AUTH_JSON_PATH=" + ctx.CodexAuthPath!,
                }
                : new List<string>
                {
                    "--agent", "benchmark_antigravity:IsolatedAntigravity", "--model", ctx.VariantId,
                    "--skip-model-parsing-and-provider-mapping",
                    "--ak", "benchmark_task=" + harborTask,
                    "--ak", "agy_binary=" + ctx.AgyBinary!,
                    "--ak", "cache_nonce=" + ctx.CacheNonce,
                };
            if (ctx.SkillsDir is not null) { agentArgs.Add("--ak"); agentArgs.Add("skills_bundle=" + ctx.SkillsDir); }

            var exec = await RunProcessAsync(ctx.UvxPath!, [.. sharedArgs, .. agentArgs],
                captureOutput: false, bmCfg.HarborAttemptTimeout, token, adapterDir, streamToLog: true,
                logPrefix: ctx.LogPrefix, onStarted: TrackRunner, logPath: logPath, hooks: hooks).ConfigureAwait(false);
            var ended = DateTimeOffset.UtcNow;
            var elapsedMs = (long)Math.Max(0, (ended - start).TotalMilliseconds);
            hooks.OnPhase($"{ctx.StepTag} · midiendo cuota final…");
            var after = before is not null
                ? await ReadAfterQuotaWithRetryAsync(ctx.Provider, before, ctx.Pool, elapsedMs,
                    bmCfg.QuotaSettleHarborSeconds, hooks, token).ConfigureAwait(false)
                : null;
            var concurrent = before is not null && hooks.HasConcurrentActivity(ctx.Provider, before.At, after?.At ?? ended);

            var intermediate = before is not null && after is not null
                ? hooks.GetWindowSamples?.Invoke(ctx.Provider, before.At, after.At)
                : null;
            var measured = initial with
            {
                Ended = ended,
                DurationMs = elapsedMs,
                Short = before is not null ? ComputeSuiteReading(before, after, 300, ctx.Pool, concurrent, intermediate, start, ended) : BenchmarkReading.Unavailable,
                Week = before is not null ? ComputeSuiteReading(before, after, 10080, ctx.Pool, concurrent, intermediate, start, ended) : BenchmarkReading.Unavailable,
            };
            var finalRun = ReadHarborAttempt(pending with { Attempt = measured }, harborTask, ctx.HarborTaskRef)
                ?? pending with
                {
                    Attempt = measured, Owner = null, Runner = null,
                    RunStatus = exec.ExitCode == 0 ? "Evaluación no disponible" : $"Error de Harbor ({exec.ExitCode})",
                };
            BenchmarkStore.Store(finalRun);
            return finalRun;
        }
        else
        {
            var runnerScript = Collector.FindScript("native_benchmark_runner.py");
            var adapterDir = Path.GetDirectoryName(runnerScript)!;
            var resultOut = BenchmarkStore.AttemptFile(runId, ".json")!;
            var agentTimeoutSeconds = ctx.AgentTimeoutSeconds >= 0
                ? ctx.AgentTimeoutSeconds
                : bmCfg.NativeAgentTimeoutSeconds;
            TimeSpan? outerTimeout = (!string.IsNullOrWhiteSpace(ctx.PauseFlagPath) || agentTimeoutSeconds == 0)
                ? null
                : TimeSpan.FromSeconds(Math.Max(bmCfg.NativeAttemptTimeoutSeconds, agentTimeoutSeconds + 360));
            if (ctx.Template.IsHard51) outerTimeout = TimeSpan.FromMinutes(80);
            var providerArg = isCodex ? "codex" : isClaude ? "claude" : "antigravity";
            var binaryArg = isCodex ? ctx.CodexBinary! : isClaude ? ctx.ClaudeBinary! : ctx.AgyBinary!;
            var artifactsDir = BenchmarkStore.BuildGroupedArtifactsDir(
                pending.Task,
                ctx.BatchId,
                runId,
                providerArg,
                ctx.ModelLabel,
                ctx.EffortRaw,
                ctx.SkillsDir is not null,
                ctx.Trial,
                start);
            var args = new List<string>
            {
                "-B", runnerScript,
                "--provider", providerArg,
                "--binary", binaryArg,
                "--model", ctx.VariantId,
                "--effort", ctx.EffortRaw,
                "--nonce", ctx.CacheNonce,
                "--timeout", agentTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
                "--artifacts-dir", artifactsDir,
                "--result-out", resultOut,
                "--log-out", logPath,
            };
            if (isCodex && ctx.CodexAuthPath is not null) { args.Add("--auth-json"); args.Add(ctx.CodexAuthPath); }
            if (ctx.SkillsDir is not null) { args.Add("--skills-bundle"); args.Add(ctx.SkillsDir); }
            if (!string.IsNullOrWhiteSpace(ctx.PauseFlagPath)) { args.Add("--pause-flag"); args.Add(ctx.PauseFlagPath); }
            if (!string.IsNullOrWhiteSpace(ctx.PythonBinary)) { args.Add("--python-bin"); args.Add(ctx.PythonBinary); }
            if (!string.IsNullOrWhiteSpace(ctx.NodeBinary)) { args.Add("--node-bin"); args.Add(ctx.NodeBinary); }
            var cliVersionHint = isCodex ? ctx.CodexVersion : isClaude ? ctx.ClaudeVersion : ctx.AgyVersion;
            if (!string.IsNullOrWhiteSpace(cliVersionHint)) { args.Add("--cli-version"); args.Add(cliVersionHint); }
            if (isCodex && !string.IsNullOrWhiteSpace(ctx.CodexHostSkillsCachePath))
            {
                args.Add("--codex-host-skills-cache");
                args.Add(ctx.CodexHostSkillsCachePath);
            }
            if (ctx.Template.NativeTask is { } nativeKey)
            {
                args.Add("--task");
                args.Add(nativeKey);
                if (ctx.Template.IsHard51) args.AddRange(["--hard51-dir", ctx.StagedRoot]);
            }
            else if (ctx.CustomSpec is { } custom)
            {
                var promptFile = Path.Combine(ctx.StagedRoot, $"prompt-{runId}.txt");
                File.WriteAllText(promptFile, custom.Prompt, Encoding.UTF8);
                args.Add("--custom-prompt-file");
                args.Add(promptFile);
                args.Add("--eval-mode");
                args.Add(custom.EvalMode);
                if (!string.IsNullOrWhiteSpace(custom.EvalDir)) { args.Add("--eval-dir"); args.Add(custom.EvalDir); }
                if (!string.IsNullOrWhiteSpace(custom.EvalCmd)) { args.Add("--eval-cmd"); args.Add(custom.EvalCmd); }
            }

            var runnerPython = ctx.PythonBinary ?? RuntimeManager.InspectById("python").ExecutablePath ?? cfg.ResolvePython();
            // The offline verifier may take 20 minutes. Start the final quota probe as soon as
            // the local agent hands off its patch, independently of the verifier's verdict.
            DateTimeOffset? delivered = null;
            Task<QuotaSample?>? finalProbe = null;
            Task<QuotaSample?> Probe(DateTimeOffset at) => before is null ? Task.FromResult<QuotaSample?>(null)
                : ReadAfterQuotaWithRetryAsync(ctx.Provider, before, ctx.Pool, (long)(at - start).TotalMilliseconds,
                    bmCfg.QuotaSettleNativeSeconds, hooks, token);
            var runnerHooks = ctx.Template.IsHard51 ? hooks with
            {
                OnLog = (line, prefix) =>
                {
                    if (line == "[HARD51_PATCH_READY]" && delivered == null)
                    {
                        delivered = DateTimeOffset.UtcNow;
                        finalProbe = Probe(delivered.Value);
                        hooks.OnPhase($"{ctx.StepTag} · verificando el parche y midiendo cuota…");
                        return;
                    }
                    hooks.OnLog(line, prefix);
                }
            } : hooks;
            var exec = await RunProcessAsync(runnerPython, [.. args],
                captureOutput: false, outerTimeout, token, adapterDir, streamToLog: true,
                logPrefix: ctx.LogPrefix, onStarted: TrackRunner, hooks: runnerHooks).ConfigureAwait(false);
            var ended = delivered ?? DateTimeOffset.UtcNow;
            var elapsedMs = (long)Math.Max(0, (ended - start).TotalMilliseconds);
            if (finalProbe == null) hooks.OnPhase($"{ctx.StepTag} · midiendo cuota final…");
            var after = await (finalProbe ?? Probe(ended)).ConfigureAwait(false);
            var concurrent = before is not null && hooks.HasConcurrentActivity(ctx.Provider, before.At, after?.At ?? ended);

            var intermediate = before is not null && after is not null
                ? hooks.GetWindowSamples?.Invoke(ctx.Provider, before.At, after.At)
                : null;
            var measured = initial with
            {
                Ended = ended,
                DurationMs = elapsedMs,
                Short = before is not null ? ComputeSuiteReading(before, after, 300, ctx.Pool, concurrent, intermediate, start, ended) : BenchmarkReading.Unavailable,
                Week = before is not null ? ComputeSuiteReading(before, after, 10080, ctx.Pool, concurrent, intermediate, start, ended) : BenchmarkReading.Unavailable,
            };

            var finalRun = BenchmarkStore.ReadNativeResult(pending with { Attempt = measured }, resultOut, exec.ExitCode)
                ?? pending with { Attempt = measured, RunStatus = $"Error de ejecución ({exec.ExitCode})", Owner = null, Runner = null };
            BenchmarkStore.Store(finalRun);
            BenchmarkStore.WriteGroupedArtifactsMetadata(finalRun, resultOut);
            return finalRun;
        }
    }

    internal static async Task<JsonElement> ReadProviderAsync(
        ProviderKind provider,
        bool models,
        Func<ProviderKind, Collector> getCollector)
    {
        try
        {
            var collector = getCollector(provider);
            using var process = await collector.StartAsync(watch: false, quotaOnly: !models, benchmarkModels: models).ConfigureAwait(false);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(AppConfig.Current.Collector.ProbeTimeoutSeconds));
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            try
            {
                var payload = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                await errors.ConfigureAwait(false);
                if (process.ExitCode != 0) return default;
                using var doc = JsonDocument.Parse(payload);
                return doc.RootElement.Clone();
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                try { await errors.ConfigureAwait(false); } catch (OperationCanceledException) { }
                return default;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or Win32Exception or InvalidOperationException)
        {
            return default;
        }
    }

    internal static async Task<QuotaSample?> ReadQuotaAsync(
        ProviderKind provider,
        Func<ProviderKind, Collector> getCollector)
    {
        var root = await ReadProviderAsync(provider, models: false, getCollector).ConfigureAwait(false);
        if (provider == ProviderKind.Codex && string.IsNullOrWhiteSpace(root.Text("accountScope"))) return null;
        if (!root.Get("quota").Rows("windows").Any()) return null;
        return QuotaSample.From(root, saved: false, provider);
    }

    internal static bool ShouldRetryQuota(double? old5, double? new5, double? oldWeek, double? newWeek)
    {
        static bool Changed(double? a, double? b) => a.HasValue && b.HasValue && Math.Abs(a.Value - b.Value) >= 0.0001;
        return (old5.HasValue || oldWeek.HasValue) && !Changed(old5, new5) && !Changed(oldWeek, newWeek);
    }

    internal static async Task<QuotaSample?> ReadAfterQuotaWithRetryAsync(
        ProviderKind provider,
        QuotaSample before,
        string pool,
        long durationMs,
        int initialDelaySec,
        BenchmarkRunHooks hooks,
        CancellationToken token)
    {
        await Task.Delay(TimeSpan.FromSeconds(initialDelaySec), token).ConfigureAwait(false);
        var after = await ReadQuotaAsync(provider, hooks.GetCollector).ConfigureAwait(false);
        if (after is not null && durationMs >= 3000)
        {
            var old5 = before.Window(300, pool).Number("usedPercent");
            var new5 = after.Window(300, pool).Number("usedPercent");
            var oldW = before.Window(10080, pool).Number("usedPercent");
            var newW = after.Window(10080, pool).Number("usedPercent");
            if (ShouldRetryQuota(old5, new5, oldW, newW))
            {
                await Task.Delay(TimeSpan.FromSeconds(AppConfig.Current.Benchmarks.QuotaRetryDelaySeconds), token).ConfigureAwait(false);
                var retried = await ReadQuotaAsync(provider, hooks.GetCollector).ConfigureAwait(false);
                if (retried is not null) after = retried;
            }
        }
        if (after is not null)
            hooks.OnFreshQuota(provider, after);
        return after;
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(
        string executable,
        string[] arguments,
        bool captureOutput,
        TimeSpan? timeout,
        CancellationToken externalCancellation,
        string? adapterDirectory = null,
        bool streamToLog = false,
        string? logPrefix = null,
        Action<Process>? onStarted = null,
        string? logPath = null,
        BenchmarkRunHooks? hooks = null)
    {
        var bmCfg = AppConfig.Current.Benchmarks;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = BenchmarkStore.BenchmarkJobs,
        };
        Directory.CreateDirectory(BenchmarkStore.BenchmarkJobs);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var name in bmCfg.StrippedEnvVars) start.Environment.Remove(name);
        start.Environment["DOCKER_CONTEXT"] = bmCfg.DockerContext;
        start.Environment["PYTHONUTF8"] = "1";
        if (adapterDirectory is not null)
        {
            start.Environment["PYTHONPATH"] = adapterDirectory;
            start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            if (PortableRuntime.Root is { } root)
                start.Environment["PATH"] = Path.Combine(root, "runtime") + Path.PathSeparator + start.Environment["PATH"];
        }
        if (logPath is not null) Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        using var localLog = logPath is null ? null : TextWriter.Synchronized(new StreamWriter(logPath, append: true) { AutoFlush = true });
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new InvalidOperationException("No se pudo iniciar el ejecutor del benchmark.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(externalCancellation);
        if (timeout.HasValue) linked.CancelAfter(timeout.Value);
        var token = linked.Token;

        var stdoutBuilder = new StringBuilder();
        var stdoutTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (captureOutput) stdoutBuilder.AppendLine(line);
                if (streamToLog) hooks?.OnLog(line, logPrefix);
                localLog?.WriteLine($"[{DateTime.Now:HH:mm:ss}] {line}");
            }
        }, token);
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (streamToLog || !captureOutput) hooks?.OnLog("[stderr] " + line, logPrefix);
                localLog?.WriteLine($"[{DateTime.Now:HH:mm:ss}] [stderr] {line}");
            }
        }, token);

        try
        {
            onStarted?.Invoke(process);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(token).ConfigureAwait(false);
            return (process.ExitCode, stdoutBuilder.ToString());
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            linked.Cancel();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
            try { await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
            throw;
        }
    }

    internal static BenchmarkReading ComputeSuiteReading(
        QuotaSample before,
        QuotaSample? after,
        int minutes,
        string pool,
        bool concurrentLocal = false,
        IReadOnlyList<QuotaSample>? intermediateSamples = null,
        DateTimeOffset? sent = null,
        DateTimeOffset? ended = null)
    {
        if (after is null || before.Provider != after.Provider || before.Quota.Text("source") != after.Quota.Text("source") ||
            before.AccountScope != after.AccountScope || before.At >= after.At)
            return BenchmarkReading.Unavailable;
        if (before.AccountScope is null)
            return new BenchmarkReading("unverified", null, before.At, after.At, null);

        if (after.At <= sent || before.At >= ended) return BenchmarkReading.Unavailable;
        var status = concurrentLocal ? "shared" : before.At > sent || after.At < ended ? "partial" : "observed";
        var oldPlan = before.Quota.Text("plan");
        var newPlan = after.Quota.Text("plan");
        if (oldPlan != newPlan || BenchmarkCandidate.ObservedPlan(before, before.Provider, pool) != BenchmarkCandidate.ObservedPlan(after, after.Provider, pool)
            || intermediateSamples?.Any(s => s.At > before.At && s.At < after.At &&
                (s.AccountScope != before.AccountScope || s.Quota.Text("plan") != oldPlan)) == true)
            return new BenchmarkReading("discontinuity", null, before.At, after.At, null);

        // Guard against implicit account switches (e.g. Antigravity profile switch without changing installation_id):
        // if a non-expired weekly window's resetsAt shifted prematurely while active usage existed, invalidate both windows.
        var oldWeekWin = before.Window(10080, pool);
        var newWeekWin = after.Window(10080, pool);
        if (oldWeekWin.Date("resetsAt") is { Year: >= 2000 } oldWReset
            && newWeekWin.Date("resetsAt") is { Year: >= 2000 } newWReset
            && oldWeekWin.Number("usedPercent") is > 0
            && oldWReset > after.At + TimeSpan.FromMinutes(5)
            && (newWReset - oldWReset).Duration() > TimeSpan.FromMinutes(5))
        {
            return new BenchmarkReading("discontinuity", null, before.At, after.At, oldWReset);
        }

        var oldWindow = before.Window(minutes, pool);
        var newWindow = after.Window(minutes, pool);
        if (oldWindow.Number("usedPercent") is not { } oldUsed || newWindow.Number("usedPercent") is not { } newUsed)
            return BenchmarkReading.Unavailable;
        if (oldUsed is < 0 or > 100 || newUsed is < 0 or > 100)
            return BenchmarkReading.Unavailable;
        var rawOldReset = oldWindow.Date("resetsAt");
        var rawNewReset = newWindow.Date("resetsAt");
        var reset = rawOldReset is { Year: >= 2000 } ? rawOldReset : null;
        var nextReset = rawNewReset is { Year: >= 2000 } ? rawNewReset : null;

        // 1. Fresh window activation from idle 0% (supports null/epoch/expired/sliding idle resetsAt)
        var elapsed = after.At - before.At;
        var freshWindowStart = oldUsed == 0
            && intermediateSamples?.Any(s => s.At > before.At && s.At < reset &&
                s.Window(minutes, pool).Number("usedPercent") is > 0) != true
            && nextReset is not null
            && nextReset > after.At
            && (reset is null
                || reset.Value <= after.At
                || (nextReset.Value >= reset.Value && (nextReset.Value - reset.Value) <= elapsed + TimeSpan.FromMinutes(2)));
        if (freshWindowStart && (reset is null || reset.Value <= after.At || (nextReset!.Value - reset.Value).Duration() > TimeSpan.FromSeconds(5)))
        {
            return new BenchmarkReading(status, Math.Round(newUsed, 4), before.At, after.At, nextReset)
                { ActivatedFromIdle = true }.WithUsage(oldUsed, newUsed);
        }

        // 2. Genuine scheduled reset mid-benchmark (reconstruct total drop from pre-reset peak + post-reset usage when well-sampled)
        var minSpan = TimeSpan.FromMinutes(Math.Max(1, minutes - 5));
        var isScheduledReset = reset is not null
            && nextReset is not null
            && before.At < reset.Value
            && reset.Value <= after.At
            && nextReset.Value > after.At
            && (nextReset.Value - reset.Value) >= minSpan;
        if (isScheduledReset)
        {
            var prePeak = oldUsed;
            var lastOldAt = before.At;
            if (intermediateSamples is not null)
            {
                foreach (var mid in intermediateSamples.OrderBy(s => s.At))
                {
                    if (mid.At <= before.At || mid.At >= after.At) continue;
                    var mw = mid.Window(minutes, pool);
                    if (mw.Number("usedPercent") is not { } midUsed || midUsed is < 0 or > 100) continue;
                    var midReset = mw.Date("resetsAt");
                    if (midReset is { Year: >= 2000 } mr
                        && (mr - reset!.Value).Duration() <= TimeSpan.FromSeconds(5)
                        && mid.At <= reset.Value)
                    {
                        if (midUsed > prePeak) prePeak = midUsed;
                        if (mid.At > lastOldAt) lastOldAt = mid.At;
                    }
                }
            }
            var blindGap = reset!.Value - lastOldAt;
            if (blindGap <= TimeSpan.FromSeconds(120))
            {
                // Preserve the measured parts. A blind gap at reset excludes the sum from estimates.
                var span = new BenchmarkRollover(reset.Value, lastOldAt, Math.Round(prePeak - oldUsed, 4), Math.Round(newUsed, 4));
                var totalDrop = Math.Round(span.PreviousDrop + span.NewDrop, 4);
                return new BenchmarkReading(concurrentLocal ? "shared" : "partial", totalDrop, before.At, after.At, nextReset)
                    { Rollover = span };
            }
            return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
        }

        // 3. Standard single-window reading
        if (reset is null || nextReset is null)
            return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
        if (reset.Value <= after.At || (nextReset.Value - reset.Value).Duration() > TimeSpan.FromSeconds(5))
            return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
        if (newUsed < oldUsed)
        {
            // Antigravity backend replicas can oscillate slightly (~0.2-0.3 pp) within the exact same window.
            if (before.Provider == ProviderKind.Antigravity && (oldUsed - newUsed) <= 0.35)
                return new BenchmarkReading(concurrentLocal ? "shared" : "partial", 0, before.At, after.At, reset);
            return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
        }

        return new BenchmarkReading(status, Math.Round(newUsed - oldUsed, 4), before.At, after.At, reset)
            .WithUsage(oldUsed, newUsed);
    }

    internal static (BenchmarkEvaluation Evaluation, bool Passed) ReadHarborResult(JsonElement result, string task)
    {
        var bmCfg = AppConfig.Current.Benchmarks;
        var name = result.Text("task_name");
        if (name != task && name != $"terminal-bench/{task}")
            throw new InvalidDataException("La tarea del archivo no coincide con la seleccionada.");
        if (result.Get("exception_info").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ||
            result.Get("reward_valid").ValueKind == JsonValueKind.False)
            throw new InvalidDataException("El archivo reporta un error de ejecución o una evaluación inválida.");
        var taskRef = result.Get("task_id").Text("ref");
        var commit = result.Get("task_id").Text("git_commit_id");
        var refValid = taskRef is null
            || bmCfg.HarborAllowedRefs.Contains(taskRef, StringComparer.OrdinalIgnoreCase)
            || taskRef.StartsWith("sha256:", StringComparison.Ordinal);
        if (!refValid || (commit is not null && !string.Equals(commit, bmCfg.HarborTerminalBenchCommit, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"El archivo identifica una versión distinta a Terminal-Bench {bmCfg.HarborTerminalBenchVersion}.");
        var reward = result.Get("verifier_result").Get("rewards").Number("reward");
        if (reward is not (0 or 1))
            throw new InvalidDataException("El archivo no contiene el veredicto binario del verificador.");
        return (new BenchmarkEvaluation("Harbor importado", null, null, taskRef ?? commit, result.Text("task_checksum")), reward == 1);
    }

    internal static BenchmarkRun? ReadHarborAttempt(BenchmarkRun pending, string harborTask, string? taskRef)
    {
        if (ReadSuiteGrade(pending.RunId!, harborTask) is not { } grade) return null;
        var usage = grade.Usage;
        var attempt = pending.Attempt with
        {
            DurationMs = grade.DurationMs ?? pending.Attempt.DurationMs,
            Calls = usage?.Calls ?? pending.Attempt.Calls,
            TokensTotal = usage?.TokensTotal,
            CachedTokens = usage?.CachedTokens,
            CacheHitPct = usage?.CacheHitPct,
            CliVersion = usage?.CliVersion ?? pending.Attempt.CliVersion,
            ExecutionMode = usage?.ExecutionMode ?? pending.Attempt.ExecutionMode,
            SkillsActivated = usage?.SkillsActivated,
            BillingTokens = usage?.BillingTokens,
        };
        var method = attempt.Provider == nameof(ProviderKind.Codex) ? "Terminal-Bench · Docker" : "Terminal-Bench · entrega";
        return pending with
        {
            Attempt = attempt,
            Protocol = pending.Protocol is { } protocol ? protocol with
            {
                AuditClean = BenchmarkRun.IsTaskDigest(taskRef) && usage is not null
                    && (protocol.SkillsDigest is not null || usage.SkillsActivated is not { Length: > 0 }),
            } : null,
            Passed = grade.Passed,
            Evaluation = grade.Evaluation with { Method = method, TaskRef = taskRef ?? grade.Evaluation.TaskRef },
            RunStatus = null,
            Owner = null,
            Runner = null,
        };
    }

    internal static BenchmarkRun? ReadSavedAttempt(BenchmarkRun pending)
    {
        if (BenchmarkStore.AttemptFile(pending.RunId, ".json") is not { } path) return null;
        try
        {
            var completed = BenchmarkStore.ReadNativeResult(pending, path);
            if (completed is null && pending.Owner is null)
            {
                foreach (var pattern in new[] { "quotalab-benchmark-*", "aiusage-benchmark-*", "aiusage-versus-*" })
                {
                    foreach (var dir in Directory.EnumerateDirectories(Path.GetTempPath(), pattern))
                    {
                        completed = BenchmarkStore.ReadNativeResult(pending, Path.Combine(dir, $"result-{pending.RunId}.json"));
                        if (completed is not null) break;
                    }
                    if (completed is not null) break;
                }
            }
            var template = BenchmarkCatalog.Tasks.FirstOrDefault(task => task.Id == pending.Task);
            if (completed is null && template is { UsesDocker: true, HarborTask: { } harborTask })
                completed = ReadHarborAttempt(pending, harborTask, null);
            if (completed is null) return null;

            var attempt = completed.Attempt;
            var bmCfg = AppConfig.Current.Benchmarks;
            var timeout = template?.UsesDocker == true ? bmCfg.HarborAttemptTimeout : bmCfg.NativeAttemptTimeout;
            var ended = attempt.Sent.AddMilliseconds(Math.Clamp(attempt.DurationMs, 0, timeout.TotalMilliseconds));
            return completed with { Attempt = attempt with { Ended = ended } };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static void FinishInterruptedAttempt(BenchmarkRun pending, string status)
    {
        // Only the live execution path observes the close. Startup recovery uses ReadSavedAttempt alone.
        var closed = DateTimeOffset.UtcNow;
        var attempt = pending.Attempt;
        BenchmarkStore.Store(ReadSavedAttempt(pending)
            ?? pending with
            {
                RunStatus = status, Owner = null, Runner = null,
                Attempt = closed > attempt.Sent ? attempt with { Ended = closed } : attempt
            });
    }

    internal static BenchmarkReading CombineReadings(BenchmarkReading[] readings, bool planChanged)
    {
        if (readings.Length == 1) return readings[0];
        if (readings.All(reading => reading.Status == "unavailable"))
            return BenchmarkReading.Unavailable;
        var ordered = readings.OrderBy(reading => reading.Before).ToArray();
        var complete = ordered.All(reading => reading.ObservedDrop.HasValue && reading.Reset.HasValue);
        if (!complete || planChanged || ordered.Zip(ordered.Skip(1)).Any(pair => pair.First.After > pair.Second.Before))
            return new BenchmarkReading("partial", null, null, null, null);
        if (ordered.Select(reading => reading.Reset).Distinct().Count() > 1)
            return new BenchmarkReading("split", null, null, null, null);
        var total = Math.Round(ordered.Sum(reading => reading.Drop!.Value), 6);
        if (total > 100) return BenchmarkReading.Unavailable;
        return new BenchmarkReading("observed", total,
            ordered[0].Before, ordered[^1].After, ordered[0].Reset)
        {
            ActivatedFromIdle = ordered[0].ActivatedFromIdle,
        };
    }

    internal static BenchmarkCandidate? BuildCapturedCandidate(
        JsonElement[] turns,
        string scope,
        ProviderKind provider,
        string? preferredPool)
    {
        var pool = preferredPool;
        if (provider == ProviderKind.Antigravity)
        {
            if (pool is null)
            {
                var groups = turns.SelectMany(InteractionAnalyticsService.ChatTurnPools).Distinct().Take(2).ToArray();
                if (groups.Length != 1) return null;
                pool = groups[0];
            }
            if (pool is not ("gemini" or "claude_gpt")) return null;
            // A turn can contain calls from both groups. Scope it before checking completion or summing usage.
            turns = turns.Select(turn => InteractionAnalyticsService.TurnForPool(turn, pool))
                .Where(turn => turn.ValueKind == JsonValueKind.Object).ToArray();
        }
        if (turns.Length == 0 || !turns.Any(turn => turn.Text("kind") == "question") ||
            turns.Any(turn => turn.Date("endedAt") is null ||
                (turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("firstRequestAt")) is null))
            return null;

        var sent = turns.Min(turn => (turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("firstRequestAt"))!.Value);
        var ended = turns.Max(turn => turn.Date("endedAt")!.Value);
        var impacts = turns.SelectMany(turn => turn.Rows("quota")).ToArray();
        pool ??= provider.DefaultPool();
        var plans = impacts.Where(impact => InteractionAnalyticsService.MatchesPool(impact, pool))
            .Select(impact => impact.Text("plan")).Where(plan => plan is not null).Distinct().ToArray();
        var models = turns.Select(turn =>
        {
            var actor = turn.Rows("activity").FirstOrDefault(value => value.Text("kind") == "main");
            var served = InteractionAnalyticsService.JoinLabels(actor, "models");
            return served == "—" ? InteractionAnalyticsService.JoinLabels(turn, "configuredModels") : served;
        }).Distinct().ToArray();
        var efforts = turns.Select(turn => InteractionAnalyticsService.JoinLabels(turn, "reasoningEfforts")).Distinct().ToArray();

        BenchmarkReading[] ReadWindow(int minutes) => turns.Select(turn => BenchmarkReading.From(
            InteractionAnalyticsService.TurnImpact(turn, minutes, pool),
            (turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("firstRequestAt"))!.Value,
            turn.Date("endedAt")!.Value,
            scope == "Prompt" && (turn.Count("messageCount") ?? 0) > 1)).ToArray();

        var shortReadings = ReadWindow(300);
        var weekReadings = ReadWindow(10080);

        long totalTok = turns.Sum(t => t.Count("tokensObserved") ?? 0);
        long cachedTok = 0, inputPool = 0;
        foreach (var turn in turns)
        {
            var parts = TokenComposition.Read(turn);
            cachedTok += parts.CacheRead;
            inputPool += parts.Context;
        }
        double? cachePct = inputPool > 0 ? Math.Round(100.0 * cachedTok / inputPool, 1) : null;

        return new BenchmarkCandidate(
            sent, ended, provider.ToString(), plans.Length == 1 ? plans[0] : null,
            pool,
            models.Length == 1 ? models[0] : $"Mixto ({string.Join(", ", models)})",
            efforts.Length == 1 ? EffortLabel(efforts[0]) : $"Mixto ({string.Join(", ", efforts)})",
            (long)Math.Max(0, (ended - sent).TotalMilliseconds),
            turns.Sum(turn => turn.Count("observedRequests") ?? 0),
            CombineReadings(shortReadings, plans.Length > 1),
            CombineReadings(weekReadings, plans.Length > 1),
            scope, shortReadings, weekReadings,
            TokensTotal: totalTok > 0 ? totalTok : null,
            CachedTokens: inputPool > 0 ? cachedTok : null,
            CacheHitPct: cachePct);
    }

    internal static BenchmarkRun[] FilterRuns(IReadOnlyList<BenchmarkRun> all, string? taskFilter, int skillFilterIndex)
    {
        IEnumerable<BenchmarkRun> query = all;
        if (!string.IsNullOrWhiteSpace(taskFilter) && taskFilter != "Todas las tareas")
            query = query.Where(r => r.Task == taskFilter);
        if (skillFilterIndex == 1) query = query.Where(r => !r.Attempt.HasSkills);
        else if (skillFilterIndex == 2) query = query.Where(r => r.Attempt.HasSkills);
        return query.ToArray();
    }

    private static SuiteGrade? ReadSuiteGrade(string runId, string task)
    {
        var job = Path.Combine(BenchmarkStore.BenchmarkJobs, runId);
        if (!Directory.Exists(job)) return null;
        var trials = Path.Combine(job, "trials");
        foreach (var directory in Directory.EnumerateDirectories(Directory.Exists(trials) ? trials : job))
        {
            var path = Path.Combine(directory, "result.json");
            if (!File.Exists(path)) continue;
            try
            {
                using var file = File.OpenRead(path);
                if (file.Length > 4 * 1024 * 1024) continue;
                using var doc = JsonDocument.Parse(file);
                var (evaluation, passed) = ReadHarborResult(doc.RootElement, task);
                var (ctrfPassed, ctrfTotal, passedTests, failedTests) = BenchmarkStore.ReadHarborCtrfSummary(directory);
                if (ctrfTotal is > 0)
                {
                    evaluation = evaluation with
                    {
                        Completed = ctrfPassed ?? evaluation.Completed,
                        Total = ctrfTotal ?? evaluation.Total,
                        Detail = $"{ctrfPassed}/{ctrfTotal} tests del informe del verificador",
                        PassedTests = passedTests,
                        FailedTests = failedTests,
                    };
                }
                var execution = doc.RootElement.Get("agent_execution");
                var start = execution.Date("started_at");
                var end = execution.Date("finished_at");
                var duration = start.HasValue && end.HasValue && end >= start
                    ? (long?)(end.Value - start.Value).TotalMilliseconds : null;
                var usage = BenchmarkStore.ReadSuiteUsage(directory);
                return new SuiteGrade(evaluation, passed, duration, usage);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or IOException)
            {
                continue;
            }
        }
        return null;
    }
}

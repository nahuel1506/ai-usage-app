using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Execution;

// One prepared task can serve multiple providers and rounds. The attempt selects its own agent and skills.
internal sealed record BenchmarkAttemptContext(
    ProviderKind Provider,
    string Pool,
    string ModelLabel,
    string EffortRaw,
    string EffortLabel,
    string VariantId,
    string ScopeLabel,
    TaskTemplate Template,
    BenchmarkPrereqs Prereqs,
    string CacheNonce,
    string StepTag,
    string StagedRoot,
    string BatchId,
    string LogPrefix,
    BenchmarkTrial Trial,
    int AgentTimeoutSeconds,
    CustomBenchmarkSpec? CustomSpec = null,
    StagedSkillBundle? Skills = null,
    string? PauseFlagPath = null,
    BenchmarkForecastBasis? ForecastBasis = null)
{
    internal BenchmarkAgentCli Agent => Prereqs.Agents[Provider];
    internal HarborStage Harbor => Prereqs.Harbor ?? throw new InvalidOperationException("Falta preparar la tarea de Harbor.");
    internal string SkillsLabel => Skills?.SkillsLabel ?? "Sin skills";
    private int NativeTimeout => AgentTimeoutSeconds >= 0 ? AgentTimeoutSeconds : AppConfig.Current.Benchmarks.NativeAgentTimeoutSeconds;

    internal BenchmarkProtocol? CreateProtocol()
    {
        if (CustomSpec is not null || Template.IsCustom) return null;
        var config = AppConfig.Current.Benchmarks;
        if (Template.UsesDocker && Prereqs.Harbor is { } harbor && BenchmarkRun.IsTaskDigest(harbor.TaskRef))
        {
            var outer = (int)config.HarborAttemptTimeout.TotalSeconds;
            int agent;
            try
            {
                using var limits = JsonDocument.Parse(File.ReadAllText(Path.Combine(StagedRoot, "agent-limits.json")));
                var key = Provider == ProviderKind.Codex ? "agent" : "one_shot";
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
                config.HarborTerminalBenchCommit, harbor.TaskRef, outer.ToString(CultureInfo.InvariantCulture)),
                VariantId, agent > 0 ? Math.Min(agent, outer) : outer, Skills?.FullDigest, false);
        }
        if (Template.NativeTask is null) return null;
        var timeout = NativeTimeout;
        if (Template.IsHard51)
            return new(BenchmarkProtocol.Fingerprint("hard51-local-v1"), VariantId,
                timeout is <= 0 or > 3000 ? 3000 : timeout, Skills?.FullDigest, false);
        var segment = timeout <= 0 ? 0 : Math.Max(30, timeout);
        if (Provider == ProviderKind.Antigravity)
        {
            // runner.py enforces the segment budget; drivers_antigravity.py also sets --print-timeout.
            var print = Math.Max(60, segment - 30);
            var effective = segment == 0 ? print : Math.Min(segment, print);
            return new(BenchmarkProtocol.Fingerprint("native-runner-v1", "agy-print-v1",
                segment.ToString(CultureInfo.InvariantCulture)), VariantId, effective, Skills?.FullDigest, false);
        }
        return new(BenchmarkProtocol.Fingerprint("native-runner-v1"), VariantId, segment, Skills?.FullDigest, false);
    }

    internal BenchmarkCommand PrepareNative(BenchmarkRun pending, string resultPath, string logPath)
    {
        var script = Collector.FindScript("native_benchmark_runner.py");
        var python = Prereqs.PythonBinary ?? throw new InvalidOperationException("Falta preparar Python para el ejecutor.");
        var agent = Agent;
        var binary = agent.Binary ?? throw new InvalidOperationException("Falta preparar el ejecutable del agente.");
        var runId = pending.RunId!;
        var tag = Provider.Tag();
        var artifacts = BenchmarkStore.BuildGroupedArtifactsDir(pending.Task, BatchId, runId, tag, ModelLabel,
            EffortRaw, Skills is not null, Trial, pending.Attempt.Sent);
        var timeout = NativeTimeout;
        var args = new List<string>
        {
            "-B", script,
            "--provider", tag,
            "--binary", binary,
            "--model", VariantId,
            "--effort", EffortRaw,
            "--nonce", CacheNonce,
            "--timeout", timeout.ToString(CultureInfo.InvariantCulture),
            "--artifacts-dir", artifacts,
            "--result-out", resultPath,
            "--log-out", logPath,
        };
        void Optional(string flag, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) args.AddRange([flag, value]);
        }

        if (Provider == ProviderKind.Codex) Optional("--auth-json", agent.AuthPath);
        Optional("--skills-bundle", Skills?.BundleDir);
        Optional("--pause-flag", PauseFlagPath);
        Optional("--python-bin", python);
        Optional("--node-bin", Prereqs.NodeBinary);
        Optional("--cli-version", agent.Version);
        if (Provider == ProviderKind.Codex) Optional("--codex-host-skills-cache", agent.HostSkillsCache);

        if (Template.NativeTask is { } nativeKey)
        {
            args.AddRange(["--task", nativeKey]);
            if (Template.IsHard51) args.AddRange(["--hard51-dir", StagedRoot]);
        }
        else if (CustomSpec is { } custom)
        {
            var promptFile = Path.Combine(StagedRoot, $"prompt-{runId}.txt");
            File.WriteAllText(promptFile, custom.Prompt, Encoding.UTF8);
            args.AddRange(["--custom-prompt-file", promptFile, "--eval-mode", custom.EvalMode]);
            Optional("--eval-dir", custom.EvalDir);
            Optional("--eval-cmd", custom.EvalCmd);
        }

        TimeSpan? outer = null;
        if (Template.IsHard51) outer = TimeSpan.FromMinutes(80);
        else if (timeout != 0 && string.IsNullOrWhiteSpace(PauseFlagPath))
            outer = TimeSpan.FromSeconds(Math.Max(AppConfig.Current.Benchmarks.NativeAttemptTimeoutSeconds, timeout + 360));
        return new(python, [.. args], outer, Path.GetDirectoryName(script));
    }

    internal BenchmarkCommand HarborCommand(string runId, string isolationScript)
    {
        var config = AppConfig.Current.Benchmarks;
        var harbor = Harbor;
        var compose = Provider == ProviderKind.Codex ? "sandbox-compose.json" : "offline-compose.json";
        var args = new List<string>
        {
            "--from", config.HarborPackage, "harbor", "run", "--path", harbor.TaskDirectory,
            "--env", "docker", "--job-name", runId,
            "--extra-docker-compose", Path.Combine(StagedRoot, compose),
            "--jobs-dir", BenchmarkStore.BenchmarkJobs, "--n-attempts", "1", "--n-concurrent", "1", "--max-retries", "0",
        };
        switch (Provider)
        {
            case ProviderKind.Codex:
                args.AddRange([
                    "--agent", "benchmark_isolation:IsolatedCodex", "--model", "openai/" + VariantId,
                    "--ak", "config=" + CodexHarborConfig(EffortRaw),
                    "--ak", "web_search=disabled",
                    "--ae", "CODEX_AUTH_JSON_PATH=" + Agent.AuthPath,
                ]);
                break;
            case ProviderKind.Antigravity:
                args.AddRange([
                    "--agent", "benchmark_antigravity:IsolatedAntigravity", "--model", VariantId,
                    "--skip-model-parsing-and-provider-mapping",
                    "--ak", "benchmark_task=" + Template.HarborTask,
                    "--ak", "agy_binary=" + Agent.Binary,
                    "--ak", "cache_nonce=" + CacheNonce,
                ]);
                break;
            default:
                throw new InvalidOperationException($"Harbor no admite {Provider.DisplayName()}.");
        }
        if (Skills is not null) args.AddRange(["--ak", "skills_bundle=" + Skills.BundleDir]);
        return new(harbor.Uvx, [.. args], config.HarborAttemptTimeout, Path.GetDirectoryName(isolationScript));
    }

    private static string CodexHarborConfig(string effort)
    {
        var config = new Dictionary<string, object>
        {
            ["approval_policy"] = "never",
            ["sandbox_workspace_write"] = new { network_access = false },
            ["web_search"] = "disabled",
            ["features"] = new
            {
                apps = false, in_app_browser = false, plugins = false,
                multi_agent = false, multi_agent_v2 = false, memories = false,
            },
        };
        var selected = NormalizeEffortKey(effort);
        if (selected != "unspecified") config["model_reasoning_effort"] = selected;
        return JsonSerializer.Serialize(config);
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Execution;

internal sealed record BenchmarkRunHooks(
    Action<string, string?> OnLog,
    Action<string> OnPhase,
    Action OnAttemptStarted,
    Action<ProviderKind, QuotaSample> OnFreshQuota,
    Func<ProviderKind, string, DateTimeOffset, DateTimeOffset, bool> HasConcurrentActivity,
    Func<ProviderKind, Collector> GetCollector,
    Func<ProviderKind, DateTimeOffset, DateTimeOffset, IReadOnlyList<QuotaSample>>? GetWindowSamples = null)
{
    internal ParallelQuotaSession? ParallelQuota { get; init; }
}

internal static class BenchmarkExecutionService
{
    private sealed record SuiteGrade(
        BenchmarkEvaluation Evaluation,
        bool Passed,
        long? DurationMs,
        BenchmarkUsageTelemetry? Usage);

    internal static async Task<IReadOnlyDictionary<string, string>> ReadTaskDigestsAsync(string python, CancellationToken token)
    {
        var script = Collector.FindScript("native_benchmark_runner.py");
        var command = new BenchmarkCommand(python, ["-B", script, "--task-digests"],
            TimeSpan.FromSeconds(AppConfig.Current.Benchmarks.CliVersionTimeoutSeconds), Path.GetDirectoryName(script));
        var result = await command.CaptureAsync(token).ConfigureAwait(false);
        if (result.ExitCode != 0) throw new InvalidOperationException("No se pudo comprobar la versión de las tareas.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(result.Output) ?? [];
    }

    internal static async Task<BenchmarkRun> ExecuteSingleAttemptAsync(
        BenchmarkAttemptContext ctx,
        BenchmarkRunHooks hooks,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var taskId = ctx.CustomSpec?.TaskId ?? ctx.Template.Id;
        var runId = "quotalab-" + Guid.NewGuid().ToString("N");

        hooks.OnPhase($"{ctx.StepTag} · midiendo cuota inicial…");
        var before = await ReadQuotaAsync(ctx.Provider, hooks.GetCollector).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (before is null && ctx.Provider != ProviderKind.ClaudeCode)
            throw new InvalidOperationException($"{ctx.Provider.DisplayName()} no devolvió la cuota de tu sesión. Revisá el inicio de sesión.");

        using var participant = hooks.ParallelQuota?.Enter(ctx.Provider, ctx.Pool, before);
        var start = DateTimeOffset.UtcNow;
        var execMode = ctx.Template.UsesDocker && ctx.Provider == ProviderKind.Antigravity ? "One-shot" : "Agéntico";
        var detectedPlan = BenchmarkCandidate.ObservedPlan(before, ctx.Provider, ctx.Pool);
        var initial = new BenchmarkCandidate(
            start, start, ctx.Provider.ToString(), detectedPlan, ctx.Pool,
            ctx.ModelLabel, ctx.EffortLabel, 0, null,
            BenchmarkReading.Unavailable, BenchmarkReading.Unavailable, ctx.ScopeLabel,
            SkillsLabel: ctx.SkillsLabel, SkillsHash: ctx.Skills?.SkillsHash,
            CliVersion: ctx.Agent.Version, CacheNonce: ctx.CacheNonce, ExecutionMode: execMode);
        using var owner = Process.GetCurrentProcess();
        var account = BenchmarkRun.LocalKey(before?.AccountScope);
        var pending = new BenchmarkRun(taskId, null, initial, null, runId, BenchmarkRun.Running, ctx.BatchId,
            BenchmarkProcess.Identify(owner), Trial: ctx.Trial,
            Origin: BenchmarkRun.Suite, AccountKey: account,
            Forecast: ctx.ForecastBasis?.Issue(taskId, initial, account),
            Protocol: ctx.CreateProtocol());
        BenchmarkStore.Store(pending);
        try
        {
            return await RunStoredAttemptAsync(ctx, pending, before, hooks, participant, token).ConfigureAwait(false);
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

    private static async Task<BenchmarkRun> RunStoredAttemptAsync(
        BenchmarkAttemptContext ctx,
        BenchmarkRun pending,
        QuotaSample? before,
        BenchmarkRunHooks hooks,
        ParallelQuotaSession.Participant? participant,
        CancellationToken token)
    {
        var config = AppConfig.Current.Benchmarks;
        var runId = pending.RunId!;
        var start = pending.Attempt.Sent;
        var logPath = BenchmarkStore.AttemptFile(runId, ".txt")!;
        var harbor = ctx.Template.UsesDocker ? ctx.Harbor : null;
        var resultPath = harbor is null ? BenchmarkStore.AttemptFile(runId, ".json")! : null;

        hooks.OnAttemptStarted();
        hooks.OnLog($"--- {ctx.StepTag} ({runId}) · {ctx.SkillsLabel} ---", ctx.LogPrefix);
        hooks.OnPhase($"{ctx.StepTag} · ejecutando en harness real…");

        BenchmarkCommand command;
        if (harbor is not null)
        {
            var script = Collector.FindScript("benchmark_isolation.py");
            var nonce = new BenchmarkCommand(harbor.Uvx,
                ["--from", config.HarborPackage, "python", "-B", script, "--nonce", harbor.TaskDirectory, ctx.CacheNonce],
                TimeSpan.FromSeconds(30));
            if ((await nonce.CaptureAsync(token).ConfigureAwait(false)).ExitCode != 0)
                throw new InvalidOperationException("No se pudo aplicar el nonce anti-caché a la consigna.");
            command = ctx.HarborCommand(runId, script);
        }
        else
        {
            command = ctx.PrepareNative(pending, resultPath!, logPath);
        }

        void TrackRunner(Process process)
        {
            if (BenchmarkProcess.Identify(process) is { } identity)
                BenchmarkStore.Store(pending with { Runner = identity });
        }

        // HARD-51 verifies the patch offline. Close the usage interval at delivery, not at the verdict.
        DateTimeOffset? delivered = null;
        Task<(BenchmarkReading Short, BenchmarkReading Week)>? finalProbe = null;
        async Task<(BenchmarkReading Short, BenchmarkReading Week)> Probe(DateTimeOffset at)
        {
            var after = before is null ? null
                : await ReadAfterQuotaWithRetryAsync(ctx.Provider, before, ctx.Pool, (long)(at - start).TotalMilliseconds,
                    harbor is null ? config.QuotaSettleNativeSeconds : config.QuotaSettleHarborSeconds, hooks, token)
                    .ConfigureAwait(false);
            return participant?.Finish(after, hooks, start, at) ?? MeasureQuota(before, after, ctx.Pool, hooks, start, at);
        }

        void OnLine(string line)
        {
            if (ctx.Template.IsHard51 && line == "[HARD51_PATCH_READY]" && delivered is null)
            {
                delivered = DateTimeOffset.UtcNow;
                finalProbe = Probe(delivered.Value);
                hooks.OnPhase($"{ctx.StepTag} · verificando el parche y midiendo cuota…");
                return;
            }
            hooks.OnLog(line, ctx.LogPrefix);
        }

        int exitCode;
        try
        {
            exitCode = await command.StreamAsync(token, OnLine, TrackRunner, harbor is null ? null : logPath).ConfigureAwait(false);
        }
        catch
        {
            // A canceled verifier may still have a quota probe in flight. Drain it before releasing the slot.
            if (finalProbe != null) await ((Task)finalProbe).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
        finally
        {
            if (ctx.Template.IsHard51) await DockerCleanup.FinishHard51Async(ctx.StagedRoot).ConfigureAwait(false);
        }
        var ended = delivered ?? DateTimeOffset.UtcNow;
        if (finalProbe is null) hooks.OnPhase($"{ctx.StepTag} · midiendo cuota final…");
        var (shortReading, weekReading) = await (finalProbe ?? Probe(ended)).ConfigureAwait(false);
        var measured = pending with
        {
            Attempt = pending.Attempt with
            {
                Ended = ended,
                DurationMs = (long)Math.Max(0, (ended - start).TotalMilliseconds),
                Short = shortReading,
                Week = weekReading,
            },
            Owner = null, Runner = null,
        };

        BenchmarkRun finalRun;
        if (harbor is not null)
        {
            finalRun = ReadHarborAttempt(measured, ctx.Template.HarborTask!, harbor.TaskRef)
                ?? measured with { RunStatus = exitCode == 0 ? "Evaluación no disponible" : $"Error de Harbor ({exitCode})" };
        }
        else
        {
            finalRun = BenchmarkStore.ReadNativeResult(measured, resultPath!, exitCode)
                ?? measured with { RunStatus = $"Error de ejecución ({exitCode})" };
        }
        BenchmarkStore.Store(finalRun);
        if (resultPath is not null) BenchmarkStore.WriteGroupedArtifactsMetadata(finalRun, resultPath);
        return finalRun;
    }

    internal static (BenchmarkReading Short, BenchmarkReading Week) MeasureQuota(
        QuotaSample? before, QuotaSample? after, string pool, BenchmarkRunHooks hooks,
        DateTimeOffset? sent = null, DateTimeOffset? ended = null)
    {
        if (before is null || after is null) return (BenchmarkReading.Unavailable, BenchmarkReading.Unavailable);
        var concurrent = hooks.HasConcurrentActivity(before.Provider, pool, before.At, after.At);
        var samples = hooks.GetWindowSamples?.Invoke(before.Provider, before.At, after.At);
        return BenchmarkQuota.Measure(before, after, pool, concurrent, samples, sent, ended);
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
            // A native run may have no deadline. Bound recovered durations by
            // elapsed wall time, independently of the current runner settings.
            var elapsed = Math.Max(0, (DateTimeOffset.UtcNow - attempt.Sent).TotalMilliseconds);
            if (template?.UsesDocker == true)
                elapsed = Math.Min(elapsed, AppConfig.Current.Benchmarks.HarborAttemptTimeout.TotalMilliseconds);
            var ended = attempt.Sent.AddMilliseconds(Math.Clamp(attempt.DurationMs, 0, elapsed));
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
            BenchmarkReading.Combine(shortReadings, plans.Length > 1),
            BenchmarkReading.Combine(weekReadings, plans.Length > 1),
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

using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab;

/// <summary>
/// Persisted benchmark suite orchestration, quota-aware auto-wait, hooks, and cancellation.
/// </summary>
public partial class MainWindow
{
    private BenchmarkRunHooks CreateBenchmarkHooks() => new(
        OnLog: AppendBenchmarkLog,
        OnPhase: SetBenchmarkLivePhase,
        OnAttemptStarted: () => Dispatcher.InvokeAsync(() =>
        {
            if (activePage == "benchmarks") RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
        }),
        OnFreshQuota: ApplyFreshQuotaAfterBenchmark,
        HasConcurrentActivity: HasConcurrentLocalActivity,
        GetCollector: GetOrCreateCollector,
        GetWindowSamples: GetProviderWindowSamples);

    private IReadOnlyList<QuotaSample> GetProviderWindowSamples(ProviderKind provider, DateTimeOffset from, DateTimeOffset to) =>
        Dispatcher.Invoke(() =>
            providers.TryGetValue(provider, out var state)
                ? state.Samples.Where(s => s.At >= from && s.At <= to).ToArray()
                : []);

    private Collector GetOrCreateCollector(ProviderKind provider) =>
        providers[provider].Collector ?? new Collector(provider);

    private void ApplyFreshQuotaAfterBenchmark(ProviderKind provider, QuotaSample sample)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!providers.TryGetValue(provider, out var state)) return;
            UpdateProviderLiveBadges(state, sample);
            RenderOverviewProvider(state, sample);
            ProcessQuotaAlertsAndTray(sample);
            if (state.Recording && state.Active is { } proc && !state.Stopping && !state.ManualRefreshPending)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await proc.StandardInput.WriteLineAsync("sample");
                        await proc.StandardInput.FlushAsync();
                    }
                    catch { }
                });
            }
        });
    }

    private async Task WaitForQuotaIfNeededAsync(
        ProviderKind provider,
        string pool,
        int thresholdPct,
        string stepTag,
        string logPrefix,
        CancellationToken token)
    {
        var sample = await BenchmarkExecutionService.ReadQuotaAsync(provider, GetOrCreateCollector).ConfigureAwait(false)
            ?? providers[provider].LatestSample;
        if (sample is null) return;
        var left5h = sample.Left(300, pool);
        var resetAt = sample.Window(300, pool).Date("resetsAt");
        if (!left5h.HasValue || left5h.Value >= thresholdPct) return;
        if (!resetAt.HasValue) return;

        var waitDuration = resetAt.Value - DateTimeOffset.UtcNow;
        if (waitDuration <= TimeSpan.Zero || waitDuration > TimeSpan.FromHours(6)) return;

        var resumeAt = resetAt.Value.AddSeconds(15);
        AppendBenchmarkLog(
            $"[CUOTA] {provider.DisplayName()} en {Percent(left5h)} (< {thresholdPct} %). Pausando cola hasta reinicio ({LocalTime(resumeAt)})…",
            logPrefix);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        resumeQuotaWaitTcs = tcs;
        await Dispatcher.InvokeAsync(() => RunUi.BenchmarkResumeWaitButton.Visibility = Visibility.Visible);
        try
        {
            while (!stopBenchmarkSuite && !token.IsCancellationRequested && !tcs.Task.IsCompleted)
            {
                var remaining = resumeAt - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero) break;
                var countdown = remaining.TotalHours >= 1
                    ? $"{(int)remaining.TotalHours} h {remaining.Minutes} m"
                    : $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))} m";
                SetBenchmarkLivePhase($"[CUOTA] Pausado ({provider.DisplayName()} {Percent(left5h)} < {thresholdPct}%) · reinicia en {countdown} ({stepTag})");
                var delay = Task.Delay(TimeSpan.FromSeconds(Math.Min(15, Math.Max(1, remaining.TotalSeconds))), token);
                await Task.WhenAny(delay, tcs.Task).ConfigureAwait(false);
            }
        }
        finally
        {
            resumeQuotaWaitTcs = null;
            await Dispatcher.InvokeAsync(() => RunUi.BenchmarkResumeWaitButton.Visibility = Visibility.Collapsed);
        }

        if (!stopBenchmarkSuite && !token.IsCancellationRequested)
            AppendBenchmarkLog("[CUOTA] Espera finalizada. Reanudando cola de benchmarks…", logPrefix);
    }

    private async void RunBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        var tasksToRun = SelectedExecutionTasks();
        if (!RunUi.BenchmarkRunButton.IsEnabled || tasksToRun.Length == 0) return;

        CustomBenchmarkSpec? customSpec = null;
        if (tasksToRun.Length == 1 && tasksToRun[0].IsCustom)
        {
            try { customSpec = ReadCustomBenchmarkSpec(); }
            catch (InvalidOperationException error)
            {
                RunUi.BenchmarkLiveProgressPanel.Visibility = Visibility.Visible;
                RunUi.BenchmarkRunStatus.Text = error.Message;
                return;
            }
        }

        SaveBenchmarkPreferences();
        var slots = ConfiguredVersusSlots();
        var anyUsesSkills = slots.Any(s => s.SkillMode != SkillMode.Without);
        var selectedSkills = anyUsesSkills ? GetSelectedBenchmarkSkills() : [];
        var rounds = SelectedRounds();
        var nativeTimeoutSeconds = SelectedNativeTimeoutSeconds();
        var quotaPauseEnabled = RunUi.BenchmarkQuotaPauseCheck?.IsChecked == true;
        var quotaPauseThreshold = SelectedQuotaPauseThresholdPct();
        var schedule = VersusEngine.BuildSchedule(slots, rounds);
        var parallel = tasksToRun.All(t => !t.UsesDocker) && RunUi.VersusParallelCheck.IsChecked == true;

        var queueId = "q-" + Guid.NewGuid().ToString("N");
        var queueItems = new List<PersistedQueueItem>(schedule.Length * tasksToRun.Length);
        foreach (var template in tasksToRun)
        {
            var batchId = "bm-" + Guid.NewGuid().ToString("N");
            for (var idx = 0; idx < schedule.Length; idx++)
            {
                var trial = schedule[idx];
                queueItems.Add(new PersistedQueueItem(
                    ItemId: $"{template.Id}|{idx}|{Guid.NewGuid():N}",
                    TaskId: template.Id,
                    BatchId: batchId,
                    Slot: trial.Slot,
                    Round: trial.Round,
                    Provider: trial.Option.Provider.ToString(),
                    QuotaPool: trial.Option.QuotaPool,
                    Model: trial.Option.Model,
                    EffortRaw: trial.Option.EffortRaw,
                    EffortLabel: trial.Option.EffortLabel,
                    VariantId: trial.Option.VariantId!,
                    WithSkills: trial.WithSkills,
                    SlotComparesSkills: slots[trial.Slot].SkillMode == SkillMode.Compare,
                    Status: "pending"));
            }
        }

        var persistedQueue = new PersistedBenchmarkQueue(
            QueueId: queueId,
            CreatedAt: DateTimeOffset.UtcNow,
            Rounds: rounds,
            NativeTimeoutSeconds: nativeTimeoutSeconds,
            QuotaPauseEnabled: quotaPauseEnabled,
            QuotaPauseThresholdPct: quotaPauseThreshold,
            Parallel: parallel,
            SelectedSkillPaths: selectedSkills.Select(s => s.FilePath).ToArray(),
            Items: queueItems.ToArray());

        if (customSpec is null)
            BenchmarkQueueStore.Save(persistedQueue);

        await ExecutePersistedQueueAsync(persistedQueue, customSpec, selectedSkills);
    }

    private void RefreshPendingQueueBanner()
    {
        if (RunUi.PendingQueueBanner is null) return;
        if (benchmarkSuiteRunning)
        {
            RunUi.PendingQueueBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var pending = BenchmarkQueueStore.LoadPending();
        if (pending is null || pending.PendingCount == 0)
        {
            RunUi.PendingQueueBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var pendingTasks = pending.Items
            .Where(i => string.Equals(i.Status, "pending", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.TaskId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        RunUi.PendingQueueSummaryText.Text =
            $"{pending.PendingCount} de {pending.Items.Length} corridas pendientes ({pendingTasks} {(pendingTasks == 1 ? "tarea" : "tareas")} · creada {LocalTime(pending.CreatedAt)}).";
        RunUi.PendingQueueBanner.Visibility = Visibility.Visible;
    }

    private void DiscardPendingQueue(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        BenchmarkQueueStore.Clear();
        RefreshPendingQueueBanner();
    }

    private async void ResumePendingQueue(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        var pending = BenchmarkQueueStore.LoadPending();
        if (pending is null || pending.PendingCount == 0)
        {
            RefreshPendingQueueBanner();
            return;
        }
        if (pending.SelectedSkillPaths.Length > 0 && benchmarkSkillItems.Length == 0)
            LoadBenchmarkSkills();
        var pathSet = new HashSet<string>(pending.SelectedSkillPaths, StringComparer.OrdinalIgnoreCase);
        var selectedSkills = benchmarkSkillItems
            .Select(i => i.Skill)
            .Where(s => pathSet.Contains(s.FilePath))
            .ToArray();
        await ExecutePersistedQueueAsync(pending, customSpec: null, selectedSkills);
    }

    private async Task ExecutePersistedQueueAsync(
        PersistedBenchmarkQueue queue,
        CustomBenchmarkSpec? customSpec,
        SkillOption[] selectedSkills)
    {
        var pendingItems = queue.Items
            .Where(i => string.Equals(i.Status, "pending", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (pendingItems.Length == 0)
        {
            BenchmarkQueueStore.Clear();
            RefreshPendingQueueBanner();
            return;
        }

        var taskGroups = pendingItems.GroupBy(i => (i.TaskId, i.BatchId)).ToArray();
        var allCatalog = BenchmarkCatalog.Tasks;
        var hooks = CreateBenchmarkHooks();
        var persistUpdates = customSpec is null;
        var totalPlanned = pendingItems.Length;

        benchmarkTotalPlanned = totalPlanned;
        benchmarkDoneCount = 0;
        benchmarkPassedCount = 0;
        benchmarkFailedCount = 0;
        benchmarkAllPaused = false;

        stopBenchmarkSuite = false;
        benchmarkCancelCts = new CancellationTokenSource();
        var token = benchmarkCancelCts.Token;
        var stagedRoot = Path.Combine(Path.GetTempPath(), "quotalab-benchmark-" + Guid.NewGuid().ToString("N"));
        ClearBenchmarkLog();
        RunUi.PendingQueueBanner.Visibility = Visibility.Collapsed;
        RunUi.BenchmarkLiveProgressPanel.Visibility = Visibility.Visible;
        SetBenchmarkRunnerState(true);
        StartBenchmarkClock(taskGroups.Length > 1
            ? $"Preparando cola de {taskGroups.Length} tareas ({totalPlanned} corridas)…"
            : $"Preparando {totalPlanned} {(totalPlanned == 1 ? "corrida" : "corridas")}…");

        try
        {
            Directory.CreateDirectory(stagedRoot);
            string? skillsDir = null, skillsLabel = null, skillsHash = null;
            if (selectedSkills.Length > 0)
            {
                var staged = BenchmarkStore.StageSkillsBundle(selectedSkills, Path.Combine(stagedRoot, "skills-bundle"),
                    benchmarkSkillItems.Select(i => i.Skill).ToArray());
                skillsDir = staged.BundleDir;
                skillsLabel = staged.SkillsLabel;
                skillsHash = staged.SkillsHash;
                AppendBenchmarkLog($"Skills seleccionadas: {skillsLabel} (#{skillsHash})");
            }

            var needsCodex = pendingItems.Any(i => i.Provider.Equals("Codex", StringComparison.OrdinalIgnoreCase));
            var needsAgy = pendingItems.Any(i => i.Provider.Equals("Antigravity", StringComparison.OrdinalIgnoreCase));
            var needsClaude = pendingItems.Any(i => i.Provider.Equals("ClaudeCode", StringComparison.OrdinalIgnoreCase));
            var codexHostSkillsCachePath = needsCodex ? Path.Combine(stagedRoot, "codex-host-skills.json") : null;
            var distinctModelCount = pendingItems.Select(i => $"{i.Provider}|{i.Model}|{i.EffortRaw}").Distinct(StringComparer.OrdinalIgnoreCase).Count();

            for (var taskIdx = 0; taskIdx < taskGroups.Length; taskIdx++)
            {
                token.ThrowIfCancellationRequested();
                if (stopBenchmarkSuite) break;

                var group = taskGroups[taskIdx];
                var template = allCatalog.FirstOrDefault(t => string.Equals(t.Id, group.Key.TaskId, StringComparison.OrdinalIgnoreCase));
                if (template is null)
                {
                    AppendBenchmarkLog($"Tarea no encontrada en el catálogo: {group.Key.TaskId}. Omitida.");
                    foreach (var skip in group)
                        if (persistUpdates) BenchmarkQueueStore.MarkItemStatus(queue.QueueId, skip.ItemId, "failed");
                    continue;
                }

                var itemsForTask = group.ToArray();
                liveTrialTrackers = itemsForTask.Select((it, idx) => new LiveTrialTracker(
                    idx,
                    VersusEngine.SlotLetters[Math.Clamp(it.Slot, 0, VersusEngine.SlotLetters.Length - 1)],
                    it.Model,
                    it.EffortLabel,
                    it.WithSkills)).ToArray();
                await Dispatcher.InvokeAsync(RenderLiveProgressStrip);

                var taskCustomSpec = template.IsCustom ? customSpec : null;
                var batchId = group.Key.BatchId;
                plannedBatchId = selectedVersusBatchId = batchId;
                plannedTrials = itemsForTask.Select(it =>
                {
                    var pk = ProviderKindExtensions.TryParseName(it.Provider, out var parsed) ? parsed : ProviderKind.Codex;
                    var opt = versusOptions.FirstOrDefault(o =>
                            o.Provider == pk
                            && o.Model.Equals(it.Model, StringComparison.OrdinalIgnoreCase)
                            && o.EffortRaw.Equals(it.EffortRaw, StringComparison.OrdinalIgnoreCase))
                        ?? new VersusOption($"{pk}|{it.Model}|{it.EffortRaw}", pk, pk.Tag(), pk.DisplayName(),
                            it.Model, it.EffortRaw, it.EffortLabel, it.VariantId, it.QuotaPool);
                    return new PlannedTrial(opt, it.Slot, it.Round, it.WithSkills);
                }).ToArray();
                var taskPrefix = taskGroups.Length > 1 ? $"Tarea {taskIdx + 1}/{taskGroups.Length} ({VersusEngine.ShortTaskName(template.Id)}) · " : "";

                var indexedItems = itemsForTask.Select((it, idx) => (Item: it, Index: idx)).ToArray();
                var lanes = indexedItems.GroupBy(x => (x.Item.Provider.ToLowerInvariant(), x.Item.QuotaPool.ToLowerInvariant())).ToArray();
                var parallel = !template.UsesDocker && queue.Parallel && lanes.Length > 1;

                AppendBenchmarkLog($"{taskPrefix}{taskCustomSpec?.TaskId ?? template.Id} · {itemsForTask.Length} corridas · "
                    + (parallel ? $"{lanes.Length} grupos de cuota en paralelo" : "Ejecución en serie"));

                var taskStage = Path.Combine(stagedRoot, $"task-{taskIdx}");
                Directory.CreateDirectory(taskStage);
                foreach (var tr in liveTrialTrackers)
                {
                    tr.SupportsMidRunPause = !template.UsesDocker;
                    tr.PauseFlagPath = template.UsesDocker ? null : Path.Combine(taskStage, $"pause-{tr.Index}.flag");
                    SyncTrialPauseFlag(tr, benchmarkAllPaused || tr.PausedByUser);
                }
                var prereqs = await BenchmarkExecutionService.PreparePrereqsAsync(
                    needsCodex, needsAgy, needsClaude, template, taskStage, hooks, token);

                async Task RunLaneAsync(IEnumerable<(PersistedQueueItem Item, int Index)> lane)
                {
                    try
                    {
                        foreach (var (item, trialIndex) in lane)
                        {
                            token.ThrowIfCancellationRequested();
                            if (stopBenchmarkSuite) return;
                            var provKind = ProviderKindExtensions.TryParseName(item.Provider, out var parsed) ? parsed : ProviderKind.Codex;
                            var tracker = liveTrialTrackers[trialIndex];
                            var letter = VersusEngine.SlotLetters[Math.Clamp(item.Slot, 0, VersusEngine.SlotLetters.Length - 1)];
                            var stepTag = $"{taskPrefix}Ronda {item.Round}/{queue.Rounds} · {letter} · {item.Model} ({item.EffortLabel})";
                            var skillTag = item.WithSkills ? "Con skills" : "Sin skills";
                            var logPrefix = $"[{letter} · {skillTag}]";

                            await WaitWhileTrialPausedAsync(tracker, stepTag, token);
                            token.ThrowIfCancellationRequested();
                            if (stopBenchmarkSuite) return;

                            if (queue.QuotaPauseEnabled)
                            {
                                await WaitForQuotaIfNeededAsync(provKind, item.QuotaPool, queue.QuotaPauseThresholdPct, stepTag, logPrefix, token);
                                token.ThrowIfCancellationRequested();
                                if (stopBenchmarkSuite) return;
                            }

                            tracker.State = "running";
                            await Dispatcher.InvokeAsync(RenderLiveProgressStrip);

                            var ctx = new BenchmarkAttemptContext(
                                provKind, item.QuotaPool, item.Model, item.EffortRaw, item.EffortLabel, item.VariantId,
                                distinctModelCount == 1 ? "Suite" : "Versus",
                                template, taskCustomSpec, item.WithSkills ? skillsDir : null,
                                item.WithSkills ? skillsLabel ?? skillTag : skillTag, item.WithSkills ? skillsHash : null,
                                $"bm-{Guid.NewGuid():N}", $"{stepTag} · {skillTag}", taskStage,
                                prereqs.HarborTaskDir, prereqs.HarborTaskRef, prereqs.UvxPath,
                                prereqs.CodexBinary, prereqs.CodexAuthPath, prereqs.AgyBinary, prereqs.AgyVersion, prereqs.ClaudeBinary,
                                batchId, logPrefix, new BenchmarkTrial(item.Slot, item.Round, queue.Rounds, item.SlotComparesSkills),
                                queue.NativeTimeoutSeconds, tracker.PauseFlagPath, prereqs.PythonBinary, prereqs.NodeBinary,
                                prereqs.CodexVersion, prereqs.ClaudeVersion, codexHostSkillsCachePath);

                            var result = await BenchmarkExecutionService.ExecuteSingleAttemptAsync(ctx, hooks, token);
                            if (persistUpdates)
                                BenchmarkQueueStore.MarkItemStatus(queue.QueueId, item.ItemId, result.Passed == true ? "completed" : "failed");

                            Interlocked.Increment(ref benchmarkDoneCount);
                            if (result.Passed == true) Interlocked.Increment(ref benchmarkPassedCount);
                            else if (result.Passed == false) Interlocked.Increment(ref benchmarkFailedCount);

                            var isTimeout = Ui.IsTimeoutRun(result);
                            liveTrialTrackers[trialIndex].State = result.Passed == true ? "passed"
                                : isTimeout ? "timeout"
                                : result.Passed == false ? "failed"
                                : "other";
                            liveTrialTrackers[trialIndex].ScoreText = result.Evaluation is { Completed: { } completed, Total: > 0 }
                                ? $"{completed}/{result.Evaluation.Total}"
                                : isTimeout ? "tiempo" : "";

                            var outcome = result.Passed switch
                            {
                                true => "Aprobada",
                                false => isTimeout ? "Tiempo agotado" : "Falló",
                                _ => result.RunStatus ?? "Sin evaluar",
                            };
                            var score = result.Evaluation is { Completed: { } comp, Total: > 0 }
                                ? $" · {comp}/{result.Evaluation.Total} tests" : "";
                            var usage = FormatBenchmarkQuota(result.Attempt);
                            AppendBenchmarkLog($"{stepTag} · {outcome}{score}" + (usage.Length > 0 ? $" · {usage}" : ""),
                                ctx.LogPrefix);
                            await Dispatcher.InvokeAsync(() =>
                            {
                                RenderLiveProgressStrip();
                                if (IsVersusVisible) RenderVersus();
                            });
                        }
                    }
                    catch
                    {
                        stopBenchmarkSuite = true;
                        throw;
                    }
                }

                if (parallel) await Task.WhenAll(lanes.Select(RunLaneAsync));
                else await RunLaneAsync(indexedItems);
            }

            StopBenchmarkClock();
            var done = Volatile.Read(ref benchmarkDoneCount);
            var passed = Volatile.Read(ref benchmarkPassedCount);
            RunUi.BenchmarkRunStatus.Text = stopBenchmarkSuite && done < totalPlanned
                ? $"Prueba detenida. {done} de {totalPlanned} corridas guardadas (cola restante conservada para reanudar)."
                : $"{done} de {totalPlanned} {(done == 1 ? "corrida guardada" : "corridas guardadas")}.";
            NotifyBenchmarkSuiteFinished(done, totalPlanned, passed, stopBenchmarkSuite && done < totalPlanned);
        }
        catch (OperationCanceledException)
        {
            StopBenchmarkClock();
            var done = Volatile.Read(ref benchmarkDoneCount);
            var passed = Volatile.Read(ref benchmarkPassedCount);
            var reason = token.IsCancellationRequested ? "Prueba cancelada." : "El intento agotó el tiempo.";
            AppendBenchmarkLog(reason);
            RunUi.BenchmarkRunStatus.Text = $"{reason} {done} de {totalPlanned} corridas completadas.";
            NotifyBenchmarkSuiteFinished(done, totalPlanned, passed, cancelled: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException or JsonException)
        {
            StopBenchmarkClock();
            AppendBenchmarkLog("Error: " + error.Message);
            RunUi.BenchmarkRunStatus.Text = error.Message;
        }
        catch (Exception error)
        {
            StopBenchmarkClock();
            App.LogCrash("RunBenchmarkSuite", error);
            AppendBenchmarkLog("Error inesperado: " + error.Message);
            RunUi.BenchmarkRunStatus.Text = "Error inesperado al ejecutar la prueba (detalle guardado en crash.log).";
        }
        finally
        {
            StopBenchmarkClock();
            benchmarkAllPaused = false;
            foreach (var tr in liveTrialTrackers) { tr.PausedByUser = false; SyncTrialPauseFlag(tr, false); }
            resumeQuotaWaitTcs?.TrySetCanceled();
            resumeQuotaWaitTcs = null;
            RunUi.BenchmarkResumeWaitButton.Visibility = Visibility.Collapsed;
            try { if (Directory.Exists(stagedRoot)) Directory.Delete(stagedRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            benchmarkCancelCts.Dispose();
            benchmarkCancelCts = null;
            SetBenchmarkRunnerState(false);
            RenderLiveProgressStrip();
            RefreshPendingQueueBanner();
            if (activePage == "benchmarks") RenderBenchmarks();
        }
    }

    private bool HasConcurrentLocalActivity(ProviderKind provider, DateTimeOffset from, DateTimeOffset to)
    {
        var state = providers[provider];
        if (state.CurrentInteractions.ValueKind != JsonValueKind.Object) return false;
        foreach (var turn in state.CurrentInteractions.Rows("turns"))
        {
            var start = turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("firstRequestAt");
            var end = turn.Date("endedAt") ?? turn.Date("lastRequestAt") ?? DateTimeOffset.UtcNow;
            if (start is null) continue;
            if (start.Value < to && end > from) return true;
        }
        return false;
    }

    private void SetBenchmarkRunnerState(bool running)
    {
        benchmarkSuiteRunning = running;
        RunUi.BenchmarkTaskPicker.IsEnabled = RunUi.BenchmarkRoundsInput.IsEnabled = RunUi.BenchmarkRoundsDecBtn.IsEnabled =
            RunUi.BenchmarkRoundsIncBtn.IsEnabled = RunUi.BenchmarkCustomPanel.IsEnabled = !running;
        if (RunUi.BenchmarkQueueExpander is not null) RunUi.BenchmarkQueueExpander.IsEnabled = !running;
        if (RunUi.BenchmarkTimeoutPreset is not null)
            RunUi.BenchmarkTimeoutPreset.IsEnabled = !running && !SelectedExecutionTasks().All(t => t.UsesDocker);
        if (RunUi.BenchmarkTimeoutInput is not null)
            RunUi.BenchmarkTimeoutInput.IsEnabled = !running && !SelectedExecutionTasks().All(t => t.UsesDocker);
        RunUi.BenchmarkSkillsDrawer.IsEnabled = !running;
        ActivityUi.ActProvCodexBtn.IsEnabled = ActivityUi.ActProvAgBtn.IsEnabled = !running;
        if (ActivityUi.ActProvClaudeBtn is not null) ActivityUi.ActProvClaudeBtn.IsEnabled = !running;
        RunUi.BenchmarkPauseAllButton.IsEnabled = RunUi.BenchmarkStopButton.IsEnabled = RunUi.BenchmarkCancelButton.IsEnabled = running;
        RunUi.BenchmarkPauseAllButton.Visibility = RunUi.BenchmarkStopButton.Visibility = RunUi.BenchmarkCancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (BenchmarkNavBadge is not null)
        {
            BenchmarkNavBadge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            Motion.SetPulse(BenchmarkNavBadge, running);
        }
        if (IsVersusVisible) RenderVersus();
        else UpdateBenchmarkControls();
    }

    private void StopBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        resumeQuotaWaitTcs?.TrySetResult();
        RunUi.BenchmarkStopButton.IsEnabled = false;
        RunUi.BenchmarkRunStatus.Text = "La serie se detendrá al terminar y guardar el intento actual.";
    }

    private void CancelBenchmarkAttempt(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        benchmarkAllPaused = false;
        foreach (var tr in liveTrialTrackers) { tr.PausedByUser = false; SyncTrialPauseFlag(tr, false); }
        resumeQuotaWaitTcs?.TrySetResult();
        RunUi.BenchmarkPauseAllButton.IsEnabled = RunUi.BenchmarkStopButton.IsEnabled = RunUi.BenchmarkCancelButton.IsEnabled = false;
        RunUi.BenchmarkRunStatus.Text = "Cancelando intento en curso y cerrando subprocesos…";
        try { benchmarkCancelCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}

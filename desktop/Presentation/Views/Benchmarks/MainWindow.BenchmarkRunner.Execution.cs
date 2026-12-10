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
            if (state.AcceptBenchmarkBalance(sample, DateTimeOffset.UtcNow))
            {
                UpdateProviderLiveBadges(state, sample);
                RefreshOverview();
                DrawVisibleCharts();
                ProcessQuotaAlertsAndTray(sample);
                if (ResultsUi.Decisions.IsVisible) decisionController?.RefreshBalance();
                if (IsValueTabVisible && provider == valueProvider) RenderBenchmarkValueTab();
            }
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
        while (!stopBenchmarkSuite)
        {
            token.ThrowIfCancellationRequested();
            var sample = await BenchmarkExecutionService.ReadQuotaAsync(provider, GetOrCreateCollector);
            var now = DateTimeOffset.UtcNow;
            var limit = BenchmarkQuotaGuard.Evaluate(sample, pool, thresholdPct, now);
            if (limit is null) return;
            var window = limit.Minutes == 300 ? "5 h" : "semanal";
            var resumeAt = limit.Reset?.AddSeconds(15) ?? now.AddMinutes(1);
            var summary = limit.Reset.HasValue
                ? $"{provider.DisplayName()} · {window} · {Percent(limit.Remaining)} disponible"
                : $"{provider.DisplayName()} · no se pudo verificar la cuota o su reinicio";
            AppendBenchmarkLog($"[CUOTA] {summary}. En pausa hasta volver a consultar a las {LocalTime(resumeAt)}.", logPrefix);

            // Parallel pools can enter and leave the guard independently.
            var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            quotaWaits.Add(wait);
            RunUi.BenchmarkResumeWaitButton.Visibility = Visibility.Visible;
            try
            {
                while (!stopBenchmarkSuite && !wait.Task.IsCompleted)
                {
                    token.ThrowIfCancellationRequested();
                    var remaining = resumeAt - DateTimeOffset.UtcNow;
                    if (remaining <= TimeSpan.Zero) break;
                    var countdown = remaining.TotalHours >= 1
                        ? $"{(int)remaining.TotalHours} h {remaining.Minutes} min"
                        : $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))} min";
                    SetBenchmarkLivePhase($"En pausa · {summary} · nueva consulta en {countdown} ({stepTag})");
                    await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(Math.Min(15, remaining.TotalSeconds)), token), wait.Task);
                }
            }
            finally
            {
                quotaWaits.Remove(wait);
                RunUi.BenchmarkResumeWaitButton.Visibility = VisibleWhen(quotaWaits.Count > 0);
            }
            if (wait.Task.IsCompleted) return;
        }
    }

    private async void RunBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        var tasksToRun = SelectedExecutionTasks();
        if (!RunUi.BenchmarkRunButton.IsEnabled || tasksToRun.Length == 0) return;

        RunUi.BenchmarkSetupError.Visibility = Visibility.Collapsed;
        CustomBenchmarkSpec? customSpec = null;
        if (tasksToRun.Length == 1 && tasksToRun[0].IsCustom)
        {
            try { customSpec = ReadCustomBenchmarkSpec(); }
            catch (InvalidOperationException error)
            {
                RunUi.BenchmarkSetupError.Visibility = Visibility.Visible;
                RunUi.BenchmarkSetupError.Text = error.Message;
                RunUi.ShowPreparation();
                return;
            }
        }

        SaveBenchmarkPreferences();
        var slotEntries = ConfiguredVersusSlotEntries();
        var slots = slotEntries.Select(e => (e.Option, e.Slot.SkillMode)).ToArray();
        var slotSkillsByIndex = slotEntries.Select(e => ResolveSlotSkills(e.Slot)).ToArray();
        var allSelectedSkills = slotSkillsByIndex
            .SelectMany(list => list)
            .DistinctBy(s => s.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var rounds = SelectedRounds();
        var nativeTimeoutSeconds = SelectedNativeTimeoutSeconds();
        var quotaPauseEnabled = RunUi.QuotaPausePanel.Visibility == Visibility.Visible && RunUi.BenchmarkQuotaPauseCheck.IsChecked == true;
        var quotaPauseThreshold = SelectedQuotaPauseThresholdPct();
        var schedule = VersusEngine.BuildSchedule(slots, rounds);
        var parallel = RunUi.VersusParallelCheck.IsChecked == true &&
            CanParallelizeBenchmark(tasksToRun, slots.Select(s => s.Option));

        var queueId = "q-" + Guid.NewGuid().ToString("N");
        var queueItems = new List<PersistedQueueItem>(schedule.Length * tasksToRun.Length);
        foreach (var template in tasksToRun)
        {
            var batchId = "bm-" + Guid.NewGuid().ToString("N");
            for (var idx = 0; idx < schedule.Length; idx++)
            {
                var trial = schedule[idx];
                var itemSkillPaths = trial.WithSkills
                    ? slotSkillsByIndex[trial.Slot].Select(s => s.FilePath).ToArray()
                    : [];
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
                    Status: "pending",
                    SkillPaths: itemSkillPaths));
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
            SelectedSkillPaths: allSelectedSkills.Select(s => s.FilePath).ToArray(),
            Items: queueItems.ToArray());

        if (customSpec is null)
            BenchmarkQueueStore.Save(persistedQueue);

        await ExecutePersistedQueueAsync(persistedQueue, customSpec, allSelectedSkills);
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
        var neededPaths = pending.SelectedSkillPaths
            .Concat(pending.Items.SelectMany(i => i.SkillPaths ?? []))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var selectedSkills = neededPaths.Length > 0 ? ResolveSkillPaths(neededPaths) : [];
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
        lastSuiteBatchIds = taskGroups.Select(g => g.Key.BatchId).Distinct().ToArray();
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
        liveTrialTrackers = [];
        SetBenchmarkRunnerState(true);
        RenderLiveProgressStrip();
        RunUi.BenchmarkRunScroll.ScrollToTop();
        StartBenchmarkClock(taskGroups.Length > 1
            ? $"Preparando cola de {taskGroups.Length} tareas ({totalPlanned} corridas)…"
            : $"Preparando {totalPlanned} {(totalPlanned == 1 ? "corrida" : "corridas")}…");

        try
        {
            Directory.CreateDirectory(stagedRoot);
            var catalogSkills = benchmarkSkillItems.Select(i => i.Skill).ToArray();
            var skillsByPath = selectedSkills
                .Concat(catalogSkills)
                .DistinctBy(s => s.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(s => s.FilePath, StringComparer.OrdinalIgnoreCase);
            var stagedBundles = new Dictionary<string, (string SkillsLabel, string SkillsHash, string BundleDir, string FullDigest)>(StringComparer.OrdinalIgnoreCase);
            var nextBundleIndex = 0;

            (string SkillsLabel, string SkillsHash, string BundleDir, string FullDigest)? ResolveBundleForItem(PersistedQueueItem item)
            {
                if (!item.WithSkills) return null;
                var rawPaths = item.SkillPaths is { Length: > 0 } ? item.SkillPaths : queue.SelectedSkillPaths;
                var resolved = rawPaths
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .Select(p => skillsByPath.GetValueOrDefault(p))
                    .Where(s => s is not null)
                    .Cast<SkillOption>()
                    .ToArray();
                if (resolved.Length == 0) return null;
                var cacheKey = string.Join("|", resolved.Select(s => s.FilePath));
                if (!stagedBundles.TryGetValue(cacheKey, out var staged))
                {
                    staged = BenchmarkStore.StageSkillsBundle(
                        resolved,
                        Path.Combine(stagedRoot, $"skills-bundle-{nextBundleIndex++}"),
                        catalogSkills);
                    stagedBundles[cacheKey] = staged;
                    AppendBenchmarkLog($"Skills preparadas: {staged.SkillsLabel} (#{staged.SkillsHash})");
                }
                return staged;
            }

            // Pre-stage all distinct skill bundles before launching parallel lanes.
            foreach (var pendingItem in pendingItems) ResolveBundleForItem(pendingItem);

            var requiredProviders = pendingItems.Select(i => i.Kind).ToHashSet();
            var needsCodex = requiredProviders.Contains(ProviderKind.Codex);
            var needsAgy = requiredProviders.Contains(ProviderKind.Antigravity);
            var needsClaude = requiredProviders.Contains(ProviderKind.ClaudeCode);
            var codexHostSkillsCachePath = needsCodex ? Path.Combine(stagedRoot, "codex-host-skills.json") : null;
            var distinctModelCount = pendingItems.Select(i => $"{i.Kind}|{i.Model}|{i.EffortRaw}").Distinct(StringComparer.OrdinalIgnoreCase).Count();

            // Freeze the history once. Neither later rounds nor a parallel lane can train on this batch.
            var previous = estimateHistory.Where(r => !lastSuiteBatchIds.Contains(r.BatchId))
                .ToLookup(r => r.Task, StringComparer.OrdinalIgnoreCase);
            var versions = taskDigests;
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
                var trials = plannedTrials = itemsForTask.Select(it =>
                {
                    var pk = it.Kind;
                    var opt = versusOptions.FirstOrDefault(o =>
                            o.Provider == pk
                            && o.Model.Equals(it.Model, StringComparison.OrdinalIgnoreCase)
                            && o.EffortRaw.Equals(it.EffortRaw, StringComparison.OrdinalIgnoreCase))
                        ?? new VersusOption($"{pk}|{it.Model}|{it.EffortRaw}", pk, pk.Tag(), pk.DisplayName(),
                            it.Model, it.EffortRaw, it.EffortLabel, it.VariantId, it.QuotaPool);
                    return new PlannedTrial(opt, it.Slot, it.Round, it.WithSkills);
                }).ToArray();
                var digest = !template.IsCustom && template.DigestKey is { } key ? versions?.GetValueOrDefault(key) : null;
                var taskPrefix = taskGroups.Length > 1 ? $"Tarea {taskIdx + 1}/{taskGroups.Length} ({VersusEngine.ShortTaskName(template.Id)}) · " : "";

                var indexedItems = itemsForTask.Select((it, idx) => (Item: it, Index: idx)).ToArray();
                var lanes = indexedItems.GroupBy(x => (x.Item.Kind, x.Item.QuotaPool.ToLowerInvariant())).ToArray();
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
                            var provKind = item.Kind;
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
                                await WaitWhileTrialPausedAsync(tracker, stepTag, token);
                                token.ThrowIfCancellationRequested();
                                if (stopBenchmarkSuite) return;
                            }

                            tracker.State = "running";
                            await Dispatcher.InvokeAsync(RenderLiveProgressStrip);

                            var itemBundle = ResolveBundleForItem(item);
                            var ctx = new BenchmarkAttemptContext(
                                provKind, item.QuotaPool, item.Model, item.EffortRaw, item.EffortLabel, item.VariantId,
                                distinctModelCount == 1 ? "Suite" : "Versus",
                                template, taskCustomSpec, itemBundle?.BundleDir,
                                itemBundle?.SkillsLabel ?? skillTag, itemBundle?.SkillsHash,
                                $"bm-{Guid.NewGuid():N}", $"{stepTag} · {skillTag}", taskStage,
                                prereqs.HarborTaskDir, prereqs.HarborTaskRef, prereqs.UvxPath,
                                prereqs.CodexBinary, prereqs.CodexAuthPath, prereqs.AgyBinary, prereqs.AgyVersion, prereqs.ClaudeBinary,
                                batchId, logPrefix, new BenchmarkTrial(item.Slot, item.Round, queue.Rounds, item.SlotComparesSkills),
                                queue.NativeTimeoutSeconds, tracker.PauseFlagPath, prereqs.PythonBinary, prereqs.NodeBinary,
                                prereqs.CodexVersion, prereqs.ClaudeVersion, codexHostSkillsCachePath,
                                digest is null ? null : new BenchmarkForecastBasis(previous[template.Id], digest, trials[trialIndex]),
                                itemBundle?.FullDigest);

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
                            var failedTest = result.Passed == false ? BenchmarkChecks.ExtractFailedTests(result.Evaluation).FirstOrDefault() : null;
                            QueueBenchmarkLog($"{stepTag} · {outcome}{score}" + (failedTest is null ? "" : $" · {failedTest}")
                                + (usage.Length > 0 ? $" · {usage}" : ""), ctx.LogPrefix, failure: result.Passed == false || isTimeout);
                            await Dispatcher.InvokeAsync(() =>
                            {
                                RenderLiveProgressStrip();
                                if (IsVersusVisible) RenderVersus();
                                RefreshVisibleJournal();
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
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or Win32Exception or IOException or UnauthorizedAccessException or JsonException)
        {
            StopBenchmarkClock();
            QueueBenchmarkLog("Error: " + error.Message, failure: true);
            RunUi.BenchmarkRunStatus.Text = error.Message;
        }
        catch (Exception error)
        {
            StopBenchmarkClock();
            App.LogCrash("RunBenchmarkSuite", error);
            QueueBenchmarkLog("Error inesperado: " + error.Message, failure: true);
            RunUi.BenchmarkRunStatus.Text = "Error inesperado al ejecutar la prueba (detalle guardado en crash.log).";
        }
        finally
        {
            StopBenchmarkClock();
            benchmarkAllPaused = false;
            foreach (var tr in liveTrialTrackers) { tr.PausedByUser = false; SyncTrialPauseFlag(tr, false); }
            quotaWaits.Clear();
            RunUi.BenchmarkResumeWaitButton.Visibility = Visibility.Collapsed;
            try { if (Directory.Exists(stagedRoot)) Directory.Delete(stagedRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            benchmarkCancelCts.Dispose();
            benchmarkCancelCts = null;
            SetBenchmarkRunnerState(false);
            RenderLiveProgressStrip();

            RefreshPendingQueueBanner();
            if (MountedBenchmarks?.CommunityTab.IsVisible == true) community?.Refresh();
            else if (activePage == "benchmarks") RenderBenchmarks();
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
        RunUi.SetRunning(running);
        RunUi.BenchmarkContenderProgress.Visibility = VisibleWhen(running);
        RunUi.BenchmarkLiveTrials.Visibility = VisibleWhen(running);
        RunUi.BenchmarkRunProgress.Visibility = VisibleWhen(running);
        RunUi.BenchmarkSignal.Visibility = VisibleWhen(running);
        RunUi.BenchmarkLogTitle.Text = running ? "Registro en vivo" : "Registro de la prueba";
        if (running)
        {
            RunUi.BenchmarkBatchDetails.Visibility = Visibility.Collapsed;
            RunUi.BenchmarkLiveLog.IsExpanded = false;
            RunUi.BenchmarkCapture.Visibility = Visibility.Collapsed;
        }
        else if (benchmarkFailedCount > 0 || benchmarkDoneCount < benchmarkTotalPlanned || benchmarkLastFailure is not null)
        {
            benchmarkLogDirty = true;
            RunUi.BenchmarkLiveLog.IsExpanded = true;
            FlushBenchmarkLogUi();
        }
        RunUi.BenchmarkFinishedButton.Visibility = VisibleWhen(!running && benchmarkDoneCount > 0);
        RunUi.BenchmarkTaskPicker.IsEnabled = RunUi.BenchmarkRoundsInput.IsEnabled = RunUi.BenchmarkRoundsDecBtn.IsEnabled =
            RunUi.BenchmarkRoundsIncBtn.IsEnabled = RunUi.BenchmarkCustomPanel.IsEnabled = !running;
        RunUi.TaskMode.IsEnabled = RunUi.BenchmarkQueuePanel.IsEnabled = !running;
        if (RunUi.BenchmarkTimeoutPreset is not null)
            RunUi.BenchmarkTimeoutPreset.IsEnabled = !running && !SelectedExecutionTasks().All(t => t.UsesDocker);
        if (RunUi.BenchmarkTimeoutInput is not null)
            RunUi.BenchmarkTimeoutInput.IsEnabled = !running && !SelectedExecutionTasks().All(t => t.UsesDocker);
        AgentNavigation.IsEnabled = !running;
        RunUi.BenchmarkPauseAllButton.IsEnabled = RunUi.BenchmarkStopButton.IsEnabled = RunUi.BenchmarkCancelButton.IsEnabled = running;
        RunUi.BenchmarkPauseAllButton.Visibility = RunUi.BenchmarkStopButton.Visibility = RunUi.BenchmarkCancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        UpdateBenchmarkBadge();
        if (IsVersusVisible) RenderVersus();
        else UpdateBenchmarkControls();
    }

    private void StopBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        ResumeQuotaWaits();
        RunUi.BenchmarkStopButton.IsEnabled = false;
        SetBenchmarkLivePhase("La serie se detendrá al terminar y guardar el intento actual.");
    }

    private void CancelBenchmarkAttempt(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        benchmarkAllPaused = false;
        foreach (var tr in liveTrialTrackers) { tr.PausedByUser = false; SyncTrialPauseFlag(tr, false); }
        ResumeQuotaWaits();
        RunUi.BenchmarkPauseAllButton.IsEnabled = RunUi.BenchmarkStopButton.IsEnabled = RunUi.BenchmarkCancelButton.IsEnabled = false;
        SetBenchmarkLivePhase("Cancelando intento en curso y cerrando subprocesos…");
        try { benchmarkCancelCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}

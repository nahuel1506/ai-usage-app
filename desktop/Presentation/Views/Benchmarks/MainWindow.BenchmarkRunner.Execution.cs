using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;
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
                if (IsPlanVisible && provider == planProvider) RefreshPlan();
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
        if (!RunUi.BenchmarkRunButton.IsEnabled || tasksToRun.Length == 0 || !TryReadRounds(out var rounds)) return;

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

        var slotEntries = ConfiguredVersusSlotEntries();
        var slots = slotEntries.Select(e => (e.Option, e.Slot.SkillMode)).ToArray();
        var total = BenchmarkGuideSummary.Create(tasksToRun, slots, rounds).Total;
        if (!CanPrepareQueue(total, slotEntries, tasksToRun.Length, rounds))
        {
            QueueSetupError(QueueTooLarge);
            return;
        }
        // Freeze the project before writing the library queue. Resuming a saved queue
        // must never run a prompt or folder from a different editing session.
        LabSpec? project = null;
        if (BenchmarksUi.IncludesProject)
        {
            BenchmarksUi.LabTab.ExecutionPicker.CopyFrom(RunUi.ExecutionPicker);
            labEditor.UseLibraryChoices(RunUi.LibraryModels.Selection);
            project = labEditor.PrepareRun();
            if (project == null) return;
            if ((Int128)project.AttemptCount * tasksToRun.Length != total)
            {
                QueueSetupError("Cambió la selección de modelos. Revisá las variantes antes de iniciar la tanda.");
                return;
            }
        }
        SaveBenchmarkPreferences();
        var skillsBySlot = slotEntries.Select(e => e.Slot.SkillPaths.ToArray()).ToArray();
        var digests = slotEntries.Select(e => e.Slot.SkillPaths.Count == 0 ? null :
            BenchmarkStore.SelectedSkillsDigest(ResolveSlotSkills(e.Slot))).ToArray();
        var nativeTimeoutSeconds = Math.Max(0, SelectedNativeTimeoutSeconds());
        var quotaPauseEnabled = RunUi.QuotaPausePanel.Visibility == Visibility.Visible && RunUi.BenchmarkQuotaPauseCheck.IsChecked == true;
        var quotaPauseThreshold = SelectedQuotaPauseThresholdPct();
        var schedule = VersusEngine.BuildSchedule(slots, rounds);
        var parallelism = slots.Length == 1 && slots[0].SkillMode != SkillMode.Compare ? 1 : RunUi.ExecutionPicker.Parallelism;

        var queueId = "q-" + Guid.NewGuid().ToString("N");
        var queueItems = new PersistedQueueItem[checked((int)total)];
        var position = 0;
        foreach (var template in tasksToRun)
        {
            var batchId = "bm-" + Guid.NewGuid().ToString("N");
            var idx = 0;
            foreach (var trial in schedule)
            {
                var itemSkillPaths = trial.WithSkills ? skillsBySlot[trial.Slot] : [];
                queueItems[position++] = new PersistedQueueItem(
                    ItemId: $"{template.Id}|{idx++}|{Guid.NewGuid():N}",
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
                    SkillPaths: itemSkillPaths,
                    SkillsDigest: trial.WithSkills ? digests[trial.Slot] : null,
                    AccountKey: BenchmarkRun.LocalKey(providers[trial.Option.Provider].AccountScope),
                    Plan: CurrentBenchmarkPlan(trial.Option.Provider, trial.Option.QuotaPool));
            }
        }

        var persistedQueue = new PersistedBenchmarkQueue(
            QueueId: queueId,
            CreatedAt: DateTimeOffset.UtcNow,
            Rounds: rounds,
            NativeTimeoutSeconds: nativeTimeoutSeconds,
            QuotaPauseEnabled: quotaPauseEnabled,
            QuotaPauseThresholdPct: quotaPauseThreshold,
            // Older versions can only honor an unrestricted group limit. A numeric limit falls back to serial there.
            Parallel: parallelism == 0,
            SelectedSkillPaths: skillsBySlot.SelectMany(paths => paths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            Items: queueItems,
            Parallelism: parallelism);

        if (customSpec is null)
        {
            try { BenchmarkQueueStore.Create(persistedQueue); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                QueueSetupError(File.Exists(BenchmarkQueueStore.QueueFilePath)
                    ? "Reanudá o descartá la tanda pendiente antes de comenzar otra."
                    : $"No se pudo guardar la cola. {error.Message}");
                return;
            }
        }

        await ExecutePersistedQueueAsync(persistedQueue, customSpec,
            project == null ? null : new PendingProject(project, queueItems.Length));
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
        RunUi.ResumePendingQueueBtn.IsEnabled = pending != null && !LoadingVersusCatalogs;
        if (pending == null)
        {
            RunUi.PendingQueueBanner.Visibility = VisibleWhen(File.Exists(BenchmarkQueueStore.QueueFilePath));
            RunUi.PendingQueueSummaryText.Text = "No pudimos leer la cola guardada. Revisá benchmark-queue.json o descartala para iniciar otra prueba.";
            return;
        }
        var pendingTasks = pending.Items
            .Where(i => string.Equals(i.Status, "pending", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.TaskId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        RunUi.PendingQueueSummaryText.Text =
            $"{pending.PendingCount} de {pending.Items.Length} corridas pendientes ({pendingTasks.Count} {(pendingTasks.Count == 1 ? "tarea" : "tareas")} · creada {LocalTime(pending.CreatedAt)}). " +
            ExecutionModeLabel(pending) + ".";
        if (pending.Parallelism is 0 or > 1)
        {
            RunUi.PendingQueueSummaryText.Text += " Las corridas que comparten cuota se miden en conjunto.";
            if (ContainerNotice(BenchmarkCatalog.Tasks.Where(t => pendingTasks.Contains(t.Id))) is { } notice)
                RunUi.PendingQueueSummaryText.Text += " " + notice;
        }
        RunUi.PendingQueueBanner.Visibility = Visibility.Visible;
    }

    private void QueueSetupError(string message)
    {
        RefreshPendingQueueBanner();
        UpdateBenchmarkControls();
        RunUi.BenchmarkSetupError.Text = message;
        RunUi.BenchmarkSetupError.Visibility = Visibility.Visible;
        RunUi.ShowPreparation();
    }

    private void DiscardPendingQueue(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        try { BenchmarkQueueStore.Clear(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            QueueSetupError($"No se pudo descartar la cola. {error.Message}");
            return;
        }
        RunUi.BenchmarkSetupError.Visibility = Visibility.Collapsed;
        RefreshPendingQueueBanner();
        UpdateBenchmarkControls();
    }

    private async void ResumePendingQueue(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || LoadingVersusCatalogs || applyingUpdate || closing) return;
        RunUi.BenchmarkSetupError.Visibility = Visibility.Collapsed;
        try
        {
            var pending = BenchmarkQueueStore.Reconcile(BenchmarkStore.ReadResultScopes().Local);
            RefreshPendingQueueBanner();
            UpdateBenchmarkControls();
            if (pending == null) return;
            if (pending.PendingCount == 0)
            {
                lastSuiteBatchIds = pending.Items.Select(i => i.BatchId).Distinct().ToArray();
                pendingCompletion = true;
                OpenBenchmarkLibrary();
                return;
            }
            var available = RunnableOptions();
            foreach (var item in pending.Items.Where(i => i.Status == "pending"))
            {
                var provider = item.Kind;
                if (item.AccountKey != null && item.AccountKey != BenchmarkRun.LocalKey(providers[provider].AccountScope) ||
                    item.Plan != null && item.Plan != CurrentBenchmarkPlan(provider, item.QuotaPool))
                    throw new InvalidOperationException($"Verificá la cuenta y el plan de {provider} antes de reanudar la tanda.");
                if (!available.Any(o => o.Provider == provider && o.VariantId == item.VariantId &&
                        o.EffortRaw == item.EffortRaw && o.QuotaPool == item.QuotaPool))
                    throw new InvalidOperationException($"Ya no está disponible {item.Model} con esfuerzo {item.EffortLabel}. Actualizá los modelos.");
                if (!BenchmarkCatalog.Tasks.Any(t => t.Id == item.TaskId && t.CanRunIsolated && !t.IsCustom))
                    throw new InvalidOperationException($"Falta una prueba de la tanda. Revisá la biblioteca antes de reanudar ({item.TaskId}).");
            }
            await ExecutePersistedQueueAsync(pending, customSpec: null);
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException or JsonException)
        {
            QueueSetupError(error.Message);
        }
    }

    private static string ExecutionModeLabel(PersistedBenchmarkQueue queue) => queue.Parallelism switch
    {
        0 => "En paralelo, toda la ronda",
        > 1 => $"En paralelo, hasta {queue.Parallelism} simultáneas por ronda",
        null when queue.Parallel => "En paralelo entre grupos de cuota distintos",
        _ => "En serie"
    };

    internal static async Task RunLibraryTaskAsync(PersistedBenchmarkQueue queue, TaskTemplate template,
        PersistedQueueItem[] items, Func<int, Task> run, CancellationToken token, Func<bool>? stopped = null)
    {
        var limit = queue.Parallelism ?? (queue.Parallel && !UsesContainer(template) ? 0 : 1);
        foreach (var round in Enumerable.Range(0, items.Length).GroupBy(index => items[index].Round).OrderBy(g => g.Key))
        {
            token.ThrowIfCancellationRequested();
            if (stopped?.Invoke() == true) return;
            if (limit == 0 && queue.Parallelism is null)
            {
                // Legacy opt-in only allowed one active attempt per independent quota pool.
                var lanes = round.GroupBy(i => (items[i].Kind, items[i].QuotaPool.ToLowerInvariant())).ToArray();
                await BenchmarkParallelism.RunRoundAsync(lanes, 0, async lane =>
                {
                    foreach (var i in lane)
                    {
                        token.ThrowIfCancellationRequested();
                        if (stopped?.Invoke() == true) return;
                        await run(i);
                    }
                }, token);
            }
            else
                await BenchmarkParallelism.RunRoundAsync(round.ToArray(), limit, run, token);
        }
    }

    private async Task ExecutePersistedQueueAsync(PersistedBenchmarkQueue queue, CustomBenchmarkSpec? customSpec, PendingProject? next = null)
    {
        var pendingItems = queue.Items
            .Where(i => string.Equals(i.Status, "pending", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (pendingItems.Length == 0) return;

        var taskGroups = pendingItems.GroupBy(i => (i.TaskId, i.BatchId)).ToArray();
        lastSuiteBatchIds = queue.Items.Select(item => item.BatchId).Distinct().ToArray();
        pendingCompletion = false;
        var allCatalog = BenchmarkCatalog.Tasks;
        var hooks = CreateBenchmarkHooks();
        if (queue.RunsInParallel) hooks = hooks with { ParallelQuota = new ParallelQuotaSession() };
        var persistUpdates = customSpec is null;
        var totalPlanned = pendingItems.Length;
        LabSpec? project = null;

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
        var plan = LiveTrialTracker.Create(taskGroups.SelectMany(g => g), allCatalog, customSpec?.TaskId);
        var offset = 0;
        liveTrialTrackers = [];
        RunUi.BeginTracking(plan, queue.Rounds, customSpec?.EvalMode == "visual", ToggleSingleTrialPause);
        if (next != null)
            RunUi.TrackingCaption.Text += $" · Después, {BenchmarkGuideSummary.RunsLabel(next.Attempts)} en el proyecto";
        SetBenchmarkRunnerState(true);
        RenderLiveProgressStrip();
        RunUi.BenchmarkRunScroll.ScrollToTop();
        StartBenchmarkClock(taskGroups.Length > 1
            ? $"Preparando cola de {taskGroups.Length} tareas ({totalPlanned} corridas)…"
            : $"Preparando {totalPlanned} {(totalPlanned == 1 ? "corrida" : "corridas")}…");

        try
        {
            Directory.CreateDirectory(stagedRoot);
            Dictionary<string, StagedSkillBundle> bundlesByItem = [];
            if (pendingItems.Any(item => item.WithSkills))
            {
                var catalog = AvailableBenchmarkSkills();
                bundlesByItem = await Task.Run(() => BenchmarkStore.StageQueueSkills(
                    pendingItems, queue.SelectedSkillPaths, catalog, stagedRoot, token), token);
                foreach (var bundle in bundlesByItem.Values.Distinct())
                    AppendBenchmarkLog($"Skills preparadas: {bundle.SkillsLabel} (#{bundle.SkillsHash})");
            }

            var requiredProviders = pendingItems.Select(i => i.Kind).ToHashSet();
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
                liveTrialTrackers = plan[offset..(offset + group.Count())];
                offset += group.Count();
                var template = allCatalog.FirstOrDefault(t => string.Equals(t.Id, group.Key.TaskId, StringComparison.OrdinalIgnoreCase));
                if (template is null)
                    throw new InvalidDataException($"Falta la prueba {group.Key.TaskId}. Revisá la biblioteca antes de reanudar.");

                var itemsForTask = group.ToArray();
                await Dispatcher.InvokeAsync(RenderLiveProgressStrip);

                var taskCustomSpec = template.IsCustom ? customSpec : null;
                var batchId = group.Key.BatchId;
                var trials = itemsForTask.Select(it =>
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

                AppendBenchmarkLog($"{taskPrefix}{taskCustomSpec?.TaskId ?? template.Id} · {itemsForTask.Length} corridas · "
                    + ExecutionModeLabel(queue));

                var taskStage = Path.Combine(stagedRoot, $"task-{taskIdx}");
                Directory.CreateDirectory(taskStage);
                foreach (var tr in liveTrialTrackers)
                {
                    tr.SupportsMidRunPause = !UsesContainer(template);
                    tr.PauseFlagPath = !tr.SupportsMidRunPause ? null : Path.Combine(taskStage, $"pause-{tr.Index}.flag");
                    SyncTrialPauseFlag(tr, benchmarkAllPaused || tr.PausedByUser);
                }
                var prereqs = await BenchmarkPrereqs.PrepareAsync(
                    requiredProviders, template, queueRoot: stagedRoot, stagedRoot: taskStage, hooks, token);

                async Task RunTrialAsync(int trialIndex)
                {
                    try
                    {
                        var item = itemsForTask[trialIndex];
                        token.ThrowIfCancellationRequested();
                        if (stopBenchmarkSuite) return;
                        var provKind = item.Kind;
                        var tracker = liveTrialTrackers[trialIndex];
                        var letter = tracker.Letter;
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

                        var itemBundle = item.WithSkills ? bundlesByItem[item.ItemId] : default;
                        var trial = new BenchmarkTrial(item.Slot, item.Round, queue.Rounds, item.SlotComparesSkills,
                            queue.QueueId, itemBundle?.Names, queue.Items.Length, queue.Parallelism);
                        var ctx = new BenchmarkAttemptContext(
                            Provider: provKind, Pool: item.QuotaPool, ModelLabel: item.Model,
                            EffortRaw: item.EffortRaw, EffortLabel: item.EffortLabel, VariantId: item.VariantId,
                            ScopeLabel: distinctModelCount == 1 ? "Suite" : "Versus", Template: template, Prereqs: prereqs,
                            CacheNonce: $"bm-{Guid.NewGuid():N}", StepTag: $"{stepTag} · {skillTag}", StagedRoot: taskStage,
                            BatchId: batchId, LogPrefix: logPrefix, Trial: trial, AgentTimeoutSeconds: queue.NativeTimeoutSeconds,
                            CustomSpec: taskCustomSpec, Skills: itemBundle, PauseFlagPath: tracker.PauseFlagPath,
                            ForecastBasis: digest is null ? null : new BenchmarkForecastBasis(previous[template.Id], digest, trials[trialIndex]));

                        await using var stage = await LibraryAttemptStage.PrepareAsync(ctx, queue.RunsInParallel, token);
                        await WaitWhileTrialPausedAsync(tracker, stepTag, token);
                        token.ThrowIfCancellationRequested();
                        if (stopBenchmarkSuite) return;
                        tracker.State = "running";
                        RenderLiveProgressStrip();
                        var result = await BenchmarkExecutionService.ExecuteSingleAttemptAsync(stage.Context, hooks, token);
                        if (persistUpdates)
                            BenchmarkQueueStore.MarkItemStatus(queue.QueueId, item.ItemId, result.Passed == true ? "completed" : "failed");

                        next?.Record(result);
                        Interlocked.Increment(ref benchmarkDoneCount);
                        if (result.Passed == true) Interlocked.Increment(ref benchmarkPassedCount);
                        else if (result.Passed == false) Interlocked.Increment(ref benchmarkFailedCount);

                        var isTimeout = Ui.IsTimeoutRun(result);
                        tracker.State = result.Passed == true ? "passed"
                            : isTimeout ? "timeout"
                            : result.Passed == false ? "failed"
                            : "other";
                        tracker.ScoreText = result.Evaluation is { Completed: { } completed, Total: > 0 }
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
                            RefreshVisibleJournal();
                        });
                    }
                    catch
                    {
                        StopSchedulingTrials();
                        throw;
                    }
                }

                await RunLibraryTaskAsync(queue, template, itemsForTask, RunTrialAsync, token, () => stopBenchmarkSuite);
            }

            StopBenchmarkClock();
            var done = Volatile.Read(ref benchmarkDoneCount);
            var passed = Volatile.Read(ref benchmarkPassedCount);
            RunUi.BenchmarkRunStatus.Text = stopBenchmarkSuite && done < totalPlanned
                ? $"Prueba detenida. {done} de {totalPlanned} corridas guardadas (cola restante conservada para reanudar)."
                : $"{done} de {totalPlanned} {(done == 1 ? "corrida guardada" : "corridas guardadas")}.";
            project = next?.AfterLibrary(stopBenchmarkSuite || closing, token);
            pendingCompletion = done == totalPlanned && next == null;
            if (project == null)
            {
                if (next != null)
                    RunUi.BenchmarkRunStatus.Text += stopBenchmarkSuite
                        ? " El proyecto quedó sin iniciar." : " No se inició el proyecto porque faltan entregas de Biblioteca.";
                NotifyBenchmarkSuiteFinished(done, totalPlanned, passed, stopBenchmarkSuite && (next != null || done < totalPlanned));
            }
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
            liveTrialTrackers = [];
            SetBenchmarkRunnerState(false);
            RenderLiveProgressStrip();

            RefreshPendingQueueBanner();
            UpdateBenchmarkControls();
            if (MountedBenchmarks?.Library.Community.IsVisible == true) community?.Refresh();
            else if (project == null && activePage == "benchmarks")
            {
                // No interrumpir al usuario si ya está revisando otra corrida o cambió de página.
                if (pendingCompletion && BenchmarksUi.BmRunTab.IsSelected) OpenBenchmarkLibrary();
                else RenderBenchmarks();
            }
        }

        if (project != null)
        {
            var view = BenchmarksUi;
            view.SetCombined(false);
            if (view.BmRunTab.IsSelected) view.BmLabTab.IsSelected = true;
            await labEditor.RunPreparedAsync(project);
            if (closing) return;
            // Reuse the same draft when returning from the project review.
            if (view.BmLabTab.IsSelected) view.BmRunTab.IsSelected = true;
            view.SetCombined(true);
            RunUi.ShowPreparation();
            pendingCompletion = true;
            if (activePage == "benchmarks") RenderBenchmarks();
        }
    }

    private bool HasConcurrentLocalActivity(ProviderKind provider, string pool, DateTimeOffset from, DateTimeOffset to)
    {
        var (interactions, analytics) = Dispatcher.Invoke(() =>
            (providers[provider].CurrentInteractions, providers[provider].CurrentAnalytics));
        return BenchmarkQuota.HasLocalActivity(interactions, analytics, pool, from, to);
    }

    private void SetBenchmarkRunnerState(bool running)
    {
        benchmarkSuiteRunning = running;
        RunUi.SetRunning(running);
        RunUi.BenchmarkRunProgress.Visibility = VisibleWhen(running);
        RunUi.BenchmarkSignal.Visibility = VisibleWhen(running);
        RunUi.BenchmarkLogTitle.Text = running ? "Registro en vivo" : "Registro de la prueba";
        if (running)
        {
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
        RunUi.ExecutionPicker.RoundsInput.IsEnabled = RunUi.BenchmarkCustomPanel.IsEnabled = !running;
        RunUi.BenchmarkQueuePanel.IsEnabled = !running;
        RunUi.ExecutionPicker.TimeSlot.IsEnabled = !running;
        AgentNavigation.IsEnabled = !running;
        RunUi.BenchmarkPauseAllButton.IsEnabled = RunUi.BenchmarkStopButton.IsEnabled = RunUi.BenchmarkCancelButton.IsEnabled = running;
        RunUi.BenchmarkPauseAllButton.Visibility = RunUi.BenchmarkStopButton.Visibility = RunUi.BenchmarkCancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        UpdateBenchmarkBadge();
        if (IsVersusVisible) RenderVersus();
        else UpdateBenchmarkControls();
    }

    private void StopSchedulingTrials()
    {
        if (stopBenchmarkSuite) return;
        stopBenchmarkSuite = true;
        benchmarkAllPaused = false;
        foreach (var tr in liveTrialTrackers.Where(t => t.PausedByUser || t.State == "paused"))
        {
            tr.PausedByUser = false;
            if (tr.State == "paused") tr.State = "running";
            SyncTrialPauseFlag(tr, false);
        }
        ResumeQuotaWaits();
        RunUi.BenchmarkPauseAllButton.IsEnabled = RunUi.BenchmarkStopButton.IsEnabled = false;
    }

    private void StopBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        StopSchedulingTrials();
        SetBenchmarkLivePhase("La tanda se detendrá al terminar y guardar las corridas en curso.");
    }

    private void CancelBenchmarkAttempt(object sender, RoutedEventArgs e)
    {
        StopSchedulingTrials();
        RunUi.BenchmarkCancelButton.IsEnabled = false;
        SetBenchmarkLivePhase("Cancelando las corridas en curso y cerrando sus subprocesos…");
        try { benchmarkCancelCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}

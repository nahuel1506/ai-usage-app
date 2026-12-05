using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AIUsage.Core.Config;
using AIUsage.Core.Json;
using AIUsage.Core.Models;
using AIUsage.Modules.Benchmarks.Domain;
using AIUsage.Modules.Benchmarks.Execution;
using AIUsage.Modules.Benchmarks.Storage;
using AIUsage.Modules.Collection;
using AIUsage.Presentation.Shared;
using static AIUsage.Core.Formatting.Formatters;
using SkillMode = AIUsage.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace AIUsage;

/// <summary>
/// Thin WPF presentation layer for configuring and monitoring benchmark runs.
/// All process execution, Harbor/Native orchestration, prerequisite discovery, and quota verification
/// are decoupled into BenchmarkExecutionService.
/// </summary>
public partial class MainWindow
{
    private bool benchmarkSuiteRunning;
    private bool stopBenchmarkSuite;
    private CancellationTokenSource? benchmarkCancelCts;
    private string? benchmarkSkillsFolder;
    private SkillCheckItem[] benchmarkSkillItems = [];
    private bool updatingSkillGroupPicker;
    private readonly Queue<string> benchmarkLogLines = new();
    private System.Windows.Threading.DispatcherTimer? benchmarkElapsedTimer;
    private DateTimeOffset benchmarkRunStartedAt;
    private volatile string benchmarkLivePhase = "";

    private async void ReloadBenchmarkModels(object sender, RoutedEventArgs e)
    {
        try { await EnsureVersusCatalogsAsync(reload: true); }
        catch (Exception error)
        {
            App.LogCrash("ReloadBenchmarkModels", error);
            NotifyRecoverableError(error);
        }
    }

    private void SelectBenchmarkRepetitions(object sender, RoutedEventArgs e) => UpdateBenchmarkControls();

    private SkillOption[] GetSelectedBenchmarkSkills() =>
        benchmarkSkillItems.Where(item => item.IsSelected).Select(item => item.Skill).ToArray();

    private void SelectBenchmarkSkillMode(object sender, SelectionChangedEventArgs e)
    {
        if (RunUi.BenchmarkSkillPickerPanel is null) return;
        var needsSkill = SelectedSkillMode != SkillMode.Without;
        RunUi.BenchmarkSkillPickerPanel.Visibility = needsSkill ? Visibility.Visible : Visibility.Collapsed;
        if (needsSkill && benchmarkSkillItems.Length == 0)
            LoadBenchmarkSkills();
        UpdateBenchmarkControls();
    }

    private void ToggleBenchmarkSkillCheck(object sender, RoutedEventArgs e)
    {
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void SelectAllBenchmarkSkills(object sender, RoutedEventArgs e)
    {
        foreach (var item in benchmarkSkillItems) item.IsSelected = true;
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void ClearBenchmarkSkills(object sender, RoutedEventArgs e)
    {
        foreach (var item in benchmarkSkillItems) item.IsSelected = false;
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void SelectBenchmarkSkillGroup(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSkillGroupPicker || RunUi.BenchmarkSkillGroupPicker.SelectedItem is not string chosen) return;
        if (chosen == "Elegir grupo…") return;
        var groupName = chosen.Split(" (")[0];
        foreach (var item in benchmarkSkillItems)
            item.IsSelected = string.Equals(item.Group, groupName, StringComparison.OrdinalIgnoreCase);
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void ReloadBenchmarkSkills(object sender, RoutedEventArgs e) => LoadBenchmarkSkills();

    private void SelectBenchmarkSkillsFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Elegí la carpeta raíz donde están tus skills (archivos SKILL.md)",
        };
        if (dialog.ShowDialog(this) == true && Directory.Exists(dialog.FolderName))
        {
            benchmarkSkillsFolder = dialog.FolderName;
            LoadBenchmarkSkills();
        }
    }

    private void LoadBenchmarkSkills()
    {
        if (RunUi.BenchmarkSkillsList is null) return;
        var prevSelected = new HashSet<string>(
            benchmarkSkillItems.Where(i => i.IsSelected).Select(i => i.Skill.FilePath),
            StringComparer.OrdinalIgnoreCase);
        var skills = BenchmarkStore.DiscoverSkills(benchmarkSkillsFolder);
        var hasPrev = benchmarkSkillItems.Length > 0;
        var hasIngenieria = skills.Any(s => string.Equals(s.Group, "ingenieria", StringComparison.OrdinalIgnoreCase));
        benchmarkSkillItems = skills.Select(s => new SkillCheckItem(
            s,
            hasPrev ? prevSelected.Contains(s.FilePath)
                : hasIngenieria ? string.Equals(s.Group, "ingenieria", StringComparison.OrdinalIgnoreCase) : true
        )).ToArray();

        RunUi.BenchmarkSkillsList.ItemsSource = benchmarkSkillItems;

        updatingSkillGroupPicker = true;
        try
        {
            var groups = new List<string> { "Elegir grupo…" };
            groups.AddRange(skills
                .GroupBy(s => s.Group, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, TextOrder)
                .Select(g => $"{g.Key} ({g.Count()})"));
            RunUi.BenchmarkSkillGroupPicker.ItemsSource = groups.ToArray();
            RunUi.BenchmarkSkillGroupPicker.SelectedIndex = 0;
        }
        finally { updatingSkillGroupPicker = false; }

        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void UpdateBenchmarkSkillSummary()
    {
        var all = benchmarkSkillItems.Select(i => i.Skill).ToArray();
        var chosen = GetSelectedBenchmarkSkills();
        if (RunUi.BenchmarkSkillStatus is not null)
        {
            RunUi.BenchmarkSkillStatus.Text = all.Length == 0
                ? "No se encontraron archivos SKILL.md. Elegí una carpeta con skills."
                : chosen.Length == 0
                    ? "Marcá al menos una skill para ejecutar."
                    : $"{chosen.Length} de {all.Length} seleccionadas";
        }
    }

    private void UpdateBenchmarkControls()
    {
        UpdateAppUpdateButton();
        if (RunUi.BenchmarkRunButton is null || RunUi.BenchmarkPlanText is null || RunUi.VersusParallelCheck is null) return;
        var task = RunUi.BenchmarkTaskPicker.SelectedItem as TaskTemplate;
        var options = ConfiguredVersusOptions();
        var ready = options.Length == versusSlots.Count && options.All(option => CanRunProvider(option.Provider));
        var unique = options.DistinctBy(option => option.Key, StringComparer.OrdinalIgnoreCase).Count() == options.Length;
        var includesAntigravity = options.Any(o => o.Provider == ProviderKind.Antigravity);
        var supportsModels = task?.SupportsAntigravity != false || !includesAntigravity;
        var hasSkills = SelectedSkillMode == SkillMode.Without || GetSelectedBenchmarkSkills().Length > 0;
        var rounds = Math.Max(1, RunUi.BenchmarkRepetitions.SelectedIndex + 1);
        var count = options.Length * rounds * (SelectedSkillMode == SkillMode.Compare ? 2 : 1);

        if (RunUi.VersusContenderCountText is not null)
            RunUi.VersusContenderCountText.Text = versusSlots.Count == 1
                ? "1 modelo"
                : $"{versusSlots.Count} competidores";
        RunUi.BenchmarkReload.IsEnabled = !loadingVersusCatalogs && !benchmarkSuiteRunning;
        var independentPools = options.Select(option => (option.Provider, option.QuotaPool.ToLowerInvariant())).Distinct().Count();
        var canParallel = task?.UsesDocker == false && independentPools > 1;
        RunUi.VersusParallelCheck.Visibility = canParallel ? Visibility.Visible : Visibility.Collapsed;
        RunUi.VersusParallelCheck.IsEnabled = !benchmarkSuiteRunning;

        RunUi.BenchmarkRunButton.IsEnabled = !benchmarkSuiteRunning && !loadingVersusCatalogs && !applyingUpdate && !closing
            && task?.CanRunIsolated == true && ready && unique && supportsModels && hasSkills;
        RunUi.BenchmarkRunButton.Content = count > 1 && ready && unique ? $"Ejecutar {count} corridas" : "Ejecutar prueba";
        RunUi.BenchmarkPlanText.Text = loadingVersusCatalogs ? "Buscando modelos disponibles…"
            : !agyAvailable && providers[ProviderKind.Antigravity].Detected && !providers[ProviderKind.Codex].Detected
                ? "Instalá el lector de Antigravity desde Resumen para ejecutar pruebas."
            : !ready ? "Elegí un modelo disponible por configuración. Si falta, actualizá los modelos."
            : !unique ? "Elegí un modelo o esfuerzo distinto para cada competidor."
            : !supportsModels ? "Esta tarea requiere Codex."
            : !hasSkills ? "Marcá al menos una skill para ejecutar."
            : task?.UsesDocker == true && includesAntigravity
                ? options.Any(option => option.Provider == ProviderKind.Codex)
                    ? "Docker · Antigravity entrega código en una respuesta. Codex trabaja en el contenedor."
                    : "Docker · Antigravity entrega código en una respuesta."
            : task?.UsesDocker == true ? $"Docker · límite local de {AppConfig.Current.Benchmarks.HarborAttemptTimeout.TotalHours:0.#} h por corrida"
            : count > 1 ? canParallel && RunUi.VersusParallelCheck.IsChecked == true
                ? "En serie dentro de cada grupo de cuota."
                : "En serie para aislar las lecturas de cuota."
            : "";
    }

    private void StartBenchmarkClock(string initialPhase)
    {
        benchmarkRunStartedAt = DateTimeOffset.UtcNow;
        benchmarkLivePhase = initialPhase;
        benchmarkElapsedTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        benchmarkElapsedTimer.Tick -= UpdateBenchmarkClockTick;
        benchmarkElapsedTimer.Tick += UpdateBenchmarkClockTick;
        benchmarkElapsedTimer.Start();
        UpdateBenchmarkClockTick(null, EventArgs.Empty);
    }

    private void StopBenchmarkClock() => benchmarkElapsedTimer?.Stop();

    private void SetBenchmarkLivePhase(string phase)
    {
        benchmarkLivePhase = phase;
        Dispatcher.InvokeAsync(() => UpdateBenchmarkClockTick(null, EventArgs.Empty));
    }

    private void UpdateBenchmarkClockTick(object? sender, EventArgs e)
    {
        if (!benchmarkSuiteRunning) return;
        var elapsed = DateTimeOffset.UtcNow - benchmarkRunStartedAt;
        var time = elapsed.ToString(elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");
        RunUi.BenchmarkRunStatus.Text = $"[{time}] {benchmarkLivePhase}";
    }

    private void AppendBenchmarkLog(string line, string? prefix = null)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var trimmed = line.TrimEnd();
        var isPhase = trimmed.StartsWith("[FASE]", StringComparison.Ordinal)
            || trimmed.StartsWith("[PASO", StringComparison.Ordinal)
            || trimmed.StartsWith("[TURNO", StringComparison.Ordinal)
            || trimmed.StartsWith("[EVAL]", StringComparison.Ordinal)
            || trimmed.StartsWith("[SKILL]", StringComparison.Ordinal);
        var display = string.IsNullOrEmpty(prefix) ? trimmed : $"{prefix} {trimmed}";
        if (isPhase) benchmarkLivePhase = display;
        var stamped = $"[{DateTime.Now:HH:mm:ss}] {display}";
        Dispatcher.InvokeAsync(() =>
        {
            benchmarkLogLines.Enqueue(stamped);
            while (benchmarkLogLines.Count > 180) benchmarkLogLines.Dequeue();
            RunUi.BenchmarkLogBox.Text = string.Join("\n", benchmarkLogLines);
            RunUi.BenchmarkLogBox.ScrollToEnd();
            UpdateBenchmarkClockTick(null, EventArgs.Empty);
        });
    }

    private void ClearBenchmarkLog()
    {
        benchmarkLogLines.Clear();
        RunUi.BenchmarkLogBox.Text = "";
    }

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
        GetCollector: GetOrCreateCollector);

    private Collector GetOrCreateCollector(ProviderKind provider) =>
        providers[provider].Collector ?? new Collector(provider);

    private void ApplyFreshQuotaAfterBenchmark(ProviderKind provider, QuotaSample sample)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!providers.TryGetValue(provider, out var state)) return;
            UpdateProviderLiveBadges(state, sample);
            RenderOverviewProvider(state, sample);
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

    private async void RunBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        if (!RunUi.BenchmarkRunButton.IsEnabled || RunUi.BenchmarkTaskPicker.SelectedItem is not TaskTemplate template) return;

        CustomBenchmarkSpec? customSpec = null;
        if (template.IsCustom)
        {
            try { customSpec = ReadCustomBenchmarkSpec(); }
            catch (InvalidOperationException error) { RunUi.BenchmarkRunStatus.Text = error.Message; return; }
        }

        var skillMode = SelectedSkillMode;
        var selectedSkills = skillMode == SkillMode.Without ? [] : GetSelectedBenchmarkSkills();
        var rounds = RunUi.BenchmarkRepetitions.SelectedIndex + 1;
        var options = ConfiguredVersusOptions();
        var schedule = VersusEngine.BuildSchedule(options, skillMode, rounds);
        var batchId = "bm-" + Guid.NewGuid().ToString("N");
        var pools = schedule.GroupBy(trial => (trial.Option.Provider, trial.Option.QuotaPool.ToLowerInvariant())).ToArray();
        var parallel = !template.UsesDocker && RunUi.VersusParallelCheck.IsChecked == true && pools.Length > 1;
        var hooks = CreateBenchmarkHooks();

        stopBenchmarkSuite = false;
        benchmarkCancelCts = new CancellationTokenSource();
        var token = benchmarkCancelCts.Token;
        var stagedRoot = Path.Combine(Path.GetTempPath(), "aiusage-benchmark-" + Guid.NewGuid().ToString("N"));
        plannedBatchId = selectedVersusBatchId = batchId;
        plannedTrials = schedule;
        versusScopeMode = "race";
        ClearBenchmarkLog();
        SetBenchmarkRunnerState(true);
        StartBenchmarkClock($"Preparando {schedule.Length} {(schedule.Length == 1 ? "corrida" : "corridas")}…");

        var done = 0;
        try
        {
            Directory.CreateDirectory(stagedRoot);
            AppendBenchmarkLog($"{customSpec?.TaskId ?? template.Id} · {schedule.Length} corridas · "
                + (parallel ? $"{pools.Length} grupos de cuota en paralelo" : "Ejecución en serie"));
            var prereqs = await BenchmarkExecutionService.PreparePrereqsAsync(
                options.Any(o => o.Provider == ProviderKind.Codex),
                options.Any(o => o.Provider == ProviderKind.Antigravity),
                template, stagedRoot, hooks, token);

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

            async Task RunLaneAsync(IEnumerable<PlannedTrial> lane)
            {
                try
                {
                    foreach (var trial in lane)
                    {
                        token.ThrowIfCancellationRequested();
                        if (stopBenchmarkSuite) return;
                        var option = trial.Option;
                        var letter = VersusEngine.SlotLetters[trial.Slot];
                        var stepTag = $"Ronda {trial.Round}/{rounds} · {letter} · {option.Model} ({option.EffortLabel})";
                        var skillTag = trial.WithSkills ? "Con skills" : "Sin skills";
                        var ctx = new BenchmarkAttemptContext(
                            option.Provider, option.QuotaPool, option.Model, option.EffortRaw, option.EffortLabel, option.VariantId!,
                            options.Length == 1 ? "Suite" : "Versus",
                            template, customSpec, trial.WithSkills ? skillsDir : null,
                            trial.WithSkills ? skillsLabel ?? skillTag : skillTag, trial.WithSkills ? skillsHash : null,
                            $"bm-{Guid.NewGuid():N}", $"{stepTag} · {skillTag}", stagedRoot,
                            prereqs.HarborTaskDir, prereqs.HarborTaskRef, prereqs.UvxPath,
                            prereqs.CodexBinary, prereqs.CodexAuthPath, prereqs.AgyBinary, prereqs.AgyVersion,
                            batchId, $"[{letter} · {skillTag}]", new BenchmarkTrial(trial.Slot, trial.Round, rounds, skillMode == SkillMode.Compare));

                        var result = await BenchmarkExecutionService.ExecuteSingleAttemptAsync(ctx, hooks, token);
                        done++;
                        var outcome = result.Passed switch { true => "Aprobada", false => "Falló", _ => result.RunStatus ?? "Sin evaluar" };
                        var score = result.Evaluation is { Completed: { } completed, Total: > 0 }
                            ? $" · {completed}/{result.Evaluation.Total} tests" : "";
                        var usage = FormatBenchmarkQuota(result.Attempt);
                        AppendBenchmarkLog($"{stepTag} · {outcome}{score}" + (usage.Length > 0 ? $" · {usage}" : ""),
                            ctx.LogPrefix);
                        if (IsVersusVisible) RenderVersus();
                    }
                }
                catch
                {
                    stopBenchmarkSuite = true;
                    throw;
                }
            }

            if (parallel) await Task.WhenAll(pools.Select(RunLaneAsync));
            else await RunLaneAsync(schedule);

            StopBenchmarkClock();
            RunUi.BenchmarkRunStatus.Text = stopBenchmarkSuite && done < schedule.Length
                ? $"Prueba detenida. {done} de {schedule.Length} corridas guardadas."
                : $"{done} de {schedule.Length} {(done == 1 ? "corrida guardada" : "corridas guardadas")}.";
        }
        catch (OperationCanceledException)
        {
            StopBenchmarkClock();
            var reason = token.IsCancellationRequested ? "Prueba cancelada." : "El intento agotó el tiempo.";
            AppendBenchmarkLog(reason);
            RunUi.BenchmarkRunStatus.Text = $"{reason} {done} de {schedule.Length} corridas completadas.";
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
            try { if (Directory.Exists(stagedRoot)) Directory.Delete(stagedRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            benchmarkCancelCts.Dispose();
            benchmarkCancelCts = null;
            SetBenchmarkRunnerState(false);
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
        RunUi.BenchmarkTaskPicker.IsEnabled = RunUi.BenchmarkRepetitions.IsEnabled = RunUi.BenchmarkCustomPanel.IsEnabled = !running;
        RunUi.BenchmarkSkillMode.IsEnabled = RunUi.BenchmarkSkillPickerPanel.IsEnabled = !running;
        ActivityUi.ActProvCodexBtn.IsEnabled = ActivityUi.ActProvAgBtn.IsEnabled = !running;
        RunUi.BenchmarkStopButton.IsEnabled = RunUi.BenchmarkCancelButton.IsEnabled = running;
        RunUi.BenchmarkStopButton.Visibility = RunUi.BenchmarkCancelButton.Visibility = RunUi.BenchmarkRunProgress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (BenchmarkNavBadge is not null)
            BenchmarkNavBadge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (IsVersusVisible) RenderVersus();
        else UpdateBenchmarkControls();
    }

    private void StopBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        RunUi.BenchmarkStopButton.IsEnabled = false;
        RunUi.BenchmarkRunStatus.Text = "La serie se detendrá al terminar y guardar el intento actual.";
    }

    private void CancelBenchmarkAttempt(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        RunUi.BenchmarkStopButton.IsEnabled = RunUi.BenchmarkCancelButton.IsEnabled = false;
        RunUi.BenchmarkRunStatus.Text = "Cancelando intento en curso y cerrando subprocesos…";
        try { benchmarkCancelCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}

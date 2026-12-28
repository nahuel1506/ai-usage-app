using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;
using static QuotaLab.Core.Formatting.Formatters;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab;

/// <summary>
/// Core state, persisted preferences, configuration controls (rounds, timeouts, quota pause),
/// and runtime dependency banner for the Benchmark Runner tab.
/// Companion partials: QueueAndSkills, LiveUi, Execution.
/// </summary>
public partial class MainWindow
{
    private bool benchmarkSuiteRunning;
    private bool stopBenchmarkSuite;
    private volatile bool benchmarkAllPaused;
    private CancellationTokenSource? benchmarkCancelCts;
    private readonly HashSet<TaskCompletionSource> quotaWaits = [];
    private string? benchmarkSkillsFolder;
    private Dictionary<string, SkillOption>? benchmarkSkillsByPath;
    private bool restoringBenchmarkPrefs;
    private bool benchmarkPrefsRestored;
    private bool versusSlotsRestored;
    private int benchmarkRoundsValue = 1;
    private int benchmarkTimeoutMinutesValue = 60;
    private int benchmarkTotalPlanned;
    private int benchmarkDoneCount;
    private int benchmarkPassedCount;
    private int benchmarkFailedCount;
    private LiveTrialTracker[] liveTrialTrackers = [];
    private readonly Queue<string> benchmarkLogLines = new();
    private System.Windows.Threading.DispatcherTimer? benchmarkElapsedTimer;
    private DateTimeOffset benchmarkRunStartedAt;
    private volatile string benchmarkLivePhase = "";
    private string? activeBenchmarkDepIssueId;

    private void RestoreBenchmarkPreferences()
    {
        if (benchmarkPrefsRestored) return;
        benchmarkPrefsRestored = true;
        var bm = AppSettings.Load().Benchmarks;
        benchmarkSkillsFolder ??= bm.SkillsFolder;
        restoringBenchmarkPrefs = true;
        try
        {
            if (bm.Rounds is >= 1) benchmarkRoundsValue = bm.Rounds.Value;
            RunUi.ExecutionPicker.Parallelism = bm.Parallelism;
            if (RunUi.BenchmarkRoundsInput is not null)
                RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);

            var timeout = bm.NativeTimeoutSeconds is 0 or >= 300 and <= 21600
                ? bm.NativeTimeoutSeconds.Value
                : AppConfig.Current.Benchmarks.NativeAgentTimeoutSeconds;
            if (timeout == 0) SelectTimeoutPresetByTag("0");
            else
            {
                benchmarkTimeoutMinutesValue = Math.Clamp(timeout / 60, 5, 360);
                if (!SelectTimeoutPresetByTag((benchmarkTimeoutMinutesValue * 60).ToString(CultureInfo.InvariantCulture)))
                {
                    SelectTimeoutPresetByTag("custom");
                    RunUi.BenchmarkTimeoutInput.Text = benchmarkTimeoutMinutesValue.ToString(CultureInfo.InvariantCulture);
                }
            }

            if (RunUi.BenchmarkQuotaPauseCheck is not null)
                RunUi.BenchmarkQuotaPauseCheck.IsChecked = bm.QuotaPauseEnabled;

            TrySelectPreset(RunUi.BenchmarkQuotaPausePct, bm.QuotaPauseThresholdPct.ToString(CultureInfo.InvariantCulture));

            if (bm.LeaderboardSkillIndex is >= 0 and <= 2 && ResultsUi.BenchmarkFilterSkill is not null)
                ResultsUi.BenchmarkFilterSkill.SelectedIndex = bm.LeaderboardSkillIndex.Value;
            if (bm.LeaderboardMinRunsIndex is >= 0 and <= 1 && ResultsUi.BenchmarkFilterMinRuns is not null)
                ResultsUi.BenchmarkFilterMinRuns.SelectedIndex = bm.LeaderboardMinRunsIndex.Value;
            if (bm.LeaderboardAxis is "5h" or "week" or "api" or "time")
            {
                benchmarkAxisMode = bm.LeaderboardAxis;
                if (benchmarkAxisMode is "5h" or "week") lastBenchmarkQuotaWindow = benchmarkAxisMode;
                UpdateBenchmarkAxisButtons();
            }
            if (bm.LeaderboardPareto.HasValue && ResultsUi.BmParetoCheck is not null)
            {
                benchmarkShowPareto = bm.LeaderboardPareto.Value;
                ResultsUi.BmParetoCheck.IsChecked = benchmarkShowPareto;
            }
        }
        finally
        {
            restoringBenchmarkPrefs = false;
        }
    }

    private void SaveBenchmarkPreferences()
    {
        if (restoringBenchmarkPrefs || !IsLoaded) return;
        var tasks = SelectedExecutionTasks();
        var taskId = tasks.Length == 1 ? tasks[0].Id : null;
        var queuedIds = tasks.Where(t => !t.IsCustom).Select(t => t.Id).ToArray();
        var timeoutSec = SelectedNativeTimeoutSeconds();
        var qpEnabled = RunUi.BenchmarkQuotaPauseCheck?.IsChecked == true;
        var qpThreshold = SelectedQuotaPauseThresholdPct();
        var savedSlots = ConfiguredVersusSlotEntries()
            .Select(s => new AppSettings.SavedVersusSlot(
                s.Option.Provider.ToString(),
                s.Option.Model,
                s.Option.EffortRaw,
                (int)s.Slot.SkillMode,
                s.Slot.SkillPaths.Count > 0 ? s.Slot.SkillPaths.ToArray() : null))
            .ToArray();
        var lbTask = ResultsUi.BenchmarkFilterTask?.SelectedItem as string;
        var lbSkill = ResultsUi.BenchmarkFilterSkill?.SelectedIndex ?? 0;
        var lbMin = ResultsUi.BenchmarkFilterMinRuns?.SelectedIndex ?? 0;

        AppSettings.Update(s =>
        {
            if (RunUi.BenchmarkQueuePanel.Catalog.Length > 0)
            {
                s.Benchmarks.LastTaskId = taskId;
                s.Benchmarks.QueuedTaskIds = RunUi.BenchmarkQueuePanel.CustomSelected ? null : queuedIds;
            }
            s.Benchmarks.NativeTimeoutSeconds = timeoutSec;
            s.Benchmarks.Rounds = benchmarkRoundsValue;
            s.Benchmarks.Parallelism = RunUi.ExecutionPicker.Parallelism;
            s.Benchmarks.QuotaPauseEnabled = qpEnabled;
            s.Benchmarks.QuotaPauseThresholdPct = qpThreshold;
            if (versusSlotsRestored && !LoadingVersusCatalogs && savedSlots.Length == versusSlots.Count && !unresolvedDraft)
                s.Benchmarks.VersusSlots = savedSlots;
            s.Benchmarks.LeaderboardTask = lbTask;
            s.Benchmarks.LeaderboardSkillIndex = lbSkill;
            s.Benchmarks.LeaderboardMinRunsIndex = lbMin;
            s.Benchmarks.LeaderboardAxis = benchmarkAxisMode;
            s.Benchmarks.LeaderboardPareto = benchmarkShowPareto;
        });
    }

    private void TryRestoreSavedVersusSlots(VersusOption[] available)
    {
        if (versusSlotsRestored || available.Length == 0) return;
        versusSlotsRestored = true;
        var saved = AppSettings.Load().Benchmarks.VersusSlots;
        versusSlots.Clear();
        if (saved == null)
        {
            var initial = available.OrderBy(o => o.PriceOnly)
                .ThenByDescending(o => o.Provider == Current.Kind)
                .ThenByDescending(o => o.EffortRaw == "medium").First();
            versusSlots.Add(new() { OptionKey = initial.Key });
            return;
        }
        // Preservar también las selecciones ausentes. Se reactivan si el proveedor vuelve
        // al catálogo y bloquean el inicio si todavía falta algún modelo o skill.
        foreach (var entry in saved)
        {
            var key = $"{entry.Provider}|{entry.ModelId}|{NormalizeEffortKey(entry.EffortRaw)}";
            if (entry.SkillMode > (int)SkillMode.Without && entry.SkillPaths is not { Length: > 0 })
            {
                InvalidateDraft("Faltan las skills de la selección anterior. Elegí la configuración para esta prueba.");
                return;
            }
            var slot = new VersusSlotState { OptionKey = key };
            slot.SetSkills(entry.SkillPaths ?? [], compareAB: entry.SkillMode == (int)SkillMode.Compare);
            if (!versusSlots.Any(m => m.OptionKey == slot.OptionKey &&
                string.Equals(m.CanonicalSkillKey(), slot.CanonicalSkillKey(), StringComparison.OrdinalIgnoreCase)))
                versusSlots.Add(slot);
        }
    }

    private void ToggleBenchmarkQuotaPause(object sender, RoutedEventArgs e)
    {
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private void SelectBenchmarkQuotaPausePct(object sender, SelectionChangedEventArgs e)
    {
        if (restoringBenchmarkPrefs) return;
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private void ResumeBenchmarkQuotaWait(object sender, RoutedEventArgs e)
    {
        ResumeQuotaWaits();
    }

    private void ResumeQuotaWaits()
    {
        foreach (var wait in quotaWaits) wait.TrySetResult();
    }

    private int SelectedQuotaPauseThresholdPct()
    {
        if (RunUi.BenchmarkQuotaPausePct?.SelectedValue is string raw
            && int.TryParse(raw, out var pct) && pct is >= 5 and <= 50)
            return pct;
        return 15;
    }

    private async void ReloadBenchmarkModels(object sender, RoutedEventArgs e)
    {
        digestRuntime = null;
        benchmarkSkillsByPath = null;
        renderedPickerSignatures = [];
        try
        {
            await EnsureVersusCatalogsAsync(reload: true);
            labEditor?.InvalidateCatalog();
        }
        catch (Exception error)
        {
            App.LogCrash("ReloadBenchmarkModels", error);
            NotifyRecoverableError();
        }
    }

    private bool TryReadRounds(out int value) =>
        BenchmarkRounds.TryParse(RunUi.BenchmarkRoundsInput.Text, out value);

    private void StepBenchmarkRounds(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || sender is not Button { Tag: string raw } || !int.TryParse(raw, out var delta)) return;
        benchmarkRoundsValue = BenchmarkRounds.Step(TryReadRounds(out var value) ? value : 0, delta);
        RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private void EditBenchmarkRounds(object sender, TextChangedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkRoundsInput is null) return;
        if (TryReadRounds(out var parsed)) benchmarkRoundsValue = parsed;
        UpdateBenchmarkControls();
    }

    private void CommitBenchmarkRounds(object sender, RoutedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkRoundsInput is null || !TryReadRounds(out var rounds)) return;
        benchmarkRoundsValue = rounds;
        RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private static bool TrySelectPreset(ComboBox picker, string tag)
    {
        // Un valor antiguo o desconocido no debe vaciar la selección inicial.
        if (!picker.Items.OfType<ComboBoxItem>().Any(item => Equals(item.Tag, tag))) return false;
        picker.SelectedValue = tag;
        return true;
    }

    private bool SelectTimeoutPresetByTag(string tag)
    {
        if (!TrySelectPreset(RunUi.BenchmarkTimeoutPreset, tag)) return false;
        RunUi.BenchmarkTimeoutCustomBox.Visibility = VisibleWhen(tag == "custom");
        return true;
    }

    private void SelectBenchmarkTimeoutPreset(object sender, SelectionChangedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkTimeoutPreset?.SelectedValue is not string tag) return;
        var isCustom = tag == "custom";
        if (RunUi.BenchmarkTimeoutCustomBox is not null)
            RunUi.BenchmarkTimeoutCustomBox.Visibility = VisibleWhen(isCustom);
        if (isCustom && RunUi.BenchmarkTimeoutInput is not null)
        {
            RunUi.BenchmarkTimeoutInput.Text = benchmarkTimeoutMinutesValue.ToString(CultureInfo.InvariantCulture);
            RunUi.BenchmarkTimeoutInput.Focus();
            RunUi.BenchmarkTimeoutInput.SelectAll();
        }
        else if (int.TryParse(tag, out var sec) && sec >= 300)
        {
            benchmarkTimeoutMinutesValue = sec / 60;
        }
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private int SelectedNativeTimeoutSeconds()
    {
        var tag = RunUi.BenchmarkTimeoutPreset?.SelectedValue as string;
        if (tag == "0") return 0;
        if (tag != "custom" && int.TryParse(tag, out var presetSec) && presetSec >= 300)
            return presetSec;
        if (int.TryParse(RunUi.BenchmarkTimeoutInput?.Text?.Trim(), out var mins))
            return Math.Clamp(mins, 5, 360) * 60;
        return Math.Clamp(benchmarkTimeoutMinutesValue, 5, 360) * 60;
    }

    private void EditBenchmarkTimeout(object sender, TextChangedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkTimeoutInput is null) return;
        if (int.TryParse(RunUi.BenchmarkTimeoutInput.Text.Trim(), out var mins) && mins is >= 5 and <= 360)
            benchmarkTimeoutMinutesValue = mins;
        UpdateBenchmarkControls();
    }

    private void CommitBenchmarkTimeout(object sender, RoutedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkTimeoutInput is null) return;
        benchmarkTimeoutMinutesValue = Math.Clamp(SelectedNativeTimeoutSeconds() / 60, 5, 360);
        RunUi.BenchmarkTimeoutInput.Text = benchmarkTimeoutMinutesValue.ToString(CultureInfo.InvariantCulture);
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private void ChangeLibraryParallelism()
    {
        if (restoringBenchmarkPrefs || benchmarkSuiteRunning) return;
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private static bool UsesContainer(TaskTemplate task) => task.UsesDocker || task.IsHard51;

    private static string? ContainerNotice(IEnumerable<TaskTemplate> tasks) => tasks.Any(t => t.IsHard51)
        ? "Cada corrida simultánea necesita recursos de Docker. En HARD-51 cada contenedor puede usar hasta 4 GiB y 1 CPU."
        : tasks.Any(t => t.UsesDocker) ? "Cada corrida simultánea usa memoria y CPU adicionales en Docker." : null;

    private const string QueueTooLarge = "La cola es demasiado grande para la memoria disponible. Reducí las rondas, las pruebas o las configuraciones.";

    private static bool CanPrepareQueue(Int128 total, (VersusSlotState Slot, VersusOption Option)[] entries,
        int tasks, int rounds)
    {
        if (total > Array.MaxLength) return false;
        // The queue, live trackers and a second copy for atomic status updates coexist.
        // Also account for skill paths read back from JSON on every repetition.
        const int bytesPerTrial = 4096;
        var paths = entries.SelectMany(e => e.Slot.SkillPaths).Sum(p => 32L + 2L * p.Length);
        var estimated = total * bytesPerTrial + (Int128)tasks * rounds * paths;
        var available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes - GC.GetTotalMemory(false);
        return estimated <= available / 4;
    }

    // Each enabled comparison includes a baseline without skills. Do not schedule that
    // baseline twice, even when the corresponding sets of skills are different.
    private static string? RepeatedRun((VersusSlotState Slot, VersusOption Option)[] entries)
    {
        var firstRow = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entries.Length; i++)
        {
            var (slot, option) = entries[i];
            var letter = BenchmarkSlot.Label(i);
            var baseline = $"{option.Key}|";
            if (slot.SkillMode != SkillMode.With && !firstRow.TryAdd(baseline, letter))
                return $"{firstRow[baseline]} y {letter} repiten la corrida sin skills. Cambiá el esfuerzo o usá una sola comparación.";
            var withSkills = baseline + slot.CanonicalSkillKey();
            if (slot.SkillMode != SkillMode.Without && !firstRow.TryAdd(withSkills, letter))
                return $"{firstRow[withSkills]} y {letter} son idénticas. Cambiá el modelo, el esfuerzo o las skills.";
        }
        return null;
    }

    private void UpdateBenchmarkControls()
    {
        UpdateAppUpdateButton();
        if (MountedBenchmarks is null) return;
        var tasks = SelectedExecutionTasks();
        var primaryTask = tasks.FirstOrDefault();
        var anyDocker = tasks.Any(t => t.UsesDocker);
        var allDocker = tasks.Length > 0 && tasks.All(t => t.UsesDocker);
        var slotEntries = ConfiguredVersusSlotEntries();
        var slots = slotEntries.Select(e => (e.Option, e.Slot.SkillMode)).ToArray();
        var options = slotEntries.Select(e => e.Option).ToArray();
        var ready = slots.Length > 0 && slots.Length == versusSlots.Count && options.All(option => CanRunProvider(option.Provider));
        var missingSkills = AnySlotUsesSkills && versusSlots.Any(slot => slot.SkillPaths.Any(path => !AvailableBenchmarkSkills().ContainsKey(path)));
        var queueBlocked = primaryTask?.IsCustom != true && RunUi.PendingQueueBanner.Visibility == Visibility.Visible;
        var conflict = RepeatedRun(slotEntries);
        var unique = conflict is null;
        var includesAntigravity = options.Any(o => o.Provider == ProviderKind.Antigravity);
        var includesClaude = options.Any(o => o.Provider == ProviderKind.ClaudeCode);
        var supportsModels = tasks.All(t =>
            (!includesAntigravity || t.SupportsAntigravity) &&
            (!includesClaude || !t.UsesDocker));
        var validRounds = TryReadRounds(out var rounds);
        if (!validRounds) rounds = 0;
        RunUi.BenchmarkRoundsDecBtn.IsEnabled = !benchmarkSuiteRunning && rounds > 1;
        RunUi.BenchmarkRoundsIncBtn.IsEnabled = !benchmarkSuiteRunning && rounds < int.MaxValue;

        RunUi.Configurations.RefreshButton.IsEnabled = !LoadingVersusCatalogs && !benchmarkSuiteRunning;
        if (RunUi.BenchmarkTimeoutPreset is not null)
        {
            RunUi.BenchmarkTimeoutPreset.IsEnabled = !benchmarkSuiteRunning && !allDocker;
            RunUi.BenchmarkTimeoutPreset.ToolTip = allDocker
                ? $"Las tareas Docker usan su propio límite local de {AppConfig.Current.Benchmarks.HarborAttemptTimeout.TotalHours:0.#} h."
                : "Tiempo máximo por corrida nativa. El límite personalizado admite de 5 a 360 minutos.";
        }
        if (RunUi.BenchmarkTimeoutInput is not null)
            RunUi.BenchmarkTimeoutInput.IsEnabled = !benchmarkSuiteRunning && !allDocker;
        var comparisons = slots.LongCount(slot => slot.SkillMode == SkillMode.Compare);
        var sharesQuota = comparisons > 0 || BenchmarkExecutionPicker.SharesQuota(options);
        var perRound = slots.LongLength + comparisons;
        var parallel = perRound > 1 && RunUi.ExecutionPicker.Parallelism != 1;
        RunUi.ExecutionPicker.Update(perRound, !benchmarkSuiteRunning, sharesQuota,
            parallel ? ContainerNotice(tasks) : null);
        var notices = new List<string>();
        if (tasks.Any(t => t.IsHard51) && SelectedNativeTimeoutSeconds() is <= 0 or > 3000)
            notices.Add("HARD-51 admite hasta 50 min por corrida.");
        if (anyDocker)
            notices.Add($"Harbor usa {AppConfig.Current.Benchmarks.HarborAttemptTimeout.TotalHours:0.#} h por corrida.");
        RunUi.TimeoutNotice.Text = string.Join(" ", notices);
        RunUi.TimeoutNotice.Visibility = VisibleWhen(notices.Count > 0);
        var guide = BenchmarkGuideSummary.Create(tasks, slots, rounds);
        var fitsQueue = CanPrepareQueue(guide.Total, slotEntries, tasks.Length, rounds);
        RunUi.UpdateGuide(guide);
        var windows = CombineWindows(options.Select(option => providers[option.Provider].QuotaFor(
            option.QuotaPool == ProviderKindExtensions.UnknownPool ? null : option.QuotaPool)));
        var limit = windows.Both ? "5 h o semanal" : windows.WeeklyOnly ? "semanal" : "5 h";
        RunUi.QuotaPausePanel.Visibility = VisibleWhen(windows.Any);
        RunUi.BenchmarkQuotaPauseCheck.ToolTip = $"Se comprueba la cuota ({limit}) antes de cada corrida y se espera al próximo reinicio si hace falta.";
        RunUi.BenchmarkQuotaPauseCheck.IsEnabled = !benchmarkSuiteRunning && windows.Any;
        if (RunUi.BenchmarkQuotaPausePct is not null)
            RunUi.BenchmarkQuotaPausePct.IsEnabled = !benchmarkSuiteRunning && windows.Any && RunUi.BenchmarkQuotaPauseCheck?.IsChecked == true;

        RunUi.BenchmarkRunButton.IsEnabled = validRounds && fitsQueue && !benchmarkSuiteRunning && !LoadingVersusCatalogs && !applyingUpdate && !closing
            && tasks.Length > 0 && tasks.All(t => t.CanRunIsolated) && ready && unique && supportsModels && !missingSkills && !queueBlocked;
        RunUi.NativeTimeLimit.Visibility = VisibleWhen(!allDocker);
        var estimate = validRounds && fitsQueue && ready && unique && supportsModels && !benchmarkSuiteRunning && !LoadingVersusCatalogs
            ? EstimateBenchmarkUsage(slotEntries, tasks, rounds, windows)
            : null;
        RunUi.BenchmarkUsageEstimate.Text = estimate ?? "";
        RunUi.BenchmarkUsageEstimate.Visibility = VisibleWhen(estimate is not null);

        UpdateBenchmarkDepsBanner(tasks, options);

        RunUi.BenchmarkPlanText.Text = !validRounds ? BenchmarkRounds.InvalidMessage
            : !fitsQueue ? QueueTooLarge
            : LoadingVersusCatalogs ? "Buscando modelos disponibles…"
            : queueBlocked ? "Reanudá o descartá la tanda pendiente para iniciar otra."
            : missingSkills ? "Hay skills que ya no están disponibles. Revisá la selección."
            : tasks.Length == 0 ? "Marcá al menos una prueba para empezar."
            : providers[ProviderKind.Antigravity] is { Detected: true, ReaderAvailable: false }
                && providers.Values.Count(state => state.Detected) == 1
                ? "Instalá el lector de Antigravity desde Resumen para ejecutar pruebas."
            : slots.Length != versusSlots.Count && options.Length > 0 ? "Hay modelos que ya no están disponibles. Revisá la selección."
            : !ready ? "Marcá un nivel de esfuerzo en al menos un modelo disponible."
            : conflict is not null ? conflict
            : !supportsModels ? (includesClaude && anyDocker ? "Claude Code requiere tareas [Nativo] o [Personalizado] (sin Docker)." : "Esta tarea requiere Codex.")
            : primaryTask?.UsesDocker == true && tasks.Length == 1 && includesAntigravity
                ? options.Any(option => option.Provider == ProviderKind.Codex)
                    ? "Docker · Antigravity entrega código en una respuesta. Codex trabaja en el contenedor."
                    : "Docker · Antigravity entrega código en una respuesta."
            : tasks.Length > 1 && tasks.Any(t => t.IsHard51) ? "HARD-51 descarga cada caso al ejecutarlo."
            : "";
        RunUi.BenchmarkPlanText.Visibility = VisibleWhen(RunUi.BenchmarkPlanText.Text.Length > 0);
    }

    private BenchmarkRun[] estimateHistory = [];
    private ILookup<string, BenchmarkRun>? estimateByTask;
    private string? digestRuntime;
    private int digestRequest;
    private IReadOnlyDictionary<string, string>? taskDigests;

    private async Task RefreshTaskDigestsAsync(string python)
    {
        digestRuntime = python;
        var request = ++digestRequest;
        taskDigests = null;
        var token = lifetime.Token;
        IReadOnlyDictionary<string, string> digests;
        try
        {
            digests = await Task.Run(() => BenchmarkExecutionService.ReadTaskDigestsAsync(python, token), token);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            // A missing runtime, timeout or unreadable manifest must not select a historical version.
            digests = new Dictionary<string, string>();
        }
        if (closing || token.IsCancellationRequested || request != digestRequest || digestRuntime != python) return;
        taskDigests = digests;
        UpdateBenchmarkControls();
    }

    private string? EstimateBenchmarkUsage((VersusSlotState Slot, VersusOption Option)[] slotEntries,
        TaskTemplate[] tasks, int rounds, QuotaAvailability windows)
    {
        if (slotEntries.Length == 0 || tasks.Length == 0) return null;
        if (slotEntries.Any(entry => entry.Option.QuotaPool == ProviderKindExtensions.UnknownPool))
            return "Al modelo sin grupo identificado no se le asignará consumo de cuota.";
        if (!windows.Any) return null;
        const string noBasis = "Sin estimación de cuota · faltan lecturas comparables.";
        if (tasks.Any(t => t.IsCustom)) return "Sin estimación previa para tareas personalizadas.";
        if (estimateHistory.Length < 3) return noBasis;
        var python = cachedRuntimeDiagnostics?.FirstOrDefault(runtime => runtime.Id == "python")?.ExecutablePath;
        if (string.IsNullOrWhiteSpace(python)) return noBasis;
        if (digestRuntime != python) _ = RefreshTaskDigestsAsync(python);
        if (taskDigests is null) return "Comprobando las versiones de las tareas…";
        if (taskDigests.Count == 0) return "Sin estimación de cuota · no se pudo comprobar la versión de las tareas.";
        var slots = slotEntries.Select(e => (e.Option, e.Slot.SkillMode)).ToArray();
        var slotHashes = slotEntries.Select(e => e.Slot.SkillPaths.Count > 0
            ? BenchmarkStore.SkillsDigest(ResolveSlotSkills(e.Slot))
            : null).ToArray();
        var byTask = estimateByTask ??= estimateHistory.ToLookup(run => run.Task, StringComparer.OrdinalIgnoreCase);
        var groups = VersusEngine.BuildSchedule(slots, 1)
            .GroupBy(t => (t.Option.Provider, t.Option.QuotaPool)).ToArray();
        var parts = new List<string>();
        foreach (var group in groups)
        {
            var (provider, pool) = group.Key;
            var state = providers[provider];
            var limits = state.QuotaFor(pool);
            var plan = CurrentBenchmarkPlan(provider, pool);
            var label = groups.Length == 1 ? "" : (provider == ProviderKind.Antigravity ? Ui.PoolLabel(pool) : provider.DisplayName()) + " · ";
            if (string.IsNullOrWhiteSpace(plan) || !limits.Any)
            {
                parts.Add(label + "sin lecturas de cuota");
                continue;
            }
            // Cada grupo tiene su propio saldo. Una configuración sin muestra invalida el total de ese límite.
            var asOf = DateTimeOffset.UtcNow;
            var estimates = tasks.SelectMany(task => group.Select(trial =>
                BenchmarkUsageEstimate.ForTrial(byTask[task.Id], task.Id,
                    task.DigestKey is { } key ? taskDigests.GetValueOrDefault(key) : null, trial, plan,
                    trial.WithSkills && trial.Slot >= 0 && trial.Slot < slotHashes.Length ? slotHashes[trial.Slot] : null,
                    state.AccountScope, asOf))).ToArray();
            var totals = new List<string>();
            if (limits.HasFiveHours)
                totals.Add(estimates.All(e => e.FiveHours.HasValue)
                    ? $"{Percent(rounds * estimates.Sum(e => e.FiveHours!.Value))} de 5 h" : "5 h sin estimación");
            if (limits.HasWeekly)
                totals.Add(estimates.All(e => e.Week.HasValue)
                    ? $"{Percent(rounds * estimates.Sum(e => e.Week!.Value))} semanal" : "semanal sin estimación");
            parts.Add(label + string.Join(" · ", totals));
        }
        return $"Cuota estimada · {string.Join("   /   ", parts)}";
    }

    private void UpdateBenchmarkDepsBanner(TaskTemplate[] tasks, VersusOption[] options)
    {
        if (MountedBenchmarks is null) return;
        if (cachedRuntimeDiagnostics is null)
        {
            RunUi.BenchmarkDepsBanner.Visibility = Visibility.Collapsed;
            activeBenchmarkDepIssueId = null;
            if (!loadingRuntimeDiagnostics) _ = RefreshRuntimeDiagnosticsAsync(forceRefresh: false);
            return;
        }

        var hasNative = tasks.Any(t => !t.UsesDocker);
        var hasDocker = tasks.Any(t => t.UsesDocker);
        var needsPythonTask = tasks.Any(t => !t.UsesDocker && t.RequiresPython);
        var needsNodeTask = tasks.Any(t => !t.UsesDocker && t.RequiresNode);
        var includesCodex = options.Any(o => o.Provider == ProviderKind.Codex);

        var py = cachedRuntimeDiagnostics.FirstOrDefault(r => r.Id == "python");
        var node = cachedRuntimeDiagnostics.FirstOrDefault(r => r.Id == "node");
        var uv = cachedRuntimeDiagnostics.FirstOrDefault(r => r.Id == "uv");
        var docker = cachedRuntimeDiagnostics.FirstOrDefault(r => r.Id == "docker");

        string? depId = null;
        string title = "";
        string detail = "";
        string installLabel = "";
        bool canInstall = false;

        if (hasNative && py is { Detected: false })
        {
            depId = "python";
            title = "Falta Python 3 para ejecutar pruebas nativas";
            detail = "El runner nativo y las tareas Python necesitan Python 3. Podés instalar una versión portable aislada (~21 MB, SHA-256) sin tocar tu sistema.";
            installLabel = "Instalar Python portable";
            canInstall = true;
        }
        else if (needsPythonTask && includesCodex && py is { Detected: true, ReadyForCodexSandbox: false })
        {
            depId = "python";
            title = "Python restringido en el sandbox de Codex";
            detail = $"Tu Python ({py.ExecutablePath}) no tiene permiso de lectura para CodexSandboxUsers. Instalá Python 3.12 portable aislado (~21 MB, sin tocar tu Python actual) o elegí otra instalación.";
            installLabel = "Instalar Python portable";
            canInstall = true;
        }
        else if (needsNodeTask && node is { Detected: false })
        {
            depId = "node";
            title = "Falta Node.js para esta tarea";
            detail = "Esta prueba ejecuta y evalúa código en Node.js. Podés instalar Node.js LTS portable aislado (~30 MB, SHA-256) en 1 clic.";
            installLabel = "Instalar Node.js portable";
            canInstall = true;
        }
        else if (needsNodeTask && includesCodex && node is { Detected: true, ReadyForCodexSandbox: false })
        {
            depId = "node";
            title = "Node.js restringido en el sandbox de Codex";
            detail = $"Tu Node.js ({node.ExecutablePath}) no es accesible desde el sandbox de Codex. Instalá Node.js portable aislado o elegí otra instalación.";
            installLabel = "Instalar Node.js portable";
            canInstall = true;
        }
        else if (tasks.Any(t => t.IsHard51) && docker is { Detected: false })
        {
            depId = "docker";
            title = "HARD-51 requiere Docker Desktop";
            detail = "Usá un motor local en modo Linux x86-64 con 4 GB de memoria libres y docker en el PATH.";
        }
        else if (hasDocker && docker is { Detected: false })
        {
            depId = "docker";
            title = "Falta Docker Desktop para tareas Terminal-Bench";
            detail = "Las tareas [Docker] necesitan Docker Desktop en modo Linux. Podés ubicar docker.exe o cambiar a una tarea [Nativo].";
            canInstall = false;
        }
        else if (hasDocker && uv is { Detected: false })
        {
            depId = "uv";
            title = "Falta uv / uvx para preparar tareas Terminal-Bench";
            detail = "Harbor utiliza uvx para preparar el entorno aislado. Podés instalar uv / uvx portable (~15 MB, SHA-256) en 1 clic.";
            installLabel = "Instalar uv portable";
            canInstall = true;
        }

        activeBenchmarkDepIssueId = depId;
        if (depId is null)
        {
            RunUi.BenchmarkDepsBanner.Visibility = Visibility.Collapsed;
            return;
        }

        var isInstallingThis = string.Equals(installingRuntimeId, depId, StringComparison.OrdinalIgnoreCase);
        var busy = installingRuntimeId is not null || benchmarkSuiteRunning;
        RunUi.BenchmarkDepsTitle.Text = title;
        RunUi.BenchmarkDepsDetail.Text = isInstallingThis && !string.IsNullOrWhiteSpace(runtimeInstallProgressText)
            ? runtimeInstallProgressText
            : detail;
        RunUi.BenchmarkDepsInstallBtn.Visibility = VisibleWhen(canInstall);
        RunUi.BenchmarkDepsInstallBtn.Content = isInstallingThis ? "Instalando…" : installLabel;
        RunUi.BenchmarkDepsInstallBtn.IsEnabled = !busy;
        RunUi.BenchmarkDepsLocateBtn.IsEnabled = !busy;
        RunUi.BenchmarkDepsBanner.Visibility = Visibility.Visible;
        RunUi.BenchmarkRunButton.IsEnabled = false;
    }

    private async void OnInstallMissingBenchmarkDepClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(activeBenchmarkDepIssueId)) return;
        await InstallPortableRuntimeInteractiveAsync(activeBenchmarkDepIssueId);
    }

    private async void OnLocateMissingBenchmarkDepClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(activeBenchmarkDepIssueId)) return;
        await LocateRuntimeInteractiveAsync(activeBenchmarkDepIssueId);
    }
}

using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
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
    private sealed class QueuedTaskItem(TaskTemplate task, bool isSelected) : INotifyPropertyChanged
    {
        private bool isSelected = isSelected;
        public TaskTemplate Task { get; } = task;
        public string Category { get; } = task.Label.StartsWith("[Frontera", StringComparison.OrdinalIgnoreCase)
            ? "Frontera · Nativo"
            : task.UsesDocker ? "Docker · Harbor" : "Extrema · Nativo";
        public string ShortLabel { get; } = VersusEngine.ShortTaskName(task.Id);
        public string Tooltip { get; } = task.TooltipText;
        public bool IsSelected
        {
            get => isSelected;
            set
            {
                if (isSelected == value) return;
                isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class LiveTrialTracker(int index, string letter, string model, string effort, bool withSkills)
    {
        public int Index { get; } = index;
        public string Letter { get; } = letter;
        public string Model { get; } = model;
        public string Effort { get; } = effort;
        public bool WithSkills { get; } = withSkills;
        public string State { get; set; } = "pending"; // pending | running | paused | passed | failed | timeout | other
        public string ScoreText { get; set; } = "";
        public volatile bool PausedByUser;
        public string? PauseFlagPath { get; set; }
        public bool SupportsMidRunPause { get; set; } = true;
    }

    private bool benchmarkSuiteRunning;
    private bool stopBenchmarkSuite;
    private volatile bool benchmarkAllPaused;
    private CancellationTokenSource? benchmarkCancelCts;
    private TaskCompletionSource? resumeQuotaWaitTcs;
    private string? benchmarkSkillsFolder;
    private SkillCheckItem[] benchmarkSkillItems = [];
    private QueuedTaskItem[] benchmarkQueueItems = [];
    private bool benchmarkSkillsDrawerOpen;
    private bool updatingSkillGroupPicker;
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
        restoringBenchmarkPrefs = true;
        try
        {
            if (bm.Rounds is >= 1 and <= 20) benchmarkRoundsValue = bm.Rounds.Value;
            if (RunUi.BenchmarkRoundsInput is not null)
                RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);

            if (bm.NativeTimeoutSeconds is 0)
            {
                SelectTimeoutPresetByTag("0");
            }
            else if (bm.NativeTimeoutSeconds is >= 300 and <= 21600)
            {
                benchmarkTimeoutMinutesValue = Math.Clamp(bm.NativeTimeoutSeconds.Value / 60, 5, 360);
                if (!SelectTimeoutPresetByTag(bm.NativeTimeoutSeconds.Value.ToString(CultureInfo.InvariantCulture)))
                {
                    SelectTimeoutPresetByTag("custom");
                    if (RunUi.BenchmarkTimeoutInput is not null)
                        RunUi.BenchmarkTimeoutInput.Text = benchmarkTimeoutMinutesValue.ToString(CultureInfo.InvariantCulture);
                }
            }
            else
            {
                benchmarkTimeoutMinutesValue = Math.Clamp(AppConfig.Current.Benchmarks.NativeAgentTimeoutSeconds / 60, 5, 360);
                SelectTimeoutPresetByTag((benchmarkTimeoutMinutesValue * 60).ToString(CultureInfo.InvariantCulture));
            }

            if (bm.SkillModeIndex is >= 0 and <= 2)
            {
                var sm = (SkillMode)bm.SkillModeIndex.Value;
                globalSkillsMode = sm switch { SkillMode.With => "on", SkillMode.Compare => "ab", _ => "off" };
                if (versusSlots.Count == 1) versusSlots[0].SkillMode = sm;
            }

            if (RunUi.BenchmarkQuotaPauseCheck is not null)
                RunUi.BenchmarkQuotaPauseCheck.IsChecked = bm.QuotaPauseEnabled;

            if (RunUi.BenchmarkQuotaPausePct is not null)
            {
                foreach (var item in RunUi.BenchmarkQuotaPausePct.Items.OfType<ComboBoxItem>())
                {
                    if (item.Tag is string raw && int.TryParse(raw, out var pct) && pct == bm.QuotaPauseThresholdPct)
                    {
                        RunUi.BenchmarkQuotaPausePct.SelectedItem = item;
                        break;
                    }
                }
            }

            if (bm.LeaderboardSkillIndex is >= 0 and <= 2 && ResultsUi.BenchmarkFilterSkill is not null)
                ResultsUi.BenchmarkFilterSkill.SelectedIndex = bm.LeaderboardSkillIndex.Value;
            if (bm.LeaderboardMinRunsIndex is >= 0 and <= 1 && ResultsUi.BenchmarkFilterMinRuns is not null)
                ResultsUi.BenchmarkFilterMinRuns.SelectedIndex = bm.LeaderboardMinRunsIndex.Value;
            if (bm.LeaderboardAxis is "5h" or "week" or "api")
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
        var taskId = (RunUi.BenchmarkTaskPicker?.SelectedItem as TaskTemplate)?.Id;
        var queuedIds = benchmarkQueueItems.Where(i => i.IsSelected).Select(i => i.Task.Id).ToArray();
        var timeoutSec = SelectedNativeTimeoutSeconds();
        var rounds = SelectedRounds();
        var skillIdx = versusSlots.Count > 0 ? (int)versusSlots[0].SkillMode : 0;
        var qpEnabled = RunUi.BenchmarkQuotaPauseCheck?.IsChecked == true;
        var qpThreshold = SelectedQuotaPauseThresholdPct();
        var savedSlots = ConfiguredVersusSlots(includeHistory: true)
            .Select(s => new AppSettings.SavedVersusSlot(s.Option.Provider.ToString(), s.Option.Model, s.Option.EffortRaw, (int)s.SkillMode))
            .ToArray();
        var lbTask = ResultsUi.BenchmarkFilterTask?.SelectedItem as string;
        var lbSkill = ResultsUi.BenchmarkFilterSkill?.SelectedIndex ?? 0;
        var lbMin = ResultsUi.BenchmarkFilterMinRuns?.SelectedIndex ?? 0;

        AppSettings.Update(s =>
        {
            s.Benchmarks.LastTaskId = taskId;
            s.Benchmarks.QueuedTaskIds = queuedIds.Length > 0 ? queuedIds : null;
            s.Benchmarks.NativeTimeoutSeconds = timeoutSec;
            s.Benchmarks.Rounds = rounds;
            s.Benchmarks.SkillModeIndex = skillIdx;
            s.Benchmarks.QuotaPauseEnabled = qpEnabled;
            s.Benchmarks.QuotaPauseThresholdPct = qpThreshold;
            if (savedSlots.Length > 0) s.Benchmarks.VersusSlots = savedSlots;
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
        var bm = AppSettings.Load().Benchmarks;
        var saved = bm.VersusSlots;
        if (saved is not { Length: > 0 }) return;
        var defaultSkill = bm.SkillModeIndex is >= 0 and <= 2 ? (SkillMode)bm.SkillModeIndex.Value : SkillMode.Without;
        var matched = new List<VersusSlotState>();
        foreach (var entry in saved)
        {
            var key = $"{entry.Provider}|{entry.ModelId}|{NormalizeEffortKey(entry.EffortRaw)}";
            var opt = available.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (opt is not null && matched.All(m => !string.Equals(m.OptionKey, opt.Key, StringComparison.OrdinalIgnoreCase)))
            {
                var mode = entry.SkillMode is >= 0 and <= 2 ? (SkillMode)entry.SkillMode.Value : defaultSkill;
                matched.Add(new VersusSlotState { OptionKey = opt.Key, SkillMode = mode });
            }
        }
        if (matched.Count > 0)
        {
            versusSlots.Clear();
            versusSlots.AddRange(matched);
            var distinctModes = matched.Select(m => m.SkillMode).Distinct().ToArray();
            globalSkillsMode = distinctModes.Length > 1
                ? "per_model"
                : distinctModes[0] switch { SkillMode.With => "on", SkillMode.Compare => "ab", _ => "off" };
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
        resumeQuotaWaitTcs?.TrySetResult();
    }

    private int SelectedQuotaPauseThresholdPct()
    {
        if (RunUi.BenchmarkQuotaPausePct?.SelectedItem is ComboBoxItem { Tag: string raw }
            && int.TryParse(raw, out var pct) && pct is >= 5 and <= 50)
            return pct;
        return 15;
    }

    private async void ReloadBenchmarkModels(object sender, RoutedEventArgs e)
    {
        try { await EnsureVersusCatalogsAsync(reload: true); }
        catch (Exception error)
        {
            App.LogCrash("ReloadBenchmarkModels", error);
            NotifyRecoverableError(error);
        }
    }

    private int SelectedRounds()
    {
        if (int.TryParse(RunUi.BenchmarkRoundsInput?.Text?.Trim(), out var parsed))
            return Math.Clamp(parsed, 1, 20);
        return Math.Clamp(benchmarkRoundsValue, 1, 20);
    }

    private void StepBenchmarkRounds(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || sender is not Button { Tag: string raw } || !int.TryParse(raw, out var delta)) return;
        benchmarkRoundsValue = Math.Clamp(SelectedRounds() + delta, 1, 20);
        RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private void EditBenchmarkRounds(object sender, TextChangedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkRoundsInput is null) return;
        if (int.TryParse(RunUi.BenchmarkRoundsInput.Text.Trim(), out var parsed) && parsed is >= 1 and <= 20)
            benchmarkRoundsValue = parsed;
        UpdateBenchmarkControls();
    }

    private void CommitBenchmarkRounds(object sender, RoutedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkRoundsInput is null) return;
        benchmarkRoundsValue = SelectedRounds();
        RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private bool SelectTimeoutPresetByTag(string tag)
    {
        if (RunUi.BenchmarkTimeoutPreset is null) return false;
        foreach (var item in RunUi.BenchmarkTimeoutPreset.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                RunUi.BenchmarkTimeoutPreset.SelectedItem = item;
                if (RunUi.BenchmarkTimeoutCustomBox is not null)
                    RunUi.BenchmarkTimeoutCustomBox.Visibility = VisibleWhen(tag == "custom");
                return true;
            }
        }
        return false;
    }

    private void SelectBenchmarkTimeoutPreset(object sender, SelectionChangedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkTimeoutPreset?.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString() ?? "3600";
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
        var tag = (RunUi.BenchmarkTimeoutPreset?.SelectedItem as ComboBoxItem)?.Tag?.ToString();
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

    private void ToggleBenchmarkParallel(object sender, RoutedEventArgs e)
    {
        UpdateBenchmarkControls();
    }

    private void UpdateBenchmarkControls()
    {
        UpdateAppUpdateButton();
        if (RunUi.BenchmarkRunButton is null || RunUi.BenchmarkPlanText is null || RunUi.VersusParallelCheck is null) return;
        var tasks = SelectedExecutionTasks();
        var primaryTask = tasks.FirstOrDefault();
        var anyDocker = tasks.Any(t => t.UsesDocker);
        var allDocker = tasks.Length > 0 && tasks.All(t => t.UsesDocker);
        var slots = ConfiguredVersusSlots();
        var options = slots.Select(s => s.Option).ToArray();
        var ready = slots.Length == versusSlots.Count && options.All(option => CanRunProvider(option.Provider));
        var unique = options.DistinctBy(option => option.Key, StringComparer.OrdinalIgnoreCase).Count() == options.Length;
        var includesAntigravity = options.Any(o => o.Provider == ProviderKind.Antigravity);
        var includesClaude = options.Any(o => o.Provider == ProviderKind.ClaudeCode);
        var supportsModels = tasks.All(t =>
            (!includesAntigravity || t.SupportsAntigravity) &&
            (!includesClaude || !t.UsesDocker));
        var needsSkills = slots.Any(s => s.SkillMode != SkillMode.Without);
        var hasSkills = !needsSkills || GetSelectedBenchmarkSkills().Length > 0;
        var rounds = SelectedRounds();
        var perTaskCount = slots.Sum(s => s.SkillMode == SkillMode.Compare ? 2 : 1) * rounds;
        var totalCount = perTaskCount * Math.Max(1, tasks.Length);

        if (RunUi.VersusContenderCountText is not null)
            RunUi.VersusContenderCountText.Text = versusSlots.Count == 1
                ? "1 modelo"
                : $"{versusSlots.Count} competidores";
        RunUi.BenchmarkReload.IsEnabled = !loadingVersusCatalogs && !benchmarkSuiteRunning;
        if (RunUi.BenchmarkTimeoutPreset is not null)
        {
            RunUi.BenchmarkTimeoutPreset.IsEnabled = !benchmarkSuiteRunning && !allDocker;
            RunUi.BenchmarkTimeoutPreset.ToolTip = allDocker
                ? $"Las tareas Docker usan su propio límite local de {AppConfig.Current.Benchmarks.HarborAttemptTimeout.TotalHours:0.#} h."
                : "Tiempo máximo por corrida nativa. Elegí un preset, Sin límite o Personalizado.";
        }
        if (RunUi.BenchmarkTimeoutInput is not null)
            RunUi.BenchmarkTimeoutInput.IsEnabled = !benchmarkSuiteRunning && !allDocker;
        var timeoutSec = SelectedNativeTimeoutSeconds();
        var timeoutLabel = timeoutSec == 0 ? "Sin límite de tiempo" : $"Límite {Math.Max(5, timeoutSec / 60)} min";
        var independentPools = options.Select(option => (option.Provider, option.QuotaPool.ToLowerInvariant())).Distinct().Count();
        var canParallel = !anyDocker && independentPools > 1;
        RunUi.VersusParallelCheck.Visibility = canParallel ? Visibility.Visible : Visibility.Collapsed;
        RunUi.VersusParallelCheck.IsEnabled = !benchmarkSuiteRunning;
        if (RunUi.BenchmarkQuotaPauseCheck is not null)
            RunUi.BenchmarkQuotaPauseCheck.IsEnabled = !benchmarkSuiteRunning;
        if (RunUi.BenchmarkQuotaPausePct is not null)
            RunUi.BenchmarkQuotaPausePct.IsEnabled = !benchmarkSuiteRunning && RunUi.BenchmarkQuotaPauseCheck?.IsChecked == true;

        RunUi.BenchmarkRunButton.IsEnabled = !benchmarkSuiteRunning && !loadingVersusCatalogs && !applyingUpdate && !closing
            && tasks.Length > 0 && tasks.All(t => t.CanRunIsolated) && ready && unique && supportsModels && hasSkills;
        RunUi.BenchmarkRunButton.Content = tasks.Length > 1 && ready && unique
            ? $"Ejecutar {totalCount} corridas ({tasks.Length} tareas)"
            : totalCount > 1 && ready && unique
                ? $"Ejecutar {totalCount} corridas"
                : "Ejecutar prueba";

        var pauseHint = RunUi.BenchmarkQuotaPauseCheck?.IsChecked == true
            ? $" · pausa si 5 h < {SelectedQuotaPauseThresholdPct()} %"
            : "";

        UpdateBenchmarkDepsBanner(tasks, options);

        RunUi.BenchmarkPlanText.Text = loadingVersusCatalogs ? "Buscando modelos disponibles…"
            : !agyAvailable && providers[ProviderKind.Antigravity].Detected && !providers[ProviderKind.Codex].Detected && !providers[ProviderKind.ClaudeCode].Detected
                ? "Instalá el lector de Antigravity desde Resumen para ejecutar pruebas."
            : !ready ? "Elegí un modelo disponible por configuración. Si falta, actualizá los modelos."
            : !unique ? "Elegí un modelo o esfuerzo distinto para cada competidor."
            : !supportsModels ? (includesClaude && anyDocker ? "Claude Code requiere tareas [Nativo] o [Personalizado] (sin Docker)." : "Esta tarea requiere Codex.")
            : !hasSkills ? "Marcá al menos una skill en «Elegir skills»."
            : primaryTask?.UsesDocker == true && tasks.Length == 1 && includesAntigravity
                ? options.Any(option => option.Provider == ProviderKind.Codex)
                    ? "Docker · Antigravity entrega código en una respuesta. Codex trabaja en el contenedor."
                    : "Docker · Antigravity entrega código en una respuesta."
            : allDocker ? $"Docker · límite local de {AppConfig.Current.Benchmarks.HarborAttemptTimeout.TotalHours:0.#} h por corrida"
            : totalCount > 1 ? canParallel && RunUi.VersusParallelCheck.IsChecked == true
                ? $"{timeoutLabel} · en serie dentro de cada grupo de cuota{pauseHint}."
                : $"{timeoutLabel} · en serie para aislar las lecturas de cuota{pauseHint}."
            : $"{timeoutLabel} por corrida{pauseHint}.";
    }

    private void UpdateBenchmarkDepsBanner(TaskTemplate[] tasks, VersusOption[] options)
    {
        if (RunUi?.BenchmarkDepsBanner is null) return;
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

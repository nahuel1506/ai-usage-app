using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab;

public partial class MainWindow
{
    private sealed class VersusSlotState
    {
        public string? OptionKey { get; set; }
        public SkillMode SkillMode { get; set; } = SkillMode.Without;
    }

    private sealed record VersusFamilyChoice(string FamilyKey, string FamilyLabel);

    private readonly List<VersusSlotState> versusSlots = [new()];
    private readonly Dictionary<ProviderKind, BenchmarkModelOption[]> versusLiveCatalogs = [];
    private VersusOption[] versusOptions = [];
    private VersusOption[] renderedPickerOptions = [];
    private string[] renderedPickerSignatures = [];
    private bool pickersWereLocked;
    private bool pickersWereLoading;
    private VersusRaceSummary[] versusRaces = [];
    private VersusContenderSnapshot[] currentVersusSnapshots = [];
    private string globalSkillsMode = "off"; // "off" | "on" | "ab" | "per_model"
    private string? selectedVersusBatchId;
    private string? plannedBatchId;
    private PlannedTrial[] plannedTrials = [];
    private bool requestedVersusCatalogs;
    private bool loadingVersusCatalogs;
    private bool updatingVersusFilters;

    private bool IsVersusVisible => BenchmarksPanel.RunningTab;
    private bool IsValueTabVisible => BenchmarksPanel.ValueTab;

    private bool AnySlotUsesSkills => versusSlots.Any(s => s.SkillMode != SkillMode.Without);

    private (VersusOption Option, SkillMode SkillMode)[] ConfiguredVersusSlots(bool includeHistory = false)
    {
        var list = new List<(VersusOption, SkillMode)>();
        foreach (var slot in versusSlots)
        {
            var opt = versusOptions.FirstOrDefault(option =>
                (includeHistory || (option.VariantId is not null && CanRunProvider(option.Provider)))
                && option.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase));
            if (opt is not null) list.Add((opt, slot.SkillMode));
        }
        return [.. list];
    }

    private VersusOption[] ConfiguredVersusOptions(bool includeHistory = false) =>
        ConfiguredVersusSlots(includeHistory).Select(s => s.Option).ToArray();

    private void SelectBenchmarkTab(object sender, SelectionChangedEventArgs e)
    {
        if (MountedBenchmarks is not { } view || !ReferenceEquals(e.OriginalSource, view.BenchmarksTabControl)) return;
        if (!view.BmRunTab.IsSelected) preparedExperiment = null;
        UpdateBenchmarkBadge();
        if (!IsLoaded || activePage != "benchmarks") return;
        RenderBenchmarkWorkspace();
        _ = Dispatcher.InvokeAsync(RedrawActiveCharts, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private string[] lastSuiteBatchIds = [];
    private string[] resultBatchIds = [];

    private void JumpToBenchmarkResultsTab(object sender, RoutedEventArgs e)
    {
        // Un lote puede incluir varias tareas. Mantener la selección concreta, no todas las corridas de esas tareas.
        ResetResultFilters(imported: false);
        resultBatchIds = ReferenceEquals(sender, RunUi.BenchmarkFinishedButton) ? lastSuiteBatchIds
            : selectedVersusBatchId is { } id ? [id] : [];
        ResultsUi.AnalysisTabs.SelectedItem = ResultsUi.MatrixTab;
        BenchmarksUi.BenchmarksTabControl.SelectedItem = BenchmarksUi.BmResultsTab;
        BenchmarksUi.BenchmarkResultsScroll.ScrollToTop();
    }

    private void SelectVersusRace(object sender, SelectionChangedEventArgs e)
    {
        if (updatingVersusFilters || RunUi.VersusRacePicker.SelectedItem is not VersusRaceSummary race) return;
        selectedVersusBatchId = race.BatchId;
        RenderVersus();
    }

    private void AddVersusContender(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || versusSlots.Count >= VersusEngine.SlotLetters.Length) return;
        var used = new HashSet<string>(versusSlots.Select(s => s.OptionKey ?? ""), StringComparer.OrdinalIgnoreCase);
        var main = ConfiguredVersusOptions().FirstOrDefault();
        var available = versusOptions.Where(o => o.VariantId is not null && CanRunProvider(o.Provider) && !used.Contains(o.Key)).ToArray();
        var next = available.FirstOrDefault(o => main is not null && o.FamilyKey == main.FamilyKey && o.Model == main.Model)
            ?? available.FirstOrDefault(o => o.Provider == main?.Provider)
            ?? available.FirstOrDefault();
        if (next is null) return;
        var inheritedSkill = versusSlots.Count > 0 ? versusSlots[0].SkillMode : SkillMode.Without;
        versusSlots.Add(new VersusSlotState { OptionKey = next.Key, SkillMode = inheritedSkill });
        SaveBenchmarkPreferences();
        RenderVersus();
    }

    private VersusOption[] BaseEffortOptions()
    {
        var first = versusSlots.FirstOrDefault()?.OptionKey;
        var main = versusOptions.FirstOrDefault(o => o.Key == first && o.VariantId is not null && CanRunProvider(o.Provider));
        if (main is null) return [];
        return versusOptions
            .Where(o => o.Provider == main.Provider && o.VariantId is not null &&
                o.FamilyKey.Equals(main.FamilyKey, StringComparison.OrdinalIgnoreCase) &&
                o.Model.Equals(main.Model, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => o.Key == main.Key)
            .DistinctBy(o => o.EffortRaw, StringComparer.OrdinalIgnoreCase)
            .Take(VersusEngine.SlotLetters.Length).ToArray();
    }

    private void SweepBaseModelEfforts(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || loadingVersusCatalogs) return;
        var sameModelEfforts = BaseEffortOptions();
        if (sameModelEfforts.Length <= 1) return;
        var baseSkill = versusSlots.Count > 0 ? versusSlots[0].SkillMode : SkillMode.Without;
        versusSlots.Clear();
        foreach (var opt in sameModelEfforts)
            versusSlots.Add(new VersusSlotState { OptionKey = opt.Key, SkillMode = baseSkill });
        SaveBenchmarkPreferences();
        RenderVersus();
    }

    private void ResetVersusSlots(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || versusSlots.Count <= 1) return;
        var first = versusSlots[0];
        versusSlots.Clear();
        versusSlots.Add(first);
        if (globalSkillsMode == "per_model")
            globalSkillsMode = first.SkillMode switch { SkillMode.With => "on", SkillMode.Compare => "ab", _ => "off" };
        SaveBenchmarkPreferences();
        RenderVersus();
    }

    private void SelectGlobalSkillsMode(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || sender is not Button { Tag: string mode }) return;
        globalSkillsMode = mode;
        if (mode == "off")
            foreach (var slot in versusSlots) slot.SkillMode = SkillMode.Without;
        else if (mode == "on")
            foreach (var slot in versusSlots) slot.SkillMode = SkillMode.With;
        else if (mode == "ab")
            foreach (var slot in versusSlots) slot.SkillMode = SkillMode.Compare;
        else if (mode == "per_model" && versusSlots.All(s => s.SkillMode == SkillMode.Without) && versusSlots.Count > 1)
            versusSlots[^1].SkillMode = SkillMode.With;

        if (AnySlotUsesSkills && benchmarkSkillItems.Length == 0)
            LoadBenchmarkSkills();
        SaveBenchmarkPreferences();
        RenderVersus();
    }

    private bool CanRunProvider(ProviderKind kind) => kind switch
    {
        ProviderKind.Codex => providers[kind].Detected && detectedCodexPath is not null,
        ProviderKind.Antigravity => providers[kind].Detected && agyAvailable,
        ProviderKind.ClaudeCode => providers[kind].Detected && detectedClaudePath is not null,
        _ => false,
    };

    private async Task EnsureVersusCatalogsAsync(bool reload = false)
    {
        if (benchmarkSuiteRunning || loadingVersusCatalogs || (requestedVersusCatalogs && !reload)) return;
        requestedVersusCatalogs = true;
        loadingVersusCatalogs = true;
        UpdateBenchmarkControls();
        try
        {
            var fetches = DetectedProviders().Select(state => state.Kind).Where(CanRunProvider).Select(async kind =>
                (kind, options: Ui.ParseModelCatalog(await BenchmarkExecutionService.ReadProviderAsync(kind, models: true, GetOrCreateCollector))));
            foreach (var (kind, options) in await Task.WhenAll(fetches))
                versusLiveCatalogs[kind] = options;
        }
        finally
        {
            loadingVersusCatalogs = false;
            if (IsVersusVisible) RenderVersus();
            else UpdateBenchmarkControls();
        }
    }

    private void RenderVersus()
    {
        if (RunUi.VersusPickersGrid is null || !IsVersusVisible) return;
        _ = EnsureVersusCatalogsAsync();

        BenchmarkRun[] runs;
        try { runs = BenchmarkStore.ReadResultScopes().Local; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            RunUi.VersusRaceEmptyHint.Visibility = Visibility.Visible;
            RunUi.BenchmarkBatchDetails.Visibility = Visibility.Visible;
            RunUi.VersusRaceEmptyHint.Text = "No se pudo leer el registro de pruebas.";
            RunUi.VersusResultsBody.Visibility = Visibility.Collapsed;
            return;
        }
        _ = EnsureBenchmarkApiCostsAsync(runs);
        var analyticsMap = AnalyticsByProvider();
        var weeklyCal = BenchmarkWeeklyCalibration.BuildMap(runs.Where(IsCurrentBenchmark), analyticsMap, providers[ProviderKind.Codex].AccountScope);

        versusOptions = VersusEngine.CollectOptions(analyticsMap, runs, versusLiveCatalogs);
        var available = versusOptions.Where(option => option.VariantId is not null && CanRunProvider(option.Provider)).ToArray();
        if (available.Length > 0)
        {
            TryRestoreSavedVersusSlots(available);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var slot in versusSlots)
            {
                if (available.Any(o => o.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase)))
                {
                    used.Add(slot.OptionKey!);
                    continue;
                }

                var candidate = available.OrderBy(o => used.Contains(o.Key))
                    .ThenByDescending(o => o.VariantId is not null)
                    .ThenByDescending(o => o.Provider == Current.Kind)
                    .ThenByDescending(o => o.EffortRaw == "medium")
                    .First();
                slot.OptionKey = candidate.Key;
                used.Add(candidate.Key);
            }
        }
        if (!loadingVersusCatalogs) ApplyPreparedExperiment(available);
        RenderVersusContenderPickers(available);

        versusRaces = VersusEngine.CollectRaces(runs);
        var selectedRace = versusRaces.FirstOrDefault(r => r.BatchId == selectedVersusBatchId);
        var preparingBatch = benchmarkSuiteRunning && selectedVersusBatchId == plannedBatchId;
        if (selectedRace is null && !preparingBatch)
        {
            selectedRace = versusRaces.FirstOrDefault();
            selectedVersusBatchId = selectedRace?.BatchId;
        }

        updatingVersusFilters = true;
        try
        {
            RunUi.VersusRacePicker.ItemsSource = versusRaces;
            RunUi.VersusRacePicker.SelectedItem = selectedRace;
            RunUi.VersusRacePicker.IsEnabled = !benchmarkSuiteRunning;
            RunUi.VersusRacePicker.Visibility = selectedRace is not null ? Visibility.Visible : Visibility.Collapsed;
            RunUi.VersusRaceEmptyHint.Visibility = selectedRace is null ? Visibility.Visible : Visibility.Collapsed;
            RunUi.VersusRaceEmptyHint.Text = preparingBatch
                ? "Preparando la prueba…"
                : "Todavía no hay pruebas ejecutadas. Configurá una arriba y tocá Ejecutar.";
        }
        finally { updatingVersusFilters = false; }

        var cases = GetRaceCases(selectedRace);
        IReadOnlyList<BenchmarkRun> scopeRuns = selectedRace?.Runs ?? [];
        currentVersusSnapshots = cases.Select(entry => VersusEngine.BuildSnapshot(
            entry.Slot, entry.Option, scopeRuns, null,
            entry.WithSkills.HasValue ? (entry.WithSkills.Value ? "Con skills" : "Sin skills") : "Todas",
            showSkillCondition: entry.WithSkills.HasValue, plannedRuns: entry.PlannedRuns,
            apiCosts: benchmarkApiCosts, weeklyCalibration: weeklyCal)).ToArray();

        var showResults = currentVersusSnapshots.Length > 0;
        var hasCompleted = currentVersusSnapshots.Any(s => s.LatestRun is { RunStatus: not BenchmarkRun.Running });
        RunUi.VersusResultsBody.Visibility = VisibleWhen(showResults);
        RunUi.VersusBestLegend.Visibility = VisibleWhen(showResults && currentVersusSnapshots.Length > 1);
        RunUi.BenchmarkBatchDetails.Visibility = VisibleWhen(selectedRace is not null && !benchmarkSuiteRunning);
        RunUi.InspectSelectedBatch.Visibility = VisibleWhen(selectedRace is not null &&
            (RunUi.BenchmarkFinishedButton.Visibility != Visibility.Visible || selectedRace.BatchId != plannedBatchId));
        RunUi.VersusDetails.Visibility = VisibleWhen(hasCompleted);
        if (showResults)
        {
            RenderVersusMatrices(currentVersusSnapshots);
            RenderVersusRunDetails(currentVersusSnapshots);
        }
        UpdateBenchmarkControls();
    }

    private VersusResultCase[] GetRaceCases(VersusRaceSummary? race)
    {
        if (plannedBatchId is not null && selectedVersusBatchId == plannedBatchId)
        {
            var compare = plannedTrials.Select(t => t.WithSkills).Distinct().Count() > 1;
            var rounds = plannedTrials.Max(t => t.Round);
            return plannedTrials.Select(t => new VersusResultCase(t.Slot, t.Option, compare ? t.WithSkills : null, rounds))
                .Distinct().OrderBy(c => c.Slot).ThenBy(c => c.WithSkills).ToArray();
        }
        return race is null ? [] : VersusEngine.BuildRaceCases(race, versusOptions);
    }
}

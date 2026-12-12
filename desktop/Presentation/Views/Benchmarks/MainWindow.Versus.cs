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
using QuotaLab.Presentation.Views.Benchmarks;
using static QuotaLab.Core.Formatting.Formatters;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab;

public partial class MainWindow
{
    private sealed class VersusSlotState
    {
        public string? OptionKey { get; set; }
        public List<string> SkillPaths { get; } = [];
        public bool CompareAB { get; set; }
        public SkillMode SkillMode => SkillPaths.Count == 0 ? SkillMode.Without
            : CompareAB ? SkillMode.Compare : SkillMode.With;

        public string CanonicalSkillKey() => SkillPaths.Count == 0
            ? ""
            : string.Join("|", SkillPaths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));

        public void SetSkills(IEnumerable<string> paths, bool? compareAB = null)
        {
            SkillPaths.Clear();
            foreach (var p in paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
                SkillPaths.Add(p);
            if (SkillPaths.Count == 0) CompareAB = false;
            else if (compareAB.HasValue) CompareAB = compareAB.Value;
        }
    }

    private sealed record VersusProviderChoice(ProviderKind Provider, string Label, string IconKey);
    private sealed record VersusModelChoice(string Model, string Label, string IconKey);

    private readonly List<VersusSlotState> versusSlots = [new()];
    private readonly Dictionary<ProviderKind, BenchmarkModelOption[]> versusLiveCatalogs = [];
    private VersusOption[] versusOptions = [];
    private VersusOption[] renderedPickerOptions = [];
    private string[] renderedPickerSignatures = [];
    private bool pickersWereLocked;
    private bool pickersWereLoading;
    private VersusRaceSummary[] versusRaces = [];
    private VersusContenderSnapshot[] currentVersusSnapshots = [];
    private string? selectedVersusBatchId;
    private string? plannedBatchId;
    private PlannedTrial[] plannedTrials = [];
    private bool requestedVersusCatalogs;
    private bool loadingVersusCatalogs;
    private bool updatingVersusFilters;

    private bool IsVersusVisible => BenchmarksPanel.RunningTab;

    private bool AnySlotUsesSkills => versusSlots.Any(s => s.SkillPaths.Count > 0);

    private (VersusSlotState Slot, VersusOption Option)[] ConfiguredVersusSlotEntries(bool includeHistory = false)
    {
        var list = new List<(VersusSlotState, VersusOption)>();
        foreach (var slot in versusSlots)
        {
            var opt = versusOptions.FirstOrDefault(option =>
                (includeHistory || (option.VariantId is not null && CanRunProvider(option.Provider)))
                && option.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase));
            if (opt is not null) list.Add((slot, opt));
        }
        return [.. list];
    }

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

    private VersusOption? NextContender(VersusOption[] options)
    {
        var used = versusSlots.Where(s => s.SkillMode != SkillMode.With)
            .Select(s => s.OptionKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var models = options.Where(o => versusSlots.Any(s => o.Key == s.OptionKey))
            .Select(o => (o.Provider, o.Model)).ToHashSet();
        return options.Where(o => !used.Contains(o.Key))
            .OrderBy(o => models.Contains((o.Provider, o.Model)))
            .ThenBy(o => versusSlots.Any(s => s.OptionKey == o.Key))
            .FirstOrDefault();
    }

    private VersusOption? NextEffort(VersusSlotState source, VersusOption[] options)
    {
        var active = options.FirstOrDefault(o => o.Key == source.OptionKey);
        if (active is null) return null;
        return options.FirstOrDefault(o => o.Provider == active.Provider && o.Model == active.Model &&
            o.EffortRaw != active.EffortRaw && !versusSlots.Any(s => s.OptionKey == o.Key));
    }

    private VersusOption[] RunnableOptions() => versusOptions
        .Where(o => o.VariantId is not null && CanRunProvider(o.Provider)).ToArray();

    private void AddVersusContender(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || versusSlots.Count >= VersusEngine.SlotLetters.Length) return;
        if (NextContender(RunnableOptions()) is not { } next) return;
        versusSlots.Add(new VersusSlotState { OptionKey = next.Key });
        SaveBenchmarkPreferences();
        RenderVersus();
    }

    private void AddEffortVariant(int index)
    {
        if (benchmarkSuiteRunning || versusSlots.Count >= VersusEngine.SlotLetters.Length) return;
        if (index < 0 || index >= versusSlots.Count) return;
        var src = versusSlots[index];
        var clone = new VersusSlotState();
        if (NextEffort(src, RunnableOptions()) is { } effort)
        {
            clone.OptionKey = effort.Key;
            clone.SetSkills(src.SkillPaths, src.CompareAB);
        }
        else
        {
            var active = versusOptions.FirstOrDefault(o => o.Key == src.OptionKey);
            if (active == null) return;
            var existing = versusSlots.Where(s => s.OptionKey == src.OptionKey).ToArray();
            var sets = existing.Select(s => s.SkillPaths.ToArray()).ToList();
            if (existing.Any(s => s.CompareAB)) sets.Add([]);
            var paths = SkillPickerDialog.PickVariant(this, active.Model, AvailableBenchmarkSkills(), sets.ToArray());
            if (paths == null) return;
            clone.OptionKey = src.OptionKey;
            clone.SetSkills(paths);
        }
        versusSlots.Insert(index + 1, clone);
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
        var baseSkills = versusSlots.Count > 0 ? versusSlots[0].SkillPaths.ToArray() : [];
        var baseCompare = versusSlots.Count > 0 && versusSlots[0].CompareAB;
        versusSlots.Clear();
        foreach (var opt in sameModelEfforts)
        {
            var next = new VersusSlotState { OptionKey = opt.Key };
            next.SetSkills(baseSkills, baseCompare);
            versusSlots.Add(next);
        }
        SaveBenchmarkPreferences();
        RenderVersus();
    }

    private void ResetVersusSlots(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || versusSlots.Count <= 1) return;
        var first = versusSlots[0];
        versusSlots.Clear();
        versusSlots.Add(first);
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
        var available = RunnableOptions();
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
                : "Todavía no hay lotes ejecutados.";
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

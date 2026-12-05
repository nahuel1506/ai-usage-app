using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AIUsage.Core.Models;
using AIUsage.Modules.Benchmarks.Domain;
using AIUsage.Modules.Benchmarks.Execution;
using AIUsage.Modules.Benchmarks.Storage;
using AIUsage.Presentation.Charts;
using AIUsage.Presentation.Shared;
using static AIUsage.Core.Formatting.Formatters;
using SkillMode = AIUsage.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace AIUsage;

public partial class MainWindow
{
    private sealed class VersusSlotState
    {
        public string? OptionKey { get; set; }
    }

    private sealed record VersusFamilyChoice(string FamilyKey, string FamilyLabel);

    private readonly List<VersusSlotState> versusSlots = [new()];
    private readonly Dictionary<ProviderKind, BenchmarkModelOption[]> versusLiveCatalogs = [];
    private VersusOption[] versusOptions = [];
    private VersusOption[] renderedPickerOptions = [];
    private string?[] renderedPickerKeys = [];
    private bool pickersWereLocked;
    private bool pickersWereLoading;
    private VersusRaceSummary[] versusRaces = [];
    private VersusContenderSnapshot[] currentVersusSnapshots = [];
    private string versusPeriod = "30d";
    private string versusScopeMode = "race";
    private string? selectedVersusBatchId;
    private string? plannedBatchId;
    private PlannedTrial[] plannedTrials = [];
    private bool requestedVersusCatalogs;
    private bool loadingVersusCatalogs;
    private bool updatingVersusFilters;

    private bool IsVersusVisible =>
        BenchmarksPanel?.Visibility == Visibility.Visible
        && ReferenceEquals(BenchmarksUi.BenchmarksTabControl?.SelectedItem, BenchmarksUi.BmRunTab);

    private bool IsValueTabVisible =>
        BenchmarksPanel?.Visibility == Visibility.Visible
        && ReferenceEquals(BenchmarksUi.BenchmarksTabControl?.SelectedItem, BenchmarksUi.BmValueTab);

    private SkillMode SelectedSkillMode => (SkillMode)Math.Max(0, RunUi.BenchmarkSkillMode?.SelectedIndex ?? 0);

    private VersusOption[] ConfiguredVersusOptions(bool includeHistory = false) =>
        versusSlots.Select(slot => versusOptions.FirstOrDefault(option => (includeHistory || option.VariantId is not null && CanRunProvider(option.Provider))
            && option.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))).OfType<VersusOption>().ToArray();

    private void SelectBenchmarkTab(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !ReferenceEquals(e.OriginalSource, BenchmarksUi.BenchmarksTabControl)) return;
        RenderBenchmarks();
        if (IsVersusVisible) RenderVersus();
        if (IsValueTabVisible) RenderBenchmarkValueTab();
        _ = Dispatcher.InvokeAsync(RedrawActiveCharts, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SelectVersusScopeMode(object sender, RoutedEventArgs e)
    {
        var mode = (string)((Button)sender).Tag;
        if (benchmarkSuiteRunning || mode == versusScopeMode) return;
        versusScopeMode = mode;
        RenderVersus();
    }

    private void UpdateVersusScopeButtons()
    {
        if (RunUi.VersusModeRaceBtn is null) return;
        Ui.ApplySegmentedSelection(versusScopeMode, RunUi.VersusModeRaceBtn, RunUi.VersusModeHistoryBtn);
        RunUi.VersusRaceScopeBar.Visibility = versusScopeMode == "race" ? Visibility.Visible : Visibility.Collapsed;
        RunUi.VersusHistoryScopeBar.Visibility = versusScopeMode == "history" ? Visibility.Visible : Visibility.Collapsed;
        RunUi.VersusModeRaceBtn.IsEnabled = RunUi.VersusModeHistoryBtn.IsEnabled = !benchmarkSuiteRunning;
    }

    private void SelectVersusPeriod(object sender, RoutedEventArgs e)
    {
        var period = (string)((Button)sender).Tag;
        if (period == versusPeriod) return;
        versusPeriod = period;
        UpdateVersusPeriodButtons();
        var analyticsMap = AnalyticsByProvider();
        var refreshed = currentVersusSnapshots.DistinctBy(s => s.Option.Key, StringComparer.OrdinalIgnoreCase)
            .Select(s => VersusEngine.BuildSnapshot(s.ColorIndex, s.Option, analyticsMap, versusPeriod, [], null, "Todas"))
            .ToArray();
        PopulateComparisonGrid(RunUi.VersusUsageGrid, refreshed, VersusEngine.BuildUsageMatrix(refreshed, VersusWindows));
    }

    private void UpdateVersusPeriodButtons()
    {
        if (RunUi.VersusPeriod24hBtn is null) return;
        Ui.ApplySegmentedSelection(versusPeriod, RunUi.VersusPeriod24hBtn, RunUi.VersusPeriod7dBtn, RunUi.VersusPeriod30dBtn);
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
        versusSlots.Add(new VersusSlotState { OptionKey = next.Key });
        RenderVersus();
    }

    private bool CanRunProvider(ProviderKind kind) =>
        providers[kind].Detected && (kind != ProviderKind.Antigravity || agyAvailable);

    private void FilterVersusTask(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingVersusFilters && IsVersusVisible) RenderVersus();
    }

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
        UpdateVersusScopeButtons();
        UpdateVersusPeriodButtons();

        List<BenchmarkRun> runs;
        try { runs = BenchmarkStore.Read(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            RunUi.VersusRaceEmptyHint.Visibility = Visibility.Visible;
            RunUi.VersusRaceEmptyHint.Text = "No se pudo leer el registro de pruebas.";
            RunUi.VersusResultsBody.Visibility = RunUi.VersusUsageCard.Visibility = Visibility.Collapsed;
            return;
        }
        _ = EnsureBenchmarkApiCostsAsync(runs);

        var analyticsMap = AnalyticsByProvider();
        versusOptions = VersusEngine.CollectOptions(analyticsMap, runs, versusLiveCatalogs);
        var available = versusScopeMode == "history"
            ? versusOptions.Where(option => providers[option.Provider].Detected ||
                runs.Any(run => run.Attempt.Provider.Equals(option.Provider.ToString(), StringComparison.OrdinalIgnoreCase))).ToArray()
            : versusOptions.Where(option => option.VariantId is not null && CanRunProvider(option.Provider)).ToArray();
        if (available.Length > 0)
        {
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
            RunUi.VersusRaceEmptyHint.Text = preparingBatch ? "Preparando la prueba…" : "Todavía no hay pruebas guardadas.";

            var previousTask = RunUi.VersusTaskFilter.SelectedItem as string;
            var tasks = runs.OrderByDescending(run => run.Attempt.Sent).Select(run => run.Task)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (RunUi.VersusTaskFilter.ItemsSource is not string[] existing || !existing.SequenceEqual(tasks))
                RunUi.VersusTaskFilter.ItemsSource = tasks;
            var currentTask = (RunUi.BenchmarkTaskPicker.SelectedItem as TaskTemplate)?.Id;
            RunUi.VersusTaskFilter.SelectedItem = tasks.Contains(previousTask) ? previousTask
                : tasks.Contains(currentTask) ? currentTask : tasks.FirstOrDefault();
        }
        finally { updatingVersusFilters = false; }

        var isRaceMode = versusScopeMode == "race";
        var taskFilter = isRaceMode ? null : RunUi.VersusTaskFilter.SelectedItem as string;
        var skillsFilter = (RunUi.VersusHistorySkillFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Todas";
        var cases = isRaceMode ? GetRaceCases(selectedRace)
            : ConfiguredVersusOptions(includeHistory: true).Select((option, slot) => new VersusResultCase(slot, option, null)).ToArray();
        IReadOnlyList<BenchmarkRun> scopeRuns = isRaceMode ? selectedRace?.Runs ?? [] : runs;
        currentVersusSnapshots = cases.Select(entry => VersusEngine.BuildSnapshot(
            entry.Slot, entry.Option, analyticsMap, versusPeriod, scopeRuns, taskFilter,
            entry.WithSkills.HasValue ? (entry.WithSkills.Value ? "Con skills" : "Sin skills") : isRaceMode ? "Todas" : skillsFilter,
            showSkillCondition: entry.WithSkills.HasValue, plannedRuns: entry.PlannedRuns,
            apiCosts: benchmarkApiCosts)).ToArray();

        var showResults = currentVersusSnapshots.Length > 0 && (isRaceMode || taskFilter is not null);
        RunUi.VersusResultsBody.Visibility = RunUi.VersusUsageCard.Visibility = showResults ? Visibility.Visible : Visibility.Collapsed;
        RunUi.VersusMatrixScopePill.Visibility = showResults ? Visibility.Visible : Visibility.Collapsed;
        RunUi.VersusDetails.Visibility = currentVersusSnapshots.Any(s => s.LatestRun is not null) ? Visibility.Visible : Visibility.Collapsed;
        if (showResults)
        {
            RenderVersusCards(currentVersusSnapshots, isRaceMode);
            RenderVersusMatrices(currentVersusSnapshots, isRaceMode, selectedRace, taskFilter, skillsFilter);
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

using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;

namespace QuotaLab;

public partial class MainWindow
{
    private LabEditorController labEditor = null!;
    internal event Action? LabJournalChanged;

    internal IReadOnlyList<LabJournalItem> GetLabJournal() => labEditor?.Journal() ?? [];

    internal void BeginProjectBenchmark()
    {
        if (benchmarkSuiteRunning) { OpenTracking(); return; }
        var workspace = BenchmarksUi;
        labEditor.BeginEditor();
        workspace.BenchmarksTabControl.SelectedItem = workspace.BmLabTab;
    }

    private void InitializeLaboratory(BenchmarksView workspace)
    {
        labEditor = new LabEditorController(workspace.LabTab, CreateLabService(), workspace.Journal.ProjectResult);
        labEditor.EditRequested += spec =>
        {
            if (benchmarkSuiteRunning) { OpenTracking(); return; }
            workspace.BmLabTab.IsSelected = true;
            labEditor.ImportProject(spec);
        };
        labEditor.Completed += id =>
        {
            if (activePage != "benchmarks" || !workspace.BmLabTab.IsSelected) return;
            workspace.Journal.SelectProject(id);
            workspace.BmJournalTab.IsSelected = true;
        };
        labEditor.Statistics = workspace.ResultsTab.ProjectStatistics;
        labEditor.Statistics.FilterProject.SelectionChanged += labEditor.FilterStatistics;
        labEditor.Statistics.FilterCategory.SelectionChanged += labEditor.FilterStatistics;
        workspace.ResultsTab.ProjectStatistics.IsVisibleChanged += (_, _) =>
        {
            if (workspace.ResultsTab.ProjectStatistics.IsVisible) labEditor.RefreshStatistics();
        };
        labEditor.JournalChanged += () => LabJournalChanged?.Invoke();
        labEditor.GetBlocker = () => benchmarkSuiteRunning ? "Terminá la serie de Pruebas antes de iniciar el experimento."
            : closing || applyingUpdate || installingRuntimeId is not null || installingAntigravityReader
                ? "Esperá a que termine la operación en curso." : null;
        labEditor.LoadCatalog = async (reload, projectFolder) =>
        {
            await EnsureVersusCatalogsAsync(reload);
            var options = VersusEngine.CollectOptions(AnalyticsByProvider(), [], versusLiveCatalogs)
                .Where(o => o.VariantId is not null && CanRunProvider(o.Provider))
                .OrderByDescending(o => o.Provider == Current.Kind)
                .ThenByDescending(o => o.EffortRaw == "medium")
                .ToArray();
            var folder = benchmarkSkillsFolder;
            return (options, await Task.Run(() => BenchmarkStore.DiscoverSkills(folder, projectFolder)));
        };
        labEditor.DiscoverProjectSkills = projectFolder =>
        {
            var folder = benchmarkSkillsFolder;
            return Task.Run(() => BenchmarkStore.DiscoverSkills(folder, projectFolder));
        };
        labEditor.RunningChanged += running =>
        {
            // Both runners measure the same account and share the update/exit interlock.
            benchmarkSuiteRunning = running;
            BenchmarksUi.BmRunTab.IsEnabled = !running;
            UpdateBenchmarkBadge();
            UpdateBenchmarkControls();
            UpdateAppUpdateButton();
        };
    }
}

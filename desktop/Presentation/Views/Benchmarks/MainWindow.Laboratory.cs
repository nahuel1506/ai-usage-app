using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Views.Benchmarks;

namespace QuotaLab;

public partial class MainWindow
{
    private LabEditorController labEditor = null!;
    internal event Action? LabJournalChanged;

    internal IReadOnlyList<LabJournalItem> GetLabJournal() => labEditor?.Journal() ?? [];

    private VersusOption[] AvailableEditorModels() => VersusEngine.CollectOptions(AnalyticsByProvider(), [], versusLiveCatalogs)
        .Where(o => o.VariantId is not null && CanRunProvider(o.Provider))
        .OrderByDescending(o => o.Provider == Current.Kind)
        .ThenByDescending(o => o.EffortRaw == "medium")
        .ToArray();

    private void BeginProjectBenchmark(BenchmarkChoice[]? choices)
    {
        if (benchmarkSuiteRunning) { OpenTracking(); return; }
        var workspace = BenchmarksUi;
        labEditor.BeginEditor(choices);
        workspace.BenchmarksTabControl.SelectedItem = workspace.BmLabTab;
    }

    private void InitializeLaboratory(BenchmarksView workspace)
    {
        labEditor = new LabEditorController(workspace.LabTab, CreateLabService(), workspace.Journal.ProjectResult);
        labEditor.EditRequested += spec =>
        {
            if (benchmarkSuiteRunning) { OpenTracking(); return; }
            workspace.SetCombined(false);
            workspace.BmLabTab.IsSelected = true;
            labEditor.ImportProject(spec);
        };
        labEditor.Completed += id =>
        {
            if (activePage != "benchmarks" || !workspace.BmLabTab.IsSelected) return;
            workspace.Journal.SelectProject(id);
            workspace.BmDetailTab.IsSelected = true;
        };
        labEditor.JournalChanged += () => LabJournalChanged?.Invoke();
        labEditor.GetBlocker = () => benchmarkSuiteRunning ? "Terminá la serie de Pruebas antes de iniciar el experimento."
            : closing || applyingUpdate || installingRuntimeId is not null || installingAntigravityReader
                ? "Esperá a que termine la operación en curso." : null;
        Task<SkillOption[]> DiscoverSkills(string? projectFolder)
        {
            var folder = benchmarkSkillsFolder;
            return Task.Run(() => DiscoverBenchmarkSkills(folder, projectFolder));
        }
        labEditor.DiscoverProjectSkills = DiscoverSkills;
        labEditor.LoadCatalog = async (reload, projectFolder) =>
        {
            var skills = DiscoverSkills(projectFolder);
            await Task.WhenAll(EnsureVersusCatalogsAsync(reload), skills);
            return (AvailableEditorModels(), await skills, catalogNotice);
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

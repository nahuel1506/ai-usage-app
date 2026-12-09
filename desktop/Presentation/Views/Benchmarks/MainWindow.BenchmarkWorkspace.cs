using System.Windows;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;

namespace QuotaLab;

public partial class MainWindow
{
    private CommunityController? community;
    private BenchmarksView? MountedBenchmarks => BenchmarksPanel.Mounted;
    private BenchmarksView BenchmarksUi => BenchmarksPanel.Open();
    private BenchmarkRunTabView RunUi => BenchmarksUi.RunTab;
    private BenchmarkResultsTabView ResultsUi => BenchmarksUi.ResultsTab;
    private BenchmarkValueTabView ValueUi => BenchmarksUi.ValueTab;

    private void SyncBenchmarkProviders(BenchmarksView? view)
    {
        if (view is null) return;
        view.ShowProviders(providers[ProviderKind.Codex].Detected,
            providers[ProviderKind.Antigravity].Detected, providers[ProviderKind.ClaudeCode].Detected);
        view.SelectValueProvider(valueProvider.Tag());
    }

    private enum BenchmarkChange { Reading, Scope, Analytics }

    private void RefreshBenchmarkData(ProviderKind provider, BenchmarkChange change)
    {
        if (activePage != "benchmarks") return;
        if (MountedBenchmarks?.BmCommunityTab.IsSelected == true)
        {
            if (change == BenchmarkChange.Scope) community?.Refresh();
            return;
        }
        if (change == BenchmarkChange.Scope) RenderBenchmarkWorkspace();
        else if (IsVersusVisible && change == BenchmarkChange.Analytics) RenderVersus();
        else if (IsValueTabVisible && provider == valueProvider) RenderBenchmarkValueTab();
        if (ResultsUi.Decisions.IsVisible) decisionController?.RefreshBalance();
    }

    private void RenderBenchmarkWorkspace()
    {
        if (MountedBenchmarks?.BmCommunityTab.IsSelected == true) return;
        RenderBenchmarks();
        if (IsVersusVisible) RenderVersus();
    }

    private void UpdateBenchmarkBadge()
    {
        shortHistoryController?.SetLinksEnabled(!benchmarkSuiteRunning);
        weekHistoryController?.SetLinksEnabled(!benchmarkSuiteRunning);
        var viewingRun = activePage == "benchmarks" && (labEditor?.IsRunning == true
            ? BenchmarksUi.BmLabTab.IsSelected : BenchmarksUi.BmRunTab.IsSelected);
        MountedBenchmarks?.SetRunning(benchmarkSuiteRunning, labEditor?.IsRunning == true);
        var show = benchmarkSuiteRunning && !viewingRun;
        if (show == (BenchmarkNavBadge.Visibility == Visibility.Visible)) return;
        BenchmarkNavBadge.Visibility = VisibleWhen(show);
        System.Windows.Automation.AutomationProperties.SetHelpText(BenchmarksNav, show ? "Benchmark en ejecución" : "");
        Motion.SetPulse(BenchmarkNavBadge, show);
    }

    private void WireBenchmarkViews(BenchmarksView view)
    {
        SyncBenchmarkProviders(view);
        InitializeLaboratory(view);
        community = new CommunityController(view.CommunityTab, new CommunityStore(AppConfig.Current.DataDir),
            () => providers.ToDictionary(p => p.Key, p => p.Value.AccountScope), BeginCatalogBenchmark);
        WireExperimentJournal(view);
        view.SelectBenchmarkTabRequested += SelectBenchmarkTab;

        view.RunTab.AddVersusContenderRequested += AddVersusContender;
        view.RunTab.SweepBaseModelEffortsRequested += SweepBaseModelEfforts;
        view.RunTab.ResetVersusSlotsRequested += ResetVersusSlots;
        view.RunTab.SelectGlobalSkillsModeRequested += SelectGlobalSkillsMode;
        view.RunTab.SelectBenchmarkTimeoutPresetRequested += SelectBenchmarkTimeoutPreset;
        view.RunTab.StepBenchmarkRoundsRequested += StepBenchmarkRounds;
        view.RunTab.EditBenchmarkRoundsRequested += EditBenchmarkRounds;
        view.RunTab.CommitBenchmarkRoundsRequested += CommitBenchmarkRounds;
        view.RunTab.EditBenchmarkTimeoutRequested += EditBenchmarkTimeout;
        view.RunTab.CommitBenchmarkTimeoutRequested += CommitBenchmarkTimeout;
        view.RunTab.ToggleBenchmarkParallelRequested += ToggleBenchmarkParallel;
        view.RunTab.BrowseCustomBaseDirRequested += BrowseCustomBaseDir;
        view.RunTab.BrowseCustomEvalDirRequested += BrowseCustomEvalDir;
        view.RunTab.CancelBenchmarkAttemptRequested += CancelBenchmarkAttempt;
        view.RunTab.ClearTaskQueueRequested += ClearTaskQueue;
        view.RunTab.CopyBenchmarkTaskRequested += CopyBenchmarkTask;
        view.RunTab.ImportBenchmarkResultRequested += ImportBenchmarkResult;
        view.RunTab.OpenBenchmarkTaskSourceRequested += OpenBenchmarkTaskSource;
        view.RunTab.QueueAllNativeTasksRequested += QueueAllNativeTasks;
        view.RunTab.QueueFrontierTasksRequested += QueueFrontierTasks;
        view.RunTab.ReloadBenchmarkModelsRequested += ReloadBenchmarkModels;
        view.RunTab.ReloadBenchmarkSkillsRequested += ReloadBenchmarkSkills;
        view.RunTab.ResumeBenchmarkQuotaWaitRequested += ResumeBenchmarkQuotaWait;
        view.RunTab.RunBenchmarkSuiteRequested += RunBenchmarkSuite;
        view.RunTab.ResumePendingQueueRequested += ResumePendingQueue;
        view.RunTab.DiscardPendingQueueRequested += DiscardPendingQueue;
        view.RunTab.InstallMissingDepRequested += OnInstallMissingBenchmarkDepClicked;
        view.RunTab.LocateMissingDepRequested += OnLocateMissingBenchmarkDepClicked;
        view.RunTab.SaveBenchmarkRequested += SaveBenchmark;
        view.RunTab.SelectBenchmarkSkillsFolderRequested += SelectBenchmarkSkillsFolder;
        view.RunTab.JumpToBenchmarkResultsTabRequested += JumpToBenchmarkResultsTab;
        view.RunTab.TogglePauseAllBenchmarksRequested += TogglePauseAllBenchmarks;
        view.RunTab.StopBenchmarkSuiteRequested += StopBenchmarkSuite;
        view.RunTab.ToggleBenchmarkQuotaPauseRequested += ToggleBenchmarkQuotaPause;
        view.RunTab.ToggleBenchmarkSkillCheckRequested += ToggleBenchmarkSkillCheck;
        view.RunTab.SelectBenchmarkQuotaPausePctRequested += SelectBenchmarkQuotaPausePct;
        view.RunTab.SelectBenchmarkTaskRequested += SelectBenchmarkTask;
        view.RunTab.TaskMode.SelectionChanged += (_, args) =>
        {
            if (Ui.RestoreRequiredChoice(view.RunTab.TaskMode, args) || updatingBenchmarkFilters) return;
            OnQueueSelectionChanged();
        };
        view.RunTab.QueueSearch.TextChanged += (_, _) => FilterTaskQueue();
        view.RunTab.QueueOnlySelected.Click += (_, _) => FilterTaskQueue();
        view.RunTab.ClearQueueSearch.Click += (_, _) => view.RunTab.QueueSearch.Clear();
        view.RunTab.SelectCustomEvalModeRequested += SelectCustomEvalMode;
        view.RunTab.SelectManualBenchmarkTaskRequested += SelectManualBenchmarkTask;
        view.RunTab.SelectVersusRaceRequested += SelectVersusRace;

        view.ResultsTab.ToggleBenchmarkParetoRequested += ToggleBenchmarkPareto;
        view.ResultsTab.ComparisonRequested += UpdateBenchmarkComparison;
        view.ResultsTab.ClearLeaderboardEffortsRequested += ClearLeaderboardEfforts;
        view.ResultsTab.ClearLeaderboardModelsRequested += ClearLeaderboardModels;
        view.ResultsTab.ExportBenchmarksCsvRequested += ExportBenchmarksCsv;
        view.ResultsTab.ExportBenchmarksJsonRequested += ExportBenchmarksJson;
        view.ResultsTab.ImportBenchmarksJsonRequested += ImportBenchmarksJson;
        view.ResultsTab.JumpToBenchmarkRunTabRequested += JumpToBenchmarkRunTab;
        view.ResultsTab.SelectAllLeaderboardEffortsRequested += SelectAllLeaderboardEfforts;
        view.ResultsTab.SelectAllLeaderboardModelsRequested += SelectAllLeaderboardModels;
        view.ResultsTab.SelectAntigravityLeaderboardModelsRequested += SelectAntigravityLeaderboardModels;
        view.ResultsTab.SelectBenchmarkUnitRequested += SelectBenchmarkUnit;
        view.ResultsTab.SelectBenchmarkWindowRequested += SelectBenchmarkWindow;
        view.ResultsTab.SelectClaudeLeaderboardModelsRequested += SelectClaudeLeaderboardModels;
        view.ResultsTab.SelectCodexLeaderboardModelsRequested += SelectCodexLeaderboardModels;
        view.ResultsTab.SelectRecentRunsScopeRequested += SelectRecentRunsScope;
        view.ResultsTab.SelectHeatmapFilterRequested += SelectHeatmapFilter;
        view.ResultsTab.ExpandTestHeatmapRequested += ExpandTestHeatmap;
        view.ResultsTab.ClickBenchmarkRunRowRequested += ClickBenchmarkRunRow;
        view.ResultsTab.ClickLeaderboardRowRequested += ClickLeaderboardRow;
        view.ResultsTab.FilterBenchmarksRequested += FilterBenchmarks;
        view.ResultsTab.SelectBenchmarkRunRequested += SelectBenchmarkRun;
        view.ResultsTab.SelectLeaderboardEntryRequested += SelectLeaderboardEntry;
        view.ResultsTab.ChartSizeChangedRequested += ChartSizeChanged;

        view.ValueTab.ClickTranslatePresetRequested += ClickTranslatePreset;
        view.ValueTab.SelectValueProviderRequested += SelectValueProvider;
        view.ValueTab.SelectValueCalibSourceRequested += SelectValueCalibSource;
        view.ValueTab.EditBenchmarkValueMonthlyRequested += EditBenchmarkValueMonthly;
        view.ValueTab.EditValueTranslateUsdRequested += EditValueTranslateUsd;
    }
}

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

    private void SyncBenchmarkProviders(BenchmarksView? view)
    {
        if (view is null) return;
        foreach (var (kind, state) in providers)
            SetBenchmarkQuota(view, kind, state.LatestSample);
        view.ShowProviders(providers[ProviderKind.Codex].Detected,
            providers[ProviderKind.Antigravity].Detected, providers[ProviderKind.ClaudeCode].Detected);
    }

    private static void SetBenchmarkQuota(BenchmarksView view, ProviderKind kind, QuotaSample? sample)
    {
        view.RunTab.Configurations.SetQuota(sample, kind);
        view.LabTab.Configurations.SetQuota(sample, kind);
    }

    private enum BenchmarkChange { Reading, Scope, Analytics }

    private void RefreshBenchmarkData(ProviderKind provider, BenchmarkChange change)
    {
        if (IsPlanVisible && provider == planProvider)
        {
            if (change == BenchmarkChange.Reading) RenderSimulation();
            else RefreshPlan();
        }
        if (change != BenchmarkChange.Analytics && MountedBenchmarks is { } view)
            SetBenchmarkQuota(view, provider, providers[provider].LatestSample);
        if (activePage != "benchmarks") return;
        if (change == BenchmarkChange.Scope)
        {
            if (MountedBenchmarks?.Library.Community.IsVisible == true) community?.Refresh();
            RenderBenchmarkWorkspace();
        }
        else if (IsVersusVisible && change == BenchmarkChange.Analytics) RenderVersus();
    }

    private void RenderBenchmarkWorkspace()
    {
        // Both ranking sources share the library. Keep the local account current while viewing contributions.
        RenderBenchmarks();
        if (IsVersusVisible) RenderVersus();
    }

    private void UpdateBenchmarkBadge()
    {
        QueueMiniViewRefresh();
        shortHistoryController?.SetLinksEnabled(!benchmarkSuiteRunning);
        weekHistoryController?.SetLinksEnabled(!benchmarkSuiteRunning);
        OverviewUi.OpenProjectUsage.IsEnabled = SelectedOverviewBalance is not null && !benchmarkSuiteRunning;
        OverviewUi.RecentChatsHost.IsEnabled = !benchmarkSuiteRunning;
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
        view.Library.CommunityCreated += panel =>
            community = new CommunityController(panel, new CommunityStore(AppConfig.Current.DataDir),
                () => providers.ToDictionary(p => p.Key, p => p.Value.AccountScope), view.Library.ReturnToCatalog);
        WireExperimentJournal(view);
        view.SelectBenchmarkTabRequested += SelectBenchmarkTab;

        view.RunTab.Configurations.Changed += ApplyConfigurations;
        view.RunTab.Configurations.PickSkills = (paths, compare, canCompare) =>
        {
            var runs = versusSlots.Count * SelectedExecutionTasks().Length * SelectedRounds();
            var selection = PickBenchmarkSkills("Skills", paths, false, compare, canCompare, runs);
            return selection is { } chosen ? (chosen.Paths, chosen.Compare) : null;
        };
        view.RunTab.AddVersusContenderRequested += AddVersusContender;
        view.RunTab.SweepBaseModelEffortsRequested += SweepBaseModelEfforts;
        view.RunTab.ResetVersusSlotsRequested += ResetVersusSlots;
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
        view.RunTab.CopyBenchmarkTaskRequested += CopyBenchmarkTask;
        view.RunTab.ImportBenchmarkResultRequested += ImportBenchmarkResult;
        view.RunTab.ReloadBenchmarkModelsRequested += ReloadBenchmarkModels;
        view.RunTab.ResumeBenchmarkQuotaWaitRequested += ResumeBenchmarkQuotaWait;
        view.RunTab.RunBenchmarkSuiteRequested += RunBenchmarkSuite;
        view.RunTab.AdvancedConfigurations.Expanded += (_, _) => RenderVersusContenderPickers(RunnableOptions());
        view.RunTab.ResumePendingQueueRequested += ResumePendingQueue;
        view.RunTab.DiscardPendingQueueRequested += DiscardPendingQueue;
        view.RunTab.InstallMissingDepRequested += OnInstallMissingBenchmarkDepClicked;
        view.RunTab.LocateMissingDepRequested += OnLocateMissingBenchmarkDepClicked;
        view.RunTab.SaveBenchmarkRequested += SaveBenchmark;
        view.RunTab.JumpToBenchmarkResultsTabRequested += JumpToBenchmarkResultsTab;
        view.RunTab.TogglePauseAllBenchmarksRequested += TogglePauseAllBenchmarks;
        view.RunTab.StopBenchmarkSuiteRequested += StopBenchmarkSuite;
        view.RunTab.ToggleBenchmarkQuotaPauseRequested += ToggleBenchmarkQuotaPause;
        view.RunTab.SelectBenchmarkQuotaPausePctRequested += SelectBenchmarkQuotaPausePct;
        view.RunTab.BenchmarkQueuePanel.Changed += OnQueueSelectionChanged;
        view.RunTab.BenchmarkQueuePanel.CriteriaRequested += (button, task) => ShowBenchmarkCriteria(button, [task]);
        view.RunTab.SourceSwitch.ProjectButton.Click += (_, _) => OpenProjectWithSelection();
        view.RunTab.SourceSwitch.LibraryButton.Click += (_, _) => view.RunTab.BenchmarkQueuePanel.SetCustom(false);
        view.LabTab.SourceSwitch.LibraryButton.Click += (_, _) => ReturnFromProject();
        view.RunTab.SelectCustomEvalModeRequested += SelectCustomEvalMode;
        view.RunTab.SelectManualBenchmarkTaskRequested += SelectManualBenchmarkTask;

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
        view.ResultsTab.ClickBenchmarkRunRowRequested += ClickBenchmarkRunRow;
        view.ResultsTab.ClickLeaderboardRowRequested += ClickLeaderboardRow;
        view.ResultsTab.FilterBenchmarksRequested += FilterBenchmarks;
        view.ResultsTab.SelectBenchmarkRunRequested += SelectBenchmarkRun;
        view.ResultsTab.SelectLeaderboardEntryRequested += SelectLeaderboardEntry;
        view.ResultsTab.ChartSizeChangedRequested += ChartSizeChanged;

    }
}

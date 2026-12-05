using System.Windows;
using System.Windows.Controls;

namespace AIUsage.Presentation.Views.Benchmarks;

public partial class BenchmarkRunTabView : UserControl
{
    public BenchmarkRunTabView() => InitializeComponent();

    internal event RoutedEventHandler? BrowseCustomBaseDirRequested;
    internal event RoutedEventHandler? BrowseCustomEvalDirRequested;
    internal event RoutedEventHandler? CancelBenchmarkAttemptRequested;
    internal event RoutedEventHandler? ClearBenchmarkSkillsRequested;
    internal event RoutedEventHandler? CopyBenchmarkTaskRequested;
    internal event RoutedEventHandler? ImportBenchmarkResultRequested;
    internal event RoutedEventHandler? OpenBenchmarkTaskSourceRequested;
    internal event RoutedEventHandler? ReloadBenchmarkModelsRequested;
    internal event RoutedEventHandler? ReloadBenchmarkSkillsRequested;
    internal event RoutedEventHandler? RunBenchmarkSuiteRequested;
    internal event RoutedEventHandler? SaveBenchmarkRequested;
    internal event RoutedEventHandler? SelectAllBenchmarkSkillsRequested;
    internal event RoutedEventHandler? SelectBenchmarkSkillsFolderRequested;
    internal event RoutedEventHandler? SelectBenchmarkRepetitionsRequested;
    internal event RoutedEventHandler? SelectVersusPeriodRequested;
    internal event RoutedEventHandler? SelectVersusScopeModeRequested;
    internal event RoutedEventHandler? StopBenchmarkSuiteRequested;
    internal event RoutedEventHandler? ToggleBenchmarkSkillCheckRequested;
    internal event SelectionChangedEventHandler? FilterVersusTaskRequested;
    internal event SelectionChangedEventHandler? SelectBenchmarkSkillGroupRequested;
    internal event SelectionChangedEventHandler? SelectBenchmarkSkillModeRequested;
    internal event SelectionChangedEventHandler? SelectBenchmarkTaskRequested;
    internal event SelectionChangedEventHandler? SelectCustomEvalModeRequested;
    internal event SelectionChangedEventHandler? SelectManualBenchmarkTaskRequested;
    internal event SelectionChangedEventHandler? SelectVersusRaceRequested;

    private void BrowseCustomBaseDir(object sender, RoutedEventArgs e) => BrowseCustomBaseDirRequested?.Invoke(sender, e);
    private void BrowseCustomEvalDir(object sender, RoutedEventArgs e) => BrowseCustomEvalDirRequested?.Invoke(sender, e);
    private void CancelBenchmarkAttempt(object sender, RoutedEventArgs e) => CancelBenchmarkAttemptRequested?.Invoke(sender, e);
    private void ClearBenchmarkSkills(object sender, RoutedEventArgs e) => ClearBenchmarkSkillsRequested?.Invoke(sender, e);
    private void CopyBenchmarkTask(object sender, RoutedEventArgs e) => CopyBenchmarkTaskRequested?.Invoke(sender, e);
    private void ImportBenchmarkResult(object sender, RoutedEventArgs e) => ImportBenchmarkResultRequested?.Invoke(sender, e);
    private void OpenBenchmarkTaskSource(object sender, RoutedEventArgs e) => OpenBenchmarkTaskSourceRequested?.Invoke(sender, e);
    private void ReloadBenchmarkModels(object sender, RoutedEventArgs e) => ReloadBenchmarkModelsRequested?.Invoke(sender, e);
    private void ReloadBenchmarkSkills(object sender, RoutedEventArgs e) => ReloadBenchmarkSkillsRequested?.Invoke(sender, e);
    private void RunBenchmarkSuite(object sender, RoutedEventArgs e) => RunBenchmarkSuiteRequested?.Invoke(sender, e);
    private void SaveBenchmark(object sender, RoutedEventArgs e) => SaveBenchmarkRequested?.Invoke(sender, e);
    private void SelectAllBenchmarkSkills(object sender, RoutedEventArgs e) => SelectAllBenchmarkSkillsRequested?.Invoke(sender, e);
    private void SelectBenchmarkSkillsFolder(object sender, RoutedEventArgs e) => SelectBenchmarkSkillsFolderRequested?.Invoke(sender, e);
    private void SelectBenchmarkRepetitions(object sender, RoutedEventArgs e) => SelectBenchmarkRepetitionsRequested?.Invoke(sender, e);
    private void SelectVersusPeriod(object sender, RoutedEventArgs e) => SelectVersusPeriodRequested?.Invoke(sender, e);
    private void SelectVersusScopeMode(object sender, RoutedEventArgs e) => SelectVersusScopeModeRequested?.Invoke(sender, e);
    private void StopBenchmarkSuite(object sender, RoutedEventArgs e) => StopBenchmarkSuiteRequested?.Invoke(sender, e);
    private void ToggleBenchmarkSkillCheck(object sender, RoutedEventArgs e) => ToggleBenchmarkSkillCheckRequested?.Invoke(sender, e);
    private void FilterVersusTask(object sender, SelectionChangedEventArgs e) => FilterVersusTaskRequested?.Invoke(sender, e);
    private void SelectBenchmarkSkillGroup(object sender, SelectionChangedEventArgs e) => SelectBenchmarkSkillGroupRequested?.Invoke(sender, e);
    private void SelectBenchmarkSkillMode(object sender, SelectionChangedEventArgs e) => SelectBenchmarkSkillModeRequested?.Invoke(sender, e);
    private void SelectBenchmarkTask(object sender, SelectionChangedEventArgs e) => SelectBenchmarkTaskRequested?.Invoke(sender, e);
    private void SelectCustomEvalMode(object sender, SelectionChangedEventArgs e) => SelectCustomEvalModeRequested?.Invoke(sender, e);
    private void SelectManualBenchmarkTask(object sender, SelectionChangedEventArgs e) => SelectManualBenchmarkTaskRequested?.Invoke(sender, e);
    private void SelectVersusRace(object sender, SelectionChangedEventArgs e) => SelectVersusRaceRequested?.Invoke(sender, e);
}

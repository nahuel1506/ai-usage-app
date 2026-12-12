using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkRunTabView : UserControl
{
    public BenchmarkRunTabView()
    {
        InitializeComponent();
        CustomTaskIdBox.TextChanged += (_, _) => RefreshCustomSummary();
        CustomEvalModePicker.SelectionChanged += (_, _) => RefreshCustomSummary();
        ShowPreparation();
    }

    internal bool MultipleTasks => TaskMode.SelectedIndex == 1;

    private void ToggleSettings(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = !SettingsPopup.IsOpen;
        Selector.SetIsSelected(SettingsToggle, SettingsPopup.IsOpen);
    }

    private void SettingsPopupClosed(object? sender, EventArgs e) =>
        Selector.SetIsSelected(SettingsToggle, false);

    internal void AddModelRow(Border badge, LabChoiceList provider, ComboBox model, Control effort,
        Button variant, Button? remove, Button skillsButton, FrameworkElement selectedSkills,
        Button? copySkills, CheckBox compare)
    {
        var row = new BenchmarkModelRow();
        var skills = new WrapPanel();
        skillsButton.Margin = new Thickness(0, 0, 6, 0);
        skills.Children.Add(skillsButton);
        skills.Children.Add(selectedSkills);
        if (copySkills is not null) skills.Children.Add(copySkills);
        compare.Margin = new Thickness(4, 4, 4, 4);
        compare.VerticalAlignment = VerticalAlignment.Center;
        skills.Children.Add(compare);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(variant);
        if (remove is not null) actions.Children.Add(remove);
        row.Configure(badge, provider, model, effort, skills, actions);
        var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = row };
        line.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        VersusPickersGrid.Children.Add(line);
    }

    internal event RoutedEventHandler? AddVersusContenderRequested;
    internal event RoutedEventHandler? SweepBaseModelEffortsRequested;
    internal event RoutedEventHandler? ResetVersusSlotsRequested;
    internal event SelectionChangedEventHandler? SelectBenchmarkTimeoutPresetRequested;
    internal event RoutedEventHandler? StepBenchmarkRoundsRequested;
    internal event TextChangedEventHandler? EditBenchmarkRoundsRequested;
    internal event RoutedEventHandler? CommitBenchmarkRoundsRequested;
    internal event TextChangedEventHandler? EditBenchmarkTimeoutRequested;
    internal event RoutedEventHandler? CommitBenchmarkTimeoutRequested;
    internal event RoutedEventHandler? ToggleBenchmarkParallelRequested;
    internal event RoutedEventHandler? BrowseCustomBaseDirRequested;
    internal event RoutedEventHandler? BrowseCustomEvalDirRequested;
    internal event RoutedEventHandler? CancelBenchmarkAttemptRequested;
    internal event RoutedEventHandler? ClearTaskQueueRequested;
    internal event RoutedEventHandler? CopyBenchmarkTaskRequested;
    internal event RoutedEventHandler? ImportBenchmarkResultRequested;
    internal event RoutedEventHandler? OpenBenchmarkTaskSourceRequested;
    internal event RoutedEventHandler? QueueAllNativeTasksRequested;
    internal event RoutedEventHandler? QueueFrontierTasksRequested;
    internal event RoutedEventHandler? ReloadBenchmarkModelsRequested;
    internal event RoutedEventHandler? ReloadBenchmarkSkillsRequested;
    internal event RoutedEventHandler? ResumeBenchmarkQuotaWaitRequested;
    internal event RoutedEventHandler? RunBenchmarkSuiteRequested;
    internal event RoutedEventHandler? ResumePendingQueueRequested;
    internal event RoutedEventHandler? DiscardPendingQueueRequested;
    internal event RoutedEventHandler? InstallMissingDepRequested;
    internal event RoutedEventHandler? LocateMissingDepRequested;
    internal event RoutedEventHandler? SaveBenchmarkRequested;
    internal event RoutedEventHandler? SelectBenchmarkSkillsFolderRequested;
    internal event RoutedEventHandler? JumpToBenchmarkResultsTabRequested;
    internal event RoutedEventHandler? TogglePauseAllBenchmarksRequested;
    internal event RoutedEventHandler? StopBenchmarkSuiteRequested;
    internal event RoutedEventHandler? ToggleBenchmarkQuotaPauseRequested;
    internal event SelectionChangedEventHandler? SelectBenchmarkQuotaPausePctRequested;
    internal event SelectionChangedEventHandler? SelectBenchmarkTaskRequested;
    internal event SelectionChangedEventHandler? SelectCustomEvalModeRequested;
    internal event SelectionChangedEventHandler? SelectManualBenchmarkTaskRequested;
    internal event SelectionChangedEventHandler? SelectVersusRaceRequested;

    private void AddVersusContender(object sender, RoutedEventArgs e) => AddVersusContenderRequested?.Invoke(sender, e);
    private void PreviewEfforts(object sender, RoutedEventArgs e)
    {
        EffortPreview.Visibility = Visibility.Visible;
        ApplyEffortPreview.Focus();
    }

    private void CancelPreview(object sender, RoutedEventArgs e)
    {
        EffortPreview.Visibility = Visibility.Collapsed;
        SweepAllEffortsBtn.Focus();
    }

    private void SweepBaseModelEfforts(object sender, RoutedEventArgs e)
    {
        if (EffortPreview.Visibility != Visibility.Visible) return;
        EffortPreview.Visibility = Visibility.Collapsed;
        SweepBaseModelEffortsRequested?.Invoke(sender, e);
    }
    private void ResetVersusSlots(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = false;
        ResetVersusSlotsRequested?.Invoke(sender, e);
    }
    private void SelectBenchmarkTimeoutPreset(object sender, SelectionChangedEventArgs e) => SelectBenchmarkTimeoutPresetRequested?.Invoke(sender, e);
    private void StepBenchmarkRounds(object sender, RoutedEventArgs e) => StepBenchmarkRoundsRequested?.Invoke(sender, e);
    private void EditBenchmarkRounds(object sender, TextChangedEventArgs e) => EditBenchmarkRoundsRequested?.Invoke(sender, e);
    private void CommitBenchmarkRounds(object sender, RoutedEventArgs e) => CommitBenchmarkRoundsRequested?.Invoke(sender, e);
    private void EditBenchmarkTimeout(object sender, TextChangedEventArgs e) => EditBenchmarkTimeoutRequested?.Invoke(sender, e);
    private void CommitBenchmarkTimeout(object sender, RoutedEventArgs e) => CommitBenchmarkTimeoutRequested?.Invoke(sender, e);
    private void ToggleBenchmarkParallel(object sender, RoutedEventArgs e) => ToggleBenchmarkParallelRequested?.Invoke(sender, e);
    private void BrowseCustomBaseDir(object sender, RoutedEventArgs e) => BrowseCustomBaseDirRequested?.Invoke(sender, e);
    private void BrowseCustomEvalDir(object sender, RoutedEventArgs e) => BrowseCustomEvalDirRequested?.Invoke(sender, e);
    private void CancelBenchmarkAttempt(object sender, RoutedEventArgs e) => CancelBenchmarkAttemptRequested?.Invoke(sender, e);
    private void ClearTaskQueue(object sender, RoutedEventArgs e) => ClearTaskQueueRequested?.Invoke(sender, e);
    private void CopyBenchmarkTask(object sender, RoutedEventArgs e) => CopyBenchmarkTaskRequested?.Invoke(sender, e);
    private void ImportBenchmarkResult(object sender, RoutedEventArgs e) => ImportBenchmarkResultRequested?.Invoke(sender, e);
    private void OpenBenchmarkTaskSource(object sender, RoutedEventArgs e) => OpenBenchmarkTaskSourceRequested?.Invoke(sender, e);
    private void QueueAllNativeTasks(object sender, RoutedEventArgs e) => QueueAllNativeTasksRequested?.Invoke(sender, e);
    private void QueueFrontierTasks(object sender, RoutedEventArgs e) => QueueFrontierTasksRequested?.Invoke(sender, e);
    private void ReloadBenchmarkModels(object sender, RoutedEventArgs e) => ReloadBenchmarkModelsRequested?.Invoke(sender, e);
    private void ReloadBenchmarkSkills(object sender, RoutedEventArgs e) => ReloadBenchmarkSkillsRequested?.Invoke(sender, e);
    private void ResumeBenchmarkQuotaWait(object sender, RoutedEventArgs e) => ResumeBenchmarkQuotaWaitRequested?.Invoke(sender, e);
    private void RunBenchmarkSuite(object sender, RoutedEventArgs e) => RunBenchmarkSuiteRequested?.Invoke(sender, e);
    private void ResumePendingQueue(object sender, RoutedEventArgs e) => ResumePendingQueueRequested?.Invoke(sender, e);
    private void DiscardPendingQueue(object sender, RoutedEventArgs e) => DiscardPendingQueueRequested?.Invoke(sender, e);
    private void InstallMissingDep(object sender, RoutedEventArgs e) => InstallMissingDepRequested?.Invoke(sender, e);
    private void LocateMissingDep(object sender, RoutedEventArgs e) => LocateMissingDepRequested?.Invoke(sender, e);
    private void SaveBenchmark(object sender, RoutedEventArgs e) => SaveBenchmarkRequested?.Invoke(sender, e);
    private void SelectBenchmarkSkillsFolder(object sender, RoutedEventArgs e) => SelectBenchmarkSkillsFolderRequested?.Invoke(sender, e);
    private void JumpToBenchmarkResultsTab(object sender, RoutedEventArgs e) => JumpToBenchmarkResultsTabRequested?.Invoke(sender, e);
    private void TogglePauseAllBenchmarks(object sender, RoutedEventArgs e) => TogglePauseAllBenchmarksRequested?.Invoke(sender, e);
    private void StopBenchmarkSuite(object sender, RoutedEventArgs e) => StopBenchmarkSuiteRequested?.Invoke(sender, e);
    private void ToggleBenchmarkQuotaPause(object sender, RoutedEventArgs e) => ToggleBenchmarkQuotaPauseRequested?.Invoke(sender, e);
    private void SelectBenchmarkQuotaPausePct(object sender, SelectionChangedEventArgs e) => SelectBenchmarkQuotaPausePctRequested?.Invoke(sender, e);
    private void SelectBenchmarkTask(object sender, SelectionChangedEventArgs e) => SelectBenchmarkTaskRequested?.Invoke(sender, e);
    private void SelectCustomEvalMode(object sender, SelectionChangedEventArgs e) => SelectCustomEvalModeRequested?.Invoke(sender, e);
    private void SelectManualBenchmarkTask(object sender, SelectionChangedEventArgs e) => SelectManualBenchmarkTaskRequested?.Invoke(sender, e);
    private void SelectVersusRace(object sender, SelectionChangedEventArgs e) => SelectVersusRaceRequested?.Invoke(sender, e);
}

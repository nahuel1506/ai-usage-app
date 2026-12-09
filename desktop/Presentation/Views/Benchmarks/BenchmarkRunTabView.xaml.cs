using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkRunTabView : UserControl
{
    public BenchmarkRunTabView()
    {
        InitializeComponent();
        GuideSteps.StepRequested += ShowStep;
        GuideSource.SwitchRequested += () => ProjectRequested?.Invoke();
        CustomTaskIdBox.TextChanged += (_, _) => RefreshCustomSummary();
        CustomEvalModePicker.SelectionChanged += (_, _) => RefreshCustomSummary();
        ShowStep(0);
    }

    internal bool MultipleTasks => TaskMode.SelectedIndex == 1;

    internal void AddContenderRow(Border badge, ComboBox provider, ComboBox model, Control effort,
        ListBox? skills, Button? remove, bool showHeaders, bool reserveRemove)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star), MinWidth = 100 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star), MinWidth = 112 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.6, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(reserveRemove ? 72 : 0) });

        StackPanel AddField(int column, string label, Control field)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            if (showHeaders)
                panel.Children.Add(new TextBlock
                {
                    Text = label, Style = (Style)FindResource("Meta"), Margin = new Thickness(2, 0, 0, 4),
                });
            panel.Children.Add(field);
            Grid.SetColumn(panel, column);
            row.Children.Add(panel);
            return panel;
        }

        badge.Width = 28;
        badge.Margin = new Thickness(0, showHeaders ? 20 : 0, 10, 0);
        row.Children.Add(badge);
        AddField(1, "Proveedor", provider);
        AddField(2, "Modelo", model);
        var levels = AddField(3, "Esfuerzo", effort);
        if (remove is not null)
        {
            Grid.SetColumn(remove, 4);
            row.Children.Add(remove);
        }
        if (skills is not null)
        {
            Grid.SetRow(skills, 2);
            Grid.SetColumn(skills, 1);
            Grid.SetColumnSpan(skills, 3);
            skills.Margin = new Thickness(0, 5, 0, 4);
            row.Children.Add(skills);
        }
        // Keep every effort reachable beside the summary, including at the minimum window width.
        void Layout(bool narrow)
        {
            row.ColumnDefinitions[3].Width = narrow ? new GridLength(0) : new GridLength(2.6, GridUnitType.Star);
            Grid.SetRow(levels, narrow ? 1 : 0);
            Grid.SetColumn(levels, narrow ? 1 : 3);
            Grid.SetColumnSpan(levels, narrow ? 4 : 1);
            levels.Margin = new Thickness(0, narrow ? 6 : 0, 8, 0);
            if (showHeaders) levels.Children[0].Visibility = Visible(!narrow);
        }
        const int compactWidth = 800;
        bool compact = VersusPickersGrid.ActualWidth < compactWidth;
        Layout(compact);
        row.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < compactWidth;
            if (compact != narrow) Layout(compact = narrow);
        };
        VersusPickersGrid.Children.Add(row);
    }

    internal event RoutedEventHandler? AddVersusContenderRequested;
    internal event RoutedEventHandler? SweepBaseModelEffortsRequested;
    internal event RoutedEventHandler? ResetVersusSlotsRequested;
    internal event RoutedEventHandler? SelectGlobalSkillsModeRequested;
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
    internal event RoutedEventHandler? ToggleBenchmarkSkillCheckRequested;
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
    private void ResetVersusSlots(object sender, RoutedEventArgs e) => ResetVersusSlotsRequested?.Invoke(sender, e);
    private void SelectGlobalSkillsMode(object sender, RoutedEventArgs e) => SelectGlobalSkillsModeRequested?.Invoke(sender, e);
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
    private void ToggleBenchmarkSkillCheck(object sender, RoutedEventArgs e) => ToggleBenchmarkSkillCheckRequested?.Invoke(sender, e);
    private void SelectBenchmarkQuotaPausePct(object sender, SelectionChangedEventArgs e) => SelectBenchmarkQuotaPausePctRequested?.Invoke(sender, e);
    private void SelectBenchmarkTask(object sender, SelectionChangedEventArgs e) => SelectBenchmarkTaskRequested?.Invoke(sender, e);
    private void SelectCustomEvalMode(object sender, SelectionChangedEventArgs e) => SelectCustomEvalModeRequested?.Invoke(sender, e);
    private void SelectManualBenchmarkTask(object sender, SelectionChangedEventArgs e) => SelectManualBenchmarkTaskRequested?.Invoke(sender, e);
    private void SelectVersusRace(object sender, SelectionChangedEventArgs e) => SelectVersusRaceRequested?.Invoke(sender, e);
}

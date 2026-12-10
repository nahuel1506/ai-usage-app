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

    internal void AddContenderCard(
        Border badge,
        ComboBox providerPicker,
        ComboBox modelPicker,
        Control effortPicker,
        string runsCaption,
        Button duplicateBtn,
        Button? removeBtn,
        Button skillsBtn,
        FrameworkElement skillsChipsHost,
        Button? copyFromABtn,
        CheckBox abCheck)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 10),
        };
        card.SetResourceReference(Border.BackgroundProperty, "BgCanvas");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");

        var root = new StackPanel();

        // Top row: badge + branded provider combo + branded model combo + effort pills + runs pill + duplicate + remove
        var topHost = new Grid { Margin = new Thickness(14, 10, 12, 10) };
        topHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        topHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        topHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.82, GridUnitType.Star), MinWidth = 112, MaxWidth = 180 });
        topHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star), MinWidth = 128, MaxWidth = 290 });
        topHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        badge.Width = 26;
        badge.Height = 26;
        badge.VerticalAlignment = VerticalAlignment.Center;
        badge.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(badge, 0);
        topHost.Children.Add(badge);

        providerPicker.VerticalAlignment = VerticalAlignment.Center;
        providerPicker.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(providerPicker, 1);
        topHost.Children.Add(providerPicker);

        modelPicker.VerticalAlignment = VerticalAlignment.Center;
        modelPicker.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(modelPicker, 2);
        topHost.Children.Add(modelPicker);

        var effortWrap = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        effortWrap.Children.Add(effortPicker);
        Grid.SetColumn(effortWrap, 3);
        topHost.Children.Add(effortWrap);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var runsPill = new Border
        {
            CornerRadius = new CornerRadius(99),
            Padding = new Thickness(8, 2.5, 8, 2.5),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        runsPill.SetResourceReference(Border.BackgroundProperty, "BgSurfaceAlt");
        var runsText = new TextBlock
        {
            Text = runsCaption,
            FontSize = 11.5,
            Style = (Style)FindResource("Meta"),
        };
        runsPill.Child = runsText;
        actions.Children.Add(runsPill);
        actions.Children.Add(duplicateBtn);
        if (removeBtn is not null) actions.Children.Add(removeBtn);
        Grid.SetColumn(actions, 4);
        topHost.Children.Add(actions);

        // Integrated bottom strip: per-model skills button + removable chips + copy from A + individual A/B toggle
        var skillsStrip = new Border
        {
            CornerRadius = new CornerRadius(0, 0, 9, 9),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 8, 14, 8),
        };
        skillsStrip.SetResourceReference(Border.BackgroundProperty, "BgSurfaceAlt");
        skillsStrip.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");

        var stripGrid = new Grid();
        stripGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stripGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftSkills = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        skillsBtn.Margin = new Thickness(0, 0, 8, 0);
        skillsBtn.VerticalAlignment = VerticalAlignment.Center;
        leftSkills.Children.Add(skillsBtn);
        skillsChipsHost.VerticalAlignment = VerticalAlignment.Center;
        leftSkills.Children.Add(skillsChipsHost);
        Grid.SetColumn(leftSkills, 0);
        stripGrid.Children.Add(leftSkills);

        var rightSkills = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(10, 0, 0, 0),
        };
        if (copyFromABtn is not null)
        {
            copyFromABtn.Margin = new Thickness(0, 0, 10, 0);
            rightSkills.Children.Add(copyFromABtn);
        }
        abCheck.VerticalAlignment = VerticalAlignment.Center;
        rightSkills.Children.Add(abCheck);
        Grid.SetColumn(rightSkills, 1);
        stripGrid.Children.Add(rightSkills);

        skillsStrip.Child = stripGrid;

        root.Children.Add(topHost);
        root.Children.Add(skillsStrip);
        card.Child = root;

        // Responsive layout: drop effort pills and A/B strip cleanly on narrower windows.
        void Layout(bool narrow)
        {
            topHost.ColumnDefinitions[3].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetRow(effortWrap, narrow ? 1 : 0);
            Grid.SetColumn(effortWrap, narrow ? 1 : 3);
            Grid.SetColumnSpan(effortWrap, narrow ? 4 : 1);
            effortWrap.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(0, 0, 10, 0);

            Grid.SetRow(rightSkills, narrow ? 1 : 0);
            Grid.SetColumn(rightSkills, narrow ? 0 : 1);
            Grid.SetColumnSpan(rightSkills, narrow ? 2 : 1);
            rightSkills.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            rightSkills.Margin = narrow ? new Thickness(0, 7, 0, 0) : new Thickness(10, 0, 0, 0);
        }

        const double compactWidth = 940;
        var compact = VersusPickersGrid.ActualWidth > 0 && VersusPickersGrid.ActualWidth < compactWidth;
        Layout(compact);
        card.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            var narrow = e.NewSize.Width < compactWidth;
            if (compact != narrow) Layout(compact = narrow);
        };

        VersusPickersGrid.Children.Add(card);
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

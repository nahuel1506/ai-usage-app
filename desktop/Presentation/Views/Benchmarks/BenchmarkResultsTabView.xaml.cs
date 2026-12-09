using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkResultsTabView : UserControl
{
    public BenchmarkResultsTabView() => InitializeComponent();

    internal event RoutedEventHandler? ComparisonRequested;
    private void RequestComparison(object sender, RoutedEventArgs e) => ComparisonRequested?.Invoke(sender, e);

    internal sealed record FilterChoice(string Name, int RunCount, Brush? Color = null, string? Provider = null)
    {
        public string Hint => (Provider is null ? "" : $"{Provider} · ") + Name
            + (RunCount == 1 ? " · 1 corrida" : $" · {RunCount} corridas");
    }

    // Un cambio de selección conserva el foco y la posición de la lista.
    internal void RenderFilterChoices(WrapPanel host, bool changed, IEnumerable<FilterChoice> choices,
        IReadOnlySet<string> excluded, Action<string, bool> toggle)
    {
        if (changed || host.Children.Count == 0)
        {
            host.Children.Clear();
            var caption = (DataTemplate)FindResource("BenchmarkFilterCaption");
            foreach (var option in choices)
            {
                var check = new CheckBox
                {
                    Content = option, ContentTemplate = caption, ToolTip = option.Hint,
                    MaxWidth = 260, MinHeight = 26, Margin = new Thickness(0, 0, 18, 0),
                };
                System.Windows.Automation.AutomationProperties.SetName(check, option.Hint);
                check.Click += (_, _) => toggle(option.Name, check.IsChecked == true);
                host.Children.Add(check);
            }
        }
        foreach (CheckBox check in host.Children)
            check.IsChecked = !excluded.Contains(((FilterChoice)check.Content).Name);
    }

    internal event RoutedEventHandler? ToggleBenchmarkParetoRequested;
    internal event RoutedEventHandler? ClearLeaderboardEffortsRequested;
    internal event RoutedEventHandler? ClearLeaderboardModelsRequested;
    internal event RoutedEventHandler? ExportBenchmarksCsvRequested;
    internal event RoutedEventHandler? ExportBenchmarksJsonRequested;
    internal event RoutedEventHandler? ImportBenchmarksJsonRequested;
    internal event RoutedEventHandler? JumpToBenchmarkRunTabRequested;
    internal event RoutedEventHandler? SelectAllLeaderboardEffortsRequested;
    internal event RoutedEventHandler? SelectAllLeaderboardModelsRequested;
    internal event RoutedEventHandler? SelectAntigravityLeaderboardModelsRequested;
    internal event RoutedEventHandler? SelectBenchmarkUnitRequested;
    internal event RoutedEventHandler? SelectBenchmarkWindowRequested;
    internal event RoutedEventHandler? SelectClaudeLeaderboardModelsRequested;
    internal event RoutedEventHandler? SelectCodexLeaderboardModelsRequested;
    internal event RoutedEventHandler? SelectRecentRunsScopeRequested;
    internal event RoutedEventHandler? SelectHeatmapFilterRequested;
    internal event RoutedEventHandler? ExpandTestHeatmapRequested;
    internal event MouseButtonEventHandler? ClickBenchmarkRunRowRequested;
    internal event MouseButtonEventHandler? ClickLeaderboardRowRequested;
    internal event SelectionChangedEventHandler? FilterBenchmarksRequested;
    internal event SelectionChangedEventHandler? SelectBenchmarkRunRequested;
    internal event SelectionChangedEventHandler? SelectLeaderboardEntryRequested;
    internal event SizeChangedEventHandler? ChartSizeChangedRequested;

    private void ToggleBenchmarkPareto(object sender, RoutedEventArgs e) => ToggleBenchmarkParetoRequested?.Invoke(sender, e);
    private void ClearLeaderboardEfforts(object sender, RoutedEventArgs e) => ClearLeaderboardEffortsRequested?.Invoke(sender, e);
    private void ClearLeaderboardModels(object sender, RoutedEventArgs e) => ClearLeaderboardModelsRequested?.Invoke(sender, e);
    private void ExportBenchmarksCsv(object sender, RoutedEventArgs e) => ExportBenchmarksCsvRequested?.Invoke(sender, e);
    private void ExportBenchmarksJson(object sender, RoutedEventArgs e) => ExportBenchmarksJsonRequested?.Invoke(sender, e);
    private void ImportBenchmarksJson(object sender, RoutedEventArgs e) => ImportBenchmarksJsonRequested?.Invoke(sender, e);
    private void JumpToBenchmarkRunTab(object sender, RoutedEventArgs e) => JumpToBenchmarkRunTabRequested?.Invoke(sender, e);
    private void SelectAllLeaderboardEfforts(object sender, RoutedEventArgs e) => SelectAllLeaderboardEffortsRequested?.Invoke(sender, e);
    private void SelectAllLeaderboardModels(object sender, RoutedEventArgs e) => SelectAllLeaderboardModelsRequested?.Invoke(sender, e);
    private void SelectAntigravityLeaderboardModels(object sender, RoutedEventArgs e) => SelectAntigravityLeaderboardModelsRequested?.Invoke(sender, e);
    private void SelectBenchmarkUnit(object sender, RoutedEventArgs e) => SelectBenchmarkUnitRequested?.Invoke(sender, e);
    private void SelectBenchmarkWindow(object sender, RoutedEventArgs e) => SelectBenchmarkWindowRequested?.Invoke(sender, e);
    private void SelectClaudeLeaderboardModels(object sender, RoutedEventArgs e) => SelectClaudeLeaderboardModelsRequested?.Invoke(sender, e);
    private void SelectCodexLeaderboardModels(object sender, RoutedEventArgs e) => SelectCodexLeaderboardModelsRequested?.Invoke(sender, e);
    private void SelectRecentRunsScope(object sender, RoutedEventArgs e) => SelectRecentRunsScopeRequested?.Invoke(sender, e);
    private void SelectHeatmapFilter(object sender, RoutedEventArgs e) => SelectHeatmapFilterRequested?.Invoke(sender, e);
    private void ScatterVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) Dispatcher.InvokeAsync(() => ToggleBenchmarkParetoRequested?.Invoke(sender, new RoutedEventArgs()),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ToggleResultFilters(object sender, RoutedEventArgs e)
    {
        bool open = BmResultFilters.Visibility != Visibility.Visible;
        BmResultFilters.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Shared.Ui.SetButtonSelection(BmFilterToggle, open);
        BmModelsFilter.IsExpanded = BmEffortsFilter.IsExpanded = open;
    }

    internal void OpenResultFiles()
    {
        AnalysisTabs.SelectedItem = BenchmarkRunsTab;
        Dispatcher.InvokeAsync(() => BmResultFiles.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    internal void EnsureVisibleAnalysis()
    {
        if (AnalysisTabs.SelectedItem is not TabItem { Visibility: Visibility.Visible })
            AnalysisTabs.SelectedItem = AnalysisTabs.Items.OfType<TabItem>().First(tab => tab.Visibility == Visibility.Visible);
    }

    private void OpenAnalysis(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != AnalysisTabs || MatrixTab is null) return;
        bool matrix = AnalysisTabs.SelectedItem == MatrixTab;
        MatrixHeading.Visibility = matrix ? Visibility.Visible : Visibility.Collapsed;
        MatrixScopeBox.Visibility = matrix ? Visibility.Visible : Visibility.Collapsed;
        BmMatrixPlot.Visibility = matrix && MatrixGrid?.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ComparisonRequested?.Invoke(MatrixTab, new RoutedEventArgs());
        if (AnalysisTabs.SelectedItem == BenchmarkHeatmapCard)
            ExpandTestHeatmapRequested?.Invoke(sender, e);
    }

    private void ClickBenchmarkRunRow(object sender, MouseButtonEventArgs e) => ClickBenchmarkRunRowRequested?.Invoke(sender, e);
    private bool comparingByMouse;
    private object? selectionBeforeComparison;

    private void ClickLeaderboardRow(object sender, MouseButtonEventArgs e)
    {
        for (var node = e.OriginalSource as Visual; node is not null && node is not DataGridRow;
             node = VisualTreeHelper.GetParent(node) as Visual)
        {
            if (node is not CheckBox { Tag: "pick" }) continue;
            // The DataGridCell may select its row on mouse-down before the checkbox
            // raises Click. Keep the existing detail and leave the native click intact.
            comparingByMouse = true;
            selectionBeforeComparison = BenchmarkLeaderboardGrid.SelectedItem;
            Dispatcher.InvokeAsync(() =>
            {
                comparingByMouse = false;
                selectionBeforeComparison = null;
            }, System.Windows.Threading.DispatcherPriority.Input);
            return;
        }
        ClickLeaderboardRowRequested?.Invoke(sender, e);
    }

    private void FilterBenchmarks(object sender, SelectionChangedEventArgs e) => FilterBenchmarksRequested?.Invoke(sender, e);
    private void SelectBenchmarkRun(object sender, SelectionChangedEventArgs e) => SelectBenchmarkRunRequested?.Invoke(sender, e);
    private void SelectLeaderboardEntry(object sender, SelectionChangedEventArgs e)
    {
        if (comparingByMouse)
        {
            BenchmarkLeaderboardGrid.SelectedItem = selectionBeforeComparison;
            return;
        }
        SelectLeaderboardEntryRequested?.Invoke(sender, e);
    }
    private void ChartSizeChanged(object sender, SizeChangedEventArgs e) => ChartSizeChangedRequested?.Invoke(sender, e);
}

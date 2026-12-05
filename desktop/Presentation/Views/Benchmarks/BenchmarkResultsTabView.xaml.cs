using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AIUsage.Presentation.Views.Benchmarks;

public partial class BenchmarkResultsTabView : UserControl
{
    public BenchmarkResultsTabView() => InitializeComponent();

    internal event RoutedEventHandler? ToggleBenchmarkParetoRequested;
    internal event RoutedEventHandler? ClearAllBenchmarksRequested;
    internal event RoutedEventHandler? ClearLeaderboardEffortsRequested;
    internal event RoutedEventHandler? ClearLeaderboardModelsRequested;
    internal event RoutedEventHandler? ExportBenchmarksCsvRequested;
    internal event RoutedEventHandler? JumpToBenchmarkRunTabRequested;
    internal event RoutedEventHandler? SelectAllLeaderboardEffortsRequested;
    internal event RoutedEventHandler? SelectAllLeaderboardModelsRequested;
    internal event RoutedEventHandler? SelectAntigravityLeaderboardModelsRequested;
    internal event RoutedEventHandler? SelectBenchmarkAxisRequested;
    internal event RoutedEventHandler? SelectCodexLeaderboardModelsRequested;
    internal event RoutedEventHandler? SelectRecentRunsScopeRequested;
    internal event MouseButtonEventHandler? ClickBenchmarkRunRowRequested;
    internal event MouseButtonEventHandler? ClickLeaderboardRowRequested;
    internal event SelectionChangedEventHandler? FilterBenchmarksRequested;
    internal event SelectionChangedEventHandler? SelectBenchmarkRunRequested;
    internal event SelectionChangedEventHandler? SelectLeaderboardEntryRequested;
    internal event SizeChangedEventHandler? ChartSizeChangedRequested;

    private void ToggleBenchmarkPareto(object sender, RoutedEventArgs e) => ToggleBenchmarkParetoRequested?.Invoke(sender, e);
    private void ClearAllBenchmarks(object sender, RoutedEventArgs e) => ClearAllBenchmarksRequested?.Invoke(sender, e);
    private void ClearLeaderboardEfforts(object sender, RoutedEventArgs e) => ClearLeaderboardEffortsRequested?.Invoke(sender, e);
    private void ClearLeaderboardModels(object sender, RoutedEventArgs e) => ClearLeaderboardModelsRequested?.Invoke(sender, e);
    private void ExportBenchmarksCsv(object sender, RoutedEventArgs e) => ExportBenchmarksCsvRequested?.Invoke(sender, e);
    private void JumpToBenchmarkRunTab(object sender, RoutedEventArgs e) => JumpToBenchmarkRunTabRequested?.Invoke(sender, e);
    private void SelectAllLeaderboardEfforts(object sender, RoutedEventArgs e) => SelectAllLeaderboardEffortsRequested?.Invoke(sender, e);
    private void SelectAllLeaderboardModels(object sender, RoutedEventArgs e) => SelectAllLeaderboardModelsRequested?.Invoke(sender, e);
    private void SelectAntigravityLeaderboardModels(object sender, RoutedEventArgs e) => SelectAntigravityLeaderboardModelsRequested?.Invoke(sender, e);
    private void SelectBenchmarkAxis(object sender, RoutedEventArgs e) => SelectBenchmarkAxisRequested?.Invoke(sender, e);
    private void SelectCodexLeaderboardModels(object sender, RoutedEventArgs e) => SelectCodexLeaderboardModelsRequested?.Invoke(sender, e);
    private void SelectRecentRunsScope(object sender, RoutedEventArgs e) => SelectRecentRunsScopeRequested?.Invoke(sender, e);
    private void ClickBenchmarkRunRow(object sender, MouseButtonEventArgs e) => ClickBenchmarkRunRowRequested?.Invoke(sender, e);
    private void ClickLeaderboardRow(object sender, MouseButtonEventArgs e) => ClickLeaderboardRowRequested?.Invoke(sender, e);
    private void FilterBenchmarks(object sender, SelectionChangedEventArgs e) => FilterBenchmarksRequested?.Invoke(sender, e);
    private void SelectBenchmarkRun(object sender, SelectionChangedEventArgs e) => SelectBenchmarkRunRequested?.Invoke(sender, e);
    private void SelectLeaderboardEntry(object sender, SelectionChangedEventArgs e) => SelectLeaderboardEntryRequested?.Invoke(sender, e);
    private void ChartSizeChanged(object sender, SizeChangedEventArgs e) => ChartSizeChangedRequested?.Invoke(sender, e);
}

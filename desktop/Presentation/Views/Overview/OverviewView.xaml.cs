using System.Windows;
using System.Windows.Controls;

namespace AIUsage.Presentation.Views.Overview;

public partial class OverviewView : UserControl
{
    public OverviewView() => InitializeComponent();

    internal event RoutedEventHandler? JumpToProviderActivityRequested;
    internal event RoutedEventHandler? SelectOverviewChartProviderRequested;
    internal event SizeChangedEventHandler? ChartSizeChangedRequested;
    internal event RoutedEventHandler? OpenRecordingsRequested;

    private void JumpToProviderActivity(object sender, RoutedEventArgs e) => JumpToProviderActivityRequested?.Invoke(sender, e);
    private void SelectOverviewChartProvider(object sender, RoutedEventArgs e) => SelectOverviewChartProviderRequested?.Invoke(sender, e);
    private void ChartSizeChanged(object sender, SizeChangedEventArgs e) => ChartSizeChangedRequested?.Invoke(sender, e);
    private void OpenRecordings(object sender, RoutedEventArgs e) => OpenRecordingsRequested?.Invoke(sender, e);
}

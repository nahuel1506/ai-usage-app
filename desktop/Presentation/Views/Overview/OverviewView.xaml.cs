using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Overview;

public partial class OverviewView : UserControl
{
    public OverviewView() => InitializeComponent();

    internal event RoutedEventHandler? JumpToProviderActivityRequested;
    internal event RoutedEventHandler? SelectOverviewChartProviderRequested;
    internal event RoutedEventHandler? SelectOverviewChartWindowRequested;
    internal event RoutedEventHandler? SelectOverviewAgPoolRequested;
    internal event SizeChangedEventHandler? ChartSizeChangedRequested;

    private void JumpToProviderActivity(object sender, RoutedEventArgs e) => JumpToProviderActivityRequested?.Invoke(sender, e);
    private void SelectOverviewChartProvider(object sender, RoutedEventArgs e) => SelectOverviewChartProviderRequested?.Invoke(sender, e);
    private void SelectOverviewChartWindow(object sender, RoutedEventArgs e) => SelectOverviewChartWindowRequested?.Invoke(sender, e);
    private void SelectOverviewAgPool(object sender, RoutedEventArgs e) => SelectOverviewAgPoolRequested?.Invoke(sender, e);
    private void ChartSizeChanged(object sender, SizeChangedEventArgs e) => ChartSizeChangedRequested?.Invoke(sender, e);
}

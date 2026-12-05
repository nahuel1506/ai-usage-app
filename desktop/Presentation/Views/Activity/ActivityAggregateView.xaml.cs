using System.Windows;
using System.Windows.Controls;

namespace AIUsage.Presentation.Views.Activity;

public partial class ActivityAggregateView : UserControl
{
    public ActivityAggregateView() => InitializeComponent();

    internal event RoutedEventHandler? SelectAnalyticsBlockWindowRequested;
    internal event RoutedEventHandler? SelectComparisonMetricRequested;
    internal event RoutedEventHandler? ExpandAnalyticsSectionRequested;
    internal event SizeChangedEventHandler? ChartSizeChangedRequested;

    private void SelectAnalyticsBlockWindow(object sender, RoutedEventArgs e) => SelectAnalyticsBlockWindowRequested?.Invoke(sender, e);
    private void SelectComparisonMetric(object sender, RoutedEventArgs e) => SelectComparisonMetricRequested?.Invoke(sender, e);
    private void ExpandAnalyticsSection(object sender, RoutedEventArgs e) => ExpandAnalyticsSectionRequested?.Invoke(sender, e);
    private void ChartSizeChanged(object sender, SizeChangedEventArgs e) => ChartSizeChangedRequested?.Invoke(sender, e);
}

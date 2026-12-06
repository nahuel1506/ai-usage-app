using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Activity;

public partial class ActivityAggregateView : UserControl
{
    public ActivityAggregateView() => InitializeComponent();

    internal event RoutedEventHandler? SelectAnalyticsUnitRequested;
    internal event RoutedEventHandler? SelectAnalyticsWindowRequested;
    internal event SizeChangedEventHandler? ChartSizeChangedRequested;

    private void SelectAnalyticsUnit(object sender, RoutedEventArgs e) => SelectAnalyticsUnitRequested?.Invoke(sender, e);
    private void SelectAnalyticsWindow(object sender, RoutedEventArgs e) => SelectAnalyticsWindowRequested?.Invoke(sender, e);
    private void ChartSizeChanged(object sender, SizeChangedEventArgs e) => ChartSizeChangedRequested?.Invoke(sender, e);
}

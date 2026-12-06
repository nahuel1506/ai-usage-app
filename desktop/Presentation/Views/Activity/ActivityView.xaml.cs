using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Activity;

public partial class ActivityView : UserControl
{
    public ActivityView() => InitializeComponent();

    internal event RoutedEventHandler? SwitchProviderRequested;
    internal event SelectionChangedEventHandler? SelectProjectRequested;
    internal event SelectionChangedEventHandler? SelectSessionRequested;
    internal event RoutedEventHandler? SelectPeriodRequested;
    internal event RoutedEventHandler? ResetActivityFiltersRequested;

    private void SwitchProvider(object sender, RoutedEventArgs e) => SwitchProviderRequested?.Invoke(sender, e);
    private void SelectProject(object sender, SelectionChangedEventArgs e) => SelectProjectRequested?.Invoke(sender, e);
    private void SelectSession(object sender, SelectionChangedEventArgs e) => SelectSessionRequested?.Invoke(sender, e);
    private void SelectPeriod(object sender, RoutedEventArgs e) => SelectPeriodRequested?.Invoke(sender, e);
    private void ResetActivityFilters(object sender, RoutedEventArgs e) => ResetActivityFiltersRequested?.Invoke(sender, e);
}

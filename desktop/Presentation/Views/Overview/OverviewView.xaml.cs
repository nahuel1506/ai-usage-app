using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Overview;

public partial class OverviewView : UserControl
{
    public OverviewView() => InitializeComponent();

    internal event RoutedEventHandler? JumpToProviderActivityRequested;
    private void JumpToProviderActivity(object sender, RoutedEventArgs e) => JumpToProviderActivityRequested?.Invoke(sender, e);

    internal void SetWeeklyOnly(bool weeklyOnly)
    {
        var visibility = weeklyOnly ? Visibility.Collapsed : Visibility.Visible;
        if (ShortHistory.Visibility == visibility) return;
        ShortHistory.Visibility = visibility;
        LayoutHistory(HistoryGrid.ActualWidth);
    }

    private void ArrangeHistory(object sender, SizeChangedEventArgs e) => LayoutHistory(e.NewSize.Width);

    private void LayoutHistory(double width)
    {
        bool hasShort = ShortHistory.Visibility == Visibility.Visible;
        bool sideBySide = hasShort && width >= 660;
        bool stacked = hasShort && !sideBySide;
        RightColumn.Width = sideBySide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(WeeklyDivider, sideBySide ? 1 : 0);
        Grid.SetRow(WeeklyDivider, stacked ? 1 : 0);
        ShortHistory.Margin = new Thickness(0, 0, sideBySide ? 16 : 0, stacked ? 14 : 0);
        WeeklyDivider.Padding = new Thickness(sideBySide ? 16 : 0, stacked ? 12 : 0, 0, 0);
        WeeklyDivider.BorderThickness = new Thickness(sideBySide ? 1 : 0, stacked ? 1 : 0, 0, 0);
    }
}

using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Overview;

public partial class OverviewView : UserControl
{
    public OverviewView() => InitializeComponent();

    public static readonly DependencyProperty CompactBalancesProperty =
        DependencyProperty.Register(nameof(CompactBalances), typeof(bool), typeof(OverviewView));

    public bool CompactBalances
    {
        get => (bool)GetValue(CompactBalancesProperty);
        private set => SetValue(CompactBalancesProperty, value);
    }

    private void FitBalances(object sender, SizeChangedEventArgs e) => CompactBalances = e.NewSize.Width < 955;

    internal event RoutedEventHandler? JumpToProviderActivityRequested;
    private void JumpToProviderActivity(object sender, RoutedEventArgs e) => JumpToProviderActivityRequested?.Invoke(sender, e);

    internal void SetHistories(bool showShort, bool showWeekly)
    {
        var shortVisibility = showShort ? Visibility.Visible : Visibility.Collapsed;
        var weeklyVisibility = showWeekly ? Visibility.Visible : Visibility.Collapsed;
        if (ShortHistory.Visibility == shortVisibility && WeeklyDivider.Visibility == weeklyVisibility) return;
        ShortHistory.Visibility = shortVisibility;
        WeeklyDivider.Visibility = weeklyVisibility;
        NoHistory.Visibility = showShort || showWeekly ? Visibility.Collapsed : Visibility.Visible;
        LayoutHistory(HistoryGrid.ActualWidth);
    }

    private void ArrangeHistory(object sender, SizeChangedEventArgs e) => LayoutHistory(e.NewSize.Width);

    private void LayoutHistory(double width)
    {
        bool both = ShortHistory.Visibility == Visibility.Visible && WeeklyDivider.Visibility == Visibility.Visible;
        bool sideBySide = both && width >= 660;
        bool stacked = both && !sideBySide;
        RightColumn.Width = sideBySide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(WeeklyDivider, sideBySide ? 1 : 0);
        Grid.SetRow(WeeklyDivider, stacked ? 1 : 0);
        ShortHistory.Margin = new Thickness(0, 0, sideBySide ? 25 : 0, stacked ? 14 : 0);
        WeeklyDivider.Padding = new Thickness(sideBySide ? 24 : 0, stacked ? 12 : 0, 0, 0);
        WeeklyDivider.BorderThickness = new Thickness(sideBySide ? 1 : 0, stacked ? 1 : 0, 0, 0);
    }
}

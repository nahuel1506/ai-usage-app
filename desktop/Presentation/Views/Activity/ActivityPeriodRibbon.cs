using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed partial class ActivityPeriodRibbon : UserControl
{
    private sealed record Slot(ActivityPeriod Period, int Index);

    private IReadOnlyList<ActivityPeriod> periods = [];
    private string? selected;
    private Action<string>? select;
    private Action<bool>? setWeekly;
    private Action<int>? moved;
    private int start = -1;
    private int pageSize;
    private bool Pinned => periods.Count > 0 && periods[^1].Current;
    private int HistoryCount => periods.Count - (Pinned ? 1 : 0);
    internal IReadOnlyList<ActivityPeriod> VisiblePeriods { get; private set; } = [];
    internal IEnumerable<Button> PeriodButtons => Slots.Children.OfType<Button>();

    public ActivityPeriodRibbon()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged || e.NewSize.Width <= 0) return;
            var width = e.NewSize.Width;
            var wrap = width < 475;
            Grid.SetRow(Tools, wrap ? 1 : 0);
            Grid.SetColumn(Tools, wrap ? 0 : 1);
            Tools.HorizontalAlignment = wrap ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            Tools.Margin = wrap ? new Thickness(0, 6, 0, 4) : default;
            Title.FontSize = width < 600 ? 19 : 21;
            LayoutBudget(width);
            Refresh(true);
        };
    }

    internal void SetSummary(FrameworkElement? budget, FrameworkElement? totals)
    {
        Budget.Content = budget;
        Totals.Content = totals;
        LayoutBudget(ActualWidth);
    }

    private void LayoutBudget(double width)
    {
        var visible = Budget.Content is not null;
        var wide = visible && width >= 790;
        BudgetColumn.Width = wide ? new GridLength(1.08, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(Budget, wide ? 0 : 1);
        Grid.SetRow(Comparison, visible && !wide ? 1 : 0);
        Comparison.BorderThickness = wide ? new Thickness(1, 0, 0, 0) : default;
        Comparison.Padding = wide ? new Thickness(20, 0, 0, 0) : default;
        Comparison.Margin = visible && !wide ? new Thickness(0, 14, 0, 0) : default;
        SummaryFrame.BorderThickness = visible ? new Thickness(0, 0, 0, 1) : default;
        SummaryFrame.Padding = visible ? new Thickness(0, 4, 0, 17) : default;
        Rail.Margin = new Thickness(0, 0, 0, visible ? 10 : 21);
    }

    internal void Show(IReadOnlyList<ActivityPeriod> periods, string? selectedKey, bool weekly, bool both,
        Action<string> select, Action<bool> switchWeekly, int viewportStart, bool followSelection, Action<int> moveViewport, string? projectName = null,
        string? chatName = null)
    {
        this.periods = periods;
        selected = selectedKey;
        this.select = select;
        setWeekly = switchWeekly;
        moved = moveViewport;
        start = viewportStart;
        var parent = chatName is not null ? projectName : projectName is not null ? "Todos los proyectos" : null;
        ParentProject.Visibility = parent is not null ? Visibility.Visible : Visibility.Collapsed;
        ParentLabel.Text = parent ?? "";
        ParentProject.ToolTip = parent is not null ? $"Volver a {parent}" : null;
        ParentIcon.Data = (System.Windows.Media.Geometry)FindResource(chatName is null ? "IconLayersGeo" : "IconFolderGeo");
        AutomationProperties.SetName(ParentProject, parent is not null ? $"Volver a {parent}" : "");
        Title.Text = chatName ?? projectName ?? "Todos los proyectos";
        AutomationProperties.SetName(Slots, "Períodos de " + (chatName ?? projectName ?? "la cuenta"));
        Scales.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        SingleScale.Visibility = !both && (periods.Count > 0 || chatName is null) ? Visibility.Visible : Visibility.Collapsed;
        SingleScale.Text = weekly ? "Solo semanal" : "Solo 5 h";
        SingleIcon.Data = (System.Windows.Media.Geometry)FindResource(weekly ? "IconCalendarGeo" : "IconClockGeo");
        Selector.SetIsSelected(Hours, !weekly);
        Selector.SetIsSelected(Weeks, weekly);
        Refresh(followSelection);
    }

    private void SwitchScale(object sender, RoutedEventArgs e)
    {
        if (!Selector.GetIsSelected((Button)sender)) setWeekly?.Invoke(sender == Weeks);
    }

    private void Page(object sender, RoutedEventArgs e)
    {
        // Page by historical periods only. The current period remains pinned.
        Choose(sender == RightPage ? start - 1 : Math.Min(HistoryCount - 1, start + 2 * pageSize - 1));
    }

    private void NavigatePeriods(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not Button { DataContext: Slot slot }) return;
        var target = e.Key switch
        {
            Key.Home => periods.Count - 1,
            Key.End => 0,
            Key.Left => slot.Index + 1,
            Key.Right => slot.Index - 1,
            _ => (int?)null
        };
        if (target is not { } index) return;
        e.Handled = true;
        if (slot.Period.Current && index == slot.Index - 1 && e.Key == Key.Right)
            index = start + pageSize - 1;
        Choose(index);
    }

    private void ClickSlot(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Slot slot }) Choose(slot.Index);
    }

    private void Choose(int index)
    {
        if (index < 0 || index >= periods.Count) return;
        var key = periods[index].Key;
        var focused = IsKeyboardFocusWithin;
        if (key != selected) select?.Invoke(key);
        if (focused) PeriodButtons.FirstOrDefault(b => Equals(b.Tag, key))?.Focus();
    }

    private void Refresh(bool followSelection)
    {
        var width = ActualWidth > 0 ? ActualWidth : 764;
        var summary = Budget.Content is not null;
        if (summary && width >= 790) width = width / 2.08 - 21;
        var slotWidth = summary ? 102 : 144;
        var capacity = summary && periods.Count * slotWidth <= width
            ? Math.Max(2, periods.Count) : Math.Max(2, (int)((width - 72) / slotWidth));
        var size = Math.Min(HistoryCount, capacity - (Pinned ? 1 : 0));
        var last = HistoryCount - size;
        var previous = start;
        var target = periods.Count - 1;
        while (target >= 0 && periods[target].Key != selected) target--;

        // The data arrives in chronological order, but pages start at the newest period.
        var resized = pageSize != size;
        pageSize = size;
        var outsidePage = target >= 0 && target < HistoryCount && (target < start || target >= start + size);
        if (resized || start < 0 || start > last || outsidePage || (followSelection && target == HistoryCount))
        {
            start = size == 0 || target < 0 || target >= HistoryCount ? last
                : Math.Max(0, last - (HistoryCount - 1 - target) / size * size);
        }

        Rail.Visibility = periods.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Pager.Visibility = last > 0 ? Visibility.Visible : Visibility.Collapsed;
        RightPage.IsEnabled = start > 0;
        LeftPage.IsEnabled = start < last;

        RenderSlots();
        if (previous != start && periods.Count > 0) moved?.Invoke(start);
    }

    private void RenderSlots()
    {
        var indexes = Enumerable.Range(start, pageSize).ToList();
        if (Pinned) indexes.Add(periods.Count - 1);
        indexes.Reverse();
        VisiblePeriods = indexes.Select(i => periods[i]).ToArray();
        while (Slots.Children.Count > indexes.Count) Slots.Children.RemoveAt(Slots.Children.Count - 1);
        for (var i = 0; i < indexes.Count; i++)
        {
            if (i == Slots.Children.Count)
            {
                var created = new Button { Style = (Style)Resources["PeriodSlot"] };
                created.Click += ClickSlot;
                Slots.Children.Add(created);
            }
            var button = (Button)Slots.Children[i];
            var item = VisiblePeriods[i];
            var active = item.Key == selected;
            var slot = new Slot(item, indexes[i]);
            if (!slot.Equals(button.DataContext)) button.DataContext = slot;
            button.BorderThickness = i == 0 ? default : new Thickness(1, 0, 0, 0);
            button.Tag = item.Key;
            Selector.SetIsSelected(button, active);
            var name = item.Label + (item.Current ? " · En curso" : "") + " · " + item.ValueLabel +
                       (active ? " · Seleccionado" : "");
            AutomationProperties.SetName(button, name);
            button.ToolTip = item.Hint.Length > 0 ? name + Environment.NewLine + item.Hint : name;
        }
    }
}

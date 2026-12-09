using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed partial class ActivityPeriodRibbon : UserControl
{
    private sealed record Slot(ActivityPeriod Period, string Stamp, int Index);

    private IReadOnlyList<ActivityPeriod> periods = [];
    private string? selected;
    private Action<string>? select;
    private Action<bool>? setWeekly;
    private Action<int>? moved;
    private bool reversed;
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
            Refresh(true);
        };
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
        var parent = chatName is not null && projectName is not null;
        ParentProject.Visibility = parent ? Visibility.Visible : Visibility.Collapsed;
        ParentLabel.Text = parent ? projectName : "";
        ParentProject.ToolTip = parent ? $"Volver a {projectName}" : null;
        AutomationProperties.SetName(ParentProject, parent ? $"Volver a {projectName}" : "");
        Title.Text = chatName ?? projectName ?? (both ? "Consumo de la cuenta" : weekly ? "Consumo semanal" : "Consumo de 5 h");
        Folder.Visibility = ProjectUnit.Visibility = projectName is null || chatName is not null ? Visibility.Collapsed : Visibility.Visible;
        Unit.Text = both ? "Cuota del proyecto" : weekly ? "Cuota semanal" : "Cuota de 5 h";
        AutomationProperties.SetName(Slots, "Períodos de " + (chatName ?? projectName ?? "la cuenta"));
        Scales.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        Selector.SetIsSelected(Hours, !weekly);
        Selector.SetIsSelected(Weeks, weekly);
        Refresh(followSelection);
    }

    private void SwitchScale(object sender, RoutedEventArgs e)
    {
        if (!Selector.GetIsSelected((Button)sender)) setWeekly?.Invoke(sender == Weeks);
    }

    private void Reverse(object sender, RoutedEventArgs e)
    {
        reversed = !reversed;
        Refresh(false);
    }

    private void Page(object sender, RoutedEventArgs e)
    {
        // Page by historical periods only. The current period remains pinned.
        var older = (sender == RightPage) != reversed;
        Choose(older ? start - 1 : Math.Min(HistoryCount - 1, start + 2 * pageSize - 1));
    }

    private void NavigatePeriods(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not Button { DataContext: Slot slot }) return;
        var right = reversed ? 1 : -1;
        var target = e.Key switch
        {
            Key.Home => periods.Count - 1,
            Key.End => 0,
            Key.Left => slot.Index - right,
            Key.Right => slot.Index + right,
            _ => (int?)null
        };
        if (target is not { } index) return;
        e.Handled = true;
        if (slot.Period.Current && index == slot.Index - 1 && e.Key is Key.Left or Key.Right)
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
        var capacity = Math.Max(2, (int)(width / (width >= 900 ? 138 : 124)));
        var size = Math.Min(HistoryCount, capacity - (Pinned ? 1 : 0));
        var last = HistoryCount - size;
        var previous = start;
        var target = periods.Count - 1;
        while (target >= 0 && periods[target].Key != selected) target--;

        // Keep the position chronological even when the order on screen is reversed.
        // Page boundaries are counted from the latest date, even when drawing in reverse.
        var resized = pageSize != size;
        pageSize = size;
        var outsidePage = target >= 0 && target < HistoryCount && (target < start || target >= start + size);
        if (resized || start < 0 || start > last || outsidePage || (followSelection && target == HistoryCount))
        {
            start = size == 0 || target < 0 || target >= HistoryCount ? last
                : Math.Max(0, last - (HistoryCount - 1 - target) / size * size);
        }

        Rail.Visibility = periods.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ReverseOrder.Visibility = periods.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        var edge = Pinned ? "actual" : "más reciente";
        AutomationProperties.SetName(ReverseOrder, $"Mostrar el período {edge} a la " + (reversed ? "izquierda" : "derecha"));
        Pager.Visibility = last > 0 ? Visibility.Visible : Visibility.Collapsed;
        var older = reversed ? LeftPage : RightPage;
        var newer = reversed ? RightPage : LeftPage;
        older.IsEnabled = start > 0;
        newer.IsEnabled = start < last;
        AutomationProperties.SetName(older, "Períodos anteriores");
        AutomationProperties.SetName(newer, "Períodos más recientes");

        RenderSlots(width);
        if (previous != start && periods.Count > 0) moved?.Invoke(start);
    }

    private void RenderSlots(double width)
    {
        var indexes = Enumerable.Range(start, pageSize).ToList();
        if (Pinned) indexes.Add(periods.Count - 1);
        if (!reversed) indexes.Reverse();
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
            var slot = new Slot(item, Stamp(item), indexes[i]);
            if (!slot.Equals(button.DataContext)) button.DataContext = slot;
            button.BorderThickness = i == 0 ? default : new Thickness(1, 0, 0, 0);
            button.FontSize = width < 640 ? 18 : 20;
            button.Tag = item.Key;
            Selector.SetIsSelected(button, active);
            var name = item.Label + (item.Current ? " · En curso" : "") + " · " + item.ValueLabel +
                       (active ? " · Seleccionado" : "");
            AutomationProperties.SetName(button, name);
            button.ToolTip = item.Hint.Length > 0 ? name + Environment.NewLine + item.Hint : name;
        }
    }

    private static string Stamp(ActivityPeriod period)
    {
        if (period.Start is not { } start) return period.Label;
        var local = start.ToLocalTime();
        if (!period.Weekly) return period.Current ? local.ToString("HH:mm", Locale)
            : local.ToString("d MMM", Locale).TrimEnd('.') + $"  {local:HH:mm}";
        return period.End is { } end && local.Month != end.ToLocalTime().Month
            ? $"{local:d'/'MM}–{end.ToLocalTime():d'/'MM}" : period.Interval;
    }
}

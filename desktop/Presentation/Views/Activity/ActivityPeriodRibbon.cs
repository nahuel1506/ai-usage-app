using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed partial class ActivityPeriodRibbon : UserControl
{
    private Action<string>? select;
    private Action<bool>? setWeekly;
    private ActivityPeriod? current;
    internal ActivityPeriod? SelectedPeriod { get; private set; }
    internal IReadOnlyList<ActivityPeriod> VisiblePeriods { get; private set; } = [];
    private bool historyDirty;

    internal IEnumerable<Button> PrepareHistory()
    {
        if (historyDirty)
        {
            RenderSlots();
            historyDirty = false;
        }
        return Slots.Children.OfType<Button>();
    }

    public ActivityPeriodRibbon()
    {
        InitializeComponent();
        SizeChanged += (_, e) => AdjustHeader(e.NewSize.Width);
        Unloaded += (_, _) => PeriodPopup.IsOpen = false;
    }

    private void AdjustHeader(double width)
    {
        var inline = width >= 490 + (Scales.Visibility == Visibility.Visible ? 180 : 0) +
            (ReturnCurrent.Visibility == Visibility.Visible ? 125 : 0) +
            (TimelineToggle.Visibility == Visibility.Visible ? 95 : 0);
        Grid.SetColumnSpan(Identity, inline ? 1 : 2);
        Grid.SetColumn(Tools, inline ? 1 : 0);
        Grid.SetColumnSpan(Tools, inline ? 1 : 2);
        Grid.SetRow(Tools, inline ? 0 : 1);
        Tools.HorizontalAlignment = inline ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        Tools.Margin = new Thickness(0, inline ? 5 : 12, 0, 0);
    }

    internal void Show(IReadOnlyList<ActivityPeriod> periods, string? selectedKey, bool weekly, bool both,
        Action<string> select, Action<bool> switchWeekly, string? projectName = null, string? chatName = null, bool timeline = false)
    {
        this.select = select;
        setWeekly = switchWeekly;
        var parent = chatName is not null ? projectName : projectName is not null ? "Todos los proyectos" : null;
        ParentProject.Visibility = parent is not null ? Visibility.Visible : Visibility.Collapsed;
        ParentLabel.Text = parent ?? "";
        ParentIcon.Data = (Geometry)FindResource(chatName is null ? "IconLayersGeo" : "IconFolderGeo");
        AutomationProperties.SetName(ParentProject, parent is not null ? $"Volver a {parent}" : "");
        var title = timeline ? "Actividad por chat" : chatName ?? projectName ?? "Todos los proyectos";
        if (title != Title.Text || weekly != Selector.GetIsSelected(Weeks) ||
            selectedKey != SelectedPeriod?.Key || periods.Count == 0)
            PeriodPopup.IsOpen = false;
        Title.Text = title;
        AutomationProperties.SetName(Slots, "Períodos de " + title);
        Scales.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        Selector.SetIsSelected(Hours, !weekly);
        Selector.SetIsSelected(Weeks, weekly);
        HistoryTitle.Text = weekly ? "Semanas" : "Bloques de 5 horas";
        UsageTitle.Text = chatName is not null ? "Uso del chat" : projectName is not null ? "Uso del proyecto" : "Uso de la cuenta";

        // The input is chronological, with the current window last, even if it is empty.
        VisiblePeriods = periods.Reverse().ToArray();
        current = VisiblePeriods.FirstOrDefault(p => p.Current);
        SelectedPeriod = VisiblePeriods.FirstOrDefault(p => p.Key == selectedKey);
        TimelineToggle.Visibility = timeline ? Visibility.Visible : Visibility.Collapsed;
        Bar.Margin = new Thickness(0, 0, 0, chatName is null ? 18 : 26);
        Rail.Visibility = SelectedPeriod is null ? Visibility.Collapsed : Visibility.Visible;
        Tools.Visibility = both || SelectedPeriod is not null ? Visibility.Visible : Visibility.Collapsed;
        var active = SelectedPeriod?.Current == true;
        PeriodStatus.Text = SelectedPeriod?.CalendarWeek == true ? "Calendario"
            : active ? weekly ? "Esta semana" : "En curso" : "Histórico";
        PeriodDate.Text = SelectedPeriod?.DateLabel ?? "";
        LiveDot.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        HistoryIcon.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        ReturnCurrent.Visibility = !active && current is not null && SelectedPeriod is not null
            ? Visibility.Visible : Visibility.Collapsed;
        AdjustHeader(ActualWidth);
        AutomationProperties.SetName(PeriodPicker, $"{HistoryTitle.Text} · {PeriodStatus.Text} · {PeriodDate.Text}");
        historyDirty = true;
        if (PeriodPopup.IsOpen || periods.Count == 0) PrepareHistory();
    }

    private void SwitchScale(object sender, RoutedEventArgs e)
    {
        if (!Selector.GetIsSelected((Button)sender)) setWeekly?.Invoke(sender == Weeks);
    }

    private void ToggleHistory(object sender, RoutedEventArgs e)
    {
        if (PeriodPopup.IsOpen) PeriodPopup.IsOpen = false;
        else OpenHistory();
    }

    private void OpenHistory()
    {
        PrepareHistory();
        PeriodPopup.IsOpen = true;
    }

    private void OpenWithKeyboard(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Down or Key.Up)) return;
        e.Handled = true;
        OpenHistory();
    }

    private void FocusSelection(object sender, EventArgs e)
    {
        var selected = PrepareHistory().FirstOrDefault(Selector.GetIsSelected);
        selected?.Focus();
        selected?.BringIntoView();
    }

    private void NavigatePeriods(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.Tab)
        {
            e.Handled = true;
            PeriodPopup.IsOpen = false;
            PeriodPicker.Focus();
            if (e.Key == Key.Tab)
                PeriodPicker.MoveFocus(new TraversalRequest(e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Shift)
                    ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            return;
        }
        if (e.OriginalSource is not Button button || e.KeyboardDevice.Modifiers != ModifierKeys.None) return;
        var index = Slots.Children.IndexOf(button);
        var target = e.Key switch
        {
            Key.Home => 0,
            Key.End => Slots.Children.Count - 1,
            Key.Up => Math.Max(0, index - 1),
            Key.Down => Math.Min(Slots.Children.Count - 1, index + 1),
            _ => -1
        };
        if (target < 0) return;
        e.Handled = true;
        var row = (Button)Slots.Children[target];
        row.Focus();
        row.BringIntoView();
    }

    private void ChoosePeriod(object sender, RoutedEventArgs e)
    {
        var period = sender == ReturnCurrent ? current : ((Button)sender).DataContext as ActivityPeriod;
        if (period is null) return;
        var restoreFocus = PeriodPopup.IsOpen || IsKeyboardFocusWithin;
        PeriodPopup.IsOpen = false;
        if (period.Key != SelectedPeriod?.Key) select?.Invoke(period.Key);
        if (restoreFocus) PeriodPicker.Focus();
    }

    private void RenderSlots()
    {
        while (Slots.Children.Count > VisiblePeriods.Count) Slots.Children.RemoveAt(Slots.Children.Count - 1);
        for (var i = 0; i < VisiblePeriods.Count; i++)
        {
            if (i == Slots.Children.Count)
            {
                var created = new Button { Style = (Style)Resources["PeriodSlot"] };
                created.Click += ChoosePeriod;
                Slots.Children.Add(created);
            }
            var button = (Button)Slots.Children[i];
            var item = VisiblePeriods[i];
            if (item.Equals(button.DataContext) && Selector.GetIsSelected(button) == (item == SelectedPeriod)) continue;
            button.DataContext = item;
            button.Tag = item.Key;
            Selector.SetIsSelected(button, item == SelectedPeriod);
            var name = item.Label + (item.Current ? " · En curso" : "") + " · " + item.ValueLabel +
                       (item.ResetLabel is { } reset ? " · " + reset : "") +
                       (item == SelectedPeriod ? " · Seleccionado" : "");
            AutomationProperties.SetName(button, name);
            var description = item.Description;
            AutomationProperties.SetHelpText(button, description);
            button.ToolTip = description.Length > 0 ? description : null;
        }
    }
}

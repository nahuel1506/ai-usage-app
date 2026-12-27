using System.Windows;
using System.Windows.Automation;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Charts;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Overview;

internal sealed class BalanceHistoryController
{
    private (ProviderKind Provider, string? Account, string? Pool, string? Plan) group;
    private readonly BalanceHistoryView view;
    private readonly int minutes;
    private readonly Dictionary<(ProviderKind, string?, string?, string?), DateTimeOffset> cursors = [];
    private int largestIndex;
    internal event Action? OpenPeriodRequested;
    internal event Action<QuotaDrop>? OpenDropRequested;
    internal Func<QuotaDrop, bool>? CanOpenDrop { get; set; }
    private bool allowLinks = true;

    internal BalanceHistoryController(BalanceHistoryView view, int minutes)
    {
        this.view = view;
        this.minutes = minutes;
        view.Heading.Text = minutes == 300 ? "Últimas 5 horas" : "Últimos 7 días";
        view.PeriodIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, minutes == 300 ? "IconClockGeo" : "IconCalendarGeo");
        var name = minutes == 300 ? "Ver el período de 5 horas en Chats" : "Ver el período semanal en Chats";
        view.PeriodLink.ToolTip = name;
        AutomationProperties.SetName(view.PeriodLink, name);
        AutomationProperties.SetHelpText(view.Plot, "Usá las flechas para recorrer las lecturas, Inicio y Fin para saltar a los extremos y Escape para cerrar el detalle.");
        view.Plot.Minutes = minutes;
        view.Plot.Pick = SelectReading;
        view.Plot.Open = OpenSelectedDrop;
        view.Previous.Click += (_, _) => SelectReading(view.Plot.Selected - 1);
        view.Next.Click += (_, _) => SelectReading(view.Plot.Selected + 1);
        view.LargestDrop.Click += (_, _) => SelectReading(largestIndex);
        view.OpenLargestDrop.Click += (_, _) => OpenDrop(largestIndex);
        view.HistoricalLink.Click += (_, _) => OpenSelectedDrop();
        view.PeriodLink.Click += (_, _) => { if (allowLinks) OpenPeriodRequested?.Invoke(); };
    }

    internal void ShowGroup(ProviderKind provider, string? account, string? pool, string? plan, DateTimeOffset now,
        IReadOnlyList<BalancePoint> points, string? missing, bool canNavigate)
    {
        group = (provider, account, pool, plan);
        allowLinks = canNavigate;
        view.Plot.End = now;
        view.Plot.Points = points;
        view.PeriodLink.Visibility = missing is null ? Visibility.Visible : Visibility.Collapsed;
        view.PlainHeading.Visibility = missing is null ? Visibility.Collapsed : Visibility.Visible;
        view.PeriodLink.IsEnabled = canNavigate;
        if (points.Count == 1 && view.StepButtons.IsKeyboardFocusWithin) view.Plot.Focus();
        view.StepButtons.Visibility = points.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        bool any = points.Count > 0;
        view.MeasuredPanel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        view.EmptyPanel.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        view.RangeLabel.Text = any ? CountLabel(points.Count, "lectura") : "";
        if (!any)
        {
            view.Plot.Selected = -1;
            AutomationProperties.SetName(view.Plot, "Lecturas de saldo · " + view.Heading.Text);
            view.SelectedValue.Text = view.SelectedTime.Text = view.Change.Text = "";
            largestIndex = -1;
            view.OpenLargestDrop.IsEnabled = false;
            view.HistoricalLink.Visibility = view.LargestDrop.Visibility = Visibility.Collapsed;
            cursors.Remove(group);
            view.EmptyReason.Text = missing ?? "Sin lecturas recientes";
            view.EmptyDetail.Text = missing == "Solo semanal" ? "La cuenta informa únicamente la cuota semanal."
                : $"Sin saldo registrado en {(minutes == 300 ? "las últimas 5 horas" : "los últimos 7 días")}.";
            return;
        }
        double max = 0;
        largestIndex = -1;
        int cursor = points.Count - 1;
        cursors.TryGetValue(group, out var pinnedAt);
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i].At == pinnedAt) cursor = i;
            if (i == 0 || !points[i].Connected || points[i].Reset is null) continue;
            double drop = points[i - 1].Value - points[i].Value;
            if (drop <= max + .000001) continue;
            max = drop;
            largestIndex = i;
        }
        if (largestIndex < 0 && view.LargestDrop.IsKeyboardFocused) view.Plot.Focus();
        view.LargestDrop.Visibility = largestIndex >= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (largestIndex >= 0)
        {
            view.LargestDrop.Content = $"Mayor caída · {max.ToString("0.##", Locale)} pp";
            view.LargestDrop.ToolTip = $"{LocalTime(points[largestIndex - 1].At)} → {LocalTime(points[largestIndex].At)}";
            view.OpenLargestDrop.Content = $"↓ {max.ToString("0.##", Locale)} pp · Ver actividad";
            view.OpenLargestDrop.ToolTip = $"Ver actividad por chat · {view.LargestDrop.Content}\n{view.LargestDrop.ToolTip}";
            AutomationProperties.SetName(view.OpenLargestDrop, (string)view.OpenLargestDrop.ToolTip);
        }
        SelectReading(cursor);
    }

    private void SelectReading(int i)
    {
        var points = view.Plot.Points;
        if (i < 0 || i >= points.Count) return;
        view.Plot.Selected = i;
        var point = points[i];
        bool latest = i == points.Count - 1;
        if (latest) cursors.Remove(group);
        else cursors[group] = point.At;
        string When(DateTimeOffset time) => time.ToLocalTime().ToString(view.Plot.Minutes == 300 ? "HH:mm" : "d MMM · HH:mm", Locale);
        view.SelectedValue.Text = Percent(point.Value);
        view.SelectedTime.Text = (latest ? "Última lectura · " : "Lectura · ") + When(point.At);
        AutomationProperties.SetName(view.Plot, $"Lecturas de saldo · {view.Heading.Text} · {view.SelectedValue.Text} · {view.SelectedTime.Text}");
        // Disabling the focused arrow would also dismiss the reading details.
        if ((i == 0 && view.Previous.IsKeyboardFocused) || (latest && view.Next.IsKeyboardFocused)) view.Plot.Focus();
        view.Previous.IsEnabled = i > 0;
        view.Next.IsEnabled = i + 1 < points.Count;
        view.Change.Text = "";
        if (i > 0 && point.Connected)
        {
            var delta = point.Value - points[i - 1].Value;
            var text = Math.Abs(delta) < .000001 ? "Sin cambio" : $"{delta.ToString("+0.##;−0.##;0", Locale)} pp";
            view.Change.Text = $"{text} desde {When(points[i - 1].At)}";
        }
        RefreshNavigation();
        view.Plot.InvalidateVisual();
    }

    internal void RefreshNavigation()
    {
        var canOpen = allowLinks && DropAt(view.Plot.Selected) is { } drop && CanOpenDrop?.Invoke(drop) == true;
        var direct = largestIndex == view.Plot.Selected ? canOpen :
            allowLinks && DropAt(largestIndex) is { } largest && CanOpenDrop?.Invoke(largest) == true;
        view.OpenLargestDrop.IsEnabled = direct;
        if (!canOpen && view.HistoricalLink.IsKeyboardFocused) view.Plot.Focus();
        view.HistoricalLink.Visibility = canOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private QuotaDrop? DropAt(int i)
    {
        if (i < 1 || i >= view.Plot.Points.Count || group.Account is null) return null;
        var previous = view.Plot.Points[i - 1];
        var current = view.Plot.Points[i];
        return current.Connected && previous.Value > current.Value && previous.Reset is { } a && current.Reset is { } b
            ? new(group.Provider, group.Account, group.Pool, view.Plot.Minutes, previous.At, current.At, a, b) : null;
    }

    private void OpenSelectedDrop() => OpenDrop(view.Plot.Selected);

    private void OpenDrop(int index)
    {
        if (allowLinks && DropAt(index) is { } drop && CanOpenDrop?.Invoke(drop) == true) OpenDropRequested?.Invoke(drop);
    }

    internal void SetLinksEnabled(bool enabled)
    {
        if (allowLinks == enabled) return;
        allowLinks = enabled;
        view.PeriodLink.IsEnabled = enabled;
        SelectReading(view.Plot.Selected);
    }
}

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
        view.Plot.Pick = SelectReading;
        view.Plot.Open = OpenSelectedDrop;
        view.Previous.Click += (_, _) => SelectReading(view.Plot.Selected - 1);
        view.Next.Click += (_, _) => SelectReading(view.Plot.Selected + 1);
        view.LargestDrop.Click += (_, _) => SelectReading(largestIndex);
        view.HistoricalLink.Click += (_, _) => OpenSelectedDrop();
        view.PeriodLink.Click += (_, _) => { if (allowLinks) OpenPeriodRequested?.Invoke(); };
    }

    internal void ShowGroup(ProviderKind provider, string? account, string? pool, string? plan, DateTimeOffset now,
        IReadOnlyList<BalancePoint> points, string? missing, bool canNavigate)
    {
        group = (provider, account, pool, plan);
        allowLinks = canNavigate;
        view.Heading.Text = minutes == 300 ? "5 horas" : "Semanal";
        AutomationProperties.SetName(view.Plot, "Lecturas de saldo · " + view.Heading.Text);
        view.Plot.Minutes = minutes;
        view.Plot.End = now;
        view.Plot.Points = points;
        view.PeriodLink.Visibility = missing is null ? Visibility.Visible : Visibility.Collapsed;
        view.PeriodLink.IsEnabled = canNavigate;
        bool any = points.Count > 0;
        view.MeasuredPanel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        view.EmptyPanel.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        var range = minutes == 300 ? "Últimas 5 h" : "Últimos 7 días";
        view.RangeLabel.Text = any ? $"{range} · {Number(points.Count)} {(points.Count == 1 ? "lectura" : "lecturas")}" : "";
        if (!any)
        {
            view.Plot.Selected = -1;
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
        view.LargestDrop.Visibility = largestIndex >= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (largestIndex >= 0)
        {
            view.LargestDrop.Content = $"Mayor caída · {max.ToString("0.##", Locale)} pp";
            view.LargestDrop.ToolTip = $"{LocalTime(points[largestIndex - 1].At)} → {LocalTime(points[largestIndex].At)}";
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

    internal void RefreshNavigation() =>
        view.HistoricalLink.Visibility = allowLinks && SelectedDrop() is { } drop && CanOpenDrop?.Invoke(drop) == true
            ? Visibility.Visible : Visibility.Collapsed;

    private QuotaDrop? SelectedDrop()
    {
        int i = view.Plot.Selected;
        if (i < 1 || i >= view.Plot.Points.Count || group.Account is null) return null;
        var previous = view.Plot.Points[i - 1];
        var current = view.Plot.Points[i];
        return current.Connected && previous.Value > current.Value && previous.Reset is { } a && current.Reset is { } b
            ? new(group.Provider, group.Account, group.Pool, view.Plot.Minutes, previous.At, current.At, a, b) : null;
    }

    private void OpenSelectedDrop()
    {
        if (allowLinks && SelectedDrop() is { } drop && CanOpenDrop?.Invoke(drop) == true) OpenDropRequested?.Invoke(drop);
    }

    internal void SetLinksEnabled(bool enabled)
    {
        if (allowLinks == enabled) return;
        allowLinks = enabled;
        view.PeriodLink.IsEnabled = enabled;
        SelectReading(view.Plot.Selected);
    }
}

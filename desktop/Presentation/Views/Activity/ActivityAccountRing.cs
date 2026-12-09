using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

// The full circle is always 100% of the account. Never normalize the visible rows to a full circle.
internal sealed class ActivityAccountRing : Viewbox
{
    private readonly Canvas chart = new() { Width = 180, Height = 180 };
    private readonly List<(Path Arc, Button? Row)> arcs = [];
    private double start = -90;

    internal ActivityAccountRing(double? used, bool project = false)
    {
        Width = Height = 174;
        Child = chart;
        var track = new Ellipse { Width = 162, Height = 162, Fill = Brushes.Transparent, Stroke = Ui.Theme("TrackBg"), StrokeThickness = 19 };
        Canvas.SetTop(track, 9);
        Canvas.SetLeft(track, 9);
        chart.Children.Add(track);
        var value = used.HasValue ? Percent(used) : "Sin lectura";
        var scope = project ? "Cuota del proyecto" : "Cuota de la cuenta";
        AutomationProperties.SetName(this, $"{scope} · {value}");
        var center = new StackPanel { Width = 136, IsHitTestVisible = false };
        center.Children.Add(new TextBlock
        {
            Text = value, FontSize = used.HasValue ? 28 : 18, FontWeight = FontWeights.SemiBold,
            Foreground = Ui.Theme("TextPrimary"), TextAlignment = TextAlignment.Center
        });
        if (used.HasValue) center.Children.Add(new TextBlock
        {
            Text = project ? "de la cuota" : "usado", FontSize = 12.5, Foreground = Ui.Theme("TextMuted"), TextAlignment = TextAlignment.Center
        });
        Canvas.SetLeft(center, 22);
        Canvas.SetTop(center, used.HasValue ? 62 : 77);
        chart.Children.Add(center);
    }

    internal void EnableBreakdown(Action show, string hint = "Ver mediciones de la cuenta")
    {
        ToolTip = hint;
        Cursor = Cursors.Hand;
        Focusable = true;
        AutomationProperties.SetHelpText(this, hint);
        MouseLeftButtonUp += (_, _) => show();
        KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            if (!e.IsRepeat) show();
        };
    }

    internal void Add(string title, double quota, Brush tone, Button? row = null)
    {
        if (quota <= 0 || start >= 270) return;
        var sweep = Math.Min(quota * 3.6, 270 - start);
        var arc = new Path
        {
            Data = ChartRenderer.RingArc(90, 90, 71.5, start, sweep > 1.5 ? sweep - 1.15 : sweep),
            Stroke = tone, StrokeThickness = 19, ToolTip = $"{title} · {Percent(quota)}",
        };
        start += sweep;
        chart.Children.Add(arc);
        arcs.Add((arc, row));
        if (row is null) return;
        arc.Cursor = Cursors.Hand;
        arc.MouseLeftButtonUp += (_, e) => { e.Handled = true; row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
        void Highlight(object sender, EventArgs e)
        {
            var active = arcs.FirstOrDefault(s => s.Arc.IsMouseOver || s.Row?.IsMouseOver == true).Arc
                ?? arcs.FirstOrDefault(s => s.Row?.IsKeyboardFocusWithin == true).Arc;
            foreach (var slice in arcs) slice.Arc.Opacity = active == null || slice.Arc == active ? 1 : .45;
            if (arc.IsMouseOver) row.SetResourceReference(Control.BackgroundProperty, "BgHover");
            else row.ClearValue(Control.BackgroundProperty);
        }
        row.MouseEnter += Highlight;
        row.MouseLeave += Highlight;
        row.IsKeyboardFocusWithinChanged += (_, _) => Highlight(row, EventArgs.Empty);
        arc.MouseEnter += Highlight;
        arc.MouseLeave += Highlight;
    }
}

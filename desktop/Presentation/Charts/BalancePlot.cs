using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Charts;

internal readonly record struct QuotaDrop(ProviderKind Provider, string Account, string? Pool, int Minutes,
    DateTimeOffset BeforeAt, DateTimeOffset At, DateTimeOffset BeforeReset, DateTimeOffset Reset);

public sealed class BalancePlot : FrameworkElement
{
    internal IReadOnlyList<BalancePoint> Points { get; set; } = [];
    internal int Selected { get; set; } = -1;
    internal int Minutes { get; set; }
    internal DateTimeOffset End { get; set; }
    internal Action<int>? Pick { get; set; }
    internal Action? Open { get; set; }
    private const double Left = 38, Right = 9, Top = 20, Bottom = 24;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        double width = ActualWidth - Left - Right, height = ActualHeight - Top - Bottom;
        if (width <= 0 || height <= 0 || Minutes <= 0 || Points.Count == 0) return;
        var start = End.AddMinutes(-Minutes);
        double X(DateTimeOffset at) => Left + (at - start).TotalMinutes / Minutes * width;
        double Y(double percent) => Top + (100 - percent) * height / 100;
        Brush Color(string key) => (Brush)FindResource(key);
        var muted = Color("TextMuted");
        var grid = new Pen(Color("BorderSubtle"), 1);
        var accent = Color("AccentPrimary");
        var line = new Pen(accent, 1.6);
        var face = new Typeface(System.Windows.Documents.TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string text, double x, double y, double alignment = 0)
        {
            var label = new FormattedText(text, Locale, FlowDirection.LeftToRight, face, 10.5, muted, dpi);
            dc.DrawText(label, new Point(Math.Clamp(x - label.Width * alignment, 0, Math.Max(0, ActualWidth - label.Width)), y));
        }
        foreach (var level in new[] { 100, 50, 0 })
        {
            dc.DrawLine(grid, new Point(Left, Y(level)), new Point(Left + width, Y(level)));
            Label(level + " %", Left - 5, Y(level) - 7, 1);
        }
        for (int i = 0; i < 3; i++)
        {
            var at = start.AddMinutes(i * Minutes / 2.0);
            Label(at.ToLocalTime().ToString(Minutes == 300 ? "HH:mm" : "d MMM", Locale),
                X(at), Y(0) + 6, i / 2.0);
        }

        // A reset marker uses a reported deadline actually crossed between two observations.
        double lastMarker = -100;
        var path = new StreamGeometry();
        var dots = new StreamGeometry();
        using (var strokes = path.Open())
        using (var marks = dots.Open())
        {
            double lastDot = -10;
            BalancePoint? previous = null;
            foreach (var point in Points)
            {
                var pos = new Point(X(point.At), Y(point.Value));
                if (point.Connected && previous is { } prior)
                {
                    strokes.LineTo(new Point(pos.X, Y(prior.Value)), true, false);
                    if (prior.Value != point.Value) strokes.LineTo(pos, true, false);
                }
                else strokes.BeginFigure(pos, false, false);
                if (previous is { Reset: { } reset } before && before.At < reset && reset <= point.At &&
                    point.Reset > reset && X(reset) - lastMarker > 68)
                {
                    lastMarker = X(reset);
                    dc.DrawLine(grid, new Point(lastMarker, Top - 3), new Point(lastMarker, Y(0)));
                    Label("Reinicio", lastMarker, 1, .5);
                }
                // Coalesce dots at screen resolution, retaining every reading for selection.
                if (pos.X - lastDot >= 3 || previous?.Value != point.Value && pos.X - lastDot >= 1)
                {
                    marks.BeginFigure(new Point(pos.X - .6, pos.Y), false, false);
                    marks.LineTo(new Point(pos.X + .6, pos.Y), true, false);
                    lastDot = pos.X;
                }
                previous = point;
            }
        }
        path.Freeze();
        dots.Freeze();
        dc.DrawGeometry(null, line, path);
        dc.DrawGeometry(null, new Pen(accent, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, dots);
        if (Selected >= 0 && Selected < Points.Count)
        {
            var point = Points[Selected];
            dc.DrawEllipse(Color("BgSurface"), line, new Point(X(point.At), Y(point.Value)), 3.7, 3.7);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Points.Count == 0) return;
        Focus();
        var fraction = Math.Clamp((e.GetPosition(this).X - Left) / Math.Max(1, ActualWidth - Left - Right), 0, 1);
        var target = End.AddMinutes((fraction - 1) * Minutes);
        int lo = 0, hi = Points.Count - 1;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Points[mid].At < target) lo = mid + 1;
            else hi = mid;
        }
        if (lo > 0 && (Points[lo].At - target).Duration() > (Points[lo - 1].At - target).Duration()) lo--;
        Pick?.Invoke(lo);
        if (e.ClickCount == 2) Open?.Invoke();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Points.Count == 0) return;
        switch (e.Key)
        {
            case Key.Left: Pick?.Invoke(Math.Max(0, Selected - 1)); break;
            case Key.Right: Pick?.Invoke(Math.Min(Points.Count - 1, Selected + 1)); break;
            case Key.Home: Pick?.Invoke(0); break;
            case Key.End: Pick?.Invoke(Points.Count - 1); break;
            case Key.Enter: Open?.Invoke(); break;
            default: return;
        }
        e.Handled = true;
    }
}

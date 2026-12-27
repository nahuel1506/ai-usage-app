using System.Windows;
using System.Windows.Automation.Peers;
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
    internal bool ShowResets { get; set; }
    internal Action<int>? Pick { get; set; }
    internal Action? Open { get; set; }
    private const double Left = 48, Right = 4, Top = 20, Bottom = 28;

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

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
        var accent = Color(Minutes == 300 ? "AccentPrimary" : "AccentSecondary");
        var face = new Typeface(System.Windows.Documents.TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string text, double x, double y, double alignment = 0, double fontSize = 11)
        {
            var label = new FormattedText(text, Locale, FlowDirection.LeftToRight, face, fontSize, muted, dpi);
            dc.DrawText(label, new Point(Math.Clamp(x - label.Width * alignment, 0, Math.Max(0, ActualWidth - label.Width)), y));
        }
        foreach (var level in new[] { 100, 50, 0 })
        {
            dc.DrawRectangle(grid.Brush, null, new Rect(Left, Y(level), width, 1));
            Label(level + " %", Left - 12, Y(level) - 8, 1);
        }
        for (int i = 0; i < 3; i++)
        {
            var at = start.AddMinutes(i * Minutes / 2.0);
            var local = at.ToLocalTime();
            var stamp = Minutes == 300 ? local.ToString("HH:mm", Locale) : local.ToString("d MMM", Locale).TrimEnd('.') + ".";
            Label(stamp, X(at), Y(0) + 11, i / 2.0, 11.5);
        }

        // A reset marker uses a reported deadline actually crossed between two observations.
        double lastMarker = -100;
        void MarkReset(DateTimeOffset reset)
        {
            if (X(reset) - lastMarker <= 68) return;
            lastMarker = X(reset);
            dc.DrawLine(grid, new Point(lastMarker, Top - 3), new Point(lastMarker, Y(0)));
            Label("Reinicio", lastMarker, 1, .5);
        }
        DrawReadings(dc, Points, X, Y, accent, ShowResets ? MarkReset : null);
        if (Selected >= 0 && Selected < Points.Count)
        {
            var point = Points[Selected];
            dc.DrawEllipse(accent, null, new Point(X(point.At), Y(point.Value)), 4, 4);
        }
    }

    internal static void DrawReadings(DrawingContext dc, IReadOnlyList<BalancePoint> points,
        Func<DateTimeOffset, double> X, Func<double, double> Y, Brush accent, Action<DateTimeOffset>? markReset = null)
    {
        var line = new Pen(accent, 2.5) { LineJoin = PenLineJoin.Round };
        var area = accent.Clone();
        area.Opacity = .055;
        var path = new StreamGeometry();
        var dots = new StreamGeometry();
        using (var strokes = path.Open())
        using (var marks = dots.Open())
        {
            double lastDot = -10;
            BalancePoint? previous = null;
            for (int i = 0; i < points.Count; i++)
            {
                var point = points[i];
                var pos = new Point(X(point.At), Y(point.Value));
                bool nextConnected = i + 1 < points.Count && points[i + 1].Connected;
                if (point.Connected && previous is { } prior)
                {
                    // Keep all readings selectable but draw flat runs as a single segment.
                    if (prior.Value != point.Value || !nextConnected)
                        strokes.LineTo(new Point(pos.X, Y(prior.Value)), true, false);
                    if (prior.Value != point.Value) strokes.LineTo(pos, true, false);
                }
                else
                {
                    // Each run has its own baseline. Never shade an interval without observations.
                    strokes.BeginFigure(new Point(pos.X, Y(0)), true, false);
                    strokes.LineTo(pos, false, false);
                }
                if (!nextConnected) strokes.LineTo(new Point(pos.X, Y(0)), false, false);
                if (markReset is not null && previous is { Reset: { } reset } before && before.At < reset &&
                    reset <= point.At && point.Reset > reset) markReset(reset);
                // Retain isolated observations without adding a dot to every connected step.
                if (!point.Connected && !nextConnected && (pos.X - lastDot >= 3 || previous?.Value != point.Value))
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
        dc.DrawGeometry(area, line, path);
        dc.DrawGeometry(null, new Pen(accent, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, dots);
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

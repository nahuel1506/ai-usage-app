using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Analytics;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Charts;

// One time axis for the balance and for every visible conversation.
internal sealed class ChatTimelinePlot : FrameworkElement
{
    public const double RowsTop = 161, RowHeight = 50;
    private const double Left = 42, Right = 9, Top = 30, Baseline = 128;
    private ChatTimeline? timeline;
    private TimelineChat[] rows = [];
    private DateTimeOffset start, end;
    private int selected;
    internal Action<int>? Pick { get; set; }
    private double PlotWidth => Math.Max(0, ActualWidth - Left - Right);
    private double X(DateTimeOffset at) => Left + (at - start) / (end - start) * PlotWidth;

    internal void Show(ChatTimeline data, TimelineChat[] chats, int index, bool zoom)
    {
        timeline = data;
        start = data.Start;
        end = data.End;
        if (zoom && index >= 0)
        {
            var focus = data.Spans[index];
            var duration = focus.End - focus.Start;
            var width = TimeSpan.FromMinutes(Math.Max(15, duration.TotalMinutes * 5));
            if (width < end - start)
            {
                var padding = (width - duration) / 2;
                start = focus.Start - start < padding ? start : focus.Start - padding;
                if (end - start < width) start = end - width;
                end = start + width;
            }
        }
        rows = chats;
        selected = index;
        Height = RowsTop + RowHeight * rows.Length + 26;
        InvalidateVisual();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (timeline is null || PlotWidth < 1) return;
        var minimum = timeline.Points.Length > 0 && timeline.Points.All(p => p.Value >= 50) ? 50 : 0;
        double Y(double percent) => Top + (100 - Math.Max(minimum, percent)) * (Baseline - Top) / (100 - minimum);
        Brush Color(string key) => (Brush)FindResource(key);
        var accent = Color(timeline.Weekly ? "AccentSecondary" : "AccentPrimary");
        var muted = Color("TextMuted");
        var onAccent = Color("OnAccent");
        var thin = new Pen(Color("BorderSubtle"), 1);
        var guide = new Pen(accent, 1) { DashStyle = DashStyles.Dash };
        var face = new Typeface(System.Windows.Documents.TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string value, Brush color) => new(value, Locale, FlowDirection.LeftToRight, face, 11.5, color, dpi);
        var bottom = RowsTop + rows.Length * RowHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (IsKeyboardFocused) dc.DrawRoundedRectangle(null, new Pen(accent, 1), new Rect(RenderSize), 5, 5);
        TimelineSpan? selectedSpan = selected >= 0 ? timeline.Spans[selected] : null;
        if (selectedSpan is { } span)
        {
            var x = X(span.Start);
            var right = X(span.End);
            dc.DrawRectangle(Color("BgSelected"), null, new Rect(x, Top - 7, Math.Max(2, right - x), bottom - Top + 7));
            dc.DrawLine(guide, new(right, Top - 7), new(right, bottom));
            if (right - x > 3) dc.DrawLine(guide, new(x, Top - 7), new(x, bottom));
        }
        var dates = (end - start).TotalDays >= 3;
        var divisions = PlotWidth >= 430 ? dates ? 7 : 5 : PlotWidth >= 245 ? 3 : 2;
        for (int i = 0; i <= divisions; i++)
        {
            var at = start + (end - start) * ((double)i / divisions);
            var x = X(at);
            var label = Text(at.ToLocalTime().ToString(dates ? "dd/MM" : "HH:mm", Locale), muted);
            dc.DrawText(label, new(Math.Min(x - label.Width / 2, ActualWidth - label.Width - 2), bottom + 4));
            if (i > 0 && i < divisions)
                dc.DrawLine(new Pen(thin.Brush, 1) { DashStyle = DashStyles.Dash }, new(x, Top), new(x, bottom));
        }
        foreach (var level in new[] { 100, (100 + minimum) / 2, minimum })
        {
            var label = Text(level + " %", muted);
            dc.DrawText(label, new(Left - label.Width - 7, Y(level) - 8));
            dc.DrawLine(thin, new(Left, Y(level)), new(Left + PlotWidth, Y(level)));
        }
        if (timeline.Points.Length > 0)
        {
            dc.PushClip(new RectangleGeometry(new Rect(Left - 4, 0, PlotWidth + 8, RowsTop)));
            BalancePlot.DrawReadings(dc, timeline.Points, X, Y, accent);
            var last = timeline.Points[^1];
            dc.DrawEllipse(accent, null, new(X(last.At), Y(last.Value)), 3.2, 3.2);
            var dot = new Pen(accent, 1.8);
            double previous = -10;
            foreach (var change in timeline.Spans)
            {
                if (change.After is not { } level || X(change.End) - previous < 7) continue;
                previous = X(change.End);
                dc.DrawEllipse(Color("BgSurface"), dot, new(previous, Y(level)), 2.5, 2.5);
            }
            dc.Pop();
        }
        if (selectedSpan is { } chosen)
        {
            var x = X(chosen.End);
            if (chosen.After is { } level)
                dc.DrawEllipse(Color("BgSurface"), new Pen(accent, 2.5), new(x, Y(level)), 5, 5);
            var stamp = Text(chosen.End.ToLocalTime().ToString(timeline.Weekly ? "dd/MM HH:mm" : "HH:mm", Locale), onAccent);
            var left = Math.Clamp(x - stamp.Width / 2 - 10, 0, Math.Max(0, ActualWidth - stamp.Width - 21));
            dc.DrawRoundedRectangle(accent, null, new(left, 1, stamp.Width + 20, 21), 5, 5);
            dc.DrawText(stamp, new(left + 10, 3));
        }

        var inactive = Color("ControlBorder").Clone();
        inactive.Opacity = .62;
        var hatch = new Pen(onAccent, 1);
        for (int i = 0; i < rows.Length; i++)
        {
            var y = RowsTop + RowHeight * (i + .5);
            dc.DrawRoundedRectangle(Color("TrackBg"), null, new(Left, y - 3, PlotWidth, 6), 3, 3);
            // Draw the highlighted activity last so nearby short turns cannot cover it.
            foreach (var active in new[] { false, true })
            foreach (var turn in rows[i].Turns)
            {
                if (turn.End < start || turn.Start > end) continue;
                if (active != (selectedSpan?.Contains(turn) == true)) continue;
                var x = Math.Max(Left, X(turn.Start));
                var width = Math.Min(Left + PlotWidth, X(turn.End)) - x;
                // A centred marker represents a subpixel span, not a longer duration.
                var marker = width < (active ? 12 : 4);
                if (marker)
                {
                    var size = active ? 12 : 4;
                    x += (width - size) / 2;
                    width = size;
                }
                var rect = new Rect(x, y - 8, width, 16);
                var radius = marker ? 6 : 4;
                dc.DrawRoundedRectangle(active ? accent : inactive, null, rect, radius, radius);
                if (!active || turn.Item.Text(timeline.Weekly ? "statusWeek" : "status5h") != "shared" ||
                    turn.Item.Number(timeline.Weekly ? "estimatedWeekPp" : "estimated5hPp") is not (> 0 and <= 100)) continue;
                dc.PushClip(new RectangleGeometry(new Rect(x + 1, y - 6, width - 2, 12), radius, radius));
                for (double u = -3; u < width; u += 6) dc.DrawLine(hatch, new(x + u, y + 4), new(x + u + 6, y - 4));
                dc.Pop();
            }
        }
    }

    private int Hit(Point p)
    {
        if (timeline is null || timeline.Spans.Length == 0) return -1;
        var row = (int)Math.Floor((p.Y - RowsTop) / RowHeight);
        TimelineTurn? turn = null;
        if (row >= 0 && row < rows.Length)
        {
            double Distance(TimelineTurn t) => Math.Max(0, Math.Max(X(t.Start) - p.X, p.X - X(t.End)));
            turn = rows[row].Turns.MinBy(Distance);
            if (turn is null || Distance(turn) > 7) return -1;
        }
        int result = -1;
        var closest = double.MaxValue;
        for (int i = 0; i < timeline.Spans.Length; i++)
        {
            var span = timeline.Spans[i];
            if (span.End < start || span.End > end) continue;
            if (turn is not null && !span.Contains(turn)) continue;
            var distance = Math.Abs(X(span.End) - p.X);
            if (turn is null && !span.IsDrop && timeline.Points.Length > 1) distance += 14;
            if (distance >= closest) continue;
            closest = distance;
            result = i;
        }
        return result;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        int index = Hit(e.GetPosition(this));
        if (index >= 0) Pick?.Invoke(index);
        e.Handled = true;
    }

    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusedChanged(e);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (timeline is null || timeline.Spans.Length == 0) return;
        var next = e.Key switch
        {
            Key.Left => selected - 1,
            Key.Right => selected + 1,
            Key.Home => 0,
            Key.End => timeline.Spans.Length - 1,
            _ => (int?)null
        };
        if (next is not { } index) return;
        e.Handled = true;
        Pick?.Invoke(Math.Clamp(index, 0, timeline.Spans.Length - 1));
    }
}

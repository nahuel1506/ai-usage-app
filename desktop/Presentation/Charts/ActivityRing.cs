using System.Windows;
using System.Windows.Media;

namespace QuotaLab.Presentation.Charts;

internal sealed record ActivityRingSlice(double Percent, Brush Color, string Label, Action? Open = null);

public sealed class ActivityRing : FrameworkElement
{
    private static readonly string[] Palette =
        ["AccentPrimary", "AccentSecondary", "AccentPurple", "AccentAmber", "AccentRose", "AccentBlue", "AccentSuccess", "AccentDanger"];
    private readonly VisualCollection targets;
    private readonly List<(int Index, double Start, double Length, ActivityChartButton Target)> arcs = [];
    private int? highlighted, hovered;
    private double? accountUsed;
    private Geometry? otherUsage;
    private Size? arcSize;

    public ActivityRing() => targets = new VisualCollection(this);

    public static Brush ColorFor(int index)
    {
        // Some palettes reuse near-identical tones for distinct roles (e.g. gold
        // and amber in Forest). Keep six distinguishable marks in theme order.
        var slot = Math.Abs(index % 6);
        var used = new List<Color>(6);
        foreach (var key in Palette)
        {
            var brush = (SolidColorBrush)Application.Current.FindResource(key);
            var color = brush.Color;
            if (used.Any(c => Math.Abs(c.R - color.R) < 32 && Math.Abs(c.G - color.G) < 32 && Math.Abs(c.B - color.B) < 32))
                continue;
            if (used.Count == slot) return brush;
            used.Add(color);
        }
        return (Brush)Application.Current.FindResource("AccentPrimary");
    }

    internal event Action<int?>? Hovered;

    public int? HighlightedIndex
    {
        get => highlighted;
        set
        {
            if (highlighted == value) return;
            highlighted = arcs.Any(arc => arc.Index == value) ? value : null;
            foreach (var arc in arcs)
                arc.Target.Opacity = highlighted == null || arc.Index == highlighted ? 1 : .36;
            InvalidateVisual();
        }
    }

    internal void SetSegments(IReadOnlyList<ActivityRingSlice> slices, double? accountUsed = null, bool showToolTips = true)
    {
        this.accountUsed = accountUsed;
        Hover(null);
        highlighted = null;
        targets.Clear();
        arcs.Clear();
        arcSize = null;
        double start = 0;
        for (int i = 0; i < slices.Count && start < 100; i++)
        {
            var slice = slices[i];
            if (!double.IsFinite(slice.Percent) || slice.Percent <= 0) continue;
            // Each point is 1/100 of the account, even inside a project or chat.
            var length = Math.Min(slice.Percent, 100 - start);
            var target = new ActivityChartButton(slice.Label, slice.Open, showToolTips) { Background = slice.Color };
            var index = i;
            target.MouseEnter += (_, _) => Hover(index);
            target.MouseLeave += (_, _) => Hover(null);
            target.GotKeyboardFocus += (_, _) => Hover(index);
            target.LostKeyboardFocus += (_, _) => { if (!target.IsMouseOver) Hover(null); };
            targets.Add(target);
            arcs.Add((index, start, length, target));
            start += length;
        }
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void Hover(int? index)
    {
        if (hovered == index) return;
        hovered = index;
        HighlightedIndex = index;
        Hovered?.Invoke(index);
    }

    protected override int VisualChildrenCount => targets.Count;
    protected override Visual GetVisualChild(int index) => targets[index];

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var arc in arcs) arc.Target.Measure(availableSize);
        var diameter = Math.Min(168, Math.Min(availableSize.Width, availableSize.Height));
        return new Size(diameter, diameter);
    }

    private static (Point Center, double Radius, double Thickness) Circle(Size size)
    {
        var diameter = Math.Min(size.Width, size.Height);
        var thickness = Math.Min(diameter * .17, diameter switch { >= 182 => 21, >= 140 => 16, _ => 13 });
        return (new Point(size.Width / 2, size.Height / 2), (diameter - thickness) / 2, thickness);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // Highlighting repaints the outline. The paths only change on resize or new data.
        if (arcSize == finalSize) return finalSize;
        arcSize = finalSize;
        otherUsage = null;
        var (center, radius, thickness) = Circle(finalSize);
        if (radius <= 0) return finalSize;
        Point At(double percent) => new(center.X + radius * Math.Sin(percent * Math.Tau / 100),
            center.Y - radius * Math.Cos(percent * Math.Tau / 100));
        var pen = new Pen(Brushes.Black, thickness);
        Geometry Arc(double start, double length)
        {
            if (length >= 100) return new EllipseGeometry(center, radius, radius);
            var gap = Math.Min(length * .07, 260 / (Math.Tau * radius));
            var from = start == 0 ? start : start + gap / 2;
            var to = start + length - gap / 2;
            var segment = new ArcSegment(At(to), new Size(radius, radius), 0, to - from > 50, SweepDirection.Clockwise, true);
            return new PathGeometry([new PathFigure(At(from), [segment], false)]);
        }
        foreach (var (_, start, length, target) in arcs)
            target.Place(Arc(start, length).GetWidenedPathGeometry(pen), finalSize);
        // The neutral part is account context, never a selectable prompt or project.
        var shown = arcs.Count == 0 ? 0 : arcs[^1].Start + arcs[^1].Length;
        if (accountUsed is >= 0 and <= 100 and var used && used - shown >= .005)
            otherUsage = Arc(shown, used - shown);
        return finalSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (center, radius, thickness) = Circle(RenderSize);
        if (radius > 0) dc.DrawEllipse(null, new Pen((Brush)FindResource("TrackBg"), thickness), center, radius, radius);
        if (otherUsage != null)
        {
            dc.PushOpacity(.6);
            dc.DrawGeometry(null, new Pen((Brush)FindResource("TextMuted"), thickness), otherUsage);
            dc.Pop();
        }
        if (highlighted is { } index && arcs.FirstOrDefault(a => a.Index == index).Target is { } active)
            dc.DrawGeometry(null, new Pen(active.Background, 5), active.Clip);
    }
}

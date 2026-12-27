using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Charts;

public sealed class QuotaCurve : FrameworkElement
{
    private const double Left = 64, Right = 19, Top = 12, Footer = 28;
    private readonly VisualCollection targets;
    private (string Label, double? Total, string Readout)[] points = [];
    private string unit = "";
    private double ceiling;
    private bool partial;
    private int? active, hovered, focused;

    public QuotaCurve() => targets = new VisualCollection(this);

    internal event Action<string?>? ReadoutChanged;

    // A leading extra label names the axis (e.g. the month). Null is missing evidence,
    // whereas a zero increment is a measured, horizontal section of the curve.
    internal void SetSeries(IReadOnlyList<double?> values, IReadOnlyList<string> labels, int? firstEstimatedIndex,
        Action<int>? open = null, IReadOnlyList<int>? promptCounts = null)
    {
        var offset = labels.Count == values.Count + 1 ? 1 : 0;
        unit = offset == 1 ? labels[0] : "";
        var month = unit.Length > 0 && Locale.DateTimeFormat.AbbreviatedMonthNames
            .Any(m => string.Equals(m.TrimEnd('.'), unit, StringComparison.OrdinalIgnoreCase));
        hovered = focused = null;
        ShowPoint(null);
        targets.Clear();
        points = new (string, double?, string)[values.Count];
        double total = 0;
        partial = false;
        // Once the line reaches the total already shown in the ring, describe the interval instead.
        var lastChange = values.Count - 1;
        while (lastChange > 0 && values[lastChange] is null or 0) lastChange--;
        for (int i = 0; i < values.Count; i++)
        {
            var index = i;
            var label = i + offset < labels.Count ? labels[i + offset] : (i + 1).ToString(Locale);
            var stamp = month && int.TryParse(label, out _) ? $"{label} {unit.ToLower(Locale)}" : label;
            string description;
            if (values[i] is >= 0 and { } increment && double.IsFinite(total + increment))
            {
                total += increment;
                var amount = i >= firstEstimatedIndex && total > 0 ? QuotaEstimate.Format(total) : Percent(total);
                var reading = amount + (partial ? " · parcial" : "");
                if (i >= lastChange && promptCounts?.Count == values.Count)
                    reading = promptCounts[i] == 0 ? "Sin actividad" : CountLabel(promptCounts[i], "prompt");
                points[i] = (label, total, $"{stamp} · {reading}");
                description = $"{stamp} · Acumulado " + (partial ? "parcial " : "") + amount;
                if (promptCounts?.Count == values.Count) description += " · " + CountLabel(promptCounts[i], "prompt");
            }
            else
            {
                partial = true;
                description = $"{stamp} · Sin medición";
                points[i] = (label, null, description);
            }
            var target = new ActivityChartButton(description, open == null ? null : () => open(index), showToolTip: false);
            target.MouseEnter += (_, _) => { hovered = index; ShowPoint(index); };
            target.MouseLeave += (_, _) => { hovered = null; ShowPoint(focused); };
            target.GotKeyboardFocus += (_, _) => { focused = index; ShowPoint(index); };
            target.LostKeyboardFocus += (_, _) => { focused = null; ShowPoint(hovered); };
            targets.Add(target);
        }
        ceiling = AxisCeiling(total);
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void ShowPoint(int? index)
    {
        InvalidateVisual();
        if (active == index) return;
        active = index;
        ReadoutChanged?.Invoke(index is int i ? points[i].Readout : null);
    }

    // Round the middle tick up, leaving room for the last mark below the top grid line.
    private static double AxisCeiling(double total)
    {
        if (total <= 0) return 0;
        var half = total / 2;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(.01, half))));
        var tick = Math.Max(.01, magnitude * (half < 2 * magnitude ? .2 : half < 5 * magnitude ? .5 : 1));
        var limit = 2 * tick * Math.Ceiling(half * 1.05 / tick);
        if (total <= 100) return Math.Min(100, limit);
        return double.IsFinite(limit) ? limit : total;
    }

    protected override int VisualChildrenCount => targets.Count;
    protected override Visual GetVisualChild(int index) => targets[index];

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (ActivityChartButton target in targets) target.Measure(availableSize);
        return new Size(Math.Min(460, availableSize.Width), Math.Min(134, availableSize.Height));
    }

    private double Step(double width) => points.Length == 0 ? 0 : Math.Max(0, width - Left - Right) / points.Length;
    private double X(int index, double step) => Left + (points.Length == 1 ? .5 : index + 1) * step;

    protected override Size ArrangeOverride(Size finalSize)
    {
        var step = Step(finalSize.Width);
        var span = points.Length == 1 ? Math.Min(64, step) : step;
        for (int i = 0; i < targets.Count; i++)
        {
            var left = X(i, step) - span / 2;
            var width = Math.Max(0, Math.Min(span, finalSize.Width - left));
            ((ActivityChartButton)targets[i]).Arrange(new Rect(left, 0, width, finalSize.Height));
        }
        return finalSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var bottom = ActualHeight - Footer;
        var step = Step(ActualWidth);
        if (step <= 0 || bottom < Top + 20) return;
        Brush Color(string key) => (Brush)FindResource(key);
        var accent = Color("AccentPrimary");
        var surface = Color("BgSurface");
        var text = Color("TextMuted");
        var face = new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Label(string caption) => new(caption, Locale, FlowDirection.LeftToRight, face, 11.5, text, dpi);
        void Level(string caption, double y)
        {
            var amount = Label(caption);
            dc.DrawText(amount, new Point(Math.Max(0, Left - amount.Width - 8), y - amount.Height / 2));
        }
        var axis = new Pen(Color("BorderSubtle"), 1);
        var grid = new Pen(axis.Brush, 1) { DashStyle = DashStyles.Dash };
        double right = ActualWidth - Right;
        dc.DrawLine(axis, new(Left, bottom), new(right, bottom));
        if (active is int index)
        {
            var x = X(index, step);
            dc.PushOpacity(focused == index ? .75 : .42);
            dc.DrawLine(new Pen(accent, 1), new(x, Top), new(x, bottom));
            dc.Pop();
        }
        if (points.All(point => point.Total == null))
        {
            var empty = Label("Sin medición");
            dc.DrawText(empty, new(Math.Max(0, (ActualWidth - empty.Width) / 2), (Top + bottom - empty.Height) / 2));
        }
        else
        {
            Level("0 %", bottom);
            if (ceiling > 0)
            {
                Level(Percent(ceiling), Top);
                dc.DrawLine(grid, new(Left, Top), new(right, Top));
                var middle = (Top + bottom) / 2;
                if (middle - Top >= (partial ? 32 : 16))
                {
                    Level(Percent(ceiling / 2), middle);
                    dc.DrawLine(grid, new(Left, middle), new(right, middle));
                }
            }
            if (partial && bottom - Top >= 32) Level("parcial", Top + 16);
            DrawSeries(dc, step, bottom, accent, surface);
        }

        // Keep the final date readable when space is tight. Each slot still has a readout.
        var next = ActualWidth;
        for (int i = points.Length - 1; i >= -1; i--)
        {
            var label = Label(i < 0 ? unit : points[i].Label);
            var x = Math.Min(ActualWidth - label.Width, (i < 0 ? Left : X(i, step)) - label.Width / 2);
            if (x < 0 || x + label.Width > next) continue;
            dc.DrawText(label, new Point(x, bottom + 8));
            next = x - 6;
        }
    }

    private void DrawSeries(DrawingContext dc, double step, double bottom, Brush accent, Brush surface)
    {
        var line = new Pen(accent, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var edge = new Pen(accent, 1.8);
        var area = new StreamGeometry();
        Point? previous = points.Length == 1 ? null : new(Left, bottom);
        var marks = new List<(int Index, Point Position)>();
        using (var fill = area.Open())
        {
            for (int i = 0; i < points.Length; i++)
            {
                if (points[i].Total is not { } total)
                {
                    previous = null;
                    continue;
                }
                var y = ceiling > 0 ? bottom - total / ceiling * (bottom - Top) : bottom;
                var current = new Point(X(i, step), y);
                if (previous is { } start)
                {
                    fill.BeginFigure(new Point(start.X, bottom), true, true);
                    fill.LineTo(start, false, false);
                    fill.LineTo(current, false, false);
                    fill.LineTo(new Point(current.X, bottom), false, false);
                    dc.DrawLine(line, start, current);
                }
                else if (points.Length == 1 && active == null)
                {
                    dc.PushOpacity(.24);
                    dc.DrawLine(new Pen(accent, 1), current, new(current.X, bottom));
                    dc.Pop();
                }
                previous = current;
                marks.Add((i, current));
            }
        }
        dc.PushOpacity(.09);
        dc.DrawGeometry(accent, null, area);
        dc.Pop();
        Point? selected = null;
        foreach (var (index, mark) in marks)
        {
            if (index == active)
            {
                selected = mark;
                continue;
            }
            bool last = index == marks[^1].Index;
            // Dense series keep their endpoints and isolated readings visible.
            if (step < 12 && !last && index > 0 && points[index - 1].Total != null && points[index + 1].Total != null)
                continue;
            double radius = last ? 3.2 : 2;
            dc.DrawEllipse(surface, last ? line : edge, mark, radius, radius);
        }
        if (selected is Point point)
            dc.DrawEllipse(accent, new Pen(surface, 2), point, 5, 5);
    }
}

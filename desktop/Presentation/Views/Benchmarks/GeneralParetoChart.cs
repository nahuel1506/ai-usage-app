using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Formatting;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class GeneralParetoChart : Canvas
{
    private const double Left = 49, Right = 40, Top = 17, Bottom = 36;
    private readonly (string Id, string Label, double Cost, double Score)[] points;
    private readonly HashSet<string> efficientIds;
    internal (string Id, string Label, double Cost, double Score)[] Frontier { get; }
    private readonly string axisLabel;
    private readonly IReadOnlyDictionary<string, string> captions;
    private readonly Func<double, string> formatCost;
    private const int Maximum = 100;
    private readonly Dictionary<string, Action<bool>> marks = [];
    private readonly double lower;
    private string? selectedId;
    private readonly Action<string> onSelect;

    internal GeneralParetoChart(IReadOnlyList<(string Id, string Label, double Cost, double Score)> points,
        IReadOnlyDictionary<string, string> captions, string axisLabel, Func<double, string> formatCost, Action<string> onSelect)
    {
        this.points = points.Where(p => double.IsFinite(p.Cost) && p.Cost >= 0 && p.Score >= 0 && p.Score <= Maximum).ToArray();
        var minimumScore = this.points.Length == 0 ? 0 : this.points.Min(p => p.Score);
        lower = Math.Clamp(Math.Floor((minimumScore - 1) / 10) * 10, 0, 80);
        Frontier = GeneralRanking.Frontier(this.points, Maximum);
        efficientIds = Frontier.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        this.axisLabel = axisLabel;
        this.captions = captions;
        this.formatCost = formatCost;
        this.onSelect = onSelect;
        AutomationProperties.SetName(this, $"Frontera de Pareto según {axisLabel}");
        Height = this.points.Length == 0 ? 70 : 196;
        ClipToBounds = true;
        SizeChanged += (_, _) => Draw();
    }

    private double Y(double score) => Top + (ActualHeight - Top - Bottom) * ((Maximum - score) / (Maximum - lower));

    internal void Highlight(string id)
    {
        if (id == selectedId) return;
        if (selectedId != null) marks.GetValueOrDefault(selectedId)?.Invoke(false);
        selectedId = id;
        marks.GetValueOrDefault(id)?.Invoke(true);
    }

    private void Draw()
    {
        Children.Clear();
        marks.Clear();
        if (points.Length == 0)
        {
            AddText("Sin mediciones comparables en este eje.", ActualWidth / 2, 27);
            return;
        }
        double width = ActualWidth - Left - Right, height = ActualHeight - Top - Bottom;
        if (width < 90 || height < 80) return;

        double min = points.Min(p => p.Cost), max = points.Max(p => p.Cost);
        // Keep close prices distinct, with a real zero for free or equal-cost runs.
        double start = min == max || min < max * .8 ? 0 : Math.Max(0, min - (max - min) * 0.1);
        int ticks = width >= 500 ? 4 : width >= 330 ? 3 : width >= 206 ? 2 : 1;
        double end = max == 0 ? 1 : max;
        if (start == 0 && max is > .000001 and < 1e12)
        {
            var unit = Math.Pow(10, Math.Floor(Math.Log10(max / ticks)));
            var stepSize = max / ticks / unit;
            double[] intervals = [1, 1.25, 1.5, 2, 2.5, 3, 4, 5, 6, 7.5, 8, 9, 10];
            end = intervals.FirstOrDefault(s => s >= stepSize, 10) * unit * ticks;
        }
        var step = lower < 40 ? 20 : 10;
        double X(double cost) => Left + width * ((cost - start) / (end - start));
        for (double score = Maximum; score >= lower; score -= step)
        {
            double y = Y(score);
            var grid = new Line { X1 = Left, X2 = ActualWidth - Right, Y1 = y, Y2 = y, IsHitTestVisible = false, Opacity = .72 };
            grid.SetResourceReference(Shape.StrokeProperty, "ChartGrid");
            Children.Add(grid);
            AddText(score.ToString("0", Formatters.Locale) + " %", 22, y - 8);
        }

        string? previous = null;
        for (int i = 0; i <= ticks; i++)
        {
            double cost = start + (end - start) * ((double)i / ticks);
            var caption = formatCost(cost);
            if (previous != caption) AddText(caption, X(cost), ActualHeight - Bottom + 12);
            previous = caption;
        }
        var path = new Polyline { IsHitTestVisible = false, StrokeThickness = 1.7, StrokeLineJoin = PenLineJoin.Round };
        path.SetResourceReference(Shape.StrokeProperty, "AccentPrimary");
        foreach (var p in Frontier)
        {
            // A score becomes attainable only at the cost of the next measured configuration.
            var next = new Point(X(p.Cost), Y(p.Score));
            if (path.Points.Count > 0)
            {
                var last = path.Points[^1];
                if (last == next) continue;
                path.Points.Add(new Point(next.X, last.Y));
            }
            path.Points.Add(next);
        }
        if (path.Points.Count > 1) Children.Add(path);

        var occupied = new List<Rect>();
        var labels = new List<(Point Position, string Id, string Label)>();
        foreach (var p in points)
        {
            var anchor = new Point(X(p.Cost), Y(p.Score));
            var position = points.Length > 80 ? anchor : PlaceMarker(anchor, occupied);
            if (position != anchor)
            {
                var leader = new Line { X1 = anchor.X, Y1 = anchor.Y, X2 = position.X, Y2 = position.Y, IsHitTestVisible = false };
                leader.SetResourceReference(Shape.StrokeProperty, "TextMuted");
                Children.Add(leader);
            }
            AddMarker(position, p);
            occupied.Add(new Rect(position.X - 10, position.Y - 10, 20, 20));
            if (p.Id == selectedId) labels.Insert(0, (position, p.Id, p.Label));
            else if (labels.Count < 18) labels.Add((position, p.Id, p.Label));
        }
        foreach (var label in labels)
            AddLabel(label.Position, label.Id, label.Label, occupied, path.Points);
    }

    // Offset only overlapping targets. The line stays on the measured coordinates.
    private Point PlaceMarker(Point anchor, List<Rect> occupied)
    {
        ReadOnlySpan<int> offsets = [0, 22, -22, 44, -44];
        foreach (var distance in offsets)
        foreach (var shift in offsets)
        {
            var candidate = new Point(anchor.X + shift, anchor.Y + distance);
            var bounds = new Rect(candidate.X - 10, candidate.Y - 10, 20, 20);
            if (bounds.Left < Left - 10 || bounds.Right > ActualWidth || bounds.Top < 0 || bounds.Bottom > ActualHeight - Bottom + 10)
                continue;
            if (!Overlaps(bounds, occupied)) return candidate;
        }
        return anchor;
    }

    private void AddMarker(Point position, (string Id, string Label, double Cost, double Score) point)
    {
        bool efficient = efficientIds.Contains(point.Id);
        Shape dot = efficient
            ? new Rectangle { Width = 10, Height = 10, RadiusX = 1.5, RadiusY = 1.5,
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(45) }
            : new Ellipse { Width = 10, Height = 10 };
        dot.SetResourceReference(Shape.FillProperty, efficient ? "AccentPrimary" : "TextMuted");
        var ring = new Border { Child = dot, Padding = new Thickness(2), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.5) };
        string hint = $"{captions[point.Id]} · {point.Score.ToString("0.##", Formatters.Locale)} % · {axisLabel} {formatCost(point.Cost)}"
            + (efficient ? " · Frontera de Pareto" : "");
        var marker = new Button { Content = ring, Tag = point.Id, ToolTip = hint, Width = 21, Height = 21, Padding = new Thickness(0) };
        marker.SetResourceReference(StyleProperty, "TitleUtilityButton");
        marker.Click += (_, _) => onSelect(point.Id);
        SetLeft(marker, position.X - 10.5);
        SetTop(marker, position.Y - 10.5);
        // Update the previous and next marks without rebuilding the axes.
        marks[point.Id] = selected =>
        {
            if (selected) ring.SetResourceReference(Border.BorderBrushProperty, efficient ? "AccentPrimary" : "TextPrimary");
            else ring.ClearValue(Border.BorderBrushProperty);
            AutomationProperties.SetName(marker, selected ? hint + " · Selección" : hint);
            SetZIndex(marker, selected ? 2 : 1);
        };
        marks[point.Id](point.Id == selectedId);
        Children.Add(marker);
    }

    private static bool Overlaps(Rect bounds, List<Rect> occupied)
    {
        foreach (var other in occupied)
            if (bounds.IntersectsWith(other)) return true;
        return false;
    }

    private static bool CrossesLine(Rect bounds, PointCollection path)
    {
        for (int i = 1; i < path.Count; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            if (new Rect(a, b).IntersectsWith(bounds)) return true;
        }
        return false;
    }

    private void AddLabel(Point position, string id, string text, List<Rect> occupied, PointCollection path)
    {
        var label = Caption(text, id == selectedId ? "AccentPrimary" : "TextMuted");
        label.FontWeight = FontWeights.SemiBold;
        label.SetResourceReference(TextBlock.BackgroundProperty, "BgSurface");
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = label.DesiredSize;
        if (size.Width > ActualWidth - Left - 5) return;
        var center = Math.Clamp(position.X - size.Width / 2, Left, ActualWidth - size.Width - 5);
        var above = position.Y - size.Height - 11;
        var below = position.Y + 11;
        var before = position.X - size.Width - 13;
        var after = position.X + 13;
        var middle = position.Y - size.Height / 2;
        foreach (var (x, y) in new[] { (before, middle), (after, middle), (center, above), (center, below),
            (before, above), (after, above), (before, below), (after, below), (center, above - 17) })
        {
            var bounds = new Rect(new Point(x, y), size);
            if (x < Left || bounds.Right > ActualWidth - 5 || y < 0 || bounds.Bottom > ActualHeight - Bottom + 8
                || Overlaps(bounds, occupied) || CrossesLine(bounds, path)) continue;
            occupied.Add(bounds);
            marks[id] += selected => label.SetResourceReference(TextBlock.ForegroundProperty, selected ? "AccentPrimary" : "TextMuted");
            SetLeft(label, x);
            SetTop(label, y);
            Children.Add(label);
            break;
        }
    }

    private static TextBlock Caption(string value, string color)
    {
        var label = new TextBlock { Text = value, FontSize = 11.5, IsHitTestVisible = false };
        label.SetResourceReference(TextBlock.ForegroundProperty, color);
        return label;
    }

    private void AddText(string text, double center, double top)
    {
        var label = Caption(text, "TextMuted");
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(label, Math.Clamp(center - label.DesiredSize.Width / 2, 0, Math.Max(0, ActualWidth - label.DesiredSize.Width)));
        SetTop(label, top);
        Children.Add(label);
    }
}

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
    private const double Left = 52, Right = 46, Top = 30, Bottom = 50;
    private readonly (string Id, string Label, double Cost, double Score)[] points;
    private readonly HashSet<string> efficientIds;
    internal (string Id, string Label, double Cost, double Score)[] Frontier { get; }
    private readonly string axisLabel;
    private readonly Func<double, string> formatCost;
    private readonly string? selectedId;
    private readonly Action<string> onSelect;

    internal GeneralParetoChart(IReadOnlyList<(string Id, string Label, double Cost, double Score)> points,
        string axisLabel, Func<double, string> formatCost, string? selectedId, Action<string> onSelect)
    {
        this.points = points.Where(p => double.IsFinite(p.Cost) && p.Cost >= 0 && p.Score is >= 0 and <= 100).ToArray();
        Frontier = GeneralRanking.Frontier(this.points);
        efficientIds = Frontier.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        this.axisLabel = axisLabel;
        this.formatCost = formatCost;
        this.selectedId = selectedId;
        this.onSelect = onSelect;
        AutomationProperties.SetName(this, $"Puntaje según {axisLabel}");
        Height = this.points.Length == 0 ? 40 : 246;
        ClipToBounds = true;
        SizeChanged += (_, _) => Draw();
    }

    private void Draw()
    {
        Children.Clear();
        if (points.Length == 0)
        {
            AddText("Sin mediciones comparables en este eje.", ActualWidth / 2, 10);
            return;
        }
        double width = ActualWidth - Left - Right, height = ActualHeight - Top - Bottom;
        if (width < 90 || height < 80) return;

        double min = points.Min(p => p.Cost), max = points.Max(p => p.Cost);
        // Keep close prices distinct, with a real zero for free or equal-cost runs.
        double start = min == max ? 0 : Math.Max(0, min - (max - min) * 0.1);
        double end = max == 0 ? 1 : max;
        double step = Math.Max(1, Math.Ceiling((100 - points.Min(p => p.Score)) / 20) * 5);
        double X(double cost) => Left + width * ((cost - start) / (end - start));
        double Y(double score) => Top + height * ((100 - score) / (4 * step));
        for (int i = 0; i <= 4; i++)
        {
            double score = 100 - step * i, y = Y(score);
            var grid = new Line { X1 = Left - 7, X2 = ActualWidth - 8, Y1 = y, Y2 = y, IsHitTestVisible = false };
            grid.SetResourceReference(Shape.StrokeProperty, "ChartGrid");
            Children.Add(grid);
            AddText(score.ToString("0", Formatters.Locale), 20, y - 8);
        }

        int ticks = Math.Clamp((int)(width / 110), 1, 8);
        string? previous = null;
        for (int i = 0; i <= ticks; i++)
        {
            double cost = start + (end - start) * ((double)i / ticks);
            var caption = formatCost(cost);
            if (previous != caption) AddText(caption, X(cost), ActualHeight - Bottom + 12);
            previous = caption;
        }
        AddText(axisLabel, ActualWidth / 2, ActualHeight - 18);
        var path = new Polyline { IsHitTestVisible = false, StrokeThickness = 1.7, StrokeLineJoin = PenLineJoin.Round };
        path.SetResourceReference(Shape.StrokeProperty, "AccentPrimary");
        foreach (var p in Frontier)
            path.Points.Add(new Point(X(p.Cost), Y(p.Score)));
        if (path.Points.Count > 1) Children.Add(path);

        var occupied = new List<Rect>();
        var labels = new List<(Point Position, string Label, bool Selected)>();
        foreach (var p in points)
        {
            var anchor = new Point(X(p.Cost), Y(p.Score));
            var position = PlaceMarker(anchor, occupied);
            if (position != anchor)
            {
                var leader = new Line { X1 = anchor.X, Y1 = anchor.Y, X2 = position.X, Y2 = position.Y, IsHitTestVisible = false };
                leader.SetResourceReference(Shape.StrokeProperty, "TextMuted");
                Children.Add(leader);
            }
            AddMarker(position, p);
            occupied.Add(new Rect(position.X - 10, position.Y - 10, 20, 20));
            if (p.Id == selectedId) labels.Insert(0, (position, p.Label, true));
            else if (labels.Count < 18) labels.Add((position, p.Label, false));
        }
        foreach (var label in labels)
            AddLabel(label.Position, label.Label, label.Selected, occupied, path.Points);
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
        bool efficient = efficientIds.Contains(point.Id), selected = point.Id == selectedId;
        var dot = new Ellipse { Width = 11, Height = 11, StrokeThickness = 1.8 };
        dot.SetResourceReference(Shape.StrokeProperty, efficient ? "AccentPrimary" : "TextMuted");
        dot.SetResourceReference(Shape.FillProperty, efficient ? "AccentPrimary" : "BgSurface");
        var ring = new Border { Child = dot, Padding = new Thickness(2), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.5) };
        if (selected) ring.SetResourceReference(Border.BorderBrushProperty, "AccentPrimary");
        string hint = $"{point.Label} · {point.Score.ToString("0.##", Formatters.Locale)} / 100 · {axisLabel}: {formatCost(point.Cost)}"
            + (efficient ? " · Frontera de Pareto" : "");
        var marker = new Button { Content = ring, ToolTip = hint, Width = 21, Height = 21, Padding = new Thickness(0) };
        marker.SetResourceReference(StyleProperty, "TitleUtilityButton");
        AutomationProperties.SetName(marker, selected ? hint + " · Seleccionado" : hint);
        marker.Click += (_, _) => onSelect(point.Id);
        SetLeft(marker, position.X - 10.5);
        SetTop(marker, position.Y - 10.5);
        SetZIndex(marker, selected ? 2 : 1);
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
            if (a.X >= b.X || a.X > bounds.Right || b.X < bounds.Left) continue;
            double slope = (b.Y - a.Y) / (b.X - a.X);
            double yLeft = a.Y + slope * (Math.Max(bounds.Left, a.X) - a.X);
            double yRight = a.Y + slope * (Math.Min(bounds.Right, b.X) - a.X);
            if (yLeft >= bounds.Top && yRight <= bounds.Bottom) return true;
        }
        return false;
    }

    private void AddLabel(Point position, string text, bool selected, List<Rect> occupied, PointCollection path)
    {
        var label = Caption(text, selected ? "AccentPrimary" : "TextPrimary");
        if (selected) label.FontWeight = FontWeights.SemiBold;
        label.SetResourceReference(TextBlock.BackgroundProperty, "BgSurface");
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = label.DesiredSize;
        if (size.Width > ActualWidth - Left - 5) return;
        double x = Math.Clamp(position.X - size.Width / 2, Left, ActualWidth - size.Width - 5);
        foreach (var y in new[] { position.Y - size.Height - 11, position.Y + 11, position.Y - size.Height - 28 })
        {
            var bounds = new Rect(new Point(x, y), size);
            if (y < 0 || bounds.Bottom > ActualHeight - Bottom + 10 || Overlaps(bounds, occupied) || CrossesLine(bounds, path)) continue;
            occupied.Add(bounds);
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

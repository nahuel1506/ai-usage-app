using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Formatting;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Charts;

internal static partial class ChartRenderer
{
    internal static StreamGeometry RingArc(double cx, double cy, double radius, double start, double sweep)
    {
        Point At(double degrees)
        {
            var angle = degrees * Math.PI / 180;
            return new Point(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle));
        }
        var arc = new StreamGeometry();
        using (var context = arc.Open())
        {
            context.BeginFigure(At(start), false, false);
            context.ArcTo(At(start + sweep), new Size(radius, radius), 0,
                sweep > 180, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        return arc;
    }

    private static readonly string[] SeriesColorKeys =
        ["AccentPrimary", "AccentSecondary", "AccentBlue", "AccentPurple", "AccentRose", "AccentAmber"];

    internal static string SeriesColorKey(int index) => SeriesColorKeys[index % SeriesColorKeys.Length];
    internal static SolidColorBrush SeriesBrush(int index) => Ui.ThemeSolid(SeriesColorKey(index));

    private static readonly Dictionary<(Color Color, byte Alpha), SolidColorBrush> AlphaBrushCache = new();
    private static SolidColorBrush FrozenAlphaBrush(Color c, byte alpha)
    {
        var key = (c, alpha);
        if (AlphaBrushCache.TryGetValue(key, out var cached)) return cached;
        if (AlphaBrushCache.Count > 128) AlphaBrushCache.Clear();
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        b.Freeze();
        AlphaBrushCache[key] = b;
        return b;
    }

    /// <summary>
    /// Creates an instant, themed ReUI-style floating tooltip card positioned directly inside the chart Canvas.
    /// Uses the frozen themed PopupElevationShadow resource (zero per-draw DropShadowEffect allocations).
    /// </summary>
    private static Border CreateFloatingPopover(out StackPanel body)
    {
        body = new StackPanel { Orientation = Orientation.Vertical };
        var card = new Border
        {
            Background = Ui.Theme("BgSurface"),
            BorderBrush = Ui.Theme("BorderTint"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = body,
            Effect = Ui.PopupShadow(),
        };
        Panel.SetZIndex(card, 120);
        return card;
    }

    // One stable hit surface for the column, its value and its label. Keep the gaps inert.
    private static void PositionPopover(Border popover, double anchorX, double anchorY, double canvasW, double canvasH)
    {
        popover.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var pw = popover.DesiredSize.Width;
        var ph = popover.DesiredSize.Height;
        var left = anchorX + 14;
        if (left + pw > canvasW - 6) left = anchorX - pw - 14;
        left = Math.Clamp(left, 6, Math.Max(6, canvasW - pw - 6));
        var top = Math.Clamp(anchorY - ph * 0.35, 4, Math.Max(4, canvasH - ph - 4));
        Canvas.SetLeft(popover, left);
        Canvas.SetTop(popover, top);
    }

    private static DockPanel PopoverMetricRow(Brush dotBrush, string label, string value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var val = new TextBlock
        {
            Text = value,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ui.Theme("TextPrimary"),
            Margin = new Thickness(14, 0, 0, 0),
        };
        DockPanel.SetDock(val, Dock.Right);
        row.Children.Add(val);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = dotBrush, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        left.Children.Add(new TextBlock { Text = label, FontSize = 11.2, Foreground = Ui.Theme("TextMuted"), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(left);
        return row;
    }
}

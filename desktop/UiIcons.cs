using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AIUsage;

/// <summary>
/// Crisp, DPI-independent vector icons (16x16 viewbox) for providers and UI sections.
/// </summary>
internal static class UiIcons
{
    // Codex: geometric terminal prompt inside a rounded hexagon-like frame
    internal static readonly Geometry Codex = Freeze("M3,2.5 H13 A1.5,1.5 0 0 1 14.5,4 V12 A1.5,1.5 0 0 1 13,13.5 H3 A1.5,1.5 0 0 1 1.5,12 V4 A1.5,1.5 0 0 1 3,2.5 Z M4.5,6 L7,8 L4.5,10 M8.5,10 H11.5");

    // Antigravity: stylized four-point star / orbital spark
    internal static readonly Geometry Antigravity = Freeze("M8,1.5 L9.8,6.2 L14.5,8 L9.8,9.8 L8,14.5 L6.2,9.8 L1.5,8 L6.2,6.2 Z");

    // UI Section icons (16x16 coordinate space)
    internal static readonly Geometry Folder = Freeze("M1.5,4 A1.5,1.5 0 0 1 3,2.5 H6.3 L7.8,4.2 H13 A1.5,1.5 0 0 1 14.5,5.7 V12 A1.5,1.5 0 0 1 13,13.5 H3 A1.5,1.5 0 0 1 1.5,12 Z");
    internal static readonly Geometry Chat = Freeze("M2,2.5 H14 A1,1 0 0 1 15,3.5 V10.5 A1,1 0 0 1 14,11.5 H6.5 L3.2,14.3 V11.5 H2 A1,1 0 0 1 1,10.5 V3.5 A1,1 0 0 1 2,2.5 Z M4.5,5.8 H11.5 M4.5,8.3 H9.2");
    internal static readonly Geometry Clock = Freeze("M8,1.5 A6.5,6.5 0 1 0 8,14.5 A6.5,6.5 0 1 0 8,1.5 M8,4.5 V8 L10.6,9.5");
    internal static readonly Geometry Calendar = Freeze("M2,4 H14 A1,1 0 0 1 15,5 V13.5 A1,1 0 0 1 14,14.5 H2 A1,1 0 0 1 1,13.5 V5 A1,1 0 0 1 2,4 Z M1,7.2 H15 M5,2 V4.8 M11,2 V4.8");
    internal static readonly Geometry Layers = Freeze("M8,2 L14.5,5.5 L8,9 L1.5,5.5 Z M1.5,8.5 L8,12 L14.5,8.5 M1.5,11.3 L8,14.8 L14.5,11.3");
    internal static readonly Geometry Bars = Freeze("M2.2,14 V9 H4.8 V14 M6.7,14 V5.5 H9.3 V14 M11.2,14 V2 H13.8 V14");
    internal static readonly Geometry List = Freeze("M2,4 H3.4 M5.5,4 H14 M2,8 H3.4 M5.5,8 H14 M2,12 H3.4 M5.5,12 H14");
    internal static readonly Geometry Search = Freeze("M7,2 A5,5 0 1 0 7,12 A5,5 0 1 0 7,2 M10.8,10.8 L14.5,14.5");
    internal static readonly Geometry Sliders = Freeze("M2,4 H14 M2,8 H14 M2,12 H14 M5.5,2.2 V5.8 M10.5,6.2 V9.8 M6.5,10.2 V13.8");
    internal static readonly Geometry Coins = Freeze("M8,1.5 A6.5,6.5 0 1 0 8,14.5 A6.5,6.5 0 1 0 8,1.5 M8,4 V12 M10,5.8 C10,4.8 6,4.8 6,6.3 C6,7.8 10,7.8 10,9.5 C10,11 6,11 6,9.8");
    internal static readonly Geometry Sparkle = Freeze("M8,1.5 L9.4,5.8 L13.8,7.2 L9.4,8.6 L8,13 L6.6,8.6 L2.2,7.2 L6.6,5.8 Z");
    internal static readonly Geometry ArrowRight = Freeze("M3,8 H13 M9.2,4.2 L13,8 L9.2,11.8");
    internal static readonly Geometry Close = Freeze("M3.5,3.5 L12.5,12.5 M12.5,3.5 L3.5,12.5");

    internal static Viewbox Make(Geometry geometry, double size, Brush stroke, double thickness = 1.5, Thickness? margin = null, bool fill = false)
    {
        var path = new Path
        {
            Data = geometry,
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = fill ? stroke : Brushes.Transparent,
            Width = 16,
            Height = 16,
        };
        return new Viewbox
        {
            Width = size,
            Height = size,
            Margin = margin ?? new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = path,
        };
    }

    private static Geometry Freeze(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }
}

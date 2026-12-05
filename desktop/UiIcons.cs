using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AIUsage;

/// <summary>
/// Crisp, DPI-independent vector icons:
/// - Official 24x24 brand marks for OpenAI (Codex) and Google Antigravity
/// - Clean 16x16 UI section icons
/// </summary>
internal static class UiIcons
{
    // Official OpenAI / Codex blossom mark (24x24 viewBox)
    internal const string OpenAiBrandData =
        "M22.2819 9.8211 a5.9847 5.9847 0 0 0 -0.5157 -4.9108 a6.0462 6.0462 0 0 0 -6.5098 -2.9 a6.0651 6.0651 0 0 0 -10.2757 2.1715 a5.9847 5.9847 0 0 0 -3.9977 2.9 a6.0462 6.0462 0 0 0 0.7427 7.0966 a5.98 5.98 0 0 0 0.511 4.9107 a6.051 6.051 0 0 0 6.5146 2.9001 a5.9847 5.9847 0 0 0 4.5086 2.0108 a6.0557 6.0557 0 0 0 5.7718 -4.2058 a5.9894 5.9894 0 0 0 3.9977 -2.9001 a6.0557 6.0557 0 0 0 -0.7475 -7.0729 z " +
        "m-9.022 12.6081 a4.4755 4.4755 0 0 1 -2.8764 -1.0408 l0.1419 -0.0804 l4.7783 -2.7582 a0.7948 0.7948 0 0 0 0.3927 -0.6813 v-6.7369 l2.02 1.1686 a0.071 0.071 0 0 1 0.038 0.052 v5.5826 a4.504 4.504 0 0 1 -4.4945 4.4944 z " +
        "m-9.6607 -4.1254 a4.4708 4.4708 0 0 1 -0.5346 -3.0137 l0.142 0.0852 l4.783 2.7582 a0.7712 0.7712 0 0 0 0.7806 0 l5.8428 -3.3685 v2.3324 a0.0804 0.0804 0 0 1 -0.0332 0.0615 L9.74 19.9502 a4.4992 4.4992 0 0 1 -6.1408 -1.6464 z " +
        "M2.3408 7.8956 a4.485 4.485 0 0 1 2.3655 -1.9728 V11.6 a0.7664 0.7664 0 0 0 0.3879 0.6765 l5.8144 3.3543 l-2.0201 1.1685 a0.0757 0.0757 0 0 1 -0.071 0 l-4.8303 -2.7865 A4.504 4.504 0 0 1 2.3408 7.872 z " +
        "m16.5963 3.8558 L13.1038 8.364 L15.1192 7.2 a0.0757 0.0757 0 0 1 0.071 0 l4.8303 2.7913 a4.4944 4.4944 0 0 1 -0.6765 8.1042 v-5.6772 a0.79 0.79 0 0 0 -0.407 -0.667 z " +
        "m2.0107 -3.0231 l-0.142 -0.0852 l-4.7735 -2.7818 a0.7759 0.7759 0 0 0 -0.7854 0 L9.409 9.2297 V6.8974 a0.0662 0.0662 0 0 1 0.0284 -0.0615 l4.8303 -2.7866 a4.4992 4.4992 0 0 1 6.6802 4.66 z " +
        "M8.3065 12.863 l-2.02 -1.1638 a0.0804 0.0804 0 0 1 -0.038 -0.0567 V6.0742 a4.4992 4.4992 0 0 1 7.3757 -3.4537 l-0.142 0.0805 L8.704 5.459 a0.7948 0.7948 0 0 0 -0.3927 0.6813 z " +
        "m1.0976 -2.3654 l2.602 -1.4998 l2.6069 1.4998 v2.9994 l-2.5974 1.4997 l-2.6067 -1.4997 Z";

    // Official Google Antigravity liftoff arch mark (24x24 viewBox)
    internal const string AntigravityBrandData =
        "M 12.006,3.020 Q 13.742,3.000 14.688,4.323 Q 15.633,5.646 16.336,7.308 Q 16.948,8.768 17.548,10.596 Q 18.148,12.425 18.804,14.279 Q 19.454,16.058 20.191,17.621 Q 20.927,19.185 21.894,20.264 Q 22.017,20.412 22.012,20.587 Q 22.007,20.762 21.882,20.871 Q 21.740,21.000 21.572,21.006 Q 21.404,21.012 21.262,20.889 Q 19.517,19.262 18.329,17.455 Q 17.140,15.648 16.033,14.435 Q 15.183,13.485 14.210,12.925 Q 13.238,12.365 12.006,12.385 Q 10.773,12.365 9.801,12.925 Q 8.829,13.485 7.979,14.435 Q 6.871,15.648 5.683,17.455 Q 4.495,19.262 2.750,20.889 Q 2.610,21.012 2.440,21.006 Q 2.270,21.000 2.129,20.871 Q 2.006,20.761 2.000,20.587 Q 1.994,20.413 2.117,20.264 Q 3.084,19.204 3.821,17.631 Q 4.558,16.058 5.208,14.279 Q 5.863,12.425 6.463,10.596 Q 7.063,8.767 7.675,7.308 Q 8.379,5.646 9.324,4.323 Q 10.269,3.000 12.006,3.019 Z";

    internal static readonly Geometry Codex = Freeze(OpenAiBrandData);
    internal static readonly Geometry Antigravity = Freeze(AntigravityBrandData);

    internal static readonly Brush AntigravityGradient = CreateAntigravityGradient();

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
    internal static readonly Geometry Activity = Freeze("M1.5,8 H4.5 L6.5,3 L9.5,13 L11.5,8 H14.5");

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

    internal static Viewbox MakeBrand(ProviderKind provider, double size, Brush? overrideFill = null, Thickness? margin = null)
    {
        var fill = overrideFill ?? (provider == ProviderKind.Antigravity
            ? AntigravityGradient
            : (Brush)Application.Current.Resources["TextPrimary"]);
        var path = new Path
        {
            Data = provider == ProviderKind.Antigravity ? Antigravity : Codex,
            Fill = fill,
            Width = 24,
            Height = 24,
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

    private static Brush CreateAntigravityGradient()
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(1, 0) };
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#4285F4"), 0.0));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#34A853"), 0.42));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FBBC05"), 0.72));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#EA4335"), 1.0));
        g.Freeze();
        return g;
    }

    private static Geometry Freeze(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }
}

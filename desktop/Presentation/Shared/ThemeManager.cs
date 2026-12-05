using System.Windows;
using System.Windows.Media;
using AIUsage.Core.Models;
using Microsoft.Win32;

namespace AIUsage.Presentation.Shared;

internal static class ThemeManager
{
    internal static readonly SolidColorBrush StatusOnline = FrozenBrush("#059669");
    internal static readonly SolidColorBrush StatusAmber = FrozenBrush("#D97706");
    internal static readonly SolidColorBrush StatusNeutral = FrozenBrush("#64748B");

    internal static Brush StatusBrush(ProviderStatusLevel level) => level switch
    {
        ProviderStatusLevel.Live => StatusOnline,
        ProviderStatusLevel.Warning => StatusAmber,
        _ => StatusNeutral,
    };

    internal static SolidColorBrush FrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
    internal static bool DetectSystemDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value) return value == 0;
        }
        catch { /* Default to light if registry is unavailable */ }
        return false;
    }

    internal static void Apply(bool dark)
    {
        var res = Application.Current.Resources;
        void Set(string key, string hex) => res[key] = FrozenBrush(hex);

        if (dark)
        {
            Set("BgCanvas", "#0A0E17");
            Set("BgSurface", "#121826");
            Set("BgSurfaceAlt", "#171F31");
            Set("BgSurfaceTint", "#161F39");
            Set("BgSurfaceMint", "#102725");
            Set("BgSuccessTint", "#0F2A1F");
            Set("BgDangerTint", "#2C161D");
            Set("BgHover", "#1A2338");
            Set("BgSelected", "#24355C");
            Set("BorderSubtle", "#222E45");
            Set("BorderTint", "#2D3F73");
            Set("BorderMint", "#1A4D46");
            Set("BorderSuccess", "#1E5C3E");
            Set("BorderDanger", "#6E2836");
            Set("TextPrimary", "#F1F5F9");
            Set("TextMuted", "#A6B7CE");
            Set("MeasurementExactFg", "#86E5BF");
            Set("MeasurementPartialBg", "#302818");
            Set("MeasurementPartialFg", "#F7D483");
            Set("MeasurementSharedFg", "#C7D2FE");
            Set("TextSelected", "#FFFFFF");
            Set("AccentPrimary", "#818CF8");
            Set("AccentPrimaryHover", "#6366F1");
            Set("AccentSecondary", "#2DD4BF");
            Set("AccentSuccess", "#34D399");
            Set("AccentDanger", "#F87171");
            Set("AccentAmber", "#FBBF24");
            Set("AccentPurple", "#C084FC");
            Set("TrackBg", "#232F46");
            Set("GridHeaderBg", "#151D2E");
            Set("GridHeaderFg", "#9CB0CC");
            Set("GridHeaderActiveBg", "#233158");
            Set("GridHeaderActiveFg", "#C7D2FE");
            Set("GridLine", "#1E283B");
            Set("InputBg", "#0E1422");
            Set("LogBg", "#090D16");
            Set("LogFg", "#CBD5E1");
            Set("ScrollThumb", "#2B3952");
            Set("ScrollThumbHover", "#415578");
        }
        else
        {
            Set("BgCanvas", "#F3F6FB");
            Set("BgSurface", "#FFFFFF");
            Set("BgSurfaceAlt", "#EFF3FA");
            Set("BgSurfaceTint", "#EEF1FF");
            Set("BgSurfaceMint", "#E8F8F3");
            Set("BgSuccessTint", "#ECFDF5");
            Set("BgDangerTint", "#FEF2F2");
            Set("BgHover", "#F3F6FC");
            Set("BgSelected", "#E5ECFF");
            Set("BorderSubtle", "#DFE6F2");
            Set("BorderTint", "#D0DBFA");
            Set("BorderMint", "#C2EADC");
            Set("BorderSuccess", "#A7F3D0");
            Set("BorderDanger", "#FECACA");
            Set("TextPrimary", "#0F172A");
            Set("TextMuted", "#5A6A85");
            Set("MeasurementExactFg", "#087252");
            Set("MeasurementPartialBg", "#FFF6DF");
            Set("MeasurementPartialFg", "#86510E");
            Set("MeasurementSharedFg", "#4338A0");
            Set("TextSelected", "#1D2E84");
            Set("AccentPrimary", "#4F46E5");
            Set("AccentPrimaryHover", "#4338CA");
            Set("AccentSecondary", "#0D9488");
            Set("AccentSuccess", "#059669");
            Set("AccentDanger", "#DC2626");
            Set("AccentAmber", "#D97706");
            Set("AccentPurple", "#9333EA");
            Set("TrackBg", "#E4EAF4");
            Set("GridHeaderBg", "#F1F4FA");
            Set("GridHeaderFg", "#475569");
            Set("GridHeaderActiveBg", "#E0E7FF");
            Set("GridHeaderActiveFg", "#312E81");
            Set("GridLine", "#E8EDF5");
            Set("InputBg", "#FFFFFF");
            Set("LogBg", "#0F172A");
            Set("LogFg", "#E2E8F0");
            Set("ScrollThumb", "#CBD5E1");
            Set("ScrollThumbHover", "#94A3B8");
        }
    }
}

using System.Windows;
using AIUsage.Core.Models;
using Microsoft.Win32;

namespace AIUsage.Presentation.Shared;

internal static class ThemeManager
{
    private const string LightPalette = "Presentation/Themes/Light.xaml";
    private const string DarkPalette = "Presentation/Themes/Dark.xaml";

    internal static string StatusBrushKey(ProviderStatusLevel level) => level switch
    {
        ProviderStatusLevel.Live => "AccentSuccess",
        ProviderStatusLevel.Warning => "AccentAmber",
        _ => "TextMuted",
    };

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
        var palettes = Application.Current.Resources.MergedDictionaries;
        var current = palettes.Single(dictionary => dictionary.Source?.OriginalString is { } source
            && (source.EndsWith(LightPalette, StringComparison.Ordinal) || source.EndsWith(DarkPalette, StringComparison.Ordinal)));
        var path = dark ? DarkPalette : LightPalette;
        if (current.Source.OriginalString.EndsWith(path, StringComparison.Ordinal)) return;

        palettes[palettes.IndexOf(current)] = new ResourceDictionary
        {
            Source = new Uri($"/{typeof(ThemeManager).Assembly.GetName().Name};component/{path}", UriKind.Relative),
        };
    }
}

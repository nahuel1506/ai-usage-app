using System.Windows;
using QuotaLab.Core.Models;
using Microsoft.Win32;

namespace QuotaLab.Presentation.Shared;

internal sealed record ThemePreset(
    string Id,
    string Name,
    string Subtitle,
    string DarkPath,
    string LightPath,
    string SwatchBase,
    string SwatchPrimary,
    string SwatchAccent);

internal static class ThemeManager
{
    internal const string DefaultThemeId = "obsidian-cobalt";

    internal static readonly IReadOnlyList<ThemePreset> Presets =
    [
        new(
            "obsidian-cobalt",
            "Obsidian & Cobalt",
            "Carbón neutro · cobalto · menta",
            "Presentation/Themes/Dark.xaml",
            "Presentation/Themes/Light.xaml",
            "#121720", "#3B82F6", "#10B981"),
        new(
            "sand-terracotta",
            "Sand & Terracotta",
            "Arena cálida · terracota · oliva",
            "Presentation/Themes/Palettes/SandTerracotta.Dark.xaml",
            "Presentation/Themes/Palettes/SandTerracotta.Light.xaml",
            "#231D19", "#D96B43", "#4F9D69"),
        new(
            "forest-gold",
            "Forest & Gold",
            "Bosque profundo · esmeralda · oro",
            "Presentation/Themes/Palettes/ForestGold.Dark.xaml",
            "Presentation/Themes/Palettes/ForestGold.Light.xaml",
            "#101B16", "#10B981", "#D99B26"),
        new(
            "plum-magenta",
            "Plum & Magenta",
            "Ciruela · fucsia · cian estudio",
            "Presentation/Themes/Palettes/PlumMagenta.Dark.xaml",
            "Presentation/Themes/Palettes/PlumMagenta.Light.xaml",
            "#181122", "#DB2777", "#06B6D4"),
        new(
            "noir-champagne",
            "Noir & Champagne",
            "Negro OLED · dorado · pizarra",
            "Presentation/Themes/Palettes/NoirChampagne.Dark.xaml",
            "Presentation/Themes/Palettes/NoirChampagne.Light.xaml",
            "#08080A", "#D4A23E", "#94A3B8"),
        new(
            "nordic-frost",
            "Nordic Frost",
            "Noche ártica · glaciar · coral",
            "Presentation/Themes/Palettes/NordicFrost.Dark.xaml",
            "Presentation/Themes/Palettes/NordicFrost.Light.xaml",
            "#131E2D", "#0EA5E9", "#F97362"),
    ];

    private static readonly HashSet<string> AllPalettePaths = new(
        Presets.SelectMany(p => new[] { p.DarkPath, p.LightPath }),
        StringComparer.OrdinalIgnoreCase);

    internal static string ActiveThemeId { get; private set; } = DefaultThemeId;
    internal static bool IsDark { get; private set; }

    internal static ThemePreset Resolve(string? themeId) =>
        Presets.FirstOrDefault(p => string.Equals(p.Id, themeId, StringComparison.OrdinalIgnoreCase))
        ?? Presets[0];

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

    internal static void Apply(bool dark) => Apply(ActiveThemeId, dark);

    internal static void Apply(string? themeId, bool dark)
    {
        var preset = Resolve(themeId);
        ActiveThemeId = preset.Id;
        IsDark = dark;

        var path = dark ? preset.DarkPath : preset.LightPath;
        var palettes = Application.Current.Resources.MergedDictionaries;
        var current = palettes.FirstOrDefault(dictionary => dictionary.Source?.OriginalString is { } source
            && AllPalettePaths.Any(p => source.EndsWith(p, StringComparison.OrdinalIgnoreCase)));

        if (current?.Source?.OriginalString.EndsWith(path, StringComparison.OrdinalIgnoreCase) == true)
            return;

        var next = new ResourceDictionary
        {
            Source = new Uri($"/{typeof(ThemeManager).Assembly.GetName().Name};component/{path}", UriKind.Relative),
        };
        if (current is not null)
            palettes[palettes.IndexOf(current)] = next;
        else
            palettes.Insert(0, next);
    }
}

using System.Windows;
using System.Windows.Media;
using QuotaLab.Core.Models;
using Microsoft.Win32;

namespace QuotaLab.Presentation.Shared;

internal sealed record ThemePreset(
    string Id,
    string Name,
    string Subtitle,
    string DarkPath,
    string LightPath);

internal static class ThemeManager
{
    internal const string DefaultThemeId = "obsidian-cobalt";

    internal static readonly IReadOnlyList<ThemePreset> Presets =
    [
        new(
            "obsidian-cobalt",
            "Cobalto",
            "Carbón neutro · cobalto · menta",
            "Presentation/Themes/Dark.xaml",
            "Presentation/Themes/Light.xaml"),
        new(
            "sand-terracotta",
            "Terracota",
            "Arena cálida · terracota · oliva",
            "Presentation/Themes/Palettes/SandTerracotta.Dark.xaml",
            "Presentation/Themes/Palettes/SandTerracotta.Light.xaml"),
        new(
            "forest-gold",
            "Bosque",
            "Bosque profundo · esmeralda · oro",
            "Presentation/Themes/Palettes/ForestGold.Dark.xaml",
            "Presentation/Themes/Palettes/ForestGold.Light.xaml"),
        new(
            "plum-magenta",
            "Ciruela",
            "Ciruela · fucsia · cian estudio",
            "Presentation/Themes/Palettes/PlumMagenta.Dark.xaml",
            "Presentation/Themes/Palettes/PlumMagenta.Light.xaml"),
    ];

    private static readonly HashSet<string> AllPalettePaths = new(
        Presets.SelectMany(p => new[] { p.DarkPath, p.LightPath }),
        StringComparer.OrdinalIgnoreCase);

    internal static string ActiveThemeId { get; private set; } = DefaultThemeId;
    internal static bool IsDark { get; private set; }

    private static readonly Dictionary<string, SolidColorBrush> AccentSamples = new();

    internal static SolidColorBrush Accent(ThemePreset preset, bool dark)
    {
        var path = dark ? preset.DarkPath : preset.LightPath;
        if (AccentSamples.TryGetValue(path, out var accent)) return accent;
        return AccentSamples[path] = (SolidColorBrush)LoadPalette(path)["AccentPrimary"];
    }

    private static ResourceDictionary LoadPalette(string path) => new()
    {
        Source = new Uri($"/{typeof(ThemeManager).Assembly.GetName().Name};component/{path}", UriKind.Relative),
    };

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

        var next = LoadPalette(path);
        if (current is not null)
            palettes[palettes.IndexOf(current)] = next;
        else
            palettes.Insert(0, next);

        // The shared drawing can outlive its first visual tree and retain the old palette.
        // Update its brush in place so existing model icons keep the same source.
        if (Application.Current.TryFindResource("OpenAiModelMark") is DrawingImage
            { Drawing: GeometryDrawing { IsFrozen: false } mark } && next["OpenAiBrandBrush"] is Brush brush)
            mark.SetCurrentValue(GeometryDrawing.BrushProperty, brush);
    }
}

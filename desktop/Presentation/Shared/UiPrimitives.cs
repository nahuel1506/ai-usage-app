using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Shared;

/// <summary>
/// Shared WPF UI primitives, theme resource accessors, icons, segmented toggle styling,
/// and reusable visual components shared across Overview, Activity, Benchmarks, and Versus.
/// </summary>
internal static class Ui
{
    // Bind a semantic key instead of caching a brush on each row. Existing cells
    // then follow the palette even when their data and selection do not change.
    public static readonly DependencyProperty ForegroundKeyProperty = DependencyProperty.RegisterAttached(
        "ForegroundKey", typeof(string), typeof(Ui), new PropertyMetadata(null, (target, args) =>
        {
            if (target is not FrameworkElement element) return;
            var property = element is TextBlock ? TextBlock.ForegroundProperty : Control.ForegroundProperty;
            if (args.NewValue is string key) element.SetResourceReference(property, key);
            else element.ClearValue(property);
        }));

    public static void SetForegroundKey(FrameworkElement element, string? key) => element.SetValue(ForegroundKeyProperty, key);
    public static string? GetForegroundKey(FrameworkElement element) => (string?)element.GetValue(ForegroundKeyProperty);

    public static readonly DependencyProperty HeaderIconProperty = DependencyProperty.RegisterAttached(
        "HeaderIcon",
        typeof(Geometry),
        typeof(Ui),
        new FrameworkPropertyMetadata(null));

    public static Geometry? GetHeaderIcon(DependencyObject obj) => (Geometry?)obj.GetValue(HeaderIconProperty);
    public static void SetHeaderIcon(DependencyObject obj, Geometry? value) => obj.SetValue(HeaderIconProperty, value);

    public static readonly DependencyProperty BrandMarkKeyProperty = DependencyProperty.RegisterAttached(
        "BrandMarkKey", typeof(string), typeof(Ui), new PropertyMetadata(null, (target, args) =>
        {
            if (target is not Image image) return;
            if (args.NewValue is string { Length: > 0 } key) image.SetResourceReference(Image.SourceProperty, key);
            else image.ClearValue(Image.SourceProperty);
        }));

    public static void SetBrandMarkKey(Image image, string? key) => image.SetValue(BrandMarkKeyProperty, key);
    public static string? GetBrandMarkKey(Image image) => (string?)image.GetValue(BrandMarkKeyProperty);

    internal static string ProviderMarkKey(ProviderKind provider) => provider switch
    {
        ProviderKind.Codex => "OpenAiModelMark",
        ProviderKind.ClaudeCode => "ClaudeModelMark",
        ProviderKind.Antigravity => "AntigravityModelMark",
        _ => "OpenAiModelMark",
    };

    internal static string ModelMarkKey(string model, ProviderKind fallbackProvider) => ResolveModelFamily(model) switch
    {
        "openai" => "OpenAiModelMark",
        "claude" => "ClaudeModelMark",
        "gemini" or "orchestrator" => "GeminiModelMark",
        _ => ProviderMarkKey(fallbackProvider),
    };

    internal static Brush Theme(string key) => (Brush)Application.Current.Resources[key];
    internal static SolidColorBrush ThemeSolid(string key) => (SolidColorBrush)Application.Current.Resources[key];
    internal static Effect? PopupShadow() => Application.Current.TryFindResource("PopupElevationShadow") as Effect;
    internal static Style FindStyle(string key) => (Style)Application.Current.FindResource(key);

    /// <summary>
    /// Renders a clean, unified quota consumption indicator ("↓ 17,86 %") where both the arrow and
    /// numeric value share the same calm accent color across 5 h and weekly windows.
    /// </summary>
    internal static StackPanel BuildDropIndicator(
        double value,
        string? unitSuffix = null,
        double fontSize = 11.5,
        bool mutedTone = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var valueBrush = value <= 0
            ? Theme("TextMuted")
            : Theme(mutedTone ? "TextMuted" : "AccentPrimary");
        if (value > 0)
        {
            row.Children.Add(new TextBlock
            {
                Text = "↓",
                Foreground = valueBrush,
                FontSize = fontSize,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 2.5, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(new TextBlock
            {
                Text = Percent(value),
                Foreground = valueBrush,
                FontSize = fontSize,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        else
        {
            row.Children.Add(new TextBlock
            {
                Text = Percent(value),
                Foreground = valueBrush,
                FontSize = fontSize,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        if (!string.IsNullOrEmpty(unitSuffix))
        {
            row.Children.Add(new TextBlock
            {
                Text = " " + unitSuffix,
                Foreground = Theme("TextMuted"),
                FontSize = Math.Max(10, fontSize - 1),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        return row;
    }

    internal static string FormatDropText(double? value) => value switch
    {
        null => "—",
        > 0 => "↓ " + Percent(value),
        _ => Percent(value),
    };

    internal static Viewbox Icon(string geoKey, Brush stroke, double size = 12.5, Thickness? margin = null, double thickness = 1.55)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = (Geometry)Application.Current.FindResource(geoKey),
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 16,
            Height = 16,
        };
        return new Viewbox
        {
            Width = size,
            Height = size,
            Margin = margin ?? new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = path,
            IsHitTestVisible = false,
        };
    }

    internal static void ApplySegmentedSelection(string activeTag, params Button[] buttons)
    {
        foreach (var button in buttons)
        {
            if (button is not null)
                SetButtonSelection(button, Equals(button.Tag?.ToString(), activeTag));
        }
    }

    internal static bool RestoreRequiredChoice(System.Windows.Controls.Primitives.Selector picker, SelectionChangedEventArgs args)
    {
        if (picker.SelectedIndex >= 0 || args.RemovedItems.Count != 1 ||
            !picker.Items.Contains(args.RemovedItems[0])) return false;
        picker.SelectedItem = args.RemovedItems[0];
        return true;
    }

    internal static void SetButtonSelection(Button button, bool selected)
    {
        System.Windows.Controls.Primitives.Selector.SetIsSelected(button, selected);
        if (selected)
        {
            button.SetResourceReference(Control.BackgroundProperty, "BgSelected");
            button.SetResourceReference(Control.BorderBrushProperty, "AccentPrimary");
            button.SetResourceReference(Control.ForegroundProperty, "TextSelected");
        }
        else
        {
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.BorderBrushProperty);
            button.ClearValue(Control.ForegroundProperty);
        }
    }

    internal static Border BuildBadge(string text, string backgroundKey = "BgSelected", string foregroundKey = "TextSelected")
    {
        var label = new TextBlock { Text = text, Style = FindStyle("BadgeText") };
        label.SetResourceReference(TextBlock.ForegroundProperty, foregroundKey);
        var badge = new Border { Style = FindStyle("Badge"), Child = label };
        badge.SetResourceReference(Border.BackgroundProperty, backgroundKey);
        return badge;
    }

    internal static T? FindClickedRowItem<T>(DependencyObject? source) where T : class
    {
        var dep = source;
        while (dep is not null and not DataGridRow) dep = VisualTreeHelper.GetParent(dep);
        return dep is DataGridRow { Item: T item } ? item : null;
    }

    internal static string PoolLabel(string? pool) => pool switch
    {
        "gemini" => "Gemini",
        "claude_gpt" => "Claude/GPT",
        "codex" => "Codex",
        _ => string.IsNullOrEmpty(pool) ? "Codex" : pool,
    };

    internal static string FormatReading(BenchmarkReading reading, bool showArrow = false) => reading switch
    {
        { ObservedDrop: { } drop } => showArrow ? FormatDropText(drop) : Percent(drop),
        { Drop: { } drop, Status: "partial" } => $"{Percent(drop)} (parcial)",
        { Status: "partial" } => "Parcial",
        { Status: "shared" } => "Compartido",
        { Status: "discontinuity" or "reset" or "split" } => "Reinició",
        { Status: "outside" or "unavailable" or "" } => "—",
        { Status: "combined" } => "Combinado",
        _ => "—",
    };

    private static readonly System.Text.RegularExpressions.Regex SafeModelIdPattern =
        new(@"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,79}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static bool IsSafeModelId(string? id) =>
        id is not null && SafeModelIdPattern.IsMatch(id);

    internal static BenchmarkModelOption[] ParseModelCatalog(System.Text.Json.JsonElement root) =>
        root.Rows("models")
            .Select(m =>
            {
                var id = m.Text("id") ?? "";
                var efforts = m.Rows("efforts")
                    .Where(e => IsSafeModelId(e.Text("variant")))
                    .Select(e => new BenchmarkEffortOption(
                        e.Text("id") ?? "default",
                        e.Text("variant")!))
                    .ToArray();
                return new BenchmarkModelOption(id, m.Text("label") ?? id, m.Text("pool"), efforts);
            })
            .Where(o => IsSafeModelId(o.Id) && o.Efforts.Length > 0)
            .ToArray();

    internal static bool IsTimeoutRun(BenchmarkRun run) =>
        string.Equals(run.RunStatus, "Tiempo agotado", StringComparison.OrdinalIgnoreCase)
        || (run.Evaluation?.Method?.Contains("tiempo agotado", StringComparison.OrdinalIgnoreCase) == true);

    internal static string QualityScore(BenchmarkRun run) =>
        BenchmarkLeaderboardEngine.RunScorePct(run) is { } score
            ? score.ToString("0.##", Locale) + " / 100" : "Sin puntaje";

    internal static (string Text, Brush Color) FormatVerdict(BenchmarkRun run)
    {
        var scoreSuffix = run.Evaluation is { Completed: { } c, Total: > 0 } ? $" ({c}/{run.Evaluation.Total})" : "";
        var timedOut = IsTimeoutRun(run);
        if (run.IsOptimization && !timedOut && run.Evaluation is { Completed: int valid, Total: > 0 } evaluation)
            return ($"Calidad {QualityScore(run)} · {valid}/{evaluation.Total} válidos", Theme("TextPrimary"));
        var isVisual = IsVisualOrManualGrading(run);
        var text = run.Passed switch
        {
            true => "✓ Pasó" + scoreSuffix,
            false => (timedOut ? "⏱ Tiempo agotado" : "✗ Falló") + scoreSuffix,
            _ => isVisual ? "Revisar visual" : (run.RunStatus ?? "Sin evaluar"),
        };
        var color = run.Passed switch
        {
            true => Theme("AccentSuccess"),
            false => timedOut ? Theme("AccentAmber") : Theme("AccentDanger"),
            _ => Theme("AccentAmber"),
        };
        return (text, color);
    }

    internal static bool IsVisualOrManualGrading(BenchmarkRun run)
    {
        var method = run.Evaluation?.Method ?? "";
        return method.Contains("visual", StringComparison.OrdinalIgnoreCase)
            || method.Contains("manual", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Shared artifact open + manual grading buttons used by Leaderboard detail, Recent Runs detail, and Versus cards.
    /// </summary>
    internal static void AddArtifactGradeButtons(
        Panel target,
        BenchmarkRun run,
        Action<string, string?> onOpenArtifact,
        Action<BenchmarkRun, bool> onGrade,
        bool compact = true)
    {
        var pad = compact ? new Thickness(7, 3, 7, 3) : new Thickness(9, 4, 9, 4);
        var fs = compact ? 11.0 : 11.5;

        if (run.Evaluation?.ArtifactsDir is { } artDir && Directory.Exists(artDir))
        {
            var isWebEntry = run.Evaluation.EntryFile?.EndsWith(".html", StringComparison.OrdinalIgnoreCase) == true;
            var openBtn = new Button
            {
                Content = isWebEntry ? "Abrir resultado" : "Abrir código",
                Style = FindStyle("SubtleAccentButton"),
                Padding = pad,
                FontSize = fs,
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = isWebEntry ? "Abrir archivo visual generado" : "Abrir carpeta con el código generado por el modelo",
            };
            openBtn.Click += (_, _) => onOpenArtifact(artDir, isWebEntry ? run.Evaluation?.EntryFile : null);
            target.Children.Add(openBtn);
        }
        if (IsVisualOrManualGrading(run) || (run.Passed is null && string.IsNullOrWhiteSpace(run.RunStatus)))
        {
            var passBtn = new Button
            {
                Content = "✓ Pasó",
                Style = FindStyle("SuccessButton"),
                Padding = pad,
                FontSize = fs,
                Margin = new Thickness(0, 0, 8, 0),
            };
            passBtn.Click += (_, _) => onGrade(run, true);
            var failBtn = new Button
            {
                Content = "✗ Falló",
                Style = FindStyle("WarningButton"),
                Padding = pad,
                FontSize = fs,
                Margin = new Thickness(0, 0, 5, 0),
            };
            failBtn.Click += (_, _) => onGrade(run, false);
            target.Children.Add(passBtn);
            target.Children.Add(failBtn);
        }
    }

    /// <summary>
    /// Positions a 2-column Star-width proportional reference marker (weekly pace / break-even)
    /// cleanly across Overview, Activity KPIs, and Plan Value bars.
    /// </summary>
    internal static void SetProportionalMarker(Grid? track, double? pct, string? tooltip = null)
    {
        if (track is null) return;
        if (pct is not { } value || !double.IsFinite(value))
        {
            track.Visibility = Visibility.Collapsed;
            track.ToolTip = null;
            return;
        }
        var clamped = Math.Clamp(value, 2.0, 98.0);
        track.ColumnDefinitions[0].Width = new GridLength(clamped, GridUnitType.Star);
        track.ColumnDefinitions[1].Width = new GridLength(100.0 - clamped, GridUnitType.Star);
        track.ToolTip = tooltip;
        track.Visibility = Visibility.Visible;
    }
}

public static class SemanticCellBrush
{
    public static readonly System.Windows.Data.IValueConverter Delta = new DeltaBrushConverter();
    public static readonly System.Windows.Data.IValueConverter Verdict = new VerdictBrushConverter();

    private static Brush Lookup(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    private sealed class DeltaBrushConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            var text = (value as string)?.Trim() ?? "";
            if (text.Length == 0 || text == "—" || text == "0 pp" || text == "0 %") return Lookup("TextMuted");
            if (text.StartsWith('+')) return Lookup("AccentSuccess");
            if (text.StartsWith('-') || text.StartsWith('−')) return Lookup("AccentDanger");
            return Lookup("AccentPrimary");
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            System.Windows.Data.Binding.DoNothing;
    }

    private sealed class VerdictBrushConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            var text = (value as string)?.Trim() ?? "";
            if (text.StartsWith('✓')) return Lookup("AccentSuccess");
            if (text.StartsWith('✗')) return Lookup("AccentDanger");
            if (text.StartsWith('⏱') || text.Contains("Revisar", StringComparison.OrdinalIgnoreCase) || text.Contains("Tiempo", StringComparison.OrdinalIgnoreCase))
                return Lookup("AccentAmber");
            return Lookup("TextMuted");
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            System.Windows.Data.Binding.DoNothing;
    }
}

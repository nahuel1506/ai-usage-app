using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Shared;

/// <summary>
/// Shared WPF UI primitives, theme resource accessors, icons, segmented toggle styling,
/// and reusable visual components shared across Overview, Activity, Benchmarks, and Versus.
/// </summary>
internal static class Ui
{
    public static readonly DependencyProperty HeaderIconProperty = DependencyProperty.RegisterAttached(
        "HeaderIcon",
        typeof(Geometry),
        typeof(Ui),
        new FrameworkPropertyMetadata(null));

    public static Geometry? GetHeaderIcon(DependencyObject obj) => (Geometry?)obj.GetValue(HeaderIconProperty);
    public static void SetHeaderIcon(DependencyObject obj, Geometry? value) => obj.SetValue(HeaderIconProperty, value);

    internal static Brush Theme(string key) => (Brush)Application.Current.Resources[key];
    internal static SolidColorBrush ThemeSolid(string key) => (SolidColorBrush)Application.Current.Resources[key];
    internal static Effect? HoverGlow() => Application.Current.TryFindResource("AccentHoverGlow") as Effect;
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

    internal static Brush PctBrush(double? pct, Brush normal, Brush warn, Brush danger) => pct switch
    {
        >= 90 => danger,
        >= 70 => warn,
        _ => normal,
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

    internal static string? ResolveModelFamily(string? modelName) =>
        QuotaLab.Core.Formatting.Formatters.ResolveModelFamily(modelName);

    internal static Viewbox? ModelFamilyBadge(string? modelName, double size = 13.5, Thickness? margin = null)
    {
        var family = ResolveModelFamily(modelName);
        if (family is null) return null;
        var geoKey = family switch
        {
            "gemini" => "GeminiBrandGeo",
            "claude" => "ClaudeBrandGeo",
            "openai" => "OpenAiBrandGeo",
            _ => "AntigravityBrandGeo",
        };
        var path = new System.Windows.Shapes.Path
        {
            Data = (Geometry)Application.Current.FindResource(geoKey),
            Stretch = Stretch.Uniform,
            Width = 24,
            Height = 24,
        };
        switch (family)
        {
            case "gemini":
                path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "GeminiBrandBrush");
                break;
            case "claude":
                path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "ClaudeBrandBrush");
                break;
            case "openai":
                path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextPrimary");
                break;
            default:
                path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AntigravityBrandBrush");
                break;
        }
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

    internal static void SetButtonSelection(Button button, bool selected)
    {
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

    internal static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, ancestor)) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    internal static string PoolLabel(string? pool) => pool switch
    {
        "gemini" => "Gemini",
        "claude_gpt" => "Claude/GPT",
        "codex" => "Codex",
        _ => string.IsNullOrEmpty(pool) ? "Codex" : pool,
    };

    /// <summary>
    /// Shared window stepper ("‹ i / N ›") used by both Overview and Single-Chat window inspectors.
    /// </summary>
    internal static StackPanel BuildWindowStepper(int index, int total, Action<int> onNavigate)
    {
        var navWrap = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        var prevBtn = new Button
        {
            Content = "‹",
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 12,
            IsEnabled = index > 0,
            ToolTip = "Ventana anterior",
        };
        prevBtn.Click += (_, _) => onNavigate(index - 1);
        var nextBtn = new Button
        {
            Content = "›",
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 12,
            IsEnabled = index < total - 1,
            ToolTip = "Ventana siguiente",
        };
        nextBtn.Click += (_, _) => onNavigate(index + 1);
        navWrap.Children.Add(prevBtn);
        navWrap.Children.Add(new TextBlock
        {
            Text = $"{index + 1} / {total}",
            Foreground = Theme("TextMuted"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 7, 0),
        });
        navWrap.Children.Add(nextBtn);
        return navWrap;
    }

    /// <summary>
    /// Renders a clean timeline chart header control: when there are more windows than fit on screen,
    /// shows chronological viewport navigation ("‹ 12–35 de 35 ›") plus a concise action hint.
    /// Detailed color categories live exclusively in the selected-window breakdown below the chart.
    /// </summary>
    internal static void RenderTimelineViewportHeader(
        Panel host,
        int startIndex,
        int visibleCount,
        int totalCount,
        string actionHint,
        Action<int>? onPanViewport)
    {
        host.Children.Clear();
        var muted = Theme("TextMuted");

        if (totalCount > visibleCount && onPanViewport is not null)
        {
            var step = Math.Max(1, visibleCount / 2);
            var maxStart = Math.Max(0, totalCount - visibleCount);
            var canPrev = startIndex > 0;
            var canNext = startIndex < maxStart;

            var prevBtn = new Button
            {
                Content = "‹",
                Padding = new Thickness(7, 1, 7, 1),
                FontSize = 11.5,
                IsEnabled = canPrev,
                ToolTip = "Ver ventanas más antiguas",
                VerticalAlignment = VerticalAlignment.Center,
            };
            prevBtn.Click += (_, _) => onPanViewport(Math.Max(0, startIndex - step));

            var rangeLabel = new TextBlock
            {
                Text = $"{startIndex + 1}–{startIndex + visibleCount} de {totalCount}",
                Foreground = muted,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 0, 7, 0),
                ToolTip = "Desplazá el rango visible del historial cronológico de ventanas.",
            };

            var nextBtn = new Button
            {
                Content = "›",
                Padding = new Thickness(7, 1, 7, 1),
                FontSize = 11.5,
                IsEnabled = canNext,
                ToolTip = "Ver ventanas más recientes",
                VerticalAlignment = VerticalAlignment.Center,
            };
            nextBtn.Click += (_, _) => onPanViewport(Math.Min(maxStart, startIndex + step));

            host.Children.Add(prevBtn);
            host.Children.Add(rangeLabel);
            host.Children.Add(nextBtn);
            host.Children.Add(new TextBlock
            {
                Text = $"· {actionHint}",
                Foreground = muted,
                FontSize = 11.5,
                Margin = new Thickness(9, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            return;
        }

        host.Children.Add(new TextBlock
        {
            Text = actionHint,
            Foreground = muted,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        });
    }

    internal static string FormatReading(BenchmarkReading? reading) => reading switch
    {
        null => "—",
        { Drop: { } drop, Status: "observed" } => Percent(drop),
        { Drop: { } drop, Status: "partial" } => $"{Percent(drop)} (parcial)",
        { Status: "shared" } => "Compartido",
        { Status: "discontinuity" or "reset" } => "Reinició",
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

    internal static (string Text, Brush Color) FormatVerdict(BenchmarkRun run)
    {
        var scoreSuffix = run.Evaluation is { Completed: { } c, Total: > 0 } ? $" ({c}/{run.Evaluation.Total})" : "";
        var timedOut = IsTimeoutRun(run);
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

    /// <summary>
    /// Renders a compact preview (up to 4 items) of failed test names with overflow hint.
    /// Shared by Leaderboard Group Detail and Versus Batch Detail cards.
    /// </summary>
    internal static StackPanel? BuildFailedTestsSummary(BenchmarkEvaluation? evaluation, double leftMargin = 2, string overflowSuffix = "")
    {
        var failed = BenchmarkStore.ExtractFailedTests(evaluation);
        if (failed.Length == 0) return null;
        var danger = Theme("AccentDanger");
        var muted = Theme("TextMuted");
        var panel = new StackPanel { Margin = new Thickness(leftMargin, 6, 0, 0) };
        foreach (var t in failed.Take(4))
        {
            panel.Children.Add(new TextBlock
            {
                Text = "✗  " + BenchmarkStore.HumanizeTestName(t),
                Foreground = danger,
                FontSize = 11.2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 1.5),
                ToolTip = t,
            });
        }
        if (failed.Length > 4)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"+{failed.Length - 4} fallos más{overflowSuffix}",
                Foreground = muted,
                FontSize = 10.5,
            });
        }
        return panel;
    }

    /// <summary>
    /// Shared collapsible test breakdown list (failed in danger + passed in muted) inside a bounded scroll area
    /// so expanding 20–40 tests never overflows the screen vertically.
    /// </summary>
    internal static UIElement? BuildTestBreakdownExpander(BenchmarkEvaluation? evaluation, bool expandFailures = false)
    {
        var failed = BenchmarkStore.ExtractFailedTests(evaluation);
        var passed = evaluation?.PassedTests ?? [];
        if (failed.Length == 0 && passed.Length == 0) return null;

        var danger = Theme("AccentDanger");
        var muted = Theme("TextMuted");
        var exp = new Expander
        {
            Header = failed.Length > 0
                ? $"Tests ({passed.Length} aprobados · {failed.Length} fallidos)"
                : $"Ver {passed.Length} tests aprobados",
            Foreground = failed.Length > 0 ? danger : muted,
            FontSize = 11.2,
            IsExpanded = expandFailures && failed.Length > 0,
            Margin = new Thickness(0, 5, 0, 0),
        };
        var sp = new StackPanel { Margin = new Thickness(6, 4, 4, 2) };
        foreach (var t in failed)
            sp.Children.Add(new TextBlock { Text = "✗  " + BenchmarkStore.HumanizeTestName(t), Foreground = danger, FontSize = 11.2, Margin = new Thickness(0, 0, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = t });
        foreach (var t in passed)
            sp.Children.Add(new TextBlock { Text = "✓  " + BenchmarkStore.HumanizeTestName(t), Foreground = muted, FontSize = 10.8, Margin = new Thickness(0, 0, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = t });
        exp.Content = new ScrollViewer
        {
            MaxHeight = 148,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = sp,
        };
        return exp;
    }

    /// <summary>
    /// Hoverable full-width checkbox menu row used inside multi-select filter popups (Models, Efforts).
    /// </summary>
    internal static Border BuildPopupCheckRow(
        string key,
        bool isChecked,
        UIElement centerContent,
        UIElement? rightContent,
        Action<string, bool> onToggle)
    {
        var bgHover = Theme("BgHover");
        var row = new DockPanel { LastChildFill = true };

        var cb = new CheckBox
        {
            Tag = key,
            IsChecked = isChecked,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 0),
        };
        cb.Checked += (_, _) => onToggle(key, true);
        cb.Unchecked += (_, _) => onToggle(key, false);
        DockPanel.SetDock(cb, Dock.Left);
        row.Children.Add(cb);

        if (rightContent is not null)
        {
            DockPanel.SetDock(rightContent, Dock.Right);
            row.Children.Add(rightContent);
        }
        row.Children.Add(centerContent);

        var rowBorder = new Border
        {
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 5, 6, 5),
            Cursor = Cursors.Hand,
            Child = row,
            Tag = cb,
        };
        rowBorder.MouseEnter += (_, _) => rowBorder.Background = bgHover;
        rowBorder.MouseLeave += (_, _) => rowBorder.Background = Brushes.Transparent;
        rowBorder.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, cb)) return;
            cb.IsChecked = !(cb.IsChecked == true);
        };
        return rowBorder;
    }

    /// <summary>
    /// Updates CheckBox states in-place inside a popup menu list without rebuilding visual trees.
    /// </summary>
    internal static void SyncPopupChecks(Panel menuList, Func<string, bool> isChecked)
    {
        foreach (var border in menuList.Children.OfType<Border>())
            if (border.Tag is CheckBox { Tag: string key } cb)
                cb.IsChecked = isChecked(key);
    }
}

public static class ModelFamilyIcon
{
    public static readonly System.Windows.Data.IValueConverter Geo = new FamilyGeoConverter();
    public static readonly System.Windows.Data.IValueConverter Brush = new FamilyBrushConverter();
    public static readonly System.Windows.Data.IValueConverter Visibility = new FamilyVisibilityConverter();

    internal static DataTemplate BuildComboItemTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        panel.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var path = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
        path.SetValue(FrameworkElement.WidthProperty, 24.0);
        path.SetValue(FrameworkElement.HeightProperty, 24.0);
        path.SetValue(System.Windows.Shapes.Shape.StretchProperty, Stretch.Uniform);
        path.SetBinding(System.Windows.Shapes.Path.DataProperty, new System.Windows.Data.Binding(".") { Converter = Geo });
        path.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding(".") { Converter = Brush });

        var vb = new FrameworkElementFactory(typeof(Viewbox));
        vb.SetValue(FrameworkElement.WidthProperty, 13.0);
        vb.SetValue(FrameworkElement.HeightProperty, 13.0);
        vb.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
        vb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        vb.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(".") { Converter = Visibility });
        vb.AppendChild(path);

        var tb = new FrameworkElementFactory(typeof(TextBlock));
        tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("."));
        tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        panel.AppendChild(vb);
        panel.AppendChild(tb);
        return new DataTemplate { VisualTree = panel };
    }

    private sealed class FamilyGeoConverter : System.Windows.Data.IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            var key = Ui.ResolveModelFamily(value as string) switch
            {
                "gemini" => "GeminiBrandGeo",
                "claude" => "ClaudeBrandGeo",
                "openai" => "OpenAiBrandGeo",
                "orchestrator" => "AntigravityBrandGeo",
                _ => null,
            };
            return key is null ? null : Application.Current.TryFindResource(key);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            System.Windows.Data.Binding.DoNothing;
    }

    private sealed class FamilyBrushConverter : System.Windows.Data.IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            var key = Ui.ResolveModelFamily(value as string) switch
            {
                "gemini" => "GeminiBrandBrush",
                "claude" => "ClaudeBrandBrush",
                "openai" => "TextPrimary",
                "orchestrator" => "AntigravityBrandBrush",
                _ => "TextMuted",
            };
            return Application.Current.TryFindResource(key) ?? Brushes.Gray;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            System.Windows.Data.Binding.DoNothing;
    }

    private sealed class FamilyVisibilityConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            Ui.ResolveModelFamily(value as string) is not null ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            System.Windows.Data.Binding.DoNothing;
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

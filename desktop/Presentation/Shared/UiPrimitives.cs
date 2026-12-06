using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
    internal static Style FindStyle(string key) => (Style)Application.Current.FindResource(key);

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
    /// Unified color-swatch legend matching the vertical timeline bars AND the horizontal breakdown bar 1-to-1:
    /// Exactos medidos (Indigo) · Parciales (Amber) · Sin aislar / resto de la cuenta (Muted translucent).
    /// </summary>
    internal static void RenderTimelineLegend(Panel host, bool scopedToSubset, string actionHint)
    {
        host.Children.Clear();
        var accent = Theme("AccentPrimary");
        var amber = Theme("AccentAmber");
        var muted = Theme("TextMuted");
        var border = Theme("BorderSubtle");

        void AddSwatch(Brush fill, double opacity, string label, bool outline = false)
        {
            var item = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
            };
            item.Children.Add(new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(2),
                Background = fill,
                Opacity = opacity,
                BorderBrush = outline ? border : Brushes.Transparent,
                BorderThickness = new Thickness(outline ? 1 : 0),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0),
            });
            item.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = muted,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            });
            host.Children.Add(item);
        }

        AddSwatch(accent, 1.0, "Exactos medidos");
        AddSwatch(amber, 1.0, "Parciales");
        AddSwatch(muted, 0.30, scopedToSubset ? "Resto de la cuenta" : "Sin aislar / otros", outline: true);

        host.Children.Add(new TextBlock
        {
            Text = $"· {actionHint}",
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
    /// Shared collapsible test breakdown list (failed in danger + passed in muted).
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
        var sp = new StackPanel { Margin = new Thickness(8, 4, 0, 0) };
        foreach (var t in failed)
            sp.Children.Add(new TextBlock { Text = "✗  " + BenchmarkStore.HumanizeTestName(t), Foreground = danger, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 2), ToolTip = t });
        foreach (var t in passed)
            sp.Children.Add(new TextBlock { Text = "✓  " + BenchmarkStore.HumanizeTestName(t), Foreground = muted, FontSize = 11, Margin = new Thickness(0, 0, 0, 2), ToolTip = t });
        exp.Content = sp;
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

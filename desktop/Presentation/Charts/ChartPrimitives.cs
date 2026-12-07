using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using QuotaLab.Core.Formatting;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Charts;

internal static partial class ChartRenderer
{
    private static readonly string[] SeriesColorKeys =
        ["AccentPrimary", "AccentSecondary", "AccentBlue", "AccentPurple", "AccentRose", "AccentAmber"];

    internal static string SeriesColorKey(int index) => SeriesColorKeys[index % SeriesColorKeys.Length];
    internal static SolidColorBrush SeriesBrush(int index) => Ui.ThemeSolid(SeriesColorKey(index));

    private static readonly DoubleCollection DashedStroke = FreezeDash(3, 3);
    private static readonly DoubleCollection ParetoDash = FreezeDash(5, 4);
    private static readonly DoubleCollection SkillTrajectoryDash = FreezeDash(5, 3);
    private static readonly Dictionary<(Color Color, byte Alpha), SolidColorBrush> AlphaBrushCache = new();
    private static readonly Dictionary<(Color Color, byte Top, byte Bottom), LinearGradientBrush> GradientCache = new();

    private static DoubleCollection FreezeDash(double a, double b)
    {
        var dash = new DoubleCollection { a, b };
        dash.Freeze();
        return dash;
    }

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

    private static LinearGradientBrush MakeAreaGradient(Color baseColor, byte topAlpha = 66, byte bottomAlpha = 4)
    {
        var key = (baseColor, topAlpha, bottomAlpha);
        if (GradientCache.TryGetValue(key, out var cached)) return cached;
        if (GradientCache.Count > 128) GradientCache.Clear();
        var top = Color.FromArgb(topAlpha, baseColor.R, baseColor.G, baseColor.B);
        var bottom = Color.FromArgb(bottomAlpha, baseColor.R, baseColor.G, baseColor.B);
        var brush = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        GradientCache[key] = brush;
        return brush;
    }

    private static LinearGradientBrush MakeBarGradient(Color baseColor) =>
        MakeAreaGradient(baseColor, topAlpha: 255, bottomAlpha: 165);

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

    private readonly record struct HorizontalBarRow(
        string Label,
        double Ratio,
        string ValueText,
        string Tooltip,
        Brush Color);

    private static void DrawHorizontalComparisonBars(
        Canvas canvas,
        IReadOnlyList<HorizontalBarRow> rows,
        double labelW,
        double valueW,
        double maxRowH,
        double labelFontSize,
        FontWeight labelWeight,
        double topPad,
        double bottomPad)
    {
        var width = canvas.ActualWidth;
        var height = double.IsNaN(canvas.Height) ? canvas.ActualHeight : canvas.Height;
        if (rows.Count == 0 || width < 140 || height <= topPad + bottomPad) return;

        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");
        var trackBg = Ui.Theme("TrackBg");
        var hoverBg = Ui.Theme("BgHover");

        labelW = Math.Min(labelW, width * 0.34);
        valueW = Math.Min(valueW, width * 0.42);
        var barAreaW = width - labelW - valueW - 14;
        var rowH = Math.Min(maxRowH, (height - topPad - bottomPad) / rows.Count);
        var barH = Math.Clamp(rowH * 0.54, 10, 18);

        var rowElements = new List<(Border Hit, UIElement? Bar, TextBlock Val, string Tip, double CenterY)>(rows.Count);
        var popover = CreateFloatingPopover(out var popoverBody);

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var y = topPad + i * rowH;

            var hit = new Border
            {
                Width = width,
                Height = Math.Max(16, rowH - 2),
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
            };
            Canvas.SetLeft(hit, 0);
            Canvas.SetTop(hit, y + 1);
            canvas.Children.Add(hit);

            var lbl = new TextBlock
            {
                Text = r.Label, Width = labelW - 8, FontSize = labelFontSize, FontWeight = labelWeight,
                Foreground = primary, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
            };
            Canvas.SetLeft(lbl, 4);
            Canvas.SetTop(lbl, y + (rowH - 16) / 2);
            canvas.Children.Add(lbl);

            var track = new Border { Width = barAreaW, Height = barH, Background = trackBg, CornerRadius = new CornerRadius(4), IsHitTestVisible = false };
            Canvas.SetLeft(track, labelW);
            Canvas.SetTop(track, y + (rowH - barH) / 2);
            canvas.Children.Add(track);

            Border? bar = null;
            if (r.Ratio > 0)
            {
                var barFill = r.Color is SolidColorBrush sb ? MakeBarGradient(sb.Color) : r.Color;
                bar = new Border { Width = Math.Max(4, barAreaW * Math.Clamp(r.Ratio, 0.02, 1.0)), Height = barH, Background = barFill, CornerRadius = new CornerRadius(4), IsHitTestVisible = false };
                Canvas.SetLeft(bar, labelW);
                Canvas.SetTop(bar, y + (rowH - barH) / 2);
                canvas.Children.Add(bar);
            }

            var valLbl = new TextBlock
            {
                Text = r.ValueText, Width = valueW - 4, FontSize = 11.2, FontWeight = FontWeights.SemiBold,
                Foreground = muted, TextAlignment = TextAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
            };
            Canvas.SetLeft(valLbl, labelW + barAreaW + 8);
            Canvas.SetTop(valLbl, y + (rowH - 16) / 2);
            canvas.Children.Add(valLbl);

            rowElements.Add((hit, bar, valLbl, r.Tooltip, y + rowH / 2));
        }

        canvas.Children.Add(popover);

        // Calm local hover + instant themed popover (consistent with Timeline & Evolution charts)
        for (var idx = 0; idx < rowElements.Count; idx++)
        {
            var item = rowElements[idx];
            item.Hit.MouseEnter += (_, _) =>
            {
                item.Hit.Background = hoverBg;
                item.Val.Foreground = primary;
                if (!string.IsNullOrWhiteSpace(item.Tip))
                {
                    popoverBody.Children.Clear();
                    var lines = item.Tip.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    for (var li = 0; li < lines.Length; li++)
                    {
                        popoverBody.Children.Add(new TextBlock
                        {
                            Text = lines[li],
                            FontSize = li == 0 ? 11.5 : 11.0,
                            FontWeight = li == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                            Foreground = li == 0 ? primary : muted,
                            Margin = li == 0 ? new Thickness(0, 0, 0, 2) : new Thickness(0, 1, 0, 0),
                        });
                    }
                    popover.Visibility = Visibility.Visible;
                    PositionPopover(popover, labelW + barAreaW * 0.5, item.CenterY, width, height);
                }
            };
            item.Hit.MouseLeave += (_, _) =>
            {
                item.Hit.Background = Brushes.Transparent;
                item.Val.Foreground = muted;
                popover.Visibility = Visibility.Collapsed;
            };
        }
    }

    private sealed record TimelineBarSpec(
        string Key,
        string? Pool,
        DateTimeOffset? StartsAt,
        bool Active,
        bool Selected,
        double? PrimaryPct,
        double? AccountPct,
        double ExactPp,
        double PartialPp,
        string Tooltip,
        string AutomationName,
        Action OnClick);

    /// <summary>
    /// Unified chronological quota timeline bar chart using a single clean accent color on the bars
    /// (unselected bars in muted accent, selected bar highlighted in vivid accent).
    /// Detailed multi-color attribution (exact, partial, benchmarks, other) lives strictly in the
    /// breakdown panel below the selected bar so the timeline stays scannable at a glance.
    /// </summary>
    private static void DrawQuotaTimelineChart(
        Canvas canvas,
        IReadOnlyList<TimelineBarSpec> bars,
        bool weekly,
        bool scopedToSubset)
    {
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (bars.Count == 0 || width < 140 || height < 80) return;

        var gridBrush = Ui.Theme("ChartGrid");
        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");
        var accent = Ui.Theme("AccentPrimary");
        var accentColor = Ui.ThemeSolid("AccentPrimary").Color;
        var mutedBarFill = FrozenAlphaBrush(accentColor, ThemeManager.IsDark ? (byte)112 : (byte)96);
        var mutedBarBorder = FrozenAlphaBrush(accentColor, ThemeManager.IsDark ? (byte)180 : (byte)155);
        var hoverBarFill = FrozenAlphaBrush(accentColor, ThemeManager.IsDark ? (byte)165 : (byte)140);
        var selectedBarFill = MakeBarGradient(accentColor);
        var subsetTrackFill = FrozenAlphaBrush(Ui.ThemeSolid("TextMuted").Color, ThemeManager.IsDark ? (byte)36 : (byte)28);
        var subsetTrackBorder = FrozenAlphaBrush(Ui.ThemeSolid("TextMuted").Color, ThemeManager.IsDark ? (byte)95 : (byte)85);
        var hoverColWash = FrozenAlphaBrush(accentColor, ThemeManager.IsDark ? (byte)22 : (byte)15);
        var track = Ui.Theme("TrackBg");

        const double left = 44, right = 12, top = 34, bottom = 42;
        var plotW = width - left - right;
        var plotH = height - top - bottom;
        var slot = plotW / bars.Count;
        var baseline = top + plotH;

        foreach (var pct in new[] { 0, 25, 50, 75, 100 })
        {
            var y = baseline - plotH * pct / 100.0;
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = left + plotW, Y1 = y, Y2 = y, Stroke = gridBrush, StrokeThickness = 1,
                StrokeDashArray = pct is 0 or 100 ? null : DashedStroke, IsHitTestVisible = false,
            });
            if (pct is 0 or 50 or 100)
            {
                var yLabel = new TextBlock { Text = $"{pct} %", FontSize = 11, Foreground = muted, Width = left - 8, TextAlignment = TextAlignment.Right };
                Canvas.SetTop(yLabel, y - 8);
                canvas.Children.Add(yLabel);
            }
        }

        var popover = CreateFloatingPopover(out var popoverBody);

        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var x = left + slot * i;
            var barWidth = Math.Round(Math.Clamp(slot * 0.48, 16, 44));
            var barLeft = Math.Round(x + (slot - barWidth) / 2);

            var hit = new Border
            {
                Width = Math.Max(14, slot - 4), Height = height - 4,
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(7), Cursor = System.Windows.Input.Cursors.Hand,
            };
            System.Windows.Automation.AutomationProperties.SetName(hit, bar.AutomationName);
            hit.MouseLeftButtonUp += (_, _) => bar.OnClick();
            Canvas.SetLeft(hit, x + 2);
            Canvas.SetTop(hit, 2);
            canvas.Children.Add(hit);

            var primaryPct = bar.PrimaryPct is { } p ? Math.Clamp(p, 0, 100) : (double?)null;
            var accountPct = bar.AccountPct is { } a ? Math.Clamp(a, 0, 100) : (double?)null;
            var ceilingPct = scopedToSubset
                ? Math.Clamp(Math.Max(accountPct ?? 0, primaryPct ?? 0), 0, 100)
                : Math.Clamp(primaryPct ?? accountPct ?? 0, 0, 100);

            double ceilingTopY = baseline - 3;
            double measuredTopY = baseline;
            Border? mainBarVisual = null;
            Brush defaultBarBg = bar.Selected ? selectedBarFill : mutedBarFill;
            Brush defaultBarBorder = bar.Selected ? accent : mutedBarBorder;

            if (!scopedToSubset)
            {
                if (ceilingPct > 0)
                {
                    var barH = Math.Max(5, plotH * ceilingPct / 100.0);
                    ceilingTopY = baseline - barH;
                    measuredTopY = ceilingTopY;
                    mainBarVisual = new Border
                    {
                        Width = barWidth, Height = barH,
                        Background = defaultBarBg,
                        BorderBrush = defaultBarBorder,
                        BorderThickness = bar.Selected ? new Thickness(2, 2, 2, 0) : new Thickness(1, 1.3, 1, 0),
                        CornerRadius = new CornerRadius(5, 5, 1, 1),
                        Effect = bar.Selected ? Ui.HoverGlow() : null,
                        SnapsToDevicePixels = true,
                        UseLayoutRounding = true,
                        IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(mainBarVisual, barLeft);
                    Canvas.SetTop(mainBarVisual, ceilingTopY);
                    canvas.Children.Add(mainBarVisual);
                }
                else
                {
                    var emptyBar = new Border
                    {
                        Width = barWidth, Height = bar.Selected ? 4 : 3, Background = bar.Selected ? accent : track,
                        CornerRadius = new CornerRadius(2), IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(emptyBar, barLeft);
                    Canvas.SetTop(emptyBar, baseline - (bar.Selected ? 4 : 3));
                    canvas.Children.Add(emptyBar);
                }
            }
            else
            {
                // Scoped to single chat or project: subtle neutral account ceiling + single-color accent inner bar
                defaultBarBg = subsetTrackFill;
                defaultBarBorder = bar.Selected ? accent : subsetTrackBorder;
                if (ceilingPct > 0)
                {
                    var bgH = Math.Max(5, plotH * ceilingPct / 100.0);
                    ceilingTopY = baseline - bgH;
                    mainBarVisual = new Border
                    {
                        Width = barWidth, Height = bgH,
                        Background = subsetTrackFill,
                        BorderBrush = defaultBarBorder,
                        BorderThickness = bar.Selected ? new Thickness(2, 2, 2, 0) : new Thickness(1, 1.2, 1, 0),
                        CornerRadius = new CornerRadius(5, 5, 1, 1),
                        SnapsToDevicePixels = true,
                        UseLayoutRounding = true,
                        IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(mainBarVisual, barLeft);
                    Canvas.SetTop(mainBarVisual, ceilingTopY);
                    canvas.Children.Add(mainBarVisual);
                }
                else
                {
                    var emptyBar = new Border
                    {
                        Width = barWidth, Height = bar.Selected ? 4 : 3, Background = bar.Selected ? accent : track,
                        CornerRadius = new CornerRadius(2), IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(emptyBar, barLeft);
                    Canvas.SetTop(emptyBar, baseline - (bar.Selected ? 4 : 3));
                    canvas.Children.Add(emptyBar);
                }

                if (primaryPct is > 0)
                {
                    var borderInset = bar.Selected ? 2.0 : 1.0;
                    var bgH = ceilingPct > 0 ? Math.Max(5, plotH * ceilingPct / 100.0) : plotH;
                    var innerH = Math.Min(Math.Max(2, bgH - borderInset), Math.Max(4, plotH * primaryPct.Value / 100.0));
                    var innerW = Math.Max(4, barWidth - borderInset * 2);
                    var innerRect = new Border
                    {
                        Width = innerW, Height = innerH,
                        Background = bar.Selected ? selectedBarFill : mutedBarFill,
                        CornerRadius = new CornerRadius(3, 3, 0, 0),
                        SnapsToDevicePixels = true,
                        UseLayoutRounding = true,
                        IsHitTestVisible = false,
                    };
                    measuredTopY = baseline - innerH;
                    Canvas.SetLeft(innerRect, barLeft + borderInset);
                    Canvas.SetTop(innerRect, measuredTopY);
                    canvas.Children.Add(innerRect);
                }
            }

            // Calm local hover + instant ReUI popover (never dims sibling bars!)
            var cxAnchor = x + slot / 2;
            var cyAnchor = Math.Min(ceilingTopY, measuredTopY);
            var tipText = bar.Tooltip;
            var isSel = bar.Selected;
            var visualRef = mainBarVisual;
            var baseBg = defaultBarBg;
            var baseBorder = defaultBarBorder;
            var isScoped = scopedToSubset;
            hit.MouseEnter += (_, _) =>
            {
                hit.Background = hoverColWash;
                if (visualRef is not null && !isSel)
                {
                    if (!isScoped) visualRef.Background = hoverBarFill;
                    visualRef.BorderBrush = accent;
                    visualRef.Effect = Ui.HoverGlow();
                }
                popoverBody.Children.Clear();
                var tipLines = tipText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                for (var li = 0; li < tipLines.Length; li++)
                {
                    popoverBody.Children.Add(new TextBlock
                    {
                        Text = tipLines[li],
                        FontSize = li == 0 ? 11.5 : 11.0,
                        FontWeight = li == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = li == 0 ? primary : muted,
                        Margin = li == 0 ? new Thickness(0, 0, 0, 2) : new Thickness(0, 1, 0, 0),
                    });
                }
                popover.Visibility = Visibility.Visible;
                PositionPopover(popover, cxAnchor, cyAnchor, width, height);
            };
            hit.MouseLeave += (_, _) =>
            {
                hit.Background = Brushes.Transparent;
                if (visualRef is not null && !isSel)
                {
                    visualRef.Background = baseBg;
                    visualRef.BorderBrush = baseBorder;
                    visualRef.Effect = null;
                }
                popover.Visibility = Visibility.Collapsed;
            };

            void AddLabel(string text, double y, Brush brush, bool bold, double fontSize = 11, double opacity = 1.0)
            {
                var tb = new TextBlock
                {
                    Text = text, Width = slot, FontSize = fontSize, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = brush, TextAlignment = TextAlignment.Center, IsHitTestVisible = false,
                    FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Opacity = opacity,
                };
                Canvas.SetLeft(tb, x);
                Canvas.SetTop(tb, y);
                canvas.Children.Add(tb);
            }

            if (bar.Active)
            {
                var poolLabel = Ui.PoolLabel(bar.Pool);
                var badgeText = slot >= 142 && bar.Pool is not null and not "codex" ? $"ACTUAL · {poolLabel}" : "ACTUAL";
                var pill = Ui.BuildBadge(badgeText);
                pill.HorizontalAlignment = HorizontalAlignment.Center;
                pill.IsHitTestVisible = false;
                var pillSlot = new Grid { Width = slot, IsHitTestVisible = false };
                pillSlot.Children.Add(pill);
                Canvas.SetLeft(pillSlot, x);
                Canvas.SetTop(pillSlot, 4);
                canvas.Children.Add(pillSlot);
            }

            var minLabelY = bar.Active ? 22.0 : 12.0;
            var showValue = slot >= 42 || bar.Selected || bar.Active || i % 2 == 0;
            if (showValue)
            {
                if (!scopedToSubset)
                {
                    if (primaryPct.HasValue)
                    {
                        var valBrush = bar.Selected || bar.Active ? primary : muted;
                        AddLabel(Formatters.Percent(primaryPct), Math.Max(minLabelY, ceilingTopY - 16), valBrush, bar.Active || bar.Selected);
                    }
                    else
                    {
                        AddLabel("Sin dato", Math.Max(minLabelY, ceilingTopY - 16), muted, false, 10);
                    }
                }
                else
                {
                    double? subsetLabelY = null;
                    if (primaryPct is > 0)
                    {
                        var ySub = Math.Clamp(measuredTopY - 16, minLabelY, baseline - 17);
                        subsetLabelY = ySub;
                        AddLabel(Formatters.Percent(primaryPct), ySub, accent, true, 11);
                    }
                    else if (ceilingPct <= 0)
                    {
                        AddLabel("—", baseline - 17, muted, false, 10.5);
                    }

                    if (accountPct is > 0)
                    {
                        var yAcc = Math.Max(minLabelY, ceilingTopY - 15);
                        var collidesWithSubset = subsetLabelY.HasValue && Math.Abs(yAcc - subsetLabelY.Value) < 15;
                        if (!collidesWithSubset)
                            AddLabel(Formatters.Percent(accountPct), yAcc, muted, false, 9.8, opacity: 0.72);
                    }
                }
            }

            if (bar.StartsAt is { } startStamp)
            {
                var local = startStamp.ToLocalTime();
                var axisLabel = bar.Active
                    ? $"Actual\n{local.ToString("HH:mm", Formatters.Locale)}"
                    : weekly ? local.ToString("dd/MM", Formatters.Locale) : $"{local.ToString("dd/MM", Formatters.Locale)}\n{local.ToString("HH:mm", Formatters.Locale)}";
                if (bar.Selected)
                {
                    var pillText = new TextBlock
                    {
                        Text = axisLabel, FontSize = 10.8, FontWeight = FontWeights.Bold,
                        Foreground = accent, TextAlignment = TextAlignment.Center, LineHeight = 12.5,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        IsHitTestVisible = false,
                    };
                    var tickPill = new Border
                    {
                        Background = Ui.Theme("BgSurfaceTint"),
                        BorderBrush = Ui.Theme("BorderTint"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(5, 2, 5, 2),
                        Child = pillText,
                        IsHitTestVisible = false,
                    };
                    tickPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    var pw = Math.Min(slot + 6, tickPill.DesiredSize.Width);
                    tickPill.Width = pw;
                    Canvas.SetLeft(tickPill, x + (slot - pw) / 2);
                    Canvas.SetTop(tickPill, baseline + 3);
                    canvas.Children.Add(tickPill);
                }
                else
                {
                    AddLabel(axisLabel, baseline + 5, bar.Active ? primary : muted, bar.Active);
                }
            }
        }

        canvas.Children.Add(popover);
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AIUsage.Core.Formatting;
using AIUsage.Presentation.Shared;

namespace AIUsage.Presentation.Charts;

internal static partial class ChartRenderer
{
    internal static readonly SolidColorBrush[] Palette =
    [
        ThemeManager.FrozenBrush("#6366F1"),
        ThemeManager.FrozenBrush("#14B8A6"),
        ThemeManager.FrozenBrush("#F59E0B"),
        ThemeManager.FrozenBrush("#A855F7"),
        ThemeManager.FrozenBrush("#EC4899"),
        ThemeManager.FrozenBrush("#3B82F6"),
    ];

    private static readonly SolidColorBrush WarnBrush = ThemeManager.FrozenBrush("#F59E0B");
    private static readonly SolidColorBrush DangerBrush = ThemeManager.FrozenBrush("#EF4444");
    private static readonly DoubleCollection DashedStroke = FreezeDash(3, 3);
    private static readonly DoubleCollection ParetoDash = FreezeDash(5, 4);
    private static readonly DoubleCollection SkillTrajectoryDash = FreezeDash(5, 3);
    private static readonly RotateTransform Rotate45 = CreateFrozenRotate(45);

    private static DoubleCollection FreezeDash(double a, double b)
    {
        var dash = new DoubleCollection { a, b };
        dash.Freeze();
        return dash;
    }

    private static RotateTransform CreateFrozenRotate(double angle)
    {
        var t = new RotateTransform(angle);
        t.Freeze();
        return t;
    }

    private static SolidColorBrush FrozenAlphaBrush(Color c, byte alpha)
    {
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush MakeAreaGradient(Color baseColor)
    {
        var top = Color.FromArgb(62, baseColor.R, baseColor.G, baseColor.B);
        var bottom = Color.FromArgb(4, baseColor.R, baseColor.G, baseColor.B);
        var brush = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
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
        var height = canvas.ActualHeight;
        if (rows.Count == 0 || width < 140 || height < 60) return;

        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");
        var trackBg = Ui.Theme("TrackBg");

        var barAreaW = Math.Max(60, width - labelW - valueW - 14);
        var rowH = Math.Min(maxRowH, (height - topPad - bottomPad) / rows.Count);
        var barH = Math.Clamp(rowH * 0.54, 10, 18);

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var y = topPad + i * rowH;

            var lbl = new TextBlock
            {
                Text = r.Label, Width = labelW - 8, FontSize = labelFontSize, FontWeight = labelWeight,
                Foreground = primary, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = r.Tooltip,
            };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, y + (rowH - 16) / 2);
            canvas.Children.Add(lbl);

            var track = new Border { Width = barAreaW, Height = barH, Background = trackBg, CornerRadius = new CornerRadius(4), ToolTip = r.Tooltip };
            Canvas.SetLeft(track, labelW);
            Canvas.SetTop(track, y + (rowH - barH) / 2);
            canvas.Children.Add(track);

            if (r.Ratio > 0)
            {
                var bar = new Border { Width = Math.Max(4, barAreaW * Math.Clamp(r.Ratio, 0.02, 1.0)), Height = barH, Background = r.Color, CornerRadius = new CornerRadius(4), ToolTip = r.Tooltip };
                Canvas.SetLeft(bar, labelW);
                Canvas.SetTop(bar, y + (rowH - barH) / 2);
                canvas.Children.Add(bar);
            }

            var valLbl = new TextBlock
            {
                Text = r.ValueText, Width = valueW, FontSize = 11.2, FontWeight = FontWeights.SemiBold,
                Foreground = muted, TextAlignment = TextAlignment.Right,
            };
            Canvas.SetLeft(valLbl, labelW + barAreaW + 8);
            Canvas.SetTop(valLbl, y + (rowH - 16) / 2);
            canvas.Children.Add(valLbl);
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
    /// Unified chronological quota timeline bar chart used by Overview (global &amp; project) and Single Chat.
    /// Stacked bar colors match HierarchyRenderer.QuotaBreakdown 1-to-1:
    /// Exactos medidos (AccentPrimary) · Parciales (AccentAmber) · Resto / sin aislar (translucent TextMuted).
    /// Percentage labels always sit directly above the exact segment they represent.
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

        var gridBrush = Ui.Theme("GridLine");
        var muted = Ui.Theme("TextMuted");
        var mutedColor = Ui.ThemeSolid("TextMuted").Color;
        var ghostFill = FrozenAlphaBrush(mutedColor, 58);
        var ghostTopLine = FrozenAlphaBrush(mutedColor, 130);
        var primary = Ui.Theme("TextPrimary");
        var accent = Ui.Theme("AccentPrimary");
        var tint = Ui.Theme("BgSurfaceTint");
        var borderTint = Ui.Theme("BorderTint");
        var warn = Ui.Theme("AccentAmber");
        var danger = Ui.Theme("AccentDanger");
        var track = Ui.Theme("TrackBg");

        const double left = 44, right = 12, top = 36, bottom = 38;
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

        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var x = left + slot * i;
            var barWidth = Math.Clamp(slot * 0.50, 16, 48);
            var barLeft = x + (slot - barWidth) / 2;

            var hit = new Border
            {
                Width = Math.Max(14, slot - 4), Height = height - 2,
                Background = bar.Selected ? tint : Brushes.Transparent,
                BorderBrush = bar.Selected ? accent : (bar.Active ? borderTint : Brushes.Transparent),
                BorderThickness = new Thickness(bar.Selected ? 1.8 : (bar.Active ? 1 : 0)),
                CornerRadius = new CornerRadius(7), Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = bar.Tooltip,
            };
            System.Windows.Automation.AutomationProperties.SetName(hit, bar.AutomationName);
            hit.MouseLeftButtonUp += (_, _) => bar.OnClick();
            Canvas.SetLeft(hit, x + 2);
            Canvas.SetTop(hit, 1);
            canvas.Children.Add(hit);

            // Compute exact stacked heights from bottom: Exact (indigo) -> Partial (amber) -> Ghost remainder (muted)
            var exactPp = Math.Clamp(bar.ExactPp, 0, 100);
            var partialPp = Math.Clamp(bar.PartialPp, 0, Math.Max(0, 100 - exactPp));
            var measuredSum = exactPp + partialPp;
            var primaryPct = bar.PrimaryPct is { } p ? Math.Clamp(p, 0, 100) : (double?)null;
            if (scopedToSubset && primaryPct is > 0 && measuredSum <= 0.001)
            {
                // Fallback if a legacy payload only reported total drop without exact/partial split
                exactPp = primaryPct.Value;
                measuredSum = exactPp;
            }
            var ceilingPct = Math.Clamp(Math.Max(bar.AccountPct ?? 0, Math.Max(primaryPct ?? 0, measuredSum)), 0, 100);

            double ceilingTopY = baseline - 3;
            if (ceilingPct > 0)
            {
                var bgH = Math.Max(5, plotH * ceilingPct / 100.0);
                ceilingTopY = baseline - bgH;
                var ghostBar = new Border
                {
                    Width = barWidth, Height = bgH,
                    Background = ghostFill,
                    BorderBrush = ghostTopLine,
                    BorderThickness = new Thickness(0, 1.2, 0, 0),
                    CornerRadius = new CornerRadius(4, 4, 1, 1),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(ghostBar, barLeft);
                Canvas.SetTop(ghostBar, ceilingTopY);
                canvas.Children.Add(ghostBar);
            }
            else
            {
                var emptyBar = new Border
                {
                    Width = barWidth, Height = 3, Background = track,
                    CornerRadius = new CornerRadius(2), IsHitTestVisible = false,
                };
                Canvas.SetLeft(emptyBar, barLeft);
                Canvas.SetTop(emptyBar, baseline - 3);
                canvas.Children.Add(emptyBar);
            }

            // Draw measured segments (Exactos = Indigo, Parciales = Amber) directly inside the column
            double measuredTopY = baseline;
            if (measuredSum > 0)
            {
                var totalMeasuredH = Math.Max(4, plotH * Math.Min(100, measuredSum) / 100.0);
                var exactH = exactPp > 0 ? Math.Max(partialPp > 0 ? 2 : 4, totalMeasuredH * (exactPp / measuredSum)) : 0;
                var partialH = partialPp > 0 ? Math.Max(2, totalMeasuredH - exactH) : 0;

                if (exactH > 0)
                {
                    var isTopSeg = partialH <= 0;
                    var exactRect = new Border
                    {
                        Width = barWidth, Height = exactH, Background = accent,
                        CornerRadius = isTopSeg ? new CornerRadius(4, 4, 1, 1) : new CornerRadius(0, 0, 1, 1),
                        IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(exactRect, barLeft);
                    Canvas.SetTop(exactRect, baseline - exactH);
                    canvas.Children.Add(exactRect);
                }
                if (partialH > 0)
                {
                    var partialRect = new Border
                    {
                        Width = barWidth, Height = partialH, Background = warn,
                        CornerRadius = new CornerRadius(4, 4, exactH > 0 ? 0 : 1, exactH > 0 ? 0 : 1),
                        IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(partialRect, barLeft);
                    Canvas.SetTop(partialRect, baseline - exactH - partialH);
                    canvas.Children.Add(partialRect);
                }
                measuredTopY = baseline - (exactH + partialH);
            }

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
                var pill = new Border
                {
                    Background = accent, CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1.5, 6, 1.5), IsHitTestVisible = false,
                    Child = new TextBlock { Text = badgeText, Foreground = Brushes.White, FontSize = 9.5, FontWeight = FontWeights.SemiBold },
                };
                pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(pill, x + Math.Max(2, (slot - pill.DesiredSize.Width) / 2));
                Canvas.SetTop(pill, 4);
                canvas.Children.Add(pill);
            }

            var minLabelY = bar.Active ? 22.0 : 14.0;
            var showValue = slot >= 42 || bar.Selected || bar.Active || i % 2 == 0;
            if (showValue)
            {
                if (!scopedToSubset)
                {
                    // Global account mode: single crisp label right at the top of the bar (matches account %)
                    if (primaryPct.HasValue)
                    {
                        var valBrush = Ui.PctBrush(primaryPct, primary, warn, danger);
                        AddLabel(Formatters.Percent(primaryPct), Math.Max(minLabelY, ceilingTopY - 16), valBrush, bar.Active || bar.Selected || primaryPct >= 70);
                    }
                    else
                    {
                        AddLabel("Sin dato", Math.Max(minLabelY, ceilingTopY - 16), muted, false, 10);
                    }
                }
                else
                {
                    // Scoped mode (Single Chat / Single Project):
                    // Bold subset % sits directly above the colored stack (NEVER floating up at 100%!),
                    // while a subtle faint account % sits at the top of the ghost column when there's room.
                    double? subsetLabelY = null;
                    if (primaryPct is > 0)
                    {
                        var ySub = Math.Clamp(measuredTopY - 16, minLabelY, baseline - 17);
                        subsetLabelY = ySub;
                        var valBrush = partialPp > 0 && exactPp <= 0.001
                            ? warn
                            : Ui.PctBrush(primaryPct, accent, warn, danger);
                        AddLabel(Formatters.Percent(primaryPct), ySub, valBrush, true, 11);
                    }
                    else if (ceilingPct <= 0)
                    {
                        AddLabel("—", baseline - 17, muted, false, 10.5);
                    }

                    if (bar.AccountPct is > 0)
                    {
                        var yAcc = Math.Max(minLabelY, ceilingTopY - 15);
                        var collidesWithSubset = subsetLabelY.HasValue && Math.Abs(yAcc - subsetLabelY.Value) < 15;
                        if (!collidesWithSubset)
                            AddLabel(Formatters.Percent(bar.AccountPct), yAcc, muted, false, 9.8, opacity: 0.72);
                    }
                }
            }

            if (bar.StartsAt is { } startStamp)
            {
                var local = startStamp.ToLocalTime();
                var axisLabel = bar.Active
                    ? $"Actual\n{local:HH:mm}"
                    : weekly ? $"{local:dd/MM}" : $"{local:dd/MM}\n{local:HH:mm}";
                AddLabel(axisLabel, baseline + 5, bar.Active || bar.Selected ? primary : muted, bar.Active || bar.Selected);
            }
        }
    }
}

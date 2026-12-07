using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Charts;

internal static partial class ChartRenderer
{
    private sealed record EvolutionSeriesDef(
        string Label,
        string IconKey,
        SolidColorBrush Color,
        bool Dashed,
        bool WithAreaFill,
        (DateTimeOffset At, double Value, DateTimeOffset? Reset, string? AccountScope)[] Points);

    /// <summary>
    /// Single-provider Quota Evolution Chart: displays ALL windows &amp; pools of the selected provider
    /// (e.g. for Antigravity, both Gemini and Claude/GPT across 5 h &amp; Weekly) using unified brand-icon
    /// legend pills and right-edge icon badges with interactive hover-to-highlight curve focus.
    /// </summary>
    internal static void DrawQuotaChart(Canvas canvas, TextBlock emptyLabel, Panel legendHost, ProviderState state)
    {
        var defs = new List<EvolutionSeriesDef>();

        void TryAdd(string label, string iconKey, string colorKey, int minutes, string? pool, bool dashed, bool fill)
        {
            var pts = state.Samples
                .Select(s =>
                {
                    var rawReset = s.Window(minutes, pool).Date("resetsAt");
                    var cleanReset = rawReset is { Year: >= 2000 } ? rawReset : null;
                    return (s.At, Val: s.Left(minutes, pool), Reset: cleanReset, s.AccountScope);
                })
                .Where(p => p.Val.HasValue)
                .OrderBy(p => p.At)
                .Select(p => (p.At, p.Val!.Value, p.Reset, p.AccountScope))
                .ToArray();
            if (pts.Length > 0)
                defs.Add(new EvolutionSeriesDef(label, iconKey, Ui.ThemeSolid(colorKey), dashed, fill, pts));
        }

        if (state.Kind == ProviderKind.Codex)
        {
            var q = state.QuotaFor(null);
            if (q.HasFiveHours) TryAdd("Codex · 5 h", "OpenAiBrandGeo", "AccentPrimary", 300, null, dashed: false, fill: true);
            if (q.HasWeekly) TryAdd("Codex · Semanal", "OpenAiBrandGeo", "AccentSecondary", 10080, null, dashed: q.HasFiveHours, fill: !q.HasFiveHours);
        }
        else if (state.Kind == ProviderKind.Antigravity)
        {
            var qGem = state.QuotaFor("gemini");
            var qAlt = state.QuotaFor("claude_gpt");
            if (qGem.HasFiveHours) TryAdd("Gemini · 5 h", "AntigravityBrandGeo", "AccentPrimary", 300, "gemini", dashed: false, fill: !qAlt.Any);
            if (qGem.HasWeekly) TryAdd("Gemini · Sem.", "AntigravityBrandGeo", "AccentSecondary", 10080, "gemini", dashed: true, fill: false);
            if (qAlt.HasFiveHours) TryAdd("Claude/GPT · 5 h", "AntigravityBrandGeo", "AccentPurple", 300, "claude_gpt", dashed: false, fill: !qGem.Any);
            if (qAlt.HasWeekly) TryAdd("Claude/GPT · Sem.", "AntigravityBrandGeo", "AccentRose", 10080, "claude_gpt", dashed: true, fill: false);
        }
        else if (state.Kind == ProviderKind.ClaudeCode)
        {
            var q = state.QuotaFor("claude");
            if (q.HasFiveHours) TryAdd("Claude · 5 h", "ClaudeBrandGeo", "AccentPrimary", 300, "claude", dashed: false, fill: true);
            if (q.HasWeekly) TryAdd("Claude · Semanal", "ClaudeBrandGeo", "AccentSecondary", 10080, "claude", dashed: q.HasFiveHours, fill: !q.HasFiveHours);
        }

        DrawInteractiveEvolutionChart(canvas, emptyLabel, legendHost, defs, headerSuffix: null);
    }

    /// <summary>
    /// Unified Multi-Provider Quota Evolution Chart ("Todos"): overlays all detected providers/pools
    /// on a shared time axis with brand-icon legend + endpoint badges and interactive hover-to-highlight.
    /// </summary>
    internal static void DrawMultiProviderQuotaChart(
        Canvas canvas, TextBlock emptyLabel, Panel legendHost,
        IReadOnlyList<ProviderState> detectedProviders, int minutes)
    {
        var defs = new List<EvolutionSeriesDef>();

        void TryAdd(ProviderState state, string label, string iconKey, string colorKey, string? pool)
        {
            var pts = state.Samples
                .Select(s =>
                {
                    var rawReset = s.Window(minutes, pool).Date("resetsAt");
                    var cleanReset = rawReset is { Year: >= 2000 } ? rawReset : null;
                    return (s.At, Val: s.Left(minutes, pool), Reset: cleanReset, s.AccountScope);
                })
                .Where(p => p.Val.HasValue)
                .OrderBy(p => p.At)
                .Select(p => (p.At, p.Val!.Value, p.Reset, p.AccountScope))
                .ToArray();
            if (pts.Length > 0)
                defs.Add(new EvolutionSeriesDef(label, iconKey, Ui.ThemeSolid(colorKey), Dashed: false, WithAreaFill: false, pts));
        }

        foreach (var state in detectedProviders)
        {
            if (state.Kind == ProviderKind.Codex)
                TryAdd(state, "Codex", "OpenAiBrandGeo", "AccentPrimary", null);
            else if (state.Kind == ProviderKind.Antigravity)
            {
                TryAdd(state, "Gemini", "AntigravityBrandGeo", "AccentSecondary", "gemini");
                TryAdd(state, "Claude/GPT", "AntigravityBrandGeo", "AccentPurple", "claude_gpt");
            }
            else if (state.Kind == ProviderKind.ClaudeCode)
                TryAdd(state, "Claude Code", "ClaudeBrandGeo", "AccentAmber", "claude");
        }

        if (defs.Count == 1)
            defs[0] = defs[0] with { WithAreaFill = true };

        DrawInteractiveEvolutionChart(canvas, emptyLabel, legendHost, defs,
            headerSuffix: minutes == 10080 ? "Semanal" : "5 h");
    }

    private static void DrawInteractiveEvolutionChart(
        Canvas canvas,
        TextBlock emptyLabel,
        Panel legendHost,
        IReadOnlyList<EvolutionSeriesDef> seriesDefs,
        string? headerSuffix)
    {
        canvas.Children.Clear();
        legendHost.Children.Clear();

        emptyLabel.Visibility = seriesDefs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;

        var surfaceBrush = Ui.Theme("BgSurface");
        var hoverBrush = Ui.Theme("BgHover");
        var gridBrush = Ui.Theme("ChartGrid");
        var mutedBrush = Ui.Theme("TextMuted");

        // Build hoverable legend items (always populated when series exist so icons appear immediately)
        var legendItems = new List<Border>(seriesDefs.Count);
        for (var si = 0; si < seriesDefs.Count; si++)
        {
            var s = seriesDefs[si];
            var inner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            inner.Children.Add(new Line
            {
                X1 = 0, X2 = 12, Y1 = 6, Y2 = 6,
                Width = 12, Height = 12,
                Stroke = s.Color, StrokeThickness = s.Dashed ? 2.0 : 2.4,
                StrokeDashArray = s.Dashed ? DashedStroke : null,
                Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            if (Application.Current?.TryFindResource(s.IconKey) is Geometry geo)
            {
                inner.Children.Add(new Viewbox
                {
                    Width = 12, Height = 12, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = new Path { Width = 24, Height = 24, Fill = s.Color, Data = geo, Stretch = Stretch.Uniform },
                });
            }
            inner.Children.Add(new TextBlock
            {
                Text = s.Label, Foreground = s.Color, FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            });
            var legWrap = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                Child = inner,
                ToolTip = $"Pasá el cursor para resaltar {s.Label}",
            };
            legendHost.Children.Add(legWrap);
            legendItems.Add(legWrap);
        }

        if (seriesDefs.Count == 0 || width < 100 || height < 70) return;

        var minTime = seriesDefs.Min(s => s.Points[0].At);
        var maxTime = seriesDefs.Max(s => s.Points[^1].At);
        var span = (maxTime - minTime).TotalSeconds;

        const double left = 40, top = 14, bottom = 24;
        var right = width - 36;
        var plotW = Math.Max(1, right - left);
        var plotH = Math.Max(1, height - top - bottom);
        var baselineY = top + plotH;

        double X(DateTimeOffset at) => span > 0 ? left + plotW * (at - minTime).TotalSeconds / span : (left + right) / 2.0;
        double Y(double v) => top + (100.0 - Math.Clamp(v, 0, 100)) * plotH / 100.0;

        for (var level = 0; level <= 100; level += 25)
        {
            var y = Y(level);
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = right, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = level == 0 ? null : DashedStroke, IsHitTestVisible = false,
            });
            var lbl = new TextBlock { Text = $"{level}%", Foreground = mutedBrush, FontSize = 11, Width = left - 6, TextAlignment = TextAlignment.Right, IsHitTestVisible = false };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, y - 7);
            canvas.Children.Add(lbl);
        }

        void AddAxisTime(string text, double x)
        {
            var lbl = new TextBlock { Text = text, Foreground = mutedBrush, FontSize = 11, IsHitTestVisible = false };
            Canvas.SetLeft(lbl, x);
            Canvas.SetTop(lbl, height - 17);
            canvas.Children.Add(lbl);
        }
        AddAxisTime(Formatters.LocalTime(minTime), left);
        if (span > 0 && width > 320) AddAxisTime(Formatters.LocalTime(maxTime), Math.Max(left + 90, right - 96));

        var seriesVisuals = new List<(Path Line, Path? Area, List<UIElement> Dots, Border? Badge, double BaseThickness)>(seriesDefs.Count);
        var drawnBadgesY = new List<double>();

        for (var si = 0; si < seriesDefs.Count; si++)
        {
            var s = seriesDefs[si];
            var lineGeo = new StreamGeometry();
            var areaGeo = s.WithAreaFill ? new StreamGeometry() : null;
            using var lineCtx = lineGeo.Open();
            using var areaCtx = areaGeo?.Open();

            (DateTimeOffset At, double X, double Y, double Value, DateTimeOffset? Reset, string? Scope)? prior = null;
            var singles = new List<(double X, double Y)>();

            for (var i = 0; i < s.Points.Length; i++)
            {
                var p = s.Points[i];
                var px = X(p.At);
                var py = Y(p.Value);
                var sameScope = prior is { } prevS && string.Equals(p.AccountScope, prevS.Scope, StringComparison.Ordinal);
                var resetCompatible = prior is { } prevR && (
                    (p.Reset.HasValue && prevR.Reset.HasValue && Math.Abs((p.Reset.Value - prevR.Reset.Value).TotalSeconds) <= 5)
                    || (!p.Reset.HasValue && !prevR.Reset.HasValue && Math.Abs(p.Value - prevR.Value) <= 0.5));
                var canConnect = prior is { } prev && sameScope && resetCompatible && (p.At - prev.At).TotalMinutes <= 5;
                if (canConnect && prior is { } pr)
                {
                    lineCtx.BeginFigure(new Point(pr.X, pr.Y), isFilled: false, isClosed: false);
                    lineCtx.LineTo(new Point(px, pr.Y), isStroked: true, isSmoothJoin: false);
                    lineCtx.LineTo(new Point(px, py), isStroked: true, isSmoothJoin: false);
                    if (areaCtx is not null)
                    {
                        areaCtx.BeginFigure(new Point(pr.X, baselineY), isFilled: true, isClosed: true);
                        areaCtx.LineTo(new Point(pr.X, pr.Y), isStroked: false, isSmoothJoin: false);
                        areaCtx.LineTo(new Point(px, pr.Y), isStroked: false, isSmoothJoin: false);
                        areaCtx.LineTo(new Point(px, py), isStroked: false, isSmoothJoin: false);
                        areaCtx.LineTo(new Point(px, baselineY), isStroked: false, isSmoothJoin: false);
                    }
                }
                else
                {
                    singles.Add((px, py));
                }
                prior = (p.At, px, py, p.Value, p.Reset, p.AccountScope);
            }

            lineGeo.Freeze();
            Path? areaPath = null;
            if (areaGeo is not null)
            {
                areaGeo.Freeze();
                areaPath = new Path { Data = areaGeo, Fill = MakeAreaGradient(s.Color.Color), IsHitTestVisible = false };
                canvas.Children.Add(areaPath);
            }

            var baseThickness = s.Dashed ? 2.0 : 2.3;
            var linePath = new Path
            {
                Data = lineGeo,
                Stroke = s.Color,
                StrokeThickness = baseThickness,
                StrokeDashArray = s.Dashed ? ParetoDash : null,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            };
            canvas.Children.Add(linePath);

            var dots = new List<UIElement>();
            if (singles.Count <= 20)
            {
                foreach (var (sx, sy) in singles)
                {
                    var dot = new Ellipse { Width = 4.5, Height = 4.5, Fill = s.Color, IsHitTestVisible = false };
                    Canvas.SetLeft(dot, sx - 2.25);
                    Canvas.SetTop(dot, sy - 2.25);
                    canvas.Children.Add(dot);
                    dots.Add(dot);
                }
            }

            var last = s.Points[^1];
            var lx = X(last.At);
            var ly = Y(last.Value);
            var endDot = new Ellipse { Width = 7, Height = 7, Fill = s.Color, Stroke = surfaceBrush, StrokeThickness = 1.6, IsHitTestVisible = false };
            Canvas.SetLeft(endDot, lx - 3.5);
            Canvas.SetTop(endDot, ly - 3.5);
            canvas.Children.Add(endDot);
            dots.Add(endDot);

            Border? badge = null;
            if (Application.Current?.TryFindResource(s.IconKey) is Geometry badgeGeo)
            {
                var badgeY = Math.Clamp(ly, top + 10, baselineY - 10);
                for (var attempt = 0; attempt < 8; attempt++)
                {
                    if (!drawnBadgesY.Any(usedY => Math.Abs(badgeY - usedY) < 20)) break;
                    badgeY = badgeY + 20 <= baselineY - 10 ? badgeY + 20 : Math.Max(top + 10, badgeY - 20);
                }
                drawnBadgesY.Add(badgeY);
                badge = new Border
                {
                    Width = 20, Height = 20, CornerRadius = new CornerRadius(6),
                    Background = surfaceBrush, BorderBrush = s.Color, BorderThickness = new Thickness(s.Dashed ? 1.2 : 1.5),
                    Cursor = Cursors.Hand,
                    ToolTip = $"{s.Label} · {Formatters.Percent(last.Value)} disp.",
                    Child = new Viewbox
                    {
                        Width = 10.5, Height = 10.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Child = new Path { Width = 24, Height = 24, Fill = s.Color, Data = badgeGeo, Stretch = Stretch.Uniform },
                    },
                };
                Panel.SetZIndex(badge, 110);
                Canvas.SetLeft(badge, Math.Min(width - 23, right + 8));
                Canvas.SetTop(badge, Math.Clamp(badgeY - 10, top, baselineY - 20));
                canvas.Children.Add(badge);
            }

            seriesVisuals.Add((linePath, areaPath, dots, badge, baseThickness));
        }

        // Interactive hover-to-highlight: hovering any legend icon OR right-edge icon badge isolates that curve cleanly
        void FocusSeries(int? activeIndex)
        {
            for (var i = 0; i < seriesVisuals.Count; i++)
            {
                var vis = seriesVisuals[i];
                var focused = activeIndex == i;
                var dimmed = activeIndex.HasValue && !focused;
                var op = dimmed ? 0.16 : 1.0;

                vis.Line.Opacity = op;
                vis.Line.StrokeThickness = focused ? vis.BaseThickness + 1.4 : vis.BaseThickness;
                vis.Line.Effect = focused ? Ui.HoverGlow() : null;
                Panel.SetZIndex(vis.Line, focused ? 85 : 10);
                if (vis.Area is not null) vis.Area.Opacity = dimmed ? 0.12 : 1.0;
                foreach (var d in vis.Dots) d.Opacity = op;
                if (vis.Badge is not null)
                {
                    vis.Badge.Opacity = dimmed ? 0.35 : 1.0;
                    vis.Badge.Effect = focused ? Ui.HoverGlow() : null;
                }
                if (i < legendItems.Count)
                {
                    legendItems[i].Background = focused ? hoverBrush : Brushes.Transparent;
                    legendItems[i].Opacity = dimmed ? 0.45 : 1.0;
                }
            }
        }

        for (var i = 0; i < seriesVisuals.Count; i++)
        {
            var idx = i;
            if (i < legendItems.Count)
            {
                legendItems[i].MouseEnter += (_, _) => FocusSeries(idx);
                legendItems[i].MouseLeave += (_, _) => FocusSeries(null);
            }
            if (seriesVisuals[i].Badge is { } b)
            {
                b.MouseEnter += (_, _) => FocusSeries(idx);
                b.MouseLeave += (_, _) => FocusSeries(null);
            }
        }

        // Unified timeline for interactive crosshair
        var allTimes = seriesDefs.SelectMany(s => s.Points.Select(p => p.At)).Distinct().OrderBy(t => t).ToArray();
        var allXs = allTimes.Select(X).ToArray();

        var crosshair = new Line
        {
            Y1 = top, Y2 = baselineY, Stroke = mutedBrush, StrokeThickness = 1,
            StrokeDashArray = DashedStroke, Opacity = 0.75, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        canvas.Children.Add(crosshair);

        var activeMarkers = new List<(Ellipse Glow, Ellipse Dot)>(seriesDefs.Count);
        foreach (var s in seriesDefs)
        {
            var glow = new Ellipse { Width = 14, Height = 14, Fill = FrozenAlphaBrush(s.Color.Color, 55), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            var dot = new Ellipse { Width = 8, Height = 8, Fill = s.Color, Stroke = surfaceBrush, StrokeThickness = 2, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            canvas.Children.Add(glow);
            canvas.Children.Add(dot);
            activeMarkers.Add((glow, dot));
        }

        var popover = CreateFloatingPopover(out var popoverBody);
        canvas.Children.Add(popover);

        var hitSurface = new Rectangle { Width = plotW, Height = plotH, Fill = Brushes.Transparent, Cursor = Cursors.Cross };
        Canvas.SetLeft(hitSurface, left);
        Canvas.SetTop(hitSurface, top);
        Panel.SetZIndex(hitSurface, 100);

        static int FindNearestTime((DateTimeOffset At, double Value, DateTimeOffset? Reset, string? AccountScope)[] pts, DateTimeOffset target)
        {
            var lo = 0;
            var hi = pts.Length - 1;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (pts[mid].At < target) lo = mid + 1;
                else hi = mid;
            }
            if (lo > 0 && Math.Abs((pts[lo - 1].At - target).TotalSeconds) < Math.Abs((pts[lo].At - target).TotalSeconds))
                return lo - 1;
            return lo;
        }

        var lastIdx = -1;
        hitSurface.MouseMove += (_, e) =>
        {
            var pos = e.GetPosition(canvas);
            var idx = FindNearestIndex(allXs, pos.X);
            if (idx < 0 || idx >= allTimes.Length) return;
            if (idx == lastIdx && popover.Visibility == Visibility.Visible) return;
            lastIdx = idx;

            var targetTime = allTimes[idx];
            var cx = allXs[idx];
            crosshair.X1 = crosshair.X2 = cx;
            crosshair.Visibility = Visibility.Visible;

            popoverBody.Children.Clear();
            popoverBody.Children.Add(new TextBlock
            {
                Text = headerSuffix is null ? Formatters.LocalTime(targetTime) : $"{Formatters.LocalTime(targetTime)} · {headerSuffix}",
                FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Theme("TextPrimary"), Margin = new Thickness(0, 0, 0, 2),
            });

            var anchorY = top + plotH * 0.35;
            var hasAnchor = false;
            for (var si = 0; si < seriesDefs.Count; si++)
            {
                var s = seriesDefs[si];
                var (glow, dot) = activeMarkers[si];
                var pi = FindNearestTime(s.Points, targetTime);
                var nearest = s.Points[pi];
                if (Math.Abs((nearest.At - targetTime).TotalMinutes) <= 5.5)
                {
                    var sy = Y(nearest.Value);
                    if (!hasAnchor) { anchorY = sy; hasAnchor = true; }
                    var sx = X(nearest.At);
                    Canvas.SetLeft(glow, sx - 7); Canvas.SetTop(glow, sy - 7);
                    Canvas.SetLeft(dot, sx - 4); Canvas.SetTop(dot, sy - 4);
                    glow.Visibility = dot.Visibility = Visibility.Visible;
                    popoverBody.Children.Add(PopoverMetricRow(s.Color, s.Label, Formatters.Percent(nearest.Value)));
                }
                else
                {
                    glow.Visibility = dot.Visibility = Visibility.Collapsed;
                }
            }

            popover.Visibility = Visibility.Visible;
            PositionPopover(popover, cx, anchorY, width, height);
        };
        hitSurface.MouseLeave += (_, _) =>
        {
            lastIdx = -1;
            crosshair.Visibility = Visibility.Collapsed;
            foreach (var (glow, dot) in activeMarkers) glow.Visibility = dot.Visibility = Visibility.Collapsed;
            popover.Visibility = Visibility.Collapsed;
        };
        canvas.Children.Add(hitSurface);
    }

    private static int FindNearestIndex(double[] sortedXs, double targetX)
    {
        var lo = 0;
        var hi = sortedXs.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (sortedXs[mid] < targetX) lo = mid + 1;
            else hi = mid;
        }
        if (lo > 0 && Math.Abs(sortedXs[lo - 1] - targetX) < Math.Abs(sortedXs[lo] - targetX))
            return lo - 1;
        return lo;
    }
}

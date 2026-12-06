using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Formatting;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Charts;

internal static partial class ChartRenderer
{
    internal static void DrawBenchmarkScatterChart(
        Canvas canvas,
        TextBlock emptyLabel,
        TextBlock metaLabel,
        IReadOnlyList<LeaderboardEntry> entries,
        IReadOnlyDictionary<string, SolidColorBrush> modelColors,
        string axisMode,
        bool showPareto,
        string? selectedKey,
        string? highlightedModel,
        string yAxisTitle,
        Action<LeaderboardEntry> onSelectEntry)
    {
        canvas.Children.Clear();
        var isApi = axisMode == "api";
        var isWeek = axisMode == "week";

        double? MetricValue(LeaderboardEntry e) => axisMode switch
        {
            "week" => e.MedianWeek,
            "api" => e.MedianApiLow,
            _ => e.Median5h,
        };

        string FormatX(double v) => isApi
            ? "$" + v.ToString(v is > 0 and < 0.1 ? "0.00" : v < 10 ? "0.##" : "0", Formatters.Locale)
            : $"{v.ToString("0.##", Formatters.Locale)}%";

        var plotted = entries
            .Select(e => (Entry: e, Cost: MetricValue(e)))
            .Where(x => x.Entry.EvaluatedCount > 0 && x.Cost.HasValue)
            .ToArray();
        var unmeasuredCount = entries.Count(e => e.EvaluatedCount > 0 && !MetricValue(e).HasValue);

        emptyLabel.Visibility = plotted.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (plotted.Length == 0)
        {
            var axisNoun = isApi ? "costo API equivalente" : isWeek ? "cuota semanal" : "cuota de 5 h";
            emptyLabel.Text = entries.Count == 0
                ? "No hay configuraciones visibles con los filtros actuales."
                : $"Todavía no hay corridas evaluadas con {axisNoun} en este filtro.";
            metaLabel.Text = unmeasuredCount > 0
                ? $"{unmeasuredCount} sin dato en este eje (visibles en la tabla)"
                : "";
            return;
        }

        metaLabel.Text = $"{plotted.Length} {(plotted.Length == 1 ? "configuración" : "configuraciones")}"
            + (unmeasuredCount > 0 ? $" · {unmeasuredCount} sin dato en este eje" : "");

        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (width < 220 || height < 140) return;

        var gridBrush = Ui.Theme("ChartGrid");
        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");
        var success = Ui.ThemeSolid("AccentSuccess");
        var surface = Ui.ThemeSolid("BgSurface");
        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var borderSubtle = Ui.Theme("BorderSubtle");

        const double left = 56, right = 36, top = 28, bottom = 48;
        var plotW = width - left - right;
        var plotH = height - top - bottom;
        const double xInnerPad = 26;
        const double xRightPad = 24;
        const double yTopHeadroom = 26;
        const double yBottomPad = 10;
        var innerW = Math.Max(40, plotW - xInnerPad - xRightPad);
        var innerH = Math.Max(40, plotH - yTopHeadroom - yBottomPad);

        var rawMaxX = plotted.Max(x => x.Cost!.Value);
        var (maxX, xStep) = ComputeNiceXAxis(rawMaxX, isApi);

        var minScoreRaw = plotted.Min(x => x.Entry.ScorePct);
        double minScore, yStep;
        if (minScoreRaw >= 80) { minScore = 60.0; yStep = 10.0; }
        else if (minScoreRaw >= 55) { minScore = 40.0; yStep = 15.0; }
        else if (minScoreRaw >= 30) { minScore = 20.0; yStep = 20.0; }
        else { minScore = 0.0; yStep = 25.0; }
        const double maxScore = 100.0;
        var scoreSpan = Math.Max(20.0, maxScore - minScore);

        double X(double value) => left + xInnerPad + Math.Clamp(value / maxX, 0, 1) * innerW;
        double Y(double score) => top + yTopHeadroom + Math.Clamp((maxScore - score) / scoreSpan, 0, 1) * innerH;

        // Subtle "best efficiency" corner wash (Artificial Analysis visual cue toward top-left)
        var sweetSpotBrush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.0, 0.0),
            Center = new Point(0.0, 0.0),
            RadiusX = 0.65, RadiusY = 0.65,
            GradientStops =
            [
                new GradientStop(Color.FromArgb(24, success.Color.R, success.Color.G, success.Color.B), 0.0),
                new GradientStop(Color.FromArgb(0, success.Color.R, success.Color.G, success.Color.B), 1.0),
            ],
        };
        sweetSpotBrush.Freeze();
        var sweetSpot = new Border
        {
            Width = plotW, Height = plotH,
            CornerRadius = new CornerRadius(6),
            IsHitTestVisible = false,
            Background = sweetSpotBrush,
        };
        Canvas.SetLeft(sweetSpot, left);
        Canvas.SetTop(sweetSpot, top);
        canvas.Children.Add(sweetSpot);

        // Plot axes border
        var frame = new Border
        {
            Width = plotW, Height = plotH, BorderBrush = gridBrush,
            BorderThickness = new Thickness(1, 0, 0, 1), IsHitTestVisible = false,
        };
        Canvas.SetLeft(frame, left);
        Canvas.SetTop(frame, top);
        canvas.Children.Add(frame);

        // Horizontal Y-axis gridlines & labels
        for (var v = minScore; v <= maxScore + 0.01; v += yStep)
        {
            var clamped = Math.Min(100.0, v);
            var y = Y(clamped);
            var isTopOrBase = Math.Abs(clamped - minScore) < 0.01 || Math.Abs(clamped - 100.0) < 0.01;
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = left + plotW, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1,
                Opacity = isTopOrBase ? 0.65 : 0.42,
                StrokeDashArray = Math.Abs(clamped - minScore) < 0.01 ? null : DashedStroke,
                IsHitTestVisible = false,
            });
            var lbl = new TextBlock
            {
                Text = $"{clamped:0}%", FontSize = 11, Foreground = muted,
                Width = left - 10, TextAlignment = TextAlignment.Right, IsHitTestVisible = false,
            };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, y - 8);
            canvas.Children.Add(lbl);
        }

        // Vertical X-axis gridlines & labels
        var xTickCount = Math.Min(14, (int)Math.Round(maxX / xStep));
        for (var t = 0; t <= xTickCount; t++)
        {
            var v = Math.Round(t * xStep, 4);
            if (v > maxX + 0.0001) break;
            var x = X(v);
            canvas.Children.Add(new Line
            {
                X1 = x, X2 = x, Y1 = top, Y2 = top + plotH,
                Stroke = gridBrush, StrokeThickness = 1, Opacity = 0.36, IsHitTestVisible = false,
            });
            var lbl = new TextBlock
            {
                Text = FormatX(v), FontSize = 11, Foreground = muted,
                Width = 54, TextAlignment = TextAlignment.Center, IsHitTestVisible = false,
            };
            Canvas.SetLeft(lbl, x - 27);
            Canvas.SetTop(lbl, top + plotH + 7);
            canvas.Children.Add(lbl);
        }

        // Y-axis title (keep top-left subtle emerald wash without tutorial badge clutter)
        var yTitle = new TextBlock { Text = yAxisTitle, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = muted, IsHitTestVisible = false };
        Canvas.SetLeft(yTitle, left);
        Canvas.SetTop(yTitle, 4);
        canvas.Children.Add(yTitle);

        var xTitleText = isApi
            ? "Costo API equivalente por corrida (USD · tarifa estándar)"
            : isWeek
                ? "Uso del límite semanal de la suscripción (%)"
                : "Uso del límite de 5 horas de la suscripción (%)";
        var xTitle = new TextBlock
        {
            Text = xTitleText,
            FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = muted,
            Width = plotW, TextAlignment = TextAlignment.Center, IsHitTestVisible = false,
        };
        Canvas.SetLeft(xTitle, left);
        Canvas.SetTop(xTitle, height - 19);
        canvas.Children.Add(xTitle);

        var nodes = plotted
            .Select(p => new ScatterNode(p.Entry, p.Cost!.Value, X(p.Cost.Value), Y(p.Entry.ScorePct)))
            .ToArray();

        SeparateCoincidentNodes(nodes);

        // Pareto efficiency frontier (highlighted line + subtle area under curve + Pareto markers set)
        var paretoKeys = new HashSet<string>(StringComparer.Ordinal);
        if (nodes.Length >= 1)
        {
            var pareto = new List<ScatterNode>();
            double bestScore = -1;
            foreach (var n in nodes.OrderBy(x => x.Usage).ThenByDescending(x => x.Entry.ScorePct))
            {
                if (n.Entry.ScorePct > bestScore + 0.05)
                {
                    pareto.Add(n);
                    paretoKeys.Add(n.Entry.Key);
                    bestScore = n.Entry.ScorePct;
                }
            }
            if (showPareto && pareto.Count >= 2)
            {
                var paretoPts = new PointCollection(pareto.Select(p => new Point(p.BaseX, p.BaseY)));
                paretoPts.Freeze();
                canvas.Children.Add(new Polyline
                {
                    Stroke = success, StrokeThickness = 2.0, StrokeDashArray = ParetoDash,
                    Opacity = 0.72, IsHitTestVisible = false, Points = paretoPts,
                });
            }
        }

        // Hover crosshair guide lines (ReUI interactive focus)
        var hoverVLine = new Line
        {
            Y1 = top, Y2 = top + plotH, Stroke = muted, StrokeThickness = 1,
            StrokeDashArray = DashedStroke, Opacity = 0.65, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        var hoverHLine = new Line
        {
            X1 = left, X2 = left + plotW, Stroke = muted, StrokeThickness = 1,
            StrokeDashArray = DashedStroke, Opacity = 0.65, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        canvas.Children.Add(hoverVLine);
        canvas.Children.Add(hoverHLine);

        // Track visuals per model for smooth hover spotlight
        var modelTrajectories = new List<(string Model, UIElement Visual, double BaseOpacity)>();
        var nodeVisuals = new List<(ScatterNode Node, UIElement Marker, Border Chip, SolidColorBrush Color, bool IsSel, bool IsPareto, bool Dimmed)>();

        // Same-model effort trajectory curves with directional chevrons (Bajo -> Medio -> Alto -> Máximo)
        var trajectorySegments = new List<(Point A, Point B)>();
        foreach (var group in nodes.GroupBy(n => (n.Entry.Provider, n.Entry.Model, n.Entry.HasSkills)))
        {
            var orderedPts = group.OrderBy(n => n.Entry.EffortOrder).ThenBy(n => n.Usage).ToArray();
            if (orderedPts.Length < 2) continue;
            var color = modelColors.TryGetValue(group.Key.Model, out var c) ? c : SeriesBrush(0);
            var dimmed = highlightedModel is not null && !string.Equals(highlightedModel, group.Key.Model, StringComparison.OrdinalIgnoreCase);
            var pts = new PointCollection();
            for (var i = 0; i < orderedPts.Length; i++)
            {
                var pt = new Point(orderedPts[i].Cx, orderedPts[i].Cy);
                pts.Add(pt);
                if (i > 0) trajectorySegments.Add((new Point(orderedPts[i - 1].Cx, orderedPts[i - 1].Cy), pt));
            }
            pts.Freeze();
            var baseOp = dimmed ? 0.14 : 0.72;
            var trajLine = new Polyline
            {
                Stroke = color, StrokeThickness = dimmed ? 1.5 : 2.4,
                Opacity = baseOp,
                StrokeDashArray = group.Key.HasSkills ? SkillTrajectoryDash : null,
                StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false, Points = pts,
            };
            canvas.Children.Add(trajLine);
            modelTrajectories.Add((group.Key.Model, trajLine, baseOp));

            // Small midpoint chevron along each trajectory segment to make effort direction obvious
            for (var i = 1; i < orderedPts.Length; i++)
            {
                var a = new Point(orderedPts[i - 1].Cx, orderedPts[i - 1].Cy);
                var b = new Point(orderedPts[i].Cx, orderedPts[i].Cy);
                var len = double.Hypot(b.X - a.X, b.Y - a.Y);
                if (len < 36) continue;
                var ux = (b.X - a.X) / len;
                var uy = (b.Y - a.Y) / len;
                var mx = (a.X + b.X) * 0.5;
                var my = (a.Y + b.Y) * 0.5;
                var arrow = new PointCollection
                {
                    new(mx - ux * 4.5 - uy * 3.5, my - uy * 4.5 + ux * 3.5),
                    new(mx + ux * 2.5, my + uy * 2.5),
                    new(mx - ux * 4.5 + uy * 3.5, my - uy * 4.5 - ux * 3.5),
                };
                arrow.Freeze();
                var arrowOp = dimmed ? 0.14 : 0.78;
                var arrowPoly = new Polyline
                {
                    Stroke = color, StrokeThickness = 1.6, Opacity = arrowOp,
                    StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false, Points = arrow,
                };
                canvas.Children.Add(arrowPoly);
                modelTrajectories.Add((group.Key.Model, arrowPoly, arrowOp));
            }
        }

        var placedRects = nodes.Select(n => new Rect(n.Cx - 13, n.Cy - 13, 26, 26)).ToList();
        var hasMixedSkills = nodes.Any(n => n.Entry.HasSkills) && nodes.Any(n => !n.Entry.HasSkills);
        var sameModelEffortCounts = nodes
            .GroupBy(n => (n.Entry.Model, n.Entry.Effort))
            .ToDictionary(g => g.Key, g => g.Count());
        var chipBg = FrozenAlphaBrush(surface.Color, 244);

        var orderedNodes = nodes.OrderBy(n => n.Entry.Key == selectedKey ? 1 : 0).ToArray();
        var labelSpecs = new List<(ScatterNode Node, UIElement Marker, double Radius, SolidColorBrush Color, bool IsSel, bool IsPareto, bool Dimmed, string Tip)>();

        foreach (var node in orderedNodes)
        {
            var entry = node.Entry;
            var isSel = entry.Key == selectedKey;
            var isPareto = showPareto && paretoKeys.Contains(entry.Key);
            var dimmed = highlightedModel is not null && !string.Equals(highlightedModel, entry.Model, StringComparison.OrdinalIgnoreCase);
            var color = modelColors.TryGetValue(entry.Model, out var c) ? c : SeriesBrush(0);
            var radius = isSel ? 8.5 : 7.0;

            var testSummary = entry.DistinctTaskCount > 1
                ? $" · {entry.DistinctTaskCount} tareas"
                : entry.SingleTaskTestTotal is > 0 && entry.AvgTestsPassed.HasValue
                    ? (entry.EvaluatedCount == 1
                        ? $" · {entry.AvgTestsPassed.Value.ToString("0", Formatters.Locale)}/{entry.SingleTaskTestTotal.Value} tests"
                        : $" · prom. {entry.AvgTestsPassed.Value.ToString("0.#", Formatters.Locale)}/{entry.SingleTaskTestTotal.Value} tests")
                    : "";
            var costLine = isApi
                ? $"Costo API: {(entry.MedianApiCost is { } ac ? ac.FormatCompact() : "—")}"
                : isWeek
                    ? $"Cuota semanal: {(entry.MedianWeek.HasValue ? Formatters.Percent(entry.MedianWeek) : "—")}"
                    : $"Cuota 5 h: {(entry.Median5h.HasValue ? Formatters.Percent(entry.Median5h) : "—")}";
            var tip = $"{entry.Model} · {entry.Effort} ({entry.Provider})\n"
                + $"Skills: {(entry.HasSkills ? entry.SkillsHint : "Sin skills (baseline)")}\n"
                + $"Score: {Formatters.Percent(entry.ScorePct)}  (n={entry.EvaluatedCount}{testSummary}"
                + (entry.ScoreStdDev is >= 0.05 ? $" · ±{Formatters.Percent(entry.ScoreStdDev)}" : "") + ")\n"
                + $"{costLine}  ·  Tiempo mediano: {entry.DurationDisplay}"
                + (entry.AvgCachePct.HasValue ? $"  ·  Caché: {entry.CacheDisplay}" : "")
                + (isPareto ? "\n★ En la frontera eficiente (Pareto)" : "")
                + "\n\nHacé clic para inspeccionar sus corridas abajo.";

            // Selection halo or subtle Pareto efficiency ring
            if (isSel || (isPareto && !dimmed))
            {
                var ringColor = isSel ? color.Color : success.Color;
                var ringPad = isSel ? 5.5 : 4.0;
                var halo = new Ellipse
                {
                    Width = (radius + ringPad) * 2, Height = (radius + ringPad) * 2,
                    Fill = FrozenAlphaBrush(ringColor, isSel ? (byte)48 : (byte)24),
                    Stroke = FrozenAlphaBrush(ringColor, isSel ? (byte)230 : (byte)130),
                    StrokeThickness = isSel ? 1.5 : 1.1, IsHitTestVisible = false,
                };
                Canvas.SetLeft(halo, node.Cx - radius - ringPad);
                Canvas.SetTop(halo, node.Cy - radius - ringPad);
                canvas.Children.Add(halo);
            }

            UIElement marker;
            if (entry.HasSkills)
            {
                var size = radius * 1.85;
                var diamond = new Rectangle
                {
                    Width = size, Height = size, RadiusX = 2.4, RadiusY = 2.4,
                    Fill = color, Stroke = isSel ? primary : surfaceAlt,
                    StrokeThickness = isSel ? 2.4 : 2.0, Opacity = dimmed ? 0.2 : 1.0,
                    Cursor = System.Windows.Input.Cursors.Hand, ToolTip = tip,
                    RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = Rotate45,
                };
                diamond.MouseLeftButtonUp += (_, _) => onSelectEntry(entry);
                Canvas.SetLeft(diamond, node.Cx - size / 2);
                Canvas.SetTop(diamond, node.Cy - size / 2);
                marker = diamond;
            }
            else
            {
                var dot = new Ellipse
                {
                    Width = radius * 2, Height = radius * 2,
                    Fill = color, Stroke = isSel ? primary : surfaceAlt,
                    StrokeThickness = isSel ? 2.4 : 2.0, Opacity = dimmed ? 0.2 : 1.0,
                    Cursor = System.Windows.Input.Cursors.Hand, ToolTip = tip,
                };
                dot.MouseLeftButtonUp += (_, _) => onSelectEntry(entry);
                Canvas.SetLeft(dot, node.Cx - radius);
                Canvas.SetTop(dot, node.Cy - radius);
                marker = dot;
            }
            canvas.Children.Add(marker);
            labelSpecs.Add((node, marker, radius, color, isSel, isPareto, dimmed, tip));
        }

        // Structured callout chips (colored dot + crisp Model·Effort + inline metric readout)
        var showValuesInChips = labelSpecs.Count <= 10;
        foreach (var (node, marker, radius, color, isSel, isPareto, dimmed, tip) in labelSpecs)
        {
            var entry = node.Entry;
            var hasPair = sameModelEffortCounts.GetValueOrDefault((entry.Model, entry.Effort)) > 1;
            var effortTag = hasPair || hasMixedSkills
                ? $"{entry.Effort} · {(entry.HasSkills ? "skills" : "base")}"
                : entry.Effort;

            var chipContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            chipContent.Children.Add(new Ellipse
            {
                Width = 6.5, Height = 6.5, Fill = color,
                Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            chipContent.Children.Add(new TextBlock
            {
                Text = $"{entry.Model} · {effortTag}",
                FontSize = 11,
                FontWeight = isSel || isPareto ? FontWeights.SemiBold : FontWeights.Medium,
                Foreground = primary,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (showValuesInChips)
            {
                chipContent.Children.Add(new TextBlock
                {
                    Text = $"  {Formatters.Percent(entry.ScorePct)} · {FormatX(node.Usage)}",
                    FontSize = 11,
                    Foreground = muted,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            var chip = new Border
            {
                Background = chipBg,
                BorderBrush = isSel ? color : isPareto ? FrozenAlphaBrush(success.Color, 145) : borderSubtle,
                BorderThickness = new Thickness(isSel ? 1.4 : 1.0),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 3, 7, 3),
                Opacity = dimmed ? 0.22 : 0.98,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = tip,
                Child = chipContent,
            };
            chip.MouseLeftButtonUp += (_, _) => onSelectEntry(entry);
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var tw = chip.DesiredSize.Width;
            var th = chip.DesiredSize.Height;

            var labelMinX = left + 4;
            var labelMaxX = Math.Max(labelMinX, left + plotW - tw - 4);
            var labelMinY = top + 3;
            var labelMaxY = Math.Max(labelMinY, top + plotH - th - 4);

            var candidates = new[]
            {
                new Point(node.Cx - tw / 2, node.Cy + radius + 9),
                new Point(node.Cx + radius + 10, node.Cy - th / 2),
                new Point(node.Cx - radius - tw - 10, node.Cy - th / 2),
                new Point(node.Cx - tw / 2, node.Cy - radius - th - 8),
                new Point(node.Cx + radius + 9, node.Cy + radius + 7),
                new Point(node.Cx - radius - tw - 9, node.Cy + radius + 7),
                new Point(node.Cx + radius + 9, node.Cy - radius - th - 6),
                new Point(node.Cx - radius - tw - 9, node.Cy - radius - th - 6),
                new Point(node.Cx - tw / 2, node.Cy + radius + th + 16),
                new Point(node.Cx - tw / 2, node.Cy - radius - th * 2 - 14),
                new Point(node.Cx + radius + 14, node.Cy + radius + th + 12),
                new Point(node.Cx - radius - tw - 14, node.Cy + radius + th + 12),
            };

            Point chosen = candidates[0];
            double bestPenalty = double.MaxValue;
            foreach (var cand in candidates)
            {
                var clamped = new Point(Math.Clamp(cand.X, labelMinX, labelMaxX), Math.Clamp(cand.Y, labelMinY, labelMaxY));
                var rect = new Rect(clamped.X - 4, clamped.Y - 3, tw + 8, th + 6);
                double overlap = 0;
                foreach (var placed in placedRects)
                {
                    var inter = Rect.Intersect(rect, placed);
                    if (!inter.IsEmpty) overlap += inter.Width * inter.Height;
                }
                var lineCrossings = 0;
                foreach (var (a, b) in trajectorySegments)
                {
                    if (SegmentIntersectsRect(a, b, rect)) lineCrossings++;
                }
                var cx = clamped.X + tw / 2;
                var cy = clamped.Y + th / 2;
                var dist = double.Hypot(cx - node.Cx, cy - node.Cy);
                var shiftPenalty = Math.Abs(clamped.X - cand.X) + Math.Abs(clamped.Y - cand.Y);
                var penalty = overlap * 20 + lineCrossings * 180 + shiftPenalty * 0.9 + dist * 0.08;
                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    chosen = clamped;
                    if (overlap == 0 && lineCrossings == 0 && shiftPenalty < 1) break;
                }
            }

            placedRects.Add(new Rect(chosen.X - 4, chosen.Y - 3, tw + 8, th + 6));

            var anchorX = Math.Clamp(node.Cx, chosen.X, chosen.X + tw);
            var anchorY = Math.Clamp(node.Cy, chosen.Y, chosen.Y + th);
            var gap = double.Hypot(anchorX - node.Cx, anchorY - node.Cy);
            if (gap > radius + 8)
            {
                var dx = anchorX - node.Cx;
                var dy = anchorY - node.Cy;
                canvas.Children.Add(new Line
                {
                    X1 = node.Cx + (dx / gap) * (radius + 2.5),
                    Y1 = node.Cy + (dy / gap) * (radius + 2.5),
                    X2 = anchorX, Y2 = anchorY,
                    Stroke = isSel ? color : borderSubtle,
                    StrokeThickness = 1.1, Opacity = dimmed ? 0.16 : 0.78, IsHitTestVisible = false,
                });
            }

            Canvas.SetLeft(chip, chosen.X);
            Canvas.SetTop(chip, chosen.Y);
            canvas.Children.Add(chip);
            nodeVisuals.Add((node, marker, chip, color, isSel, isPareto, dimmed));
        }

        // Calm local hover focus: crosshair guides + active chip border + slight trajectory highlight (never dims unrelated models!)
        void ApplyHoverFocus(ScatterNode? focused)
        {
            if (focused is null)
            {
                hoverVLine.Visibility = hoverHLine.Visibility = Visibility.Collapsed;
                foreach (var (_, visual, baseOp) in modelTrajectories) visual.Opacity = baseOp;
                foreach (var nv in nodeVisuals)
                {
                    if (!nv.IsSel) nv.Chip.BorderBrush = nv.IsPareto ? FrozenAlphaBrush(success.Color, 145) : borderSubtle;
                }
                return;
            }

            hoverVLine.X1 = hoverVLine.X2 = focused.Cx;
            hoverHLine.Y1 = hoverHLine.Y2 = focused.Cy;
            hoverVLine.Visibility = hoverHLine.Visibility = Visibility.Visible;

            var focusModel = focused.Entry.Model;
            foreach (var (model, visual, baseOp) in modelTrajectories)
                visual.Opacity = string.Equals(model, focusModel, StringComparison.OrdinalIgnoreCase) ? 0.96 : baseOp;

            foreach (var nv in nodeVisuals)
            {
                var exactNode = ReferenceEquals(nv.Node, focused);
                if (exactNode) nv.Chip.BorderBrush = nv.Color;
                else if (!nv.IsSel) nv.Chip.BorderBrush = nv.IsPareto ? FrozenAlphaBrush(success.Color, 145) : borderSubtle;
            }
        }

        foreach (var nv in nodeVisuals)
        {
            var target = nv.Node;
            nv.Marker.MouseEnter += (_, _) => ApplyHoverFocus(target);
            nv.Marker.MouseLeave += (_, _) => ApplyHoverFocus(null);
            nv.Chip.MouseEnter += (_, _) => ApplyHoverFocus(target);
            nv.Chip.MouseLeave += (_, _) => ApplyHoverFocus(null);
        }
    }

    private static (double MaxVal, double Step) ComputeNiceXAxis(double rawMax, bool isApi)
    {
        if (isApi)
        {
            if (rawMax <= 0.20) return (0.25, 0.05);
            if (rawMax <= 0.45) return (0.50, 0.10);
            if (rawMax <= 0.90) return (1.00, 0.20);
            if (rawMax <= 1.80) return (2.00, 0.50);
            if (rawMax <= 4.50) return (5.00, 1.00);
            if (rawMax <= 9.00) return (10.00, 2.00);
            var step = Math.Pow(10, Math.Floor(Math.Log10(rawMax))) / 2.0;
            var max = Math.Ceiling((rawMax * 1.15) / step) * step;
            return (max, step);
        }
        if (rawMax <= 2.5) return (3.0, 0.5);
        if (rawMax <= 5.0) return (6.0, 1.0);
        if (rawMax <= 10.0) return (12.0, 2.0);
        if (rawMax <= 16.0) return (20.0, 5.0);
        if (rawMax <= 28.0) return (30.0, 5.0);
        return (Math.Ceiling((rawMax * 1.15) / 10.0) * 10.0, 10.0);
    }

    private static void SeparateCoincidentNodes(ScatterNode[] nodes)
    {
        var visited = new bool[nodes.Length];
        for (var i = 0; i < nodes.Length; i++)
        {
            if (visited[i]) continue;
            var cluster = new List<int> { i };
            visited[i] = true;
            for (var j = i + 1; j < nodes.Length; j++)
            {
                if (visited[j]) continue;
                var dx = nodes[j].BaseX - nodes[i].BaseX;
                var dy = nodes[j].BaseY - nodes[i].BaseY;
                if (dx * dx + dy * dy <= 64)
                {
                    cluster.Add(j);
                    visited[j] = true;
                }
            }
            if (cluster.Count <= 1) continue;

            var orderedCluster = cluster
                .OrderBy(idx => nodes[idx].Entry.HasSkills ? 1 : 0)
                .ThenBy(idx => nodes[idx].Entry.Model, StringComparer.OrdinalIgnoreCase)
                .ThenBy(idx => nodes[idx].Entry.EffortOrder)
                .ToArray();
            if (orderedCluster.Length == 2)
            {
                nodes[orderedCluster[0]].Cx -= 9;
                nodes[orderedCluster[1]].Cx += 9;
            }
            else
            {
                const double sep = 11.5;
                for (var k = 0; k < orderedCluster.Length; k++)
                {
                    var angle = -Math.PI / 2 + (2 * Math.PI * k / orderedCluster.Length);
                    nodes[orderedCluster[k]].Cx += Math.Cos(angle) * sep;
                    nodes[orderedCluster[k]].Cy += Math.Sin(angle) * sep;
                }
            }
        }
    }

    private static bool SegmentIntersectsRect(Point a, Point b, Rect rect)
    {
        if (rect.Contains(a) || rect.Contains(b)) return true;
        var minX = Math.Min(a.X, b.X);
        var maxX = Math.Max(a.X, b.X);
        var minY = Math.Min(a.Y, b.Y);
        var maxY = Math.Max(a.Y, b.Y);
        if (maxX < rect.Left || minX > rect.Right || maxY < rect.Top || minY > rect.Bottom) return false;
        for (var i = 1; i <= 5; i++)
        {
            var t = i / 6.0;
            if (rect.Contains(new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t))) return true;
        }
        return false;
    }

    private sealed class ScatterNode(LeaderboardEntry entry, double usage, double baseX, double baseY)
    {
        public LeaderboardEntry Entry { get; } = entry;
        public double Usage { get; } = usage;
        public double BaseX { get; } = baseX;
        public double BaseY { get; } = baseY;
        public double Cx { get; set; } = baseX;
        public double Cy { get; set; } = baseY;
    }
}

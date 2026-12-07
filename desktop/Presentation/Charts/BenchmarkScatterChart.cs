using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        IReadOnlyDictionary<string, SolidColorBrush> seriesColors,
        bool colorByEffort,
        string axisMode,
        bool showPareto,
        string? selectedKey,
        string? highlightedSeries,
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
        var borderSubtle = Ui.Theme("BorderSubtle");

        const double left = 54, right = 30, top = 28, bottom = 46;
        var plotW = width - left - right;
        var plotH = height - top - bottom;
        const double xInnerPad = 28;
        const double xRightPad = 24;
        const double yTopHeadroom = 30;
        const double yBottomPad = 14;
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

        // Subtle "best efficiency" corner wash (top-left = higher score, lower cost)
        var sweetSpotBrush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.0, 0.0),
            Center = new Point(0.0, 0.0),
            RadiusX = 0.52, RadiusY = 0.52,
            GradientStops =
            [
                new GradientStop(Color.FromArgb(ThemeManager.IsDark ? (byte)28 : (byte)20, success.Color.R, success.Color.G, success.Color.B), 0.0),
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

        // Plot frame (left & bottom axes only)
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
            var isEdge = Math.Abs(clamped - minScore) < 0.01 || Math.Abs(clamped - 100.0) < 0.01;
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = left + plotW, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1,
                Opacity = isEdge ? 0.55 : 0.34,
                StrokeDashArray = Math.Abs(clamped - minScore) < 0.01 ? null : DashedStroke,
                IsHitTestVisible = false,
            });
            var lbl = new TextBlock
            {
                Text = $"{Formatters.Fixed(clamped, "0")} %", FontSize = 11, Foreground = muted,
                Width = left - 10, TextAlignment = TextAlignment.Right, IsHitTestVisible = false,
            };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, y - 8);
            canvas.Children.Add(lbl);
        }

        // Vertical X-axis gridlines & labels
        var xTickCount = Math.Min(12, (int)Math.Round(maxX / xStep));
        for (var t = 0; t <= xTickCount; t++)
        {
            var v = Math.Round(t * xStep, 4);
            if (v > maxX + 0.0001) break;
            var x = X(v);
            canvas.Children.Add(new Line
            {
                X1 = x, X2 = x, Y1 = top, Y2 = top + plotH,
                Stroke = gridBrush, StrokeThickness = 1, Opacity = 0.28, IsHitTestVisible = false,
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

        // Subtle directional cue in top-left corner so axes are self-explanatory in 1 second
        var cornerHint = new TextBlock
        {
            Text = "↖ Mejor (más score, menos consumo)",
            FontSize = 10.5,
            Foreground = FrozenAlphaBrush(success.Color, ThemeManager.IsDark ? (byte)190 : (byte)175),
            FontWeight = FontWeights.Medium,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(cornerHint, left + 10);
        Canvas.SetTop(cornerHint, top + 5);
        canvas.Children.Add(cornerHint);

        // Axis titles
        var yTitle = new TextBlock { Text = yAxisTitle, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = muted, IsHitTestVisible = false };
        Canvas.SetLeft(yTitle, left);
        Canvas.SetTop(yTitle, 4);
        canvas.Children.Add(yTitle);

        var anyWeekEst = isWeek && plotted.Any(p => p.Entry.WeekIsEstimated);
        var xTitleText = isApi
            ? "Costo API equivalente por corrida (USD · tarifa estándar)"
            : isWeek
                ? (anyWeekEst ? "Cuota semanal estimada proporcional a 5 h (%)" : "Uso del límite semanal de la suscripción (%)")
                : "Uso del límite de 5 horas de la suscripción (%)";
        var xTitle = new TextBlock
        {
            Text = xTitleText,
            FontSize = 11.2, FontWeight = FontWeights.SemiBold, Foreground = muted,
            Width = plotW, TextAlignment = TextAlignment.Center, IsHitTestVisible = false,
        };
        Canvas.SetLeft(xTitle, left);
        Canvas.SetTop(xTitle, height - 18);
        canvas.Children.Add(xTitle);

        var nodes = plotted
            .Select(p => new ScatterNode(p.Entry, p.Cost!.Value, X(p.Cost.Value), Y(p.Entry.ScorePct)))
            .ToArray();

        SeparateCoincidentNodes(nodes);

        // Pareto efficiency frontier: calm dashed boundary ONLY between non-dominated points (never tangled with effort lines)
        var paretoKeys = new HashSet<string>(StringComparer.Ordinal);
        var paretoSegments = new List<(Point A, Point B)>();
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
                var paretoPts = new PointCollection();
                for (var i = 0; i < pareto.Count; i++)
                {
                    var pt = new Point(pareto[i].Cx, pareto[i].Cy);
                    paretoPts.Add(pt);
                    if (i > 0) paretoSegments.Add((new Point(pareto[i - 1].Cx, pareto[i - 1].Cy), pt));
                }
                paretoPts.Freeze();
                canvas.Children.Add(new Polyline
                {
                    Stroke = FrozenAlphaBrush(success.Color, ThemeManager.IsDark ? (byte)155 : (byte)135),
                    StrokeThickness = 1.7,
                    StrokeDashArray = ParetoDash,
                    StrokeLineJoin = PenLineJoin.Round,
                    IsHitTestVisible = false,
                    Points = paretoPts,
                });
            }
        }

        // Dynamic hover-only elements: crosshair guides + optional A/B skills pair connector
        var hoverVLine = new Line
        {
            Y1 = top, Y2 = top + plotH, Stroke = muted, StrokeThickness = 1,
            StrokeDashArray = DashedStroke, Opacity = 0.55, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        var hoverHLine = new Line
        {
            X1 = left, X2 = left + plotW, Stroke = muted, StrokeThickness = 1,
            StrokeDashArray = DashedStroke, Opacity = 0.55, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        var hoverPairLine = new Line
        {
            Stroke = muted, StrokeThickness = 1.6, StrokeDashArray = SkillTrajectoryDash,
            Opacity = 0.78, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        canvas.Children.Add(hoverVLine);
        canvas.Children.Add(hoverHLine);
        canvas.Children.Add(hoverPairLine);

        // Index A/B counterparts (same Provider + Model + Effort, opposite HasSkills) for hover-only comparison
        var pairLookup = new Dictionary<string, ScatterNode>(StringComparer.Ordinal);
        foreach (var n in nodes)
        {
            var counterpart = nodes.FirstOrDefault(other =>
                !ReferenceEquals(other, n)
                && string.Equals(other.Entry.Provider, n.Entry.Provider, StringComparison.OrdinalIgnoreCase)
                && string.Equals(other.Entry.Model, n.Entry.Model, StringComparison.OrdinalIgnoreCase)
                && string.Equals(other.Entry.Effort, n.Entry.Effort, StringComparison.OrdinalIgnoreCase)
                && other.Entry.HasSkills != n.Entry.HasSkills);
            if (counterpart is not null) pairLookup[n.Entry.Key] = counterpart;
        }

        var distinctModelCount = nodes.Select(n => n.Entry.Model).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var hasMixedSkills = nodes.Any(n => n.Entry.HasSkills) && nodes.Any(n => !n.Entry.HasSkills);
        var sameModelEffortCounts = nodes
            .GroupBy(n => (n.Entry.Model, n.Entry.Effort))
            .ToDictionary(g => g.Key, g => g.Count());
        var placedRects = nodes.Select(n => new Rect(n.Cx - 14, n.Cy - 14, 28, 28)).ToList();
        var chipBg = FrozenAlphaBrush(surface.Color, 238);

        var orderedNodes = nodes.OrderBy(n => n.Entry.Key == selectedKey ? 1 : 0).ToArray();
        var nodeVisuals = new List<(ScatterNode Node, UIElement Marker, Border Chip, SolidColorBrush Color, bool IsSel, bool IsPareto)>();
        var labelSpecs = new List<(ScatterNode Node, UIElement Marker, double Radius, SolidColorBrush Color, bool IsSel, bool IsPareto, bool Dimmed)>();

        foreach (var node in orderedNodes)
        {
            var entry = node.Entry;
            var seriesKey = colorByEffort ? entry.Effort : entry.Model;
            var isSel = entry.Key == selectedKey;
            var isPareto = showPareto && paretoKeys.Contains(entry.Key);
            var dimmed = highlightedSeries is not null && !string.Equals(highlightedSeries, seriesKey, StringComparison.OrdinalIgnoreCase);
            var color = seriesColors.TryGetValue(seriesKey, out var c) ? c : SeriesBrush(0);
            var radius = isSel ? 8.5 : 7.2;

            // Selection halo or calm Pareto efficiency ring
            if (isSel || (isPareto && !dimmed))
            {
                var ringColor = isSel ? color.Color : success.Color;
                var ringPad = isSel ? 5.5 : 4.2;
                var halo = new Ellipse
                {
                    Width = (radius + ringPad) * 2, Height = (radius + ringPad) * 2,
                    Fill = FrozenAlphaBrush(ringColor, isSel ? (byte)44 : (byte)22),
                    Stroke = FrozenAlphaBrush(ringColor, isSel ? (byte)220 : (byte)115),
                    StrokeThickness = isSel ? 1.5 : 1.0, IsHitTestVisible = false,
                };
                Canvas.SetLeft(halo, node.Cx - radius - ringPad);
                Canvas.SetTop(halo, node.Cy - radius - ringPad);
                canvas.Children.Add(halo);
            }

            // Unmistakable visual encoding: Hollow ring = Sin skills (baseline) · Solid circle = Con skills
            var dot = new Ellipse
            {
                Width = radius * 2,
                Height = radius * 2,
                Fill = entry.HasSkills ? color : surface,
                Stroke = entry.HasSkills ? (isSel ? primary : surface) : color,
                StrokeThickness = entry.HasSkills ? (isSel ? 2.4 : 1.8) : (isSel ? 3.2 : 2.6),
                Opacity = dimmed ? 0.2 : 1.0,
                Cursor = Cursors.Hand,
            };
            dot.MouseLeftButtonUp += (_, _) => onSelectEntry(entry);
            Canvas.SetLeft(dot, node.Cx - radius);
            Canvas.SetTop(dot, node.Cy - radius);
            canvas.Children.Add(dot);

            labelSpecs.Add((node, dot, radius, color, isSel, isPareto, dimmed));
        }

        // Compact, scannable static labels (no repeated model name when single-model, no wall of numbers)
        foreach (var (node, marker, radius, color, isSel, isPareto, dimmed) in labelSpecs)
        {
            var entry = node.Entry;
            var hasPair = sameModelEffortCounts.GetValueOrDefault((entry.Model, entry.Effort)) > 1;
            var skillTag = hasPair || hasMixedSkills
                ? (entry.HasSkills ? " + skills" : " (base)")
                : "";
            var shortLabel = distinctModelCount == 1
                ? $"{entry.Effort}{skillTag}"
                : $"{entry.Model} · {entry.Effort}{skillTag}";

            var chipContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            chipContent.Children.Add(new Ellipse
            {
                Width = 6.5, Height = 6.5,
                Fill = entry.HasSkills ? color : surface,
                Stroke = color, StrokeThickness = entry.HasSkills ? 0 : 1.6,
                Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            chipContent.Children.Add(new TextBlock
            {
                Text = shortLabel,
                FontSize = 11.0,
                FontWeight = isSel || isPareto ? FontWeights.SemiBold : FontWeights.Medium,
                Foreground = primary,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (isPareto)
            {
                chipContent.Children.Add(new TextBlock
                {
                    Text = " ★",
                    FontSize = 10.5,
                    Foreground = success,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            var chip = new Border
            {
                Background = chipBg,
                BorderBrush = isSel ? color : isPareto ? FrozenAlphaBrush(success.Color, 130) : borderSubtle,
                BorderThickness = new Thickness(isSel ? 1.4 : 1.0),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2.5, 7, 2.5),
                Opacity = dimmed ? 0.22 : 0.96,
                Cursor = Cursors.Hand,
                Child = chipContent,
            };
            chip.MouseLeftButtonUp += (_, _) => onSelectEntry(entry);
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var tw = chip.DesiredSize.Width;
            var th = chip.DesiredSize.Height;

            var labelMinX = left + 4;
            var labelMaxX = Math.Max(labelMinX, left + plotW - tw - 4);
            var labelMinY = top + 20; // keep clear of top-left corner hint
            var labelMaxY = Math.Max(labelMinY, top + plotH - th - 4);

            var candidates = new[]
            {
                new Point(node.Cx - tw / 2, node.Cy + radius + 8),
                new Point(node.Cx + radius + 9, node.Cy - th / 2),
                new Point(node.Cx - radius - tw - 9, node.Cy - th / 2),
                new Point(node.Cx - tw / 2, node.Cy - radius - th - 8),
                new Point(node.Cx + radius + 8, node.Cy + radius + 6),
                new Point(node.Cx - radius - tw - 8, node.Cy + radius + 6),
                new Point(node.Cx + radius + 8, node.Cy - radius - th - 6),
                new Point(node.Cx - radius - tw - 8, node.Cy - radius - th - 6),
                new Point(node.Cx - tw / 2, node.Cy + radius + th + 15),
                new Point(node.Cx - tw / 2, node.Cy - radius - th * 2 - 14),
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
                foreach (var (a, b) in paretoSegments)
                {
                    if (SegmentIntersectsRect(a, b, rect)) lineCrossings++;
                }
                var cx = clamped.X + tw / 2;
                var cy = clamped.Y + th / 2;
                var dist = double.Hypot(cx - node.Cx, cy - node.Cy);
                var shiftPenalty = Math.Abs(clamped.X - cand.X) + Math.Abs(clamped.Y - cand.Y);
                var penalty = overlap * 24 + lineCrossings * 120 + shiftPenalty * 0.9 + dist * 0.08;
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
            if (gap > radius + 9)
            {
                var dx = anchorX - node.Cx;
                var dy = anchorY - node.Cy;
                canvas.Children.Add(new Line
                {
                    X1 = node.Cx + (dx / gap) * (radius + 2.5),
                    Y1 = node.Cy + (dy / gap) * (radius + 2.5),
                    X2 = anchorX, Y2 = anchorY,
                    Stroke = isSel ? color : borderSubtle,
                    StrokeThickness = 1.0, Opacity = dimmed ? 0.16 : 0.72, IsHitTestVisible = false,
                });
            }

            Canvas.SetLeft(chip, chosen.X);
            Canvas.SetTop(chip, chosen.Y);
            canvas.Children.Add(chip);
            nodeVisuals.Add((node, marker, chip, color, isSel, isPareto));
        }

        // Instant ReUI Floating Popover (full detail on demand, zero static clutter)
        var popover = CreateFloatingPopover(out var popoverBody);
        canvas.Children.Add(popover);

        void ApplyHoverFocus(ScatterNode? focused, SolidColorBrush? focusColor = null, bool focusPareto = false)
        {
            if (focused is null)
            {
                hoverVLine.Visibility = hoverHLine.Visibility = hoverPairLine.Visibility = Visibility.Collapsed;
                popover.Visibility = Visibility.Collapsed;
                foreach (var nv in nodeVisuals)
                {
                    if (!nv.IsSel) nv.Chip.BorderBrush = nv.IsPareto ? FrozenAlphaBrush(success.Color, 130) : borderSubtle;
                }
                return;
            }

            hoverVLine.X1 = hoverVLine.X2 = focused.Cx;
            hoverHLine.Y1 = hoverHLine.Y2 = focused.Cy;
            hoverVLine.Visibility = hoverHLine.Visibility = Visibility.Visible;

            if (pairLookup.TryGetValue(focused.Entry.Key, out var partner))
            {
                hoverPairLine.X1 = focused.Cx;
                hoverPairLine.Y1 = focused.Cy;
                hoverPairLine.X2 = partner.Cx;
                hoverPairLine.Y2 = partner.Cy;
                hoverPairLine.Stroke = focusColor ?? muted;
                hoverPairLine.Visibility = Visibility.Visible;
            }
            else
            {
                hoverPairLine.Visibility = Visibility.Collapsed;
            }

            foreach (var nv in nodeVisuals)
            {
                var exactNode = ReferenceEquals(nv.Node, focused);
                if (exactNode) nv.Chip.BorderBrush = nv.Color;
                else if (!nv.IsSel) nv.Chip.BorderBrush = nv.IsPareto ? FrozenAlphaBrush(success.Color, 130) : borderSubtle;
            }

            var e = focused.Entry;
            popoverBody.Children.Clear();
            popoverBody.Children.Add(new TextBlock
            {
                Text = $"{e.Model} · {e.Effort} · {(e.HasSkills ? "Con skills" : "Sin skills")}",
                FontSize = 11.8, FontWeight = FontWeights.SemiBold, Foreground = primary,
            });
            var subMeta = e.Provider + (focusPareto ? " · ★ Frontera eficiente" : "");
            popoverBody.Children.Add(new TextBlock
            {
                Text = subMeta, FontSize = 10.5, Foreground = focusPareto ? success : muted,
                Margin = new Thickness(0, 1, 0, 4),
            });

            var scoreSuffix = e.DistinctTaskCount > 1
                ? $" ({e.DistinctTaskCount} tareas · n={e.EvaluatedCount})"
                : e.SingleTaskTestTotal is > 0 && e.AvgTestsPassed.HasValue
                    ? $" ({e.AvgTestsPassed.Value.ToString("0.#", Formatters.Locale)}/{e.SingleTaskTestTotal.Value} · n={e.EvaluatedCount})"
                    : $" (n={e.EvaluatedCount})";
            popoverBody.Children.Add(PopoverMetricRow(focusColor ?? success, "Score", $"{Formatters.Percent(e.ScorePct)}{scoreSuffix}"));

            var costLabel = isApi ? "Costo API" : isWeek ? (e.WeekIsEstimated ? "Semanal (est.)" : "Cuota semanal") : "Cuota 5 h";
            var costVal = isApi
                ? (e.MedianApiCost?.FormatCompact() ?? "—")
                : isWeek
                    ? (e.WeekIsSubOnePct ? "< 1 %" : e.WeekIsEstimated ? $"~{Formatters.Percent(e.MedianWeek)}" : Formatters.Percent(e.MedianWeek))
                    : Formatters.Percent(e.Median5h);
            popoverBody.Children.Add(PopoverMetricRow(Ui.Theme("AccentPrimary"), costLabel, costVal));
            popoverBody.Children.Add(PopoverMetricRow(muted, "Tiempo mediano", e.DurationDisplay));

            if (pairLookup.TryGetValue(e.Key, out var abOther))
            {
                var baseNode = e.HasSkills ? abOther : focused;
                var skillNode = e.HasSkills ? focused : abOther;
                var dScore = skillNode.Entry.ScorePct - baseNode.Entry.ScorePct;
                var dCost = skillNode.Usage - baseNode.Usage;
                var scoreSign = Math.Abs(dScore) < 0.05 ? "0 pp" : $"{Formatters.Fixed(dScore, "+0.#;-0.#;0")} pp";
                var costSign = isApi
                    ? (Math.Abs(dCost) < 0.005 ? "$0" : $"{(dCost > 0 ? "+" : "−")}{Formatters.Money(Math.Abs(dCost))}")
                    : (Math.Abs(dCost) < 0.05 ? "0 pp" : $"{Formatters.Fixed(dCost, "+0.##;-0.##;0")} pp");
                popoverBody.Children.Add(PopoverMetricRow(success, "A/B skills", $"{scoreSign} · {costSign}"));
            }

            popoverBody.Children.Add(new TextBlock
            {
                Text = "Clic para ver las corridas",
                FontSize = 10, Foreground = muted, Margin = new Thickness(0, 5, 0, 0),
            });

            popover.Visibility = Visibility.Visible;
            PositionPopover(popover, focused.Cx, focused.Cy, width, height);
        }

        foreach (var nv in nodeVisuals)
        {
            var target = nv.Node;
            var targetColor = nv.Color;
            var targetPareto = nv.IsPareto;
            nv.Marker.MouseEnter += (_, _) => ApplyHoverFocus(target, targetColor, targetPareto);
            nv.Marker.MouseLeave += (_, _) => ApplyHoverFocus(null);
            nv.Chip.MouseEnter += (_, _) => ApplyHoverFocus(target, targetColor, targetPareto);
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
        if (rawMax <= 1.5) return (2.0, 0.5);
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
                nodes[orderedCluster[0]].Cx -= 10;
                nodes[orderedCluster[1]].Cx += 10;
            }
            else
            {
                const double sep = 12.0;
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

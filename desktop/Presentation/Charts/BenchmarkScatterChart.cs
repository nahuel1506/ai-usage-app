using System.Windows;
using System.Windows.Automation;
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
        Action<LeaderboardEntry> onSelectEntry,
        Action<string?> onHover)
    {
        canvas.Children.Clear();
        var isApi = axisMode == "api";
        var isWeek = axisMode == "week";

        var isTime = axisMode == "time";
        double? MetricValue(LeaderboardEntry entry) => BenchmarkMatrix.Metric(entry, axisMode);

        string FormatX(double v) => isApi ? Formatters.MoneyCompact(v)
            : isTime ? Formatters.Fixed(v, "0.##") : $"{Formatters.Fixed(v, "0.##")} %";

        var plotted = entries
            .Select(e => (Entry: e, Cost: MetricValue(e)))
            .Where(x => x.Entry.EvaluatedCount > 0 && x.Cost.HasValue)
            .ToArray();
        var unmeasuredCount = entries.Count(e => e.EvaluatedCount > 0 && !MetricValue(e).HasValue);

        emptyLabel.Visibility = plotted.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (plotted.Length == 0)
        {
            var axisNoun = isTime ? "duración" : isApi ? "costo API equivalente" : isWeek ? "cuota semanal" : "cuota de 5 h";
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

        const double left = 48, right = 17, top = 18, bottom = 46;
        var plotW = width - left - right;
        var plotH = height - top - bottom;
        const double xInnerPad = 20;
        const double xRightPad = 20;
        const double yTopHeadroom = 17;
        const double yBottomPad = 14;
        var innerW = Math.Max(40, plotW - xInnerPad - xRightPad);
        var innerH = Math.Max(40, plotH - yTopHeadroom - yBottomPad);

        var rawMaxX = plotted.Max(x => x.Cost!.Value);
        var (maxX, xStep) = ComputeNiceXAxis(rawMaxX, innerW, isApi);

        var minScoreRaw = plotted.Min(x => x.Entry.ScorePct);
        double minScore, yStep;
        if (minScoreRaw >= 70) { minScore = 60.0; yStep = 10.0; }
        else if (minScoreRaw >= 55) { minScore = 40.0; yStep = 15.0; }
        else if (minScoreRaw >= 30) { minScore = 20.0; yStep = 20.0; }
        else { minScore = 0.0; yStep = 25.0; }
        const double maxScore = 100.0;
        var scoreSpan = Math.Max(20.0, maxScore - minScore);

        double X(double value) => left + xInnerPad + Math.Clamp(value / maxX, 0, 1) * innerW;
        double Y(double score) => top + yTopHeadroom + Math.Clamp((maxScore - score) / scoreSpan, 0, 1) * innerH;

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
                Opacity = isEdge ? 0.95 : 0.68,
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

        // The horizontal guides are sufficient. Keep the comparison area clear.
        var xTickCount = Math.Min(12, (int)Math.Round(maxX / xStep));
        for (var t = 0; t <= xTickCount; t++)
        {
            var v = Math.Round(t * xStep, 4);
            if (v > maxX + 0.0001) break;
            var x = X(v);

            var lbl = new TextBlock
            {
                Text = FormatX(v), FontSize = 11, Foreground = muted,
                Width = 54, TextAlignment = TextAlignment.Center, IsHitTestVisible = false,
            };
            Canvas.SetLeft(lbl, x - 27);
            Canvas.SetTop(lbl, top + plotH + 7);
            canvas.Children.Add(lbl);
        }

        // Axis titles
        var yTitle = new TextBlock { Text = yAxisTitle, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = muted, IsHitTestVisible = false };
        Canvas.SetLeft(yTitle, left);
        Canvas.SetTop(yTitle, 4);
        canvas.Children.Add(yTitle);

        var xTitleText = axisMode switch
        {
            "api" => "Equivalente API (USD · tarifa estándar)",
            "time" => "Duración en minutos",
            "week" => "Cuota semanal consumida",
            _ => "Cuota de 5 h consumida",
        };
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

        // Pareto efficiency frontier: solid boundary ONLY between non-dominated points (never tangled with effort lines)
        var paretoKeys = new HashSet<string>(StringComparer.Ordinal);
        if (nodes.Length >= 1)
        {
            var pareto = new List<ScatterNode>();
            double bestScore = -1;
            foreach (var n in nodes.OrderBy(x => x.Usage).ThenByDescending(x => x.Entry.ScorePct))
            {
                if (n.Entry.ScorePct > bestScore)
                {
                    pareto.Add(n);
                    paretoKeys.Add(n.Entry.Key);
                    bestScore = n.Entry.ScorePct;
                }
                else if (pareto.Count > 0 && n.Entry.ScorePct == bestScore && n.Usage == pareto[^1].Usage)
                    paretoKeys.Add(n.Entry.Key);
            }
            if (showPareto && pareto.Count >= 2)
            {
                var paretoPts = new PointCollection();
                for (var i = 0; i < pareto.Count; i++)
                {
                    var pt = new Point(pareto[i].BaseX, pareto[i].BaseY);
                    paretoPts.Add(pt);
                }
                paretoPts.Freeze();
                canvas.Children.Add(new Polyline
                {
                    Stroke = success,
                    StrokeThickness = 1.7,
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
            Opacity = 0.55, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        var hoverHLine = new Line
        {
            X1 = left, X2 = left + plotW, Stroke = muted, StrokeThickness = 1,
            Opacity = 0.55, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        var hoverPairLine = new Line
        {
            Stroke = muted, StrokeThickness = 1.6,
            Opacity = 0.78, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        canvas.Children.Add(hoverVLine);
        canvas.Children.Add(hoverHLine);
        canvas.Children.Add(hoverPairLine);

        // A/B deltas need a unique counterpart within the same plan and tested tasks.
        var pairLookup = new Dictionary<string, ScatterNode>(StringComparer.Ordinal);
        foreach (var group in nodes.GroupBy(n => (n.Entry.PlanLabel, n.Entry.Runs[0].Attempt.Pool, n.Entry.Model, n.Entry.Effort, BenchmarkMatrix.Variant(n.Entry))))
        {
            var pair = group.ToArray();
            if (pair.Length != 2 || pair[0].Entry.HasSkills == pair[1].Entry.HasSkills) continue;
            var entriesInPair = pair.Select(n => n.Entry).ToArray();
            if (BenchmarkLeaderboardEngine.CommonTaskRuns(entriesInPair).Length != entriesInPair.Sum(e => e.TotalRuns))
                continue;
            pairLookup[pair[0].Entry.Key] = pair[1];
            pairLookup[pair[1].Entry.Key] = pair[0];
        }

        var orderedNodes = nodes.OrderBy(n => n.Entry.Key == selectedKey ? 1 : 0).ToArray();
        var nodeVisuals = new List<(ScatterNode Node, UIElement Marker, SolidColorBrush Color, bool IsPareto)>();

        foreach (var node in orderedNodes)
        {
            var entry = node.Entry;
            var seriesKey = colorByEffort ? entry.Effort : entry.Model;
            var isSel = entry.Key == selectedKey;
            var isPareto = showPareto && paretoKeys.Contains(entry.Key);
            var dimmed = highlightedSeries is not null && !string.Equals(highlightedSeries, seriesKey, StringComparison.OrdinalIgnoreCase);
            var color = seriesColors.TryGetValue(seriesKey, out var c) ? c : SeriesBrush(0);
            var radius = isSel ? 8.5 : 7.2;
            if (node.Cx != node.BaseX || node.Cy != node.BaseY)
            {
                canvas.Children.Add(new Line
                {
                    X1 = node.BaseX, Y1 = node.BaseY, X2 = node.Cx, Y2 = node.Cy,
                    Stroke = color, StrokeThickness = 1, Opacity = dimmed ? 0.2 : 0.65, IsHitTestVisible = false,
                });
            }

            // Only the active cell gets a ring. The frontier is its own visual channel.
            if (isSel)
            {
                var ringColor = color.Color;
                const double ringPad = 4;
                var halo = new Ellipse
                {
                    Width = (radius + ringPad) * 2, Height = (radius + ringPad) * 2,
                    Fill = surface,
                    Stroke = FrozenAlphaBrush(ringColor, 220),
                    StrokeThickness = 1.5, IsHitTestVisible = false,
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
                Stroke = entry.HasSkills ? surface : color,
                StrokeThickness = entry.HasSkills ? 1.4 : 2,
                Opacity = dimmed ? 0.2 : 1.0,
                Cursor = Cursors.Hand,
            };
            dot.Tag = entry.Key;
            dot.Focusable = true;
            AutomationProperties.SetName(dot, $"{entry.Model}, {entry.Effort}, {entry.SkillsLabel}, {Formatters.Percent(entry.ScorePct)}");
            dot.MouseLeftButtonUp += (_, _) => onSelectEntry(entry);
            dot.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Space)) return;
                e.Handled = true;
                onSelectEntry(entry);
            };
            Canvas.SetLeft(dot, node.Cx - radius);
            Canvas.SetTop(dot, node.Cy - radius);
            canvas.Children.Add(dot);
            nodeVisuals.Add((node, dot, color, isPareto));
        }

        AddScatterLabels(canvas, orderedNodes, selectedKey, left, top, plotW, plotH, highlightedSeries, colorByEffort);

        var popover = CreateFloatingPopover(out var popoverBody);
        canvas.Children.Add(popover);

        void ApplyHoverFocus(ScatterNode? focused, SolidColorBrush? focusColor = null, bool focusPareto = false)
        {
            onHover(focused?.Entry.Key);
            if (focused is null)
            {
                hoverVLine.Visibility = hoverHLine.Visibility = hoverPairLine.Visibility = Visibility.Collapsed;
                popover.Visibility = Visibility.Collapsed;
                return;
            }

            hoverVLine.X1 = hoverVLine.X2 = focused.BaseX;
            hoverHLine.Y1 = hoverHLine.Y2 = focused.BaseY;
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

            var e = focused.Entry;
            popoverBody.Children.Clear();
            popoverBody.Children.Add(new TextBlock
            {
                Text = $"{e.Model} · {e.Effort} · {(e.HasSkills ? "Con skills" : "Sin skills")}",
                FontSize = 11.8, FontWeight = FontWeights.SemiBold, Foreground = primary,
            });
            var subMeta = e.PlanLabel + (focusPareto ? " · Frontera eficiente" : "");
            popoverBody.Children.Add(new TextBlock
            {
                Text = subMeta, FontSize = 11, Foreground = focusPareto ? success : muted,
                Margin = new Thickness(0, 1, 0, 4),
            });

            var scoreSuffix = e.DistinctTaskCount > 1
                ? $" ({e.DistinctTaskCount} tareas · n={e.EvaluatedCount})"
                : e.SingleTaskTestTotal is > 0 && e.AvgTestsPassed.HasValue
                    ? $" ({e.AvgTestsPassed.Value.ToString("0.#", Formatters.Locale)}/{e.SingleTaskTestTotal.Value} · n={e.EvaluatedCount})"
                    : $" (n={e.EvaluatedCount})";
            popoverBody.Children.Add(PopoverMetricRow(focusColor ?? success, "Aciertos", $"{Formatters.Percent(e.ScorePct)}{scoreSuffix}"));

            if (!isTime)
            {
                var costLabel = isApi ? "Equivalente API" : isWeek ? "Cuota semanal" : "Cuota 5 h";
                var costVal = isApi ? e.MedianApiCost?.FormatCompact() ?? "—" : Formatters.Percent(MetricValue(e));
                popoverBody.Children.Add(PopoverMetricRow(Ui.Theme("AccentPrimary"), costLabel, costVal));
            }
            if (e.MedianDurationMs > 0)
                popoverBody.Children.Add(PopoverMetricRow(muted, e.TotalRuns == 1 ? "Tiempo" : "Tiempo mediano", e.DurationDisplay));

            if (pairLookup.TryGetValue(e.Key, out var abOther))
            {
                var baseNode = e.HasSkills ? abOther : focused;
                var skillNode = e.HasSkills ? focused : abOther;
                var dScore = skillNode.Entry.ScorePct - baseNode.Entry.ScorePct;
                var dCost = skillNode.Usage - baseNode.Usage;
                var scoreSign = Math.Abs(dScore) < 0.05 ? "0 pp" : $"{Formatters.Fixed(dScore, "+0.#;-0.#;0")} pp";
                var costSign = isTime ? $"{Formatters.Fixed(dCost * 60, "+0.#;-0.#;0")} s" : isApi
                    ? (Math.Abs(dCost) < 0.005 ? "$0" : $"{(dCost > 0 ? "+" : "−")}{Formatters.Money(Math.Abs(dCost))}")
                    : (Math.Abs(dCost) < 0.05 ? "0 pp" : $"{Formatters.Fixed(dCost, "+0.##;-0.##;0")} pp");
                popoverBody.Children.Add(PopoverMetricRow(success, "A/B skills", $"{scoreSign} · {costSign}"));
            }

            popoverBody.Children.Add(new TextBlock
            {
                Text = e.Key == selectedKey ? "Configuración seleccionada" : "Clic para seleccionar en la matriz",
                FontSize = 11, Foreground = muted, Margin = new Thickness(0, 5, 0, 0),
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
            nv.Marker.GotKeyboardFocus += (_, _) => ApplyHoverFocus(target, targetColor, targetPareto);
            nv.Marker.LostKeyboardFocus += (_, _) => ApplyHoverFocus(null);
        }
        ApplyHoverFocus(null);
    }

    internal static void HighlightBenchmarkPoint(Canvas canvas, string? key)
    {
        foreach (var dot in canvas.Children.OfType<Ellipse>().Where(e => e.Tag is string))
        {
            dot.RenderTransformOrigin = new Point(0.5, 0.5);
            dot.RenderTransform = (string)dot.Tag == key ? new ScaleTransform(1.28, 1.28) : Transform.Identity;
        }
    }

    private static (double MaxVal, double Step) ComputeNiceXAxis(double rawMax, double width, bool api)
    {
        if (rawMax <= 0) return (1, 0.25);
        int intervals = Math.Clamp((int)(width / (api ? 74 : 62)), 2, 9);
        var unit = rawMax / intervals;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(unit)));
        var factor = unit / magnitude;
        var step = (factor <= 1 ? 1 : factor <= 2 ? 2 : factor <= 2.5 ? 2.5 : factor <= 5 ? 5 : 10) * magnitude;
        step = Math.Max(api ? 0.0001 : 0.01, step);
        return (Math.Ceiling(rawMax / step) * step, step);
    }

    private static void AddScatterLabels(Canvas canvas, ScatterNode[] nodes, string? selectedKey,
        double left, double top, double plotWidth, double plotHeight, string? focusedSeries, bool byEffort)
    {
        var plot = new Rect(left, top, plotWidth, plotHeight);
        var occupied = nodes.Select(n => new Rect(n.Cx - 14, n.Cy - 14, 28, 28)).ToList();
        var frontier = canvas.Children.OfType<Polyline>().FirstOrDefault()?.Points;
        bool CrossesFrontier(Rect label)
        {
            if (frontier is null) return false;
            for (int i = 1; i < frontier.Count; i++)
            {
                var a = frontier[i - 1];
                var b = frontier[i];
                if (a.X > label.Right || b.X < label.Left) continue;
                var slope = (b.Y - a.Y) / Math.Max(0.001, b.X - a.X);
                var y1 = a.Y + (Math.Max(a.X, label.Left) - a.X) * slope;
                var y2 = a.Y + (Math.Min(b.X, label.Right) - a.X) * slope;
                if (Math.Min(y1, y2) < label.Bottom + 1 && Math.Max(y1, y2) > label.Top - 1) return true;
            }
            return false;
        }
        foreach (var n in nodes.Reverse().Take(18))
        {
            var e = n.Entry;
            bool chosen = e.Key == selectedKey;
            if (!chosen && focusedSeries is not null && (byEffort ? e.Effort : e.Model) != focusedSeries) continue;
            var label = new TextBlock
            {
                Text = $"{e.Model} · {e.Effort}" + (e.HasSkills ? " + skills" : ""),
                FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Ui.Theme(chosen ? "AccentPrimary" : "TextPrimary"), FontSize = 11.5,
                IsHitTestVisible = false, Padding = new Thickness(2, 0, 2, 0),
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = label.DesiredSize;
            var x = n.Cx;
            var y = n.Cy;
            Point[] places =
            [
                new(x + 17, y - size.Height / 2), new(x - size.Width - 17, y - size.Height / 2),
                new(x - size.Width / 2, y - size.Height - 16), new(x - size.Width / 2, y + 16),
                new(x - size.Width - 15, y + 11), new(x + 15, y + 11),
                new(x - size.Width - 8, y + 20), new(x - size.Width - 8, y - 20 - size.Height),
                new(x + 8, y + 20), new(x + 8, y - size.Height - 20),
                new(x - size.Width, y + 32), new(x, y + 32),
            ];
            foreach (var point in places)
            {
                var bounds = new Rect(point, size);
                if (!plot.Contains(bounds) || occupied.Any(r => r.IntersectsWith(bounds)) || CrossesFrontier(bounds)) continue;
                Canvas.SetLeft(label, point.X);
                Canvas.SetTop(label, point.Y);
                canvas.Children.Add(label);
                occupied.Add(bounds);
                break;
            }
        }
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

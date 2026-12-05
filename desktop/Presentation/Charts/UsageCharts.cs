using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AIUsage.Core.Formatting;
using AIUsage.Core.Json;
using AIUsage.Core.Models;
using AIUsage.Modules.Analytics;
using AIUsage.Modules.Collection;
using AIUsage.Presentation.Shared;

namespace AIUsage.Presentation.Charts;

internal static partial class ChartRenderer
{
    internal static void DrawContextImpactChart(Canvas canvas, TextBlock emptyLabel, TextBlock insightLabel, IEnumerable<JsonElement> buckets)
    {
        canvas.Children.Clear();
        var list = buckets.ToArray();
        var maxAvg = list.Length > 0 ? list.Max(b => b.Number("avgCostUsd") ?? 0) : 0;
        emptyLabel.Visibility = maxAvg <= 0 ? Visibility.Visible : Visibility.Collapsed;
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;

        insightLabel.Text = "Rangos de tamaño en tokens de contexto.";

        if (maxAvg <= 0 || width < 140 || height < 80) return;

        var gridBrush = Ui.Theme("ChartGrid");
        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");

        const double left = 55, rightPad = 12, top = 23, bottom = 39;
        var plotW = width - left - rightPad;
        var plotH = height - top - bottom;

        for (var step = 0; step <= 2; step++)
        {
            var val = maxAvg * step / 2.0;
            var y = top + plotH * (1 - step / 2.0);
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = width - rightPad, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = step == 0 ? null : DashedStroke,
            });
            var yl = new TextBlock { Text = Formatters.Money(val), Foreground = muted, FontSize = 11 };
            Canvas.SetLeft(yl, 0);
            Canvas.SetTop(yl, y - 7);
            canvas.Children.Add(yl);
        }

        var slotW = plotW / list.Length;
        var barW = Math.Clamp(slotW * 0.52, 24, 62);
        var apiBrush = Ui.Theme("AccentPurple");

        for (var i = 0; i < list.Length; i++)
        {
            var b = list[i];
            var avg = b.Number("avgCostUsd") ?? 0;
            var prompts = b.Count("prompts") ?? 0;
            var avgSteps = b.Number("avgSteps");
            var mult = b.Number("multiplier");
            var cx = left + slotW * i + slotW / 2;

            if (avg > 0)
            {
                var bh = Math.Max(4, plotH * (avg / maxAvg));
                var yBar = top + plotH - bh;
                var rect = new Border
                {
                    Width = barW, Height = bh, Background = apiBrush,
                    CornerRadius = new CornerRadius(6, 6, 2, 2),
                    ToolTip = $"{b.Text("label")} ({b.Text("subtitle")})\nEquivalente API: {Formatters.Money(avg)} por prompt\n{Formatters.Number(prompts)} prompts · {avgSteps?.ToString("0.#", Formatters.Locale) ?? "—"} pasos/prompt"
                        + (mult.HasValue ? $"\n{mult.Value.ToString("0.#", Formatters.Locale)}× sobre el rango base" : ""),
                };
                Canvas.SetLeft(rect, cx - barW / 2);
                Canvas.SetTop(rect, yBar);
                canvas.Children.Add(rect);

                var topLbl = new TextBlock
                {
                    Text = Formatters.Money(avg) + (mult is > 1.1 ? $" ({mult.Value.ToString("0.#", Formatters.Locale)}×)" : ""),
                    FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = primary,
                    Width = slotW, TextAlignment = TextAlignment.Center,
                };
                Canvas.SetLeft(topLbl, cx - slotW / 2);
                Canvas.SetTop(topLbl, yBar - 17);
                canvas.Children.Add(topLbl);
            }

            var xLbl = new TextBlock
            {
                Text = $"{b.Text("label")}\n({prompts})", FontSize = 11, Foreground = muted,
                Width = slotW, TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(xLbl, cx - slotW / 2);
            Canvas.SetTop(xLbl, top + plotH + 5);
            canvas.Children.Add(xLbl);
        }
    }

    internal static void DrawEffortComparisonChart(Canvas canvas, TextBlock emptyLabel, TextBlock insightLabel, IEnumerable<JsonElement> rows,
        QuotaAvailability quota = default)
    {
        canvas.Children.Clear();
        var list = rows.Where(r => (r.Number("avgCostPerPromptUsd") ?? 0) > 0).ToArray();
        emptyLabel.Visibility = list.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        insightLabel.Text = "Cada nivel reúne distintos modelos y tipos de tarea.";

        if (list.Length == 0) return;
        var maxVal = Math.Max(0.0001, list.Max(r => r.Number("avgCostPerPromptUsd") ?? 0));
        var apiBrush = Ui.Theme("AccentPurple");
        var barRows = list.Select(r =>
        {
            var effRaw = r.Text("effort");
            var label = Formatters.EffortLabel(effRaw);
            var avg = r.Number("avgCostPerPromptUsd") ?? 0;
            var steps = r.Number("avgStepsPerPrompt");
            var mult = r.Number("multiplier");
            var drop5h = r.Number("avg5hDropPp");
            var dropWeek = r.Number("avgWeekDropPp");
            var tip = $"Esfuerzo: {label}\nEquivalente API: {Formatters.Money(avg)} por prompt"
                + (mult.HasValue ? $" ({mult.Value.ToString("0.#", Formatters.Locale)}×)" : "")
                + $"\nPrompts: {Formatters.Number(r.Count("prompts"))} · Pasos prom.: {steps?.ToString("0.#", Formatters.Locale) ?? "—"}/prompt"
                + (quota.HasFiveHours && drop5h.HasValue ? $"\nCuota 5 h prom.: -{Formatters.Percent(drop5h)}/prompt" : "")
                + (quota.HasWeekly && dropWeek.HasValue ? $"\nCuota semanal prom.: -{Formatters.Percent(dropWeek)}/prompt" : "");
            var valText = Formatters.Money(avg)
                + (mult is > 1.1 ? $" ({mult.Value.ToString("0.#", Formatters.Locale)}×)" : "");
            return new HorizontalBarRow(label, avg / maxVal, valText, tip, apiBrush);
        }).ToArray();

        DrawHorizontalComparisonBars(canvas, barRows, labelW: 112, valueW: 110, maxRowH: 36, labelFontSize: 12, FontWeights.Medium, 8, 8);
    }

    internal static void DrawModelComparisonChart(Canvas canvas, TextBlock emptyLabel, IEnumerable<JsonElement> rows, string metric,
        QuotaAvailability quota = default)
    {
        canvas.Children.Clear();
        double? MetricValue(JsonElement r) => metric switch
        {
            "avgTurn" => r.Number("avgCostPerTurnUsd"),
            "drop5h" => quota.HasFiveHours ? r.Number("avg5hDropPp") : null,
            "dropWeek" => quota.HasWeekly ? r.Number("avgWeekDropPp") : null,
            _ => r.Number("usd"),
        };

        string FormatMetric(double v) => metric switch
        {
            "avgTurn" => Formatters.Money(v) + "/prompt",
            "drop5h" or "dropWeek" => Formatters.Percent(v),
            _ => Formatters.Money(v),
        };

        var quotaMetric = metric is "drop5h" or "dropWeek";
        var items = rows
            .Select(r => (Row: r, Val: MetricValue(r)))
            .Where(x => x.Val is > 0 || (quotaMetric && x.Val == 0))
            .OrderByDescending(x => x.Val!.Value)
            .Take(8)
            .ToArray();

        const double rowHeight = 27, padding = 5;
        var height = Math.Max(34, items.Length * rowHeight + padding * 2);
        if (canvas.Height != height) canvas.Height = height;
        emptyLabel.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Length == 0) return;

        var maxVal = Math.Max(0.0001, items.Max(x => x.Val!.Value));
        var color = Ui.Theme(metric switch
        {
            "drop5h" => "AccentPrimary",
            "dropWeek" => "AccentSecondary",
            _ => "AccentPurple",
        });
        var barRows = items.Select(x =>
        {
            var (row, val) = x;
            var model = row.Text("model") ?? "—";
            var effRaw = row.Text("effort");
            var eff = effRaw == "unspecified" || string.IsNullOrEmpty(effRaw) ? "" : $" ({Formatters.EffortLabel(effRaw)})";
            var fullLabel = model + eff;
            var tip = $"{fullLabel}\nEquivalente API: {Formatters.Money(row.Number("usd"))} · {Formatters.Money(row.Number("avgCostPerTurnUsd"))}/prompt\n"
                + $"Prompts: {Formatters.Number(row.Count("turns"))} · Pasos prom.: {row.Number("avgStepsPerTurn")?.ToString("0.#", Formatters.Locale) ?? "—"}/prompt\n"
                + $"Caché: {Formatters.Percent(row.Number("cacheHitRatePct"))}"
                + (quota.HasFiveHours && row.Number("avg5hDropPp") is { } d5 ? $"\nCuota 5 h: {Formatters.Percent(d5)}/prompt ({row.Count("measured5hTurns")} medidos)" : "")
                + (quota.HasWeekly && row.Number("avgWeekDropPp") is { } dw ? $"\nCuota semanal: {Formatters.Percent(dw)}/prompt ({row.Count("measuredWeekTurns")} medidos)" : "");
            return new HorizontalBarRow(fullLabel, val!.Value / maxVal, FormatMetric(val.Value), tip, color);
        }).ToArray();

        DrawHorizontalComparisonBars(canvas, barRows, labelW: 195, valueW: 104, maxRowH: rowHeight, labelFontSize: 11.5, FontWeights.Normal, padding, padding);
    }

    internal static void DrawQuotaBlocksChart(
        Canvas canvas, TextBlock emptyLabel, Panel legendHost, IEnumerable<JsonElement> blocks,
        int minutes, string? selectedKey, bool projectScoped, Action<JsonElement> onSelectBlock)
    {
        canvas.Children.Clear();
        var recentFirst = QuotaHierarchyService.RecentFirst(blocks).ToArray();
        emptyLabel.Visibility = recentFirst.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (recentFirst.Length == 0)
        {
            legendHost.Children.Clear();
            legendHost.Visibility = Visibility.Collapsed;
            return;
        }

        legendHost.Visibility = Visibility.Visible;
        Ui.RenderTimelineLegend(legendHost, scopedToSubset: projectScoped,
            "Orden antiguo → actual · Clic en una barra para inspeccionar abajo");

        var plotW = canvas.ActualWidth - 56;
        if (plotW < 84 || canvas.ActualHeight < 80) return;

        var capacity = Math.Clamp((int)(plotW / 54), 5, 28);
        var slice = recentFirst.Take(capacity).ToArray();
        if (selectedKey is not null && !slice.Any(b => QuotaHierarchyService.WindowKey(b, minutes) == selectedKey))
        {
            var selected = recentFirst.FirstOrDefault(b => QuotaHierarchyService.WindowKey(b, minutes) == selectedKey);
            if (selected.ValueKind == JsonValueKind.Object) slice[^1] = selected;
        }

        var weekly = minutes == 10080;
        var ordered = QuotaHierarchyService.ChronoOrder(slice).ToArray();
        var specs = ordered.Select(block =>
        {
            var used = block.Number("usedPct");
            var active = QuotaHierarchyService.IsCurrent(block);
            var key = QuotaHierarchyService.WindowKey(block, minutes);
            var pool = block.Text("pool");
            var start = block.Date("startsAt")?.ToLocalTime();
            var end = block.Date("endsAt")?.ToLocalTime();
            var range = weekly ? QuotaHierarchyService.FormatShortWeekRange(start, end) : QuotaHierarchyService.Format5hRange(start, end);
            var poolLabel = Ui.PoolLabel(pool);
            var usage = used.HasValue ? $"{Formatters.Percent(used)} {(projectScoped ? "medido" : "usado")}" : "Sin baja medida";
            var exactPp = block.Number("exactPp") ?? 0;
            var partialPp = block.Number("partialPp") ?? 0;
            var accountPct = projectScoped ? block.Number("accountUsedPct") : used;

            var tip = new List<string> { $"{range} · {poolLabel}" + (active ? " · En curso" : ""), usage };
            if (projectScoped && accountPct.HasValue)
                tip.Add($"Total de la cuenta · {Formatters.Percent(accountPct)} usado");
            if (used.HasValue || exactPp > 0 || partialPp > 0)
            {
                tip.Add($"Exactos medidos: {Formatters.Percent(exactPp)} · Parciales: {Formatters.Percent(partialPp)}");
                if (!projectScoped) tip.Add($"Sin aislar / otros: {Formatters.Percent(block.Number("unassignedPp"))}");
            }

            return new TimelineBarSpec(
                key, pool, block.Date("startsAt"), active, key == selectedKey,
                PrimaryPct: used, AccountPct: accountPct, ExactPp: exactPp, PartialPp: partialPp,
                Tooltip: string.Join("\n", tip),
                AutomationName: $"{range} · {usage}",
                OnClick: () => onSelectBlock(block));
        }).ToArray();

        DrawQuotaTimelineChart(canvas, specs, weekly, scopedToSubset: projectScoped);
    }

    internal sealed record ChatTimelineBar(
        string Key,
        string Label,
        DateTimeOffset? StartsAt,
        DateTimeOffset? EndsAt,
        string? Pool,
        bool Active,
        double? ChatDropPp,
        double ExactPp,
        double PartialPp,
        double? AccountUsedPct,
        long Prompts,
        long Measured,
        long Partial,
        string? WeeklySummary);

    internal static void DrawChatQuotaBlocksChart(
        Canvas canvas,
        TextBlock emptyLabel,
        Panel legendHost,
        IReadOnlyList<ChatTimelineBar> bars,
        bool weekly,
        string? selectedKey,
        Action<string> onSelectKey)
    {
        canvas.Children.Clear();
        emptyLabel.Visibility = bars.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (bars.Count == 0)
        {
            legendHost.Children.Clear();
            legendHost.Visibility = Visibility.Collapsed;
            return;
        }

        legendHost.Visibility = Visibility.Visible;
        Ui.RenderTimelineLegend(legendHost, scopedToSubset: true,
            "Orden antiguo → actual · Clic en una barra para filtrar prompts");

        var plotW = canvas.ActualWidth - 56;
        if (plotW < 84 || canvas.ActualHeight < 80) return;

        var capacity = Math.Clamp((int)(plotW / 58), 4, 24);
        var recentFirst = bars
            .OrderByDescending(b => b.Active)
            .ThenByDescending(b => b.StartsAt ?? DateTimeOffset.MinValue)
            .ToArray();
        var slice = recentFirst.Take(capacity).ToArray();
        if (selectedKey is not null && !slice.Any(b => b.Key == selectedKey))
        {
            var match = recentFirst.FirstOrDefault(b => b.Key == selectedKey);
            if (match is not null) slice[^1] = match;
        }

        var ordered = slice
            .OrderBy(b => b.Active ? 1 : 0)
            .ThenBy(b => b.StartsAt ?? DateTimeOffset.MinValue)
            .ToArray();

        var specs = ordered.Select(bar =>
        {
            var selected = bar.Key == selectedKey;
            var tipLines = new List<string>
            {
                bar.Label + (bar.Active ? " · En curso" : ""),
                bar.ChatDropPp is > 0 ? $"Este chat bajó: {Formatters.Percent(bar.ChatDropPp)}"
                    : bar.ChatDropPp == 0 ? "Este chat: 0 % observado" : "Este chat: sin baja medida",
            };
            if (bar.ExactPp > 0 || bar.PartialPp > 0)
                tipLines.Add($"Exactos medidos: {Formatters.Percent(bar.ExactPp)} · Parciales: {Formatters.Percent(bar.PartialPp)}");
            if (!string.IsNullOrEmpty(bar.WeeklySummary)) tipLines.Add(bar.WeeklySummary);
            if (bar.AccountUsedPct.HasValue) tipLines.Add($"Total de la cuenta en esta ventana: {Formatters.Percent(bar.AccountUsedPct)}");
            tipLines.Add($"{Formatters.Number(bar.Prompts)} {(bar.Prompts == 1 ? "prompt" : "prompts")} ({Formatters.Number(bar.Measured)} medidos"
                + (bar.Partial > 0 ? $", {Formatters.Number(bar.Partial)} parciales" : "") + ")");
            tipLines.Add(selected ? "Clic para volver a ver todo el chat." : "Clic para filtrar los prompts de esta ventana.");

            return new TimelineBarSpec(
                bar.Key, bar.Pool, bar.StartsAt, bar.Active, selected,
                PrimaryPct: bar.ChatDropPp, AccountPct: bar.AccountUsedPct, ExactPp: bar.ExactPp, PartialPp: bar.PartialPp,
                Tooltip: string.Join("\n", tipLines),
                AutomationName: bar.Label,
                OnClick: () => onSelectKey(bar.Key));
        }).ToArray();

        DrawQuotaTimelineChart(canvas, specs, weekly, scopedToSubset: true);
    }

    internal static void DrawCostBarChart(Canvas canvas, TextBlock emptyLabel, JsonElement period)
    {
        canvas.Children.Clear();
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        var buckets = period.Rows("series").ToArray();
        var maxUsd = buckets.Length > 0 ? buckets.Max(b => b.Number("usd") ?? 0) : 0;
        emptyLabel.Visibility = maxUsd <= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (maxUsd <= 0 || width < 100 || height < 60) return;

        var gridBrush = Ui.Theme("ChartGrid");
        var mutedBrush = Ui.Theme("TextMuted");
        var barBrush = Ui.Theme("AccentPrimary");

        const double left = 46, rightPad = 10, top = 12, bottom = 24;
        var plotW = width - left - rightPad;
        var plotH = height - top - bottom;

        for (var step = 0; step <= 3; step++)
        {
            var val = maxUsd * step / 3.0;
            var y = top + plotH * (1 - step / 3.0);
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = width - rightPad, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = step == 0 ? null : DashedStroke,
            });
            var lbl = new TextBlock { Text = Formatters.Money(val), Foreground = mutedBrush, FontSize = 11 };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, y - 7);
            canvas.Children.Add(lbl);
        }

        var slotW = plotW / buckets.Length;
        var barW = Math.Clamp(slotW * 0.62, 4, 28);
        var labelStep = buckets.Length <= 8 ? 1 : buckets.Length <= 24 ? 4 : 5;

        for (var i = 0; i < buckets.Length; i++)
        {
            var b = buckets[i];
            var usd = b.Number("usd") ?? 0;
            var reqs = b.Count("requests") ?? 0;
            var label = b.Text("label") ?? "";
            var cx = left + slotW * i + slotW / 2;

            if (usd > 0)
            {
                var bh = Math.Max(3, plotH * (usd / maxUsd));
                var rect = new Border
                {
                    Width = barW, Height = bh, Background = barBrush,
                    CornerRadius = new CornerRadius(4, 4, 1, 1),
                    ToolTip = $"{label} · {Formatters.Money(usd)}\n{Formatters.Number(reqs)} pasos del modelo",
                };
                Canvas.SetLeft(rect, cx - barW / 2);
                Canvas.SetTop(rect, top + plotH - bh);
                canvas.Children.Add(rect);
            }

            if (i % labelStep == 0 || i == buckets.Length - 1)
            {
                var xl = new TextBlock { Text = label, Foreground = mutedBrush, FontSize = 11 };
                Canvas.SetLeft(xl, cx - 12);
                Canvas.SetTop(xl, height - 16);
                canvas.Children.Add(xl);
            }
        }
    }

    internal static void DrawQuotaChart(Canvas canvas, TextBlock emptyLabel, ProviderState state)
    {
        canvas.Children.Clear();
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        var pool = state.PrimaryQuotaPool;
        var quota = state.QuotaFor(pool);
        double? Val1(QuotaSample sample) => quota.HasFiveHours ? sample.Left(300, pool) : null;
        double? Val2(QuotaSample sample) => quota.HasWeekly ? sample.Left(10080, pool) : null;

        var rows = state.Samples.Where(s => Val1(s).HasValue || Val2(s).HasValue).OrderBy(s => s.At).ToArray();
        emptyLabel.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Length == 0 || width < 80 || height < 60) return;

        var primaryBrush = Ui.ThemeSolid("AccentPrimary");
        var secondaryBrush = Ui.ThemeSolid("AccentSecondary");
        var gridBrush = Ui.Theme("ChartGrid");
        var mutedBrush = Ui.Theme("TextMuted");

        const double left = 38, top = 10, bottom = 24;
        var right = width - 10;
        var plotHeight = height - top - bottom;
        var span = (rows[^1].At - rows[0].At).TotalSeconds;
        double X(QuotaSample s) => span > 0 ? left + (right - left) * (s.At - rows[0].At).TotalSeconds / span : (left + right) / 2;
        double Y(double v) => top + (100 - v) * plotHeight / 100;

        for (var level = 0; level <= 100; level += 25)
        {
            var y = Y(level);
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = right, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = level == 0 ? null : DashedStroke,
            });
            Label($"{level}%", 0, y - 7);
        }
        Label(Formatters.LocalTime(rows[0].At), left, height - 16);
        if (span > 0 && width > 300) Label(Formatters.LocalTime(rows[^1].At), right - 92, height - 16);

        if (quota.HasWeekly) Series(Val2, 10080, secondaryBrush, withFill: !quota.HasFiveHours);
        if (quota.HasFiveHours) Series(Val1, 300, primaryBrush, withFill: true);

        void Label(string text, double x, double y)
        {
            var lbl = new TextBlock { Text = text, Foreground = mutedBrush, FontSize = 11 };
            Canvas.SetLeft(lbl, x);
            Canvas.SetTop(lbl, y);
            canvas.Children.Add(lbl);
        }

        void Series(Func<QuotaSample, double?> getter, int minutes, SolidColorBrush color, bool withFill)
        {
            var baselineY = Y(0);
            var fillBrush = withFill ? MakeAreaGradient(color.Color) : null;
            (QuotaSample Row, double Y, DateTimeOffset? Reset)? prior = null;

            foreach (var row in rows)
            {
                if (getter(row) is not { } value) { prior = null; continue; }
                var x = X(row);
                var y = Y(value);
                var reset = row.Window(minutes, pool).Date("resetsAt");
                var canConnect = prior is { } from &&
                    (reset is null || from.Reset is null || (Math.Abs((reset.Value - from.Reset.Value).TotalSeconds) <= 2 && (row.At - from.Row.At).TotalMinutes <= 5));
                if (canConnect && prior is { } p)
                {
                    var x0 = X(p.Row);
                    if (fillBrush is not null)
                    {
                        var polyPts = new PointCollection { new(x0, baselineY), new(x0, p.Y), new(x, p.Y), new(x, y), new(x, baselineY) };
                        polyPts.Freeze();
                        canvas.Children.Add(new Polygon { Fill = fillBrush, Points = polyPts });
                    }
                    var linePts = new PointCollection { new(x0, p.Y), new(x, p.Y), new(x, y) };
                    linePts.Freeze();
                    canvas.Children.Add(new Polyline { Stroke = color, StrokeThickness = 2.2, Points = linePts });
                }
                var dot = new Ellipse { Width = 5.5, Height = 5.5, Fill = color, ToolTip = $"{Formatters.LocalTime(row.At)} · {Formatters.Percent(value)}" };
                Canvas.SetLeft(dot, x - 2.75);
                Canvas.SetTop(dot, y - 2.75);
                canvas.Children.Add(dot);
                prior = (row, y, reset);
            }
        }
    }
}

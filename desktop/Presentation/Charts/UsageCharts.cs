using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Charts;

internal static partial class ChartRenderer
{
    internal static void DrawContextImpactChart(Canvas canvas, TextBlock emptyLabel, TextBlock insightLabel, IEnumerable<JsonElement> buckets, string mode = "api")
    {
        canvas.Children.Clear();
        var list = buckets.ToArray();
        double MetricVal(JsonElement b) => mode switch
        {
            "5h" => b.Number("avg5hDropPp") ?? 0,
            "week" => b.Number("avgWeekDropPp") ?? 0,
            _ => b.Number("avgCostUsd") ?? 0,
        };
        string FormatVal(double v) => mode == "api" ? Formatters.Money(v) : Formatters.Percent(v);

        var maxAvg = list.Length > 0 ? list.Max(MetricVal) : 0;
        emptyLabel.Visibility = maxAvg <= 0 ? Visibility.Visible : Visibility.Collapsed;
        emptyLabel.Text = mode == "5h" ? "Sin prompts medidos en cuota de 5 h."
            : mode == "week" ? "Sin prompts medidos en cuota semanal."
            : "Sin prompts con tarifa disponible.";
        insightLabel.Text = "";
        insightLabel.Visibility = Visibility.Collapsed;

        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (maxAvg <= 0 || width < 140 || height < 80) return;

        var gridBrush = Ui.Theme("ChartGrid");
        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");
        var colorKey = mode == "week" ? "AccentSecondary" : "AccentPrimary";
        var accentSolid = Ui.ThemeSolid(colorKey);
        var hoverBand = FrozenAlphaBrush(accentSolid.Color, ThemeManager.IsDark ? (byte)24 : (byte)16);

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
                Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = step == 0 ? null : DashedStroke, IsHitTestVisible = false,
            });
            var yl = new TextBlock { Text = FormatVal(val), Foreground = muted, FontSize = 11, IsHitTestVisible = false };
            Canvas.SetLeft(yl, 0);
            Canvas.SetTop(yl, y - 7);
            canvas.Children.Add(yl);
        }

        var slotW = plotW / list.Length;
        var barW = Math.Clamp(slotW * 0.48, 22, 54);
        var barFill = MakeBarGradient(accentSolid.Color);
        var popover = CreateFloatingPopover(out var popoverBody);

        for (var i = 0; i < list.Length; i++)
        {
            var b = list[i];
            var avg = MetricVal(b);
            var prompts = b.Count("prompts") ?? 0;
            var avgSteps = b.Number("avgSteps");
            var mult = mode == "api" ? b.Number("multiplier") : null;
            var cx = left + slotW * i + slotW / 2;

            var hit = new Border
            {
                Width = Math.Max(18, slotW - 4), Height = plotH + 20,
                Background = Brushes.Transparent, CornerRadius = new CornerRadius(6),
            };
            Canvas.SetLeft(hit, left + slotW * i + 2);
            Canvas.SetTop(hit, top - 16);
            canvas.Children.Add(hit);

            var yBar = top + plotH;
            if (avg > 0)
            {
                var bh = Math.Max(4, plotH * (avg / maxAvg));
                yBar = top + plotH - bh;
                var rect = new Border
                {
                    Width = barW, Height = bh, Background = barFill,
                    CornerRadius = new CornerRadius(6, 6, 2, 2), IsHitTestVisible = false,
                };
                Canvas.SetLeft(rect, cx - barW / 2);
                Canvas.SetTop(rect, yBar);
                canvas.Children.Add(rect);

                var topLbl = new TextBlock
                {
                    Text = FormatVal(avg) + (mult is > 1.1 ? $" ({mult.Value.ToString("0.#", Formatters.Locale)}×)" : ""),
                    FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = primary,
                    Width = slotW, TextAlignment = TextAlignment.Center, IsHitTestVisible = false,
                };
                Canvas.SetLeft(topLbl, cx - slotW / 2);
                Canvas.SetTop(topLbl, yBar - 17);
                canvas.Children.Add(topLbl);
            }

            var xLbl = new TextBlock
            {
                Text = $"{b.Text("label")}\n({prompts})", FontSize = 11, Foreground = muted,
                Width = slotW, TextAlignment = TextAlignment.Center, IsHitTestVisible = false,
            };
            Canvas.SetLeft(xLbl, cx - slotW / 2);
            Canvas.SetTop(xLbl, top + plotH + 5);
            canvas.Children.Add(xLbl);

            // Calm local hover with instant popover (never dims sibling bars)
            var title = $"{b.Text("label")} ({b.Text("subtitle")})";
            var metricLabel = mode == "5h" ? "Cuota 5 h / prompt" : mode == "week" ? "Semanal / prompt" : "Equiv. API / prompt";
            var anchorY = yBar;
            hit.MouseEnter += (_, _) =>
            {
                hit.Background = hoverBand;
                popoverBody.Children.Clear();
                popoverBody.Children.Add(new TextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = primary });
                popoverBody.Children.Add(PopoverMetricRow(accentSolid, metricLabel, avg > 0 ? FormatVal(avg) : "—"));
                popoverBody.Children.Add(PopoverMetricRow(muted, "Prompts · pasos", $"{Formatters.Number(prompts)} · {avgSteps?.ToString("0.#", Formatters.Locale) ?? "—"}/prompt"));
                popover.Visibility = Visibility.Visible;
                PositionPopover(popover, cx, anchorY, width, height);
            };
            hit.MouseLeave += (_, _) =>
            {
                hit.Background = Brushes.Transparent;
                popover.Visibility = Visibility.Collapsed;
            };
        }

        canvas.Children.Add(popover);
    }

    internal static void DrawEffortComparisonChart(Canvas canvas, TextBlock emptyLabel, TextBlock insightLabel, IEnumerable<JsonElement> rows,
        QuotaAvailability quota = default, string mode = "api")
    {
        canvas.Children.Clear();
        double MetricVal(JsonElement r) => mode switch
        {
            "5h" => quota.HasFiveHours ? (r.Number("avg5hDropPp") ?? 0) : 0,
            "week" => quota.HasWeekly ? (r.Number("avgWeekDropPp") ?? 0) : 0,
            _ => r.Number("avgCostPerPromptUsd") ?? 0,
        };
        string FormatVal(double v) => mode == "api" ? Formatters.Money(v) : Formatters.Percent(v);

        var list = rows.Where(r => MetricVal(r) > 0).ToArray();
        emptyLabel.Visibility = list.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        emptyLabel.Text = mode == "5h" ? "Sin prompts con esfuerzo medidos en 5 h."
            : mode == "week" ? "Sin prompts con esfuerzo medidos en cuota semanal."
            : "Sin prompts con esfuerzo y tarifa disponibles.";
        insightLabel.Text = "";
        insightLabel.Visibility = Visibility.Collapsed;

        if (list.Length == 0) return;
        var maxVal = Math.Max(0.0001, list.Max(MetricVal));
        var barBrush = Ui.Theme(mode == "week" ? "AccentSecondary" : "AccentPrimary");
        var barRows = list.Select(r =>
        {
            var effRaw = r.Text("effort");
            var label = Formatters.EffortLabel(effRaw);
            var val = MetricVal(r);
            var avgUsd = r.Number("avgCostPerPromptUsd");
            var steps = r.Number("avgStepsPerPrompt");
            var mult = mode == "api" ? r.Number("multiplier") : null;
            var drop5h = r.Number("avg5hDropPp");
            var dropWeek = r.Number("avgWeekDropPp");
            var tip = $"Esfuerzo: {label}"
                + (avgUsd.HasValue ? $"\nEquivalente API: {Formatters.Money(avgUsd)} por prompt" : "")
                + $"\nPrompts: {Formatters.Number(r.Count("prompts"))} · Pasos prom.: {steps?.ToString("0.#", Formatters.Locale) ?? "—"}/prompt"
                + (quota.HasFiveHours && drop5h.HasValue ? $"\nCuota 5 h prom.: {Formatters.Percent(drop5h)}/prompt" : "")
                + (quota.HasWeekly && dropWeek.HasValue ? $"\nCuota semanal prom.: {Formatters.Percent(dropWeek)}/prompt" : "");
            var valText = FormatVal(val)
                + (mult is > 1.1 ? $" ({mult.Value.ToString("0.#", Formatters.Locale)}×)" : "");
            return new HorizontalBarRow(label, val / maxVal, valText, tip, barBrush);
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
            _ => "AccentPrimary",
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
        Ui.RenderTimelineLegend(legendHost, scopedToSubset: projectScoped, "Clic en una barra para inspeccionar");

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
        Ui.RenderTimelineLegend(legendHost, scopedToSubset: true, "Clic en una barra para filtrar");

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

    /// <summary>
    /// ReUI-style interactive Daily Spend Bar Chart: vertical gradient bars, dotted average reference line,
    /// column hover band, sibling dimming, and instant floating popover.
    /// </summary>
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
        var primarySolid = Ui.ThemeSolid("AccentPrimary");
        var secondaryBrush = Ui.Theme("AccentSecondary");
        var barGrad = MakeBarGradient(primarySolid.Color);
        var hoverBandBrush = FrozenAlphaBrush(primarySolid.Color, 26);

        const double left = 48, rightPad = 10, top = 14, bottom = 24;
        var plotW = width - left - rightPad;
        var plotH = height - top - bottom;

        for (var step = 0; step <= 3; step++)
        {
            var val = maxUsd * step / 3.0;
            var y = top + plotH * (1 - step / 3.0);
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = width - rightPad, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = step == 0 ? null : DashedStroke, IsHitTestVisible = false,
            });
            var lbl = new TextBlock { Text = Formatters.Money(val), Foreground = mutedBrush, FontSize = 11, IsHitTestVisible = false };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, y - 7);
            canvas.Children.Add(lbl);
        }

        // Dotted daily average reference line (across non-zero days)
        var nonZeroDays = buckets.Where(b => (b.Number("usd") ?? 0) > 0).Select(b => b.Number("usd")!.Value).ToArray();
        if (nonZeroDays.Length >= 2)
        {
            var avgUsd = nonZeroDays.Average();
            var avgY = top + plotH * (1 - avgUsd / maxUsd);
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = width - rightPad, Y1 = avgY, Y2 = avgY,
                Stroke = secondaryBrush, StrokeThickness = 1.25, StrokeDashArray = ParetoDash, Opacity = 0.85,
                IsHitTestVisible = false,
            });
            var avgLbl = new TextBlock
            {
                Text = $"Prom. {Formatters.Money(avgUsd)}", FontSize = 10.5, FontWeight = FontWeights.SemiBold,
                Foreground = secondaryBrush, IsHitTestVisible = false,
            };
            avgLbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(avgLbl, Math.Max(left + 4, width - rightPad - avgLbl.DesiredSize.Width - 4));
            Canvas.SetTop(avgLbl, Math.Max(top, avgY - 14));
            canvas.Children.Add(avgLbl);
        }

        var slotW = plotW / buckets.Length;
        var barW = Math.Clamp(slotW * 0.58, 5, 28);
        var labelStep = buckets.Length <= 8 ? 1 : buckets.Length <= 24 ? 4 : 5;

        var popover = CreateFloatingPopover(out var popoverBody);
        var items = new List<(Border Band, Border? Bar, double Cx, double TopY, string Label, double Usd, long Reqs)>(buckets.Length);

        for (var i = 0; i < buckets.Length; i++)
        {
            var b = buckets[i];
            var usd = b.Number("usd") ?? 0;
            var reqs = b.Count("requests") ?? 0;
            var label = b.Text("label") ?? "";
            var cx = left + slotW * i + slotW / 2;

            var band = new Border
            {
                Width = Math.Max(8, slotW - 2), Height = plotH + 4,
                Background = Brushes.Transparent, CornerRadius = new CornerRadius(5),
                Cursor = Cursors.Hand,
            };
            Canvas.SetLeft(band, left + slotW * i + 1);
            Canvas.SetTop(band, top - 2);
            canvas.Children.Add(band);

            Border? rect = null;
            var topY = top + plotH;
            if (usd > 0)
            {
                var bh = Math.Max(3, plotH * (usd / maxUsd));
                topY = top + plotH - bh;
                rect = new Border
                {
                    Width = barW, Height = bh, Background = barGrad,
                    CornerRadius = new CornerRadius(4.5, 4.5, 1, 1), IsHitTestVisible = false,
                };
                Canvas.SetLeft(rect, cx - barW / 2);
                Canvas.SetTop(rect, topY);
                canvas.Children.Add(rect);
            }

            if (i % labelStep == 0 || i == buckets.Length - 1)
            {
                var xl = new TextBlock { Text = label, Foreground = mutedBrush, FontSize = 11, IsHitTestVisible = false };
                Canvas.SetLeft(xl, cx - 12);
                Canvas.SetTop(xl, height - 16);
                canvas.Children.Add(xl);
            }

            items.Add((band, rect, cx, topY, label, usd, reqs));
        }

        canvas.Children.Add(popover);

        for (var idx = 0; idx < items.Count; idx++)
        {
            var activeIdx = idx;
            items[idx].Band.MouseEnter += (_, _) =>
            {
                items[activeIdx].Band.Background = hoverBandBrush;
                var cur = items[activeIdx];
                popoverBody.Children.Clear();
                popoverBody.Children.Add(new TextBlock { Text = cur.Label, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Theme("TextPrimary") });
                popoverBody.Children.Add(PopoverMetricRow(primarySolid, "Equivalente API", Formatters.Money(cur.Usd)));
                popoverBody.Children.Add(PopoverMetricRow(mutedBrush, "Pasos", Formatters.Number(cur.Reqs)));
                popover.Visibility = Visibility.Visible;
                PositionPopover(popover, cur.Cx, cur.TopY, width, height);
            };
            items[idx].Band.MouseLeave += (_, _) =>
            {
                items[activeIdx].Band.Background = Brushes.Transparent;
                popover.Visibility = Visibility.Collapsed;
            };
        }
    }

    /// <summary>
    /// ReUI-style Donut Chart with live interactive Center KPI showing token &amp; cache efficiency breakdown.
    /// </summary>
    internal static void DrawTokenCompositionDonut(Canvas canvas, Panel legendHost, TextBlock emptyLabel, JsonElement period)
    {
        canvas.Children.Clear();
        legendHost.Children.Clear();

        var counts = period.Get("observedCounts");
        var cached = (counts.Count("cached_input_tokens") ?? 0) + (counts.Count("cache_write_input_tokens") ?? 0);
        var rawInput = counts.Count("input_tokens") ?? 0;
        // Handle both inclusive (OpenAI: input_tokens includes cached) and exclusive (Gemini/Claude) counts cleanly
        var freshInput = rawInput >= cached ? rawInput - cached : rawInput;
        var reasoning = counts.Count("reasoning_output_tokens") ?? 0;
        var rawOutput = counts.Count("output_tokens") ?? 0;
        var plainOutput = rawOutput >= reasoning ? rawOutput - reasoning : rawOutput;

        var total = cached + freshInput + plainOutput + reasoning;
        emptyLabel.Visibility = total <= 0 ? Visibility.Visible : Visibility.Collapsed;
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (total <= 0 || width < 80 || height < 80) return;

        var slices = new (string Label, long Tokens, double Pct, SolidColorBrush Brush)[]
        {
            ("Caché", cached, cached * 100.0 / total, Ui.ThemeSolid("AccentSecondary")),
            ("Input", freshInput, freshInput * 100.0 / total, Ui.ThemeSolid("AccentPrimary")),
            ("Salida", plainOutput, plainOutput * 100.0 / total, Ui.ThemeSolid("AccentBlue")),
            ("Razonam.", reasoning, reasoning * 100.0 / total, Ui.ThemeSolid("AccentPurple")),
        }.Where(s => s.Tokens > 0).ToArray();

        if (slices.Length == 0) { emptyLabel.Visibility = Visibility.Visible; return; }

        var cx = width / 2.0;
        var cy = height / 2.0;
        var radius = Math.Clamp(Math.Min(width, height) * 0.39, 26, 52);
        const double baseStroke = 13.0;

        // Background track ring
        var trackRing = new Ellipse
        {
            Width = radius * 2, Height = radius * 2,
            Stroke = Ui.Theme("TrackBg"), StrokeThickness = baseStroke, IsHitTestVisible = false,
        };
        Canvas.SetLeft(trackRing, cx - radius);
        Canvas.SetTop(trackRing, cy - radius);
        canvas.Children.Add(trackRing);

        // Center live KPI readout (defaults to Cache % when cached > 0, else largest slice)
        var defaultSlice = slices[0];
        var centerVal = new TextBlock
        {
            Text = $"{defaultSlice.Pct:0.#}%", FontSize = 18, FontWeight = FontWeights.SemiBold,
            Foreground = Ui.Theme("TextPrimary"), TextAlignment = TextAlignment.Center,
            Width = radius * 1.55, IsHitTestVisible = false,
        };
        var centerLbl = new TextBlock
        {
            Text = defaultSlice.Label, FontSize = 10.5, Foreground = Ui.Theme("TextMuted"),
            TextAlignment = TextAlignment.Center, Width = radius * 1.55, IsHitTestVisible = false,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Canvas.SetLeft(centerVal, cx - radius * 0.775);
        Canvas.SetTop(centerVal, cy - 16);
        Canvas.SetLeft(centerLbl, cx - radius * 0.775);
        Canvas.SetTop(centerLbl, cy + 5);
        canvas.Children.Add(centerVal);
        canvas.Children.Add(centerLbl);

        var paths = new List<Path>(slices.Length);
        var angle = -90.0;
        var gapDeg = slices.Length > 1 ? 2.6 : 0.0;

        for (var i = 0; i < slices.Length; i++)
        {
            var s = slices[i];
            var sweep = Math.Max(1.0, s.Pct / 100.0 * 360.0);
            var drawSweep = Math.Max(0.8, Math.Min(359.5, sweep - gapDeg));
            var startRad = angle * Math.PI / 180.0;
            var endRad = (angle + drawSweep) * Math.PI / 180.0;

            var p0 = new Point(cx + radius * Math.Cos(startRad), cy + radius * Math.Sin(startRad));
            var p1 = new Point(cx + radius * Math.Cos(endRad), cy + radius * Math.Sin(endRad));
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(p0, isFilled: false, isClosed: false);
                ctx.ArcTo(p1, new Size(radius, radius), 0, drawSweep > 180.0, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
            }
            geo.Freeze();

            var arc = new Path
            {
                Data = geo, Stroke = s.Brush, StrokeThickness = baseStroke,
                Cursor = Cursors.Hand,
                ToolTip = $"{s.Label}: {s.Pct:0.#}% ({Formatters.ShortNumber(s.Tokens)} tokens)",
            };
            canvas.Children.Add(arc);
            paths.Add(arc);
            angle += sweep;
        }

        void Highlight(int? activeIdx)
        {
            for (var j = 0; j < paths.Count; j++)
                paths[j].StrokeThickness = activeIdx == j ? baseStroke + 3.0 : baseStroke;
            var shown = activeIdx is { } idx ? slices[idx] : defaultSlice;
            centerVal.Text = $"{shown.Pct:0.#}%";
            centerLbl.Text = activeIdx.HasValue
                ? $"{shown.Label} · {Formatters.ShortNumber(shown.Tokens)}"
                : shown.Label;
        }

        for (var i = 0; i < paths.Count; i++)
        {
            var sliceIdx = i;
            paths[i].MouseEnter += (_, _) => Highlight(sliceIdx);
            paths[i].MouseLeave += (_, _) => Highlight(null);

            var s = slices[i];
            var leg = new StackPanel
            {
                Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 2, 5, 2), Cursor = Cursors.Hand, Background = Brushes.Transparent,
            };
            leg.Children.Add(new Ellipse { Width = 7.5, Height = 7.5, Fill = s.Brush, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            leg.Children.Add(new TextBlock { Text = $"{s.Label} {s.Pct:0.#}%", FontSize = 11, Foreground = Ui.Theme("TextMuted"), VerticalAlignment = VerticalAlignment.Center });
            leg.MouseEnter += (_, _) => Highlight(sliceIdx);
            leg.MouseLeave += (_, _) => Highlight(null);
            legendHost.Children.Add(leg);
        }
    }

    /// <summary>
    /// High-performance ReUI Interactive Quota Area Chart.
    /// Renders all contiguous step segments into 2–4 frozen StreamGeometry Paths (instead of ~2,500 UIElements)
    /// and provides an instant MouseMove vertical crosshair + active glowing dots + multi-series popover.
    /// </summary>
    internal static void DrawQuotaChart(Canvas canvas, TextBlock emptyLabel, ProviderState state, string? poolOverride = null)
    {
        canvas.Children.Clear();
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        var pool = !string.IsNullOrEmpty(poolOverride) && state.QuotaFor(poolOverride).Any
            ? poolOverride
            : state.PrimaryQuotaPool;
        var quota = state.QuotaFor(pool);
        double? Val1(QuotaSample sample) => quota.HasFiveHours ? sample.Left(300, pool) : null;
        double? Val2(QuotaSample sample) => quota.HasWeekly ? sample.Left(10080, pool) : null;

        var rows = state.Samples.Where(s => Val1(s).HasValue || Val2(s).HasValue).OrderBy(s => s.At).ToArray();
        emptyLabel.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Length == 0 || width < 80 || height < 60) return;

        var primaryBrush = Ui.ThemeSolid("AccentPrimary");
        var secondaryBrush = Ui.ThemeSolid("AccentSecondary");
        var surfaceBrush = Ui.Theme("BgSurface");
        var gridBrush = Ui.Theme("ChartGrid");
        var mutedBrush = Ui.Theme("TextMuted");

        const double left = 40, top = 12, bottom = 24;
        var right = width - 12;
        var plotW = Math.Max(1, right - left);
        var plotH = Math.Max(1, height - top - bottom);
        var baselineY = top + plotH;
        var span = (rows[^1].At - rows[0].At).TotalSeconds;

        var xs = new double[rows.Length];
        for (var i = 0; i < rows.Length; i++)
            xs[i] = span > 0 ? left + plotW * (rows[i].At - rows[0].At).TotalSeconds / span : (left + right) / 2.0;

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
        AddAxisTime(Formatters.LocalTime(rows[0].At), left);
        if (span > 0 && width > 320) AddAxisTime(Formatters.LocalTime(rows[^1].At), Math.Max(left + 90, right - 96));

        void DrawStreamSeries(Func<QuotaSample, double?> getter, int minutes, SolidColorBrush color, bool withFill, bool dashed)
        {
            var lineGeo = new StreamGeometry();
            var areaGeo = withFill ? new StreamGeometry() : null;
            using var lineCtx = lineGeo.Open();
            using var areaCtx = areaGeo?.Open();

            (QuotaSample Row, double X, double Y, DateTimeOffset? Reset)? prior = null;
            var singlePoints = new List<(double X, double Y)>();

            for (var i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (getter(row) is not { } value) { prior = null; continue; }
                var x = xs[i];
                var y = Y(value);
                var rawReset = row.Window(minutes, pool).Date("resetsAt");
                var reset = rawReset is { Year: >= 2000 } ? rawReset : null;
                var canConnect = prior is { } from &&
                    (reset is null || from.Reset is null || (Math.Abs((reset.Value - from.Reset.Value).TotalSeconds) <= 2 && (row.At - from.Row.At).TotalMinutes <= 5));

                if (canConnect && prior is { } p)
                {
                    lineCtx.BeginFigure(new Point(p.X, p.Y), isFilled: false, isClosed: false);
                    lineCtx.LineTo(new Point(x, p.Y), isStroked: true, isSmoothJoin: false);
                    lineCtx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: false);

                    if (areaCtx is not null)
                    {
                        areaCtx.BeginFigure(new Point(p.X, baselineY), isFilled: true, isClosed: true);
                        areaCtx.LineTo(new Point(p.X, p.Y), isStroked: false, isSmoothJoin: false);
                        areaCtx.LineTo(new Point(x, p.Y), isStroked: false, isSmoothJoin: false);
                        areaCtx.LineTo(new Point(x, y), isStroked: false, isSmoothJoin: false);
                        areaCtx.LineTo(new Point(x, baselineY), isStroked: false, isSmoothJoin: false);
                    }
                }
                else
                {
                    singlePoints.Add((x, y));
                }
                prior = (row, x, y, reset);
            }

            lineGeo.Freeze();
            if (areaGeo is not null)
            {
                areaGeo.Freeze();
                canvas.Children.Add(new Path { Data = areaGeo, Fill = MakeAreaGradient(color.Color), IsHitTestVisible = false });
            }
            canvas.Children.Add(new Path
            {
                Data = lineGeo, Stroke = color, StrokeThickness = dashed ? 2.0 : 2.3,
                StrokeDashArray = dashed ? ParetoDash : null,
                StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false,
            });

            // Only draw static end-cap dots when there are very few isolated samples (<= 16), keeping total visuals minimal
            if (rows.Length <= 16)
            {
                for (var i = 0; i < rows.Length; i++)
                {
                    if (getter(rows[i]) is not { } v) continue;
                    var dot = new Ellipse { Width = 5.5, Height = 5.5, Fill = color, IsHitTestVisible = false };
                    Canvas.SetLeft(dot, xs[i] - 2.75);
                    Canvas.SetTop(dot, Y(v) - 2.75);
                    canvas.Children.Add(dot);
                }
            }
            else if (singlePoints.Count <= 24)
            {
                foreach (var (sx, sy) in singlePoints)
                {
                    var dot = new Ellipse { Width = 4.5, Height = 4.5, Fill = color, IsHitTestVisible = false };
                    Canvas.SetLeft(dot, sx - 2.25);
                    Canvas.SetTop(dot, sy - 2.25);
                    canvas.Children.Add(dot);
                }
            }
        }

        if (quota.HasWeekly) DrawStreamSeries(Val2, 10080, secondaryBrush, withFill: !quota.HasFiveHours, dashed: quota.HasFiveHours);
        if (quota.HasFiveHours) DrawStreamSeries(Val1, 300, primaryBrush, withFill: true, dashed: false);

        // ReUI Live Interactive Crosshair + Glowing Active Dots + Structured Multi-Series Popover
        var crosshair = new Line
        {
            Y1 = top, Y2 = baselineY, Stroke = mutedBrush, StrokeThickness = 1,
            StrokeDashArray = DashedStroke, Opacity = 0.75, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        var activeGlow5 = new Ellipse { Width = 14, Height = 14, Fill = FrozenAlphaBrush(primaryBrush.Color, 55), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var activeDot5 = new Ellipse { Width = 8, Height = 8, Fill = primaryBrush, Stroke = surfaceBrush, StrokeThickness = 2, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var activeGlowW = new Ellipse { Width = 14, Height = 14, Fill = FrozenAlphaBrush(secondaryBrush.Color, 55), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var activeDotW = new Ellipse { Width = 8, Height = 8, Fill = secondaryBrush, Stroke = surfaceBrush, StrokeThickness = 2, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var popover = CreateFloatingPopover(out var popoverBody);

        canvas.Children.Add(crosshair);
        canvas.Children.Add(activeGlowW);
        canvas.Children.Add(activeDotW);
        canvas.Children.Add(activeGlow5);
        canvas.Children.Add(activeDot5);
        canvas.Children.Add(popover);

        var hitSurface = new Rectangle
        {
            Width = plotW, Height = plotH, Fill = Brushes.Transparent, Cursor = Cursors.Cross,
        };
        Canvas.SetLeft(hitSurface, left);
        Canvas.SetTop(hitSurface, top);
        Panel.SetZIndex(hitSurface, 100);

        int lastIdx = -1;
        hitSurface.MouseMove += (_, e) =>
        {
            var pos = e.GetPosition(canvas);
            var idx = FindNearestIndex(xs, pos.X);
            if (idx < 0 || idx >= rows.Length) return;
            if (idx == lastIdx && popover.Visibility == Visibility.Visible) return;
            lastIdx = idx;

            var row = rows[idx];
            var cx = xs[idx];
            crosshair.X1 = crosshair.X2 = cx;
            crosshair.Visibility = Visibility.Visible;

            var v5 = Val1(row);
            var vw = Val2(row);
            var anchorY = top + plotH * 0.35;

            if (v5.HasValue)
            {
                var y5 = Y(v5.Value);
                anchorY = y5;
                Canvas.SetLeft(activeGlow5, cx - 7); Canvas.SetTop(activeGlow5, y5 - 7);
                Canvas.SetLeft(activeDot5, cx - 4); Canvas.SetTop(activeDot5, y5 - 4);
                activeGlow5.Visibility = activeDot5.Visibility = Visibility.Visible;
            }
            else activeGlow5.Visibility = activeDot5.Visibility = Visibility.Collapsed;

            if (vw.HasValue)
            {
                var yw = Y(vw.Value);
                if (!v5.HasValue) anchorY = yw;
                Canvas.SetLeft(activeGlowW, cx - 7); Canvas.SetTop(activeGlowW, yw - 7);
                Canvas.SetLeft(activeDotW, cx - 4); Canvas.SetTop(activeDotW, yw - 4);
                activeGlowW.Visibility = activeDotW.Visibility = Visibility.Visible;
            }
            else activeGlowW.Visibility = activeDotW.Visibility = Visibility.Collapsed;

            popoverBody.Children.Clear();
            popoverBody.Children.Add(new TextBlock
            {
                Text = Formatters.LocalTime(row.At), FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Theme("TextPrimary"), Margin = new Thickness(0, 0, 0, 2),
            });
            var poolPrefix = state.Kind == ProviderKind.Antigravity && pool is not null ? Ui.PoolLabel(pool) + " · " : "";
            if (v5.HasValue) popoverBody.Children.Add(PopoverMetricRow(primaryBrush, $"{poolPrefix}Ventana 5 h", Formatters.Percent(v5)));
            if (vw.HasValue) popoverBody.Children.Add(PopoverMetricRow(secondaryBrush, $"{poolPrefix}Semanal", Formatters.Percent(vw)));
            popover.Visibility = Visibility.Visible;
            PositionPopover(popover, cx, anchorY, width, height);
        };
        hitSurface.MouseLeave += (_, _) =>
        {
            lastIdx = -1;
            crosshair.Visibility = Visibility.Collapsed;
            activeGlow5.Visibility = activeDot5.Visibility = Visibility.Collapsed;
            activeGlowW.Visibility = activeDotW.Visibility = Visibility.Collapsed;
            popover.Visibility = Visibility.Collapsed;
        };
        canvas.Children.Add(hitSurface);
    }

    /// <summary>
    /// Unified Multi-Provider Quota Evolution Chart ("Todos"): overlays all detected providers/pools
    /// on a shared time axis with distinct colors, brand-icon legend + endpoint badges, and a single
    /// unified ReUI crosshair popover comparing every provider at the hovered timestamp.
    /// </summary>
    internal static void DrawMultiProviderQuotaChart(
        Canvas canvas, TextBlock emptyLabel, Panel legendHost,
        IReadOnlyList<ProviderState> detectedProviders, int minutes)
    {
        canvas.Children.Clear();
        legendHost.Children.Clear();

        var seriesDefs = new List<(string Label, string IconKey, SolidColorBrush Color, string? Pool, (DateTimeOffset At, double Value, DateTimeOffset? Reset)[] Points)>();

        void TryAdd(ProviderState state, string label, string iconKey, string colorKey, string? pool)
        {
            var pts = state.Samples
                .Select(s =>
                {
                    var rawReset = s.Window(minutes, pool).Date("resetsAt");
                    var cleanReset = rawReset is { Year: >= 2000 } ? rawReset : null;
                    return (s.At, Val: s.Left(minutes, pool), Reset: cleanReset);
                })
                .Where(p => p.Val.HasValue)
                .OrderBy(p => p.At)
                .Select(p => (p.At, p.Val!.Value, p.Reset))
                .ToArray();
            if (pts.Length > 0)
                seriesDefs.Add((label, iconKey, Ui.ThemeSolid(colorKey), pool, pts));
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

        // Render icon + color legend for every active series
        foreach (var s in seriesDefs)
        {
            var chip = new StackPanel
            {
                Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
            };
            if (Application.Current?.TryFindResource(s.IconKey) is Geometry geo)
            {
                chip.Children.Add(new Viewbox
                {
                    Width = 12, Height = 12, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = new Path { Width = 24, Height = 24, Fill = s.Color, Data = geo, Stretch = Stretch.Uniform },
                });
            }
            else
            {
                chip.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = s.Color, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            }
            chip.Children.Add(new TextBlock
            {
                Text = s.Label, Foreground = s.Color, FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            });
            legendHost.Children.Add(chip);
        }

        emptyLabel.Visibility = seriesDefs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (seriesDefs.Count == 0 || width < 100 || height < 70) return;

        var surfaceBrush = Ui.Theme("BgSurface");
        var gridBrush = Ui.Theme("ChartGrid");
        var mutedBrush = Ui.Theme("TextMuted");

        var minTime = seriesDefs.Min(s => s.Points[0].At);
        var maxTime = seriesDefs.Max(s => s.Points[^1].At);
        var span = (maxTime - minTime).TotalSeconds;

        const double left = 40, top = 14, bottom = 24;
        var right = width - 34;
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

        var drawnBadgesY = new List<double>();
        for (var si = 0; si < seriesDefs.Count; si++)
        {
            var s = seriesDefs[si];
            var lineGeo = new StreamGeometry();
            var areaGeo = seriesDefs.Count == 1 ? new StreamGeometry() : null;
            using var lineCtx = lineGeo.Open();
            using var areaCtx = areaGeo?.Open();

            (DateTimeOffset At, double X, double Y, DateTimeOffset? Reset)? prior = null;
            var singles = new List<(double X, double Y)>();

            for (var i = 0; i < s.Points.Length; i++)
            {
                var p = s.Points[i];
                var px = X(p.At);
                var py = Y(p.Value);
                var canConnect = prior is { } prev &&
                    (p.Reset is null || prev.Reset is null || (Math.Abs((p.Reset.Value - prev.Reset.Value).TotalSeconds) <= 2 && (p.At - prev.At).TotalMinutes <= 5));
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
                prior = (p.At, px, py, p.Reset);
            }

            lineGeo.Freeze();
            if (areaGeo is not null)
            {
                areaGeo.Freeze();
                canvas.Children.Add(new Path { Data = areaGeo, Fill = MakeAreaGradient(s.Color.Color), IsHitTestVisible = false });
            }
            canvas.Children.Add(new Path
            {
                Data = lineGeo, Stroke = s.Color, StrokeThickness = 2.2,
                StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false,
            });

            if (singles.Count <= 20)
            {
                foreach (var (sx, sy) in singles)
                {
                    var dot = new Ellipse { Width = 4.5, Height = 4.5, Fill = s.Color, IsHitTestVisible = false };
                    Canvas.SetLeft(dot, sx - 2.25);
                    Canvas.SetTop(dot, sy - 2.25);
                    canvas.Children.Add(dot);
                }
            }

            // Endpoint brand badge so each series is visually identifiable directly on the chart
            var last = s.Points[^1];
            var lx = X(last.At);
            var ly = Y(last.Value);
            var endDot = new Ellipse { Width = 7, Height = 7, Fill = s.Color, Stroke = surfaceBrush, StrokeThickness = 1.6, IsHitTestVisible = false };
            Canvas.SetLeft(endDot, lx - 3.5);
            Canvas.SetTop(endDot, ly - 3.5);
            canvas.Children.Add(endDot);

            if (Application.Current?.TryFindResource(s.IconKey) is Geometry badgeGeo)
            {
                var badgeY = Math.Clamp(ly, top + 9, baselineY - 9);
                for (var attempt = 0; attempt < 6; attempt++)
                {
                    if (!drawnBadgesY.Any(usedY => Math.Abs(badgeY - usedY) < 19)) break;
                    badgeY = badgeY + 19 <= baselineY - 9 ? badgeY + 19 : Math.Max(top + 9, badgeY - 19);
                }
                drawnBadgesY.Add(badgeY);
                var badge = new Border
                {
                    Width = 18, Height = 18, CornerRadius = new CornerRadius(5),
                    Background = surfaceBrush, BorderBrush = s.Color, BorderThickness = new Thickness(1.3),
                    Child = new Viewbox
                    {
                        Width = 10, Height = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Child = new Path { Width = 24, Height = 24, Fill = s.Color, Data = badgeGeo, Stretch = Stretch.Uniform },
                    },
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(badge, Math.Min(width - 22, right + 8));
                Canvas.SetTop(badge, Math.Clamp(badgeY - 9, top, baselineY - 18));
                canvas.Children.Add(badge);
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

        static int FindNearestTime((DateTimeOffset At, double Value, DateTimeOffset? Reset)[] pts, DateTimeOffset target)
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
                Text = $"{Formatters.LocalTime(targetTime)} · {(minutes == 10080 ? "Semanal" : "5 h")}",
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

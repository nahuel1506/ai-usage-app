using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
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

    /// <summary>
    /// ReUI-style interactive Daily Spend Bar Chart: vertical gradient bars, dotted average reference line,
    /// column hover band, and instant floating popover.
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
            Text = $"{Formatters.Fixed(defaultSlice.Pct, "0.#")} %", FontSize = 18, FontWeight = FontWeights.SemiBold,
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
                ToolTip = $"{s.Label}: {Formatters.Fixed(s.Pct, "0.#")} % ({Formatters.ShortNumber(s.Tokens)} tokens)",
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
            centerVal.Text = $"{Formatters.Fixed(shown.Pct, "0.#")} %";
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
            leg.Children.Add(new TextBlock { Text = $"{s.Label} {Formatters.Fixed(s.Pct, "0.#")} %", FontSize = 11, Foreground = Ui.Theme("TextMuted"), VerticalAlignment = VerticalAlignment.Center });
            leg.MouseEnter += (_, _) => Highlight(sliceIdx);
            leg.MouseLeave += (_, _) => Highlight(null);
            legendHost.Children.Add(leg);
        }
    }
}

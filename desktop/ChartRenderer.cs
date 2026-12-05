using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AIUsage;

internal static class ChartRenderer
{
    internal static readonly SolidColorBrush[] Palette =
    [
        Formatters.FrozenBrush("#6366F1"),
        Formatters.FrozenBrush("#14B8A6"),
        Formatters.FrozenBrush("#F59E0B"),
        Formatters.FrozenBrush("#A855F7"),
        Formatters.FrozenBrush("#EC4899"),
        Formatters.FrozenBrush("#3B82F6"),
    ];

    private static readonly SolidColorBrush WarnBrush = Formatters.FrozenBrush("#F59E0B");
    private static readonly SolidColorBrush DangerBrush = Formatters.FrozenBrush("#EF4444");
    private static readonly DoubleCollection DashedStroke = CreateDashed();

    private static DoubleCollection CreateDashed()
    {
        var dash = new DoubleCollection { 3, 3 };
        dash.Freeze();
        return dash;
    }

    internal static void DrawContextImpactChart(Canvas canvas, TextBlock emptyLabel, TextBlock insightLabel, IEnumerable<JsonElement> buckets)
    {
        canvas.Children.Clear();
        var list = buckets.ToArray();
        var maxAvg = list.Length > 0 ? list.Max(b => b.Number("avgCostUsd") ?? 0) : 0;
        emptyLabel.Visibility = maxAvg <= 0 ? Visibility.Visible : Visibility.Collapsed;
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;

        // Build actionable takeaway sentence
        var heavy = list.LastOrDefault(b => (b.Count("prompts") ?? 0) > 0 && b.Number("multiplier") is > 1.2);
        if (heavy.ValueKind == JsonValueKind.Object && heavy.Number("multiplier") is { } heavyMult)
            insightLabel.Text = $"Prompts en chats {heavy.Text("label")} cuestan {heavyMult.ToString("0.#", Formatters.Locale)}× más por prompt. Considerá abrir un chat nuevo al pasar 150k–200k.";
        else
            insightLabel.Text = "Costo promedio por prompt según cuánto historial arrastra el chat.";

        if (maxAvg <= 0 || width < 140 || height < 80) return;

        var gridBrush = (Brush)Application.Current.Resources["GridLine"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var primary = (Brush)Application.Current.Resources["TextPrimary"];

        const double left = 46, rightPad = 12, top = 22, bottom = 36;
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
            var yl = new TextBlock { Text = Formatters.Money(val), Foreground = muted, FontSize = 10 };
            Canvas.SetLeft(yl, 0);
            Canvas.SetTop(yl, y - 7);
            canvas.Children.Add(yl);
        }

        var slotW = plotW / list.Length;
        var barW = Math.Clamp(slotW * 0.52, 24, 62);
        SolidColorBrush[] colors = [Palette[1], Palette[0], WarnBrush, DangerBrush];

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
                    Width = barW,
                    Height = bh,
                    Background = colors[i % colors.Length],
                    CornerRadius = new CornerRadius(6, 6, 2, 2),
                    ToolTip = $"{b.Text("label")} ({b.Text("subtitle")})\nPromedio: {Formatters.Money(avg)} / prompt\n{Formatters.Number(prompts)} prompts · {avgSteps?.ToString("0.#", Formatters.Locale) ?? "—"} pasos/prompt"
                        + (mult.HasValue ? $"\n{mult.Value.ToString("0.#", Formatters.Locale)}× respecto a chats cortos" : ""),
                };
                Canvas.SetLeft(rect, cx - barW / 2);
                Canvas.SetTop(rect, yBar);
                canvas.Children.Add(rect);

                var topLbl = new TextBlock
                {
                    Text = Formatters.Money(avg) + (mult is > 1.1 ? $" ({mult.Value.ToString("0.#", Formatters.Locale)}×)" : ""),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    Width = slotW,
                    TextAlignment = TextAlignment.Center,
                };
                Canvas.SetLeft(topLbl, cx - slotW / 2);
                Canvas.SetTop(topLbl, yBar - 17);
                canvas.Children.Add(topLbl);
            }

            var xLbl = new TextBlock
            {
                Text = $"{b.Text("label")}\n({prompts})",
                FontSize = 10,
                Foreground = muted,
                Width = slotW,
                TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(xLbl, cx - slotW / 2);
            Canvas.SetTop(xLbl, top + plotH + 5);
            canvas.Children.Add(xLbl);
        }
    }

    internal static void DrawEffortComparisonChart(Canvas canvas, TextBlock emptyLabel, TextBlock insightLabel, IEnumerable<JsonElement> rows)
    {
        canvas.Children.Clear();
        var list = rows.Where(r => (r.Number("avgCostPerPromptUsd") ?? 0) > 0).ToArray();
        emptyLabel.Visibility = list.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var highest = list.OrderByDescending(r => r.Number("avgCostPerPromptUsd") ?? 0).FirstOrDefault();
        if (highest.ValueKind == JsonValueKind.Object && highest.Number("multiplier") is > 1.2)
        {
            var effName = Formatters.EffortLabel(highest.Text("effort"));
            insightLabel.Text = $"Nivel «{effName}» cuesta {highest.Number("multiplier")!.Value.ToString("0.#", Formatters.Locale)}× más por prompt ({Formatters.Money(highest.Number("avgCostPerPromptUsd"))}) que el nivel base.";
        }
        else
        {
            insightLabel.Text = "Comparativa de costo, pasos del modelo y cuota 5 h promedio por prompt según nivel.";
        }

        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (list.Length == 0 || width < 140 || height < 60) return;

        var maxVal = list.Max(r => r.Number("avgCostPerPromptUsd") ?? 0);
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var primary = (Brush)Application.Current.Resources["TextPrimary"];
        var trackBg = (Brush)Application.Current.Resources["TrackBg"];

        const double labelW = 105, valueW = 145, topPad = 8, bottomPad = 8;
        var barAreaW = Math.Max(60, width - labelW - valueW - 12);
        var rowH = Math.Min(36, (height - topPad - bottomPad) / list.Length);
        var barH = Math.Clamp(rowH * 0.52, 10, 18);

        for (var i = 0; i < list.Length; i++)
        {
            var r = list[i];
            var effRaw = r.Text("effort");
            var label = effRaw == "unspecified" ? "Sin esp." : Formatters.EffortLabel(effRaw);
            var avg = r.Number("avgCostPerPromptUsd") ?? 0;
            var steps = r.Number("avgStepsPerPrompt");
            var mult = r.Number("multiplier");
            var drop5h = r.Number("avg5hDropPp");
            var ratio = Math.Clamp(avg / Math.Max(0.0001, maxVal), 0.04, 1.0);
            var y = topPad + i * rowH;
            var color = Palette[i % Palette.Length];

            var tip = $"Esfuerzo: {label}\nCosto prom.: {Formatters.Money(avg)} / prompt"
                + (mult.HasValue ? $" ({mult.Value.ToString("0.#", Formatters.Locale)}×)" : "")
                + $"\nPrompts: {Formatters.Number(r.Count("prompts"))} · Pasos prom.: {steps?.ToString("0.#", Formatters.Locale) ?? "—"}/prompt"
                + (drop5h.HasValue ? $"\nCuota 5 h prom.: -{Formatters.Percent(drop5h)}/prompt" : "");

            var lbl = new TextBlock { Text = label, Width = labelW - 6, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = primary, ToolTip = tip };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, y + (rowH - 16) / 2);
            canvas.Children.Add(lbl);

            var track = new Border { Width = barAreaW, Height = barH, Background = trackBg, CornerRadius = new CornerRadius(4), ToolTip = tip };
            Canvas.SetLeft(track, labelW);
            Canvas.SetTop(track, y + (rowH - barH) / 2);
            canvas.Children.Add(track);

            var bar = new Border { Width = Math.Max(4, barAreaW * ratio), Height = barH, Background = color, CornerRadius = new CornerRadius(4), ToolTip = tip };
            Canvas.SetLeft(bar, labelW);
            Canvas.SetTop(bar, y + (rowH - barH) / 2);
            canvas.Children.Add(bar);

            var valText = $"{Formatters.Money(avg)}/prompt"
                + (mult is > 1.1 ? $" ({mult.Value.ToString("0.#", Formatters.Locale)}×)" : "")
                + (steps.HasValue ? $" · {steps.Value.ToString("0.#", Formatters.Locale)} p." : "");
            var valLbl = new TextBlock { Text = valText, Width = valueW, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = muted, TextAlignment = TextAlignment.Right };
            Canvas.SetLeft(valLbl, labelW + barAreaW + 8);
            Canvas.SetTop(valLbl, y + (rowH - 16) / 2);
            canvas.Children.Add(valLbl);
        }
    }

    internal static void DrawModelComparisonChart(Canvas canvas, TextBlock emptyLabel, IEnumerable<JsonElement> rows, string metric)
    {
        canvas.Children.Clear();
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;

        double? MetricValue(JsonElement r) => metric switch
        {
            "avgTurn" => r.Number("avgCostPerTurnUsd"),
            "drop5h" => r.Number("avg5hDropPp"),
            "dropWeek" => r.Number("avgWeekDropPp"),
            _ => r.Number("usd"),
        };

        string FormatMetric(double v) => metric switch
        {
            "avgTurn" => Formatters.Money(v) + "/prompt",
            "drop5h" or "dropWeek" => "Bajó " + Formatters.Percent(v) + "/prompt",
            _ => Formatters.Money(v),
        };

        var items = rows
            .Select(r => (Row: r, Val: MetricValue(r)))
            .Where(x => x.Val.HasValue && x.Val.Value > 0)
            .OrderByDescending(x => x.Val!.Value)
            .Take(8)
            .ToArray();

        emptyLabel.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Length == 0 || width < 140 || height < 60) return;

        var maxVal = items.Max(x => x.Val!.Value);
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var primaryText = (Brush)Application.Current.Resources["TextPrimary"];
        var trackBg = (Brush)Application.Current.Resources["TrackBg"];

        const double labelW = 195, valueW = 104, topPad = 6, bottomPad = 6;
        var barAreaW = Math.Max(60, width - labelW - valueW - 14);
        var rowH = Math.Min(30, (height - topPad - bottomPad) / items.Length);
        var barH = Math.Clamp(rowH * 0.56, 10, 18);

        for (var i = 0; i < items.Length; i++)
        {
            var (row, val) = items[i];
            var model = row.Text("model") ?? "—";
            var effRaw = row.Text("effort");
            var eff = effRaw == "unspecified" || string.IsNullOrEmpty(effRaw) ? "" : $" ({Formatters.EffortLabel(effRaw)})";
            var fullLabel = model + eff;
            var y = topPad + i * rowH;
            var ratio = Math.Clamp(val!.Value / Math.Max(0.0001, maxVal), 0.02, 1.0);
            var color = Palette[i % Palette.Length];

            var tooltip = $"{fullLabel}\nCosto API: {Formatters.Money(row.Number("usd"))} · {Formatters.Money(row.Number("avgCostPerTurnUsd"))}/prompt\n"
                + $"Prompts: {Formatters.Number(row.Count("turns"))} · Pasos prom.: {row.Number("avgStepsPerTurn")?.ToString("0.#", Formatters.Locale) ?? "—"}/prompt\n"
                + $"Caché: {Formatters.Percent(row.Number("cacheHitRatePct"))}"
                + (row.Number("avg5hDropPp") is { } d5 ? $"\nCuota 5 h prom.: -{Formatters.Percent(d5)}/prompt ({row.Count("measured5hTurns")} medidos)" : "");

            var lbl = new TextBlock { Text = fullLabel, Width = labelW - 10, FontSize = 11.5, Foreground = primaryText, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = tooltip };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, y + (rowH - 16) / 2);
            canvas.Children.Add(lbl);

            var track = new Border { Width = barAreaW, Height = barH, Background = trackBg, CornerRadius = new CornerRadius(4), ToolTip = tooltip };
            Canvas.SetLeft(track, labelW);
            Canvas.SetTop(track, y + (rowH - barH) / 2);
            canvas.Children.Add(track);

            var bar = new Border { Width = Math.Max(4, barAreaW * ratio), Height = barH, Background = color, CornerRadius = new CornerRadius(4), ToolTip = tooltip };
            Canvas.SetLeft(bar, labelW);
            Canvas.SetTop(bar, y + (rowH - barH) / 2);
            canvas.Children.Add(bar);

            var valLbl = new TextBlock { Text = FormatMetric(val.Value), Width = valueW, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = muted, TextAlignment = TextAlignment.Right };
            Canvas.SetLeft(valLbl, labelW + barAreaW + 8);
            Canvas.SetTop(valLbl, y + (rowH - 16) / 2);
            canvas.Children.Add(valLbl);
        }
    }

    internal static void DrawQuotaBlocksChart(
        Canvas canvas,
        TextBlock emptyLabel,
        TextBlock subtitle,
        IEnumerable<JsonElement> blocks,
        int minutes,
        Action<JsonElement>? onSelectBlock = null)
    {
        canvas.Children.Clear();
        var list = blocks.ToArray();
        emptyLabel.Visibility = list.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var windowName = minutes == 10080 ? "bloques semanales" : "bloques de 5 horas";
        if (list.Length == 0)
        {
            subtitle.Text = $"Sin {windowName} medidos en este período.";
            return;
        }

        var maxPeak = list.Max(b => b.Number("usedPct") ?? 0);
        subtitle.Text = $"{list.Length} {(list.Length == 1 ? "bloque real" : "bloques reales")} (0 % a 100 %, pico: {Formatters.Percent(maxPeak)}) · hacé clic en una barra para inspeccionar su detalle abajo.";

        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (width < 140 || height < 80) return;

        var gridBrush = (Brush)Application.Current.Resources["GridLine"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var primary = (Brush)Application.Current.Resources["TextPrimary"];
        var accent = (Brush)Application.Current.Resources["AccentPrimary"];
        var teal = (Brush)Application.Current.Resources["AccentSecondary"];
        var purple = (Brush)Application.Current.Resources["AccentPurple"];

        const double left = 42, right = 14, top = 24, bottom = 36;
        var plotW = Math.Max(40, width - left - right);
        var plotH = Math.Max(40, height - top - bottom);

        // Fixed 0..100% scale so every block is directly comparable to the real 100% quota cap
        foreach (var pct in new[] { 0, 25, 50, 75, 100 })
        {
            var y = top + plotH * (1.0 - pct / 100.0);
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = left + plotW, Y1 = y, Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = pct == 100 ? 1.2 : 1,
                StrokeDashArray = pct is 0 or 100 ? null : DashedStroke,
            });
            if (pct is 0 or 50 or 100)
            {
                var yLbl = new TextBlock { Text = $"{pct} %", FontSize = 10, Foreground = muted, Width = left - 6, TextAlignment = TextAlignment.Right };
                Canvas.SetLeft(yLbl, 0);
                Canvas.SetTop(yLbl, y - 7);
                canvas.Children.Add(yLbl);
            }
        }

        var count = list.Length;
        var slotW = plotW / count;
        var barW = Math.Clamp(slotW * 0.56, 12, 46);
        var labelStep = count <= 10 ? 1 : count <= 18 ? 2 : 3;

        for (var i = 0; i < count; i++)
        {
            var b = list[i];
            var used = Math.Clamp(b.Number("usedPct") ?? 0, 0, 100);
            var attr = b.Number("attributedDropPp") ?? 0;
            var active = b.Get("active").ValueKind == JsonValueKind.True;
            var pool = b.Text("pool") ?? "codex";
            var starts = b.Date("startsAt")?.ToLocalTime();
            var ends = b.Date("endsAt")?.ToLocalTime();
            var prompts = b.Count("prompts") ?? 0;
            var chats = b.Rows("chats").ToArray();

            var rangeText = starts.HasValue && ends.HasValue
                ? (starts.Value.Date == ends.Value.Date
                    ? $"{starts.Value:dd/MM HH:mm} → {ends.Value:HH:mm}"
                    : $"{starts.Value:dd/MM HH:mm} → {ends.Value:dd/MM HH:mm}")
                : "Bloque";
            var poolText = pool == "gemini" ? "Gemini" : pool == "claude_gpt" ? "Claude/GPT" : "Codex";

            var tipLines = new List<string>
            {
                $"{rangeText}{(active ? " (En curso)" : "")} · {poolText}",
                $"Uso del bloque: {Formatters.Percent(used)} (de 100 %)",
            };
            if (prompts > 0)
                tipLines.Add($"Baja atribuida a chats aislados: {Formatters.Percent(attr)} ({Formatters.Number(prompts)} prompts)");
            if (chats.Length > 0)
            {
                tipLines.Add("");
                tipLines.Add("Chats en este bloque:");
                foreach (var c in chats)
                    tipLines.Add($"• {c.Text("title") ?? "Chat"}: {Formatters.Percent(c.Number("drop"))} ({c.Count("prompts") ?? 0} prompts)");
            }
            var tooltip = string.Join("\n", tipLines);

            var fill = used >= 90 ? DangerBrush
                : used >= 70 ? WarnBrush
                : pool == "claude_gpt" ? purple
                : minutes == 10080 ? teal
                : accent;

            var cx = left + slotW * i + slotW / 2;
            var bh = used > 0 ? Math.Max(4, plotH * (used / 100.0)) : 3;
            var yBar = top + plotH - bh;

            var rect = new Border
            {
                Width = barW,
                Height = bh,
                Background = used > 0 ? fill : gridBrush,
                BorderBrush = active ? primary : null,
                BorderThickness = active ? new Thickness(1.5) : new Thickness(0),
                CornerRadius = new CornerRadius(5, 5, 2, 2),
                Cursor = onSelectBlock is not null ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow,
                ToolTip = tooltip,
            };
            if (onSelectBlock is not null)
            {
                var captured = b.Clone();
                rect.MouseLeftButtonUp += (_, _) => onSelectBlock(captured);
            }
            Canvas.SetLeft(rect, cx - barW / 2);
            Canvas.SetTop(rect, yBar);
            canvas.Children.Add(rect);

            if (count <= 14 || used >= 20 || active)
            {
                var topLbl = new TextBlock
                {
                    Text = $"{Math.Round(used):0} %",
                    FontSize = 10,
                    FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                    Foreground = used >= 70 ? fill : primary,
                    Width = Math.Max(34, slotW),
                    TextAlignment = TextAlignment.Center,
                    ToolTip = tooltip,
                };
                Canvas.SetLeft(topLbl, cx - topLbl.Width / 2);
                Canvas.SetTop(topLbl, Math.Max(2, yBar - 16));
                canvas.Children.Add(topLbl);
            }

            if (i % labelStep == 0 || i == count - 1)
            {
                var xText = active
                    ? "En curso"
                    : starts.HasValue
                        ? (minutes == 10080 ? $"Sem.\n{starts.Value:dd/MM}" : $"{starts.Value:dd/MM}\n{starts.Value:HH:mm}")
                        : $"#{i + 1}";
                var xLbl = new TextBlock
                {
                    Text = xText,
                    FontSize = 9.5,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = active ? accent : muted,
                    Width = Math.Max(42, slotW * labelStep),
                    TextAlignment = TextAlignment.Center,
                    ToolTip = tooltip,
                };
                Canvas.SetLeft(xLbl, cx - xLbl.Width / 2);
                Canvas.SetTop(xLbl, top + plotH + 4);
                canvas.Children.Add(xLbl);
            }
        }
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

        var gridBrush = (Brush)Application.Current.Resources["GridLine"];
        var mutedBrush = (Brush)Application.Current.Resources["TextMuted"];
        var barBrush = (Brush)Application.Current.Resources["AccentPrimary"];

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
            var lbl = new TextBlock { Text = Formatters.Money(val), Foreground = mutedBrush, FontSize = 10 };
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
                    Width = barW,
                    Height = bh,
                    Background = barBrush,
                    CornerRadius = new CornerRadius(4, 4, 1, 1),
                    ToolTip = $"{label} · {Formatters.Money(usd)}\n{Formatters.Number(reqs)} pasos del modelo",
                };
                Canvas.SetLeft(rect, cx - barW / 2);
                Canvas.SetTop(rect, top + plotH - bh);
                canvas.Children.Add(rect);
            }

            if (i % labelStep == 0 || i == buckets.Length - 1)
            {
                var xl = new TextBlock { Text = label, Foreground = mutedBrush, FontSize = 10 };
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
        var isCodex = state.Kind == ProviderKind.Codex;

        double? Val1(QuotaSample s) => isCodex ? s.Left(300) : s.Left(300, "gemini");
        double? Val2(QuotaSample s) => isCodex ? s.Left(10080) : s.Left(10080, "gemini");

        var rows = state.Samples.Where(s => Val1(s).HasValue || Val2(s).HasValue).OrderBy(s => s.At).ToArray();
        emptyLabel.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Length == 0 || width < 80 || height < 60) return;

        var primaryBrush = (SolidColorBrush)Application.Current.Resources["AccentPrimary"];
        var secondaryBrush = (SolidColorBrush)Application.Current.Resources["AccentSecondary"];
        var gridBrush = (Brush)Application.Current.Resources["GridLine"];
        var mutedBrush = (Brush)Application.Current.Resources["TextMuted"];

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

        var hasVal1 = state.LatestSample?.IsWeeklyOnly != true && rows.Any(s => Val1(s).HasValue);
        Series(Val2, 10080, secondaryBrush, withFill: !hasVal1);
        if (hasVal1) Series(Val1, 300, primaryBrush, withFill: true);

        void Label(string text, double x, double y)
        {
            var lbl = new TextBlock { Text = text, Foreground = mutedBrush, FontSize = 10 };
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
                var reset = row.Window(minutes, isCodex ? null : "gemini").Date("resetsAt");
                var canConnect = prior is { } from &&
                    (reset is null || from.Reset is null || (Math.Abs((reset.Value - from.Reset.Value).TotalSeconds) <= 2 && (row.At - from.Row.At).TotalMinutes <= 5));
                if (canConnect && prior is { } p)
                {
                    var x0 = X(p.Row);
                    if (fillBrush is not null)
                    {
                        canvas.Children.Add(new Polygon
                        {
                            Fill = fillBrush,
                            Points = new PointCollection { new(x0, baselineY), new(x0, p.Y), new(x, p.Y), new(x, y), new(x, baselineY) },
                        });
                    }
                    canvas.Children.Add(new Polyline
                    {
                        Stroke = color,
                        StrokeThickness = 2.2,
                        Points = new PointCollection { new(x0, p.Y), new(x, p.Y), new(x, y) },
                    });
                }
                var dot = new Ellipse { Width = 5.5, Height = 5.5, Fill = color, ToolTip = $"{Formatters.LocalTime(row.At)} · {Formatters.Percent(value)}" };
                Canvas.SetLeft(dot, x - 2.75);
                Canvas.SetTop(dot, y - 2.75);
                canvas.Children.Add(dot);
                prior = (row, y, reset);
            }
        }
    }

    private static LinearGradientBrush MakeAreaGradient(Color baseColor)
    {
        var top = Color.FromArgb(62, baseColor.R, baseColor.G, baseColor.B);
        var bottom = Color.FromArgb(4, baseColor.R, baseColor.G, baseColor.B);
        var brush = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }
}

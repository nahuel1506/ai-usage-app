using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AIUsage.Core.Json;
using AIUsage.Core.Models;
using AIUsage.Modules.Analytics;
using AIUsage.Modules.Collection;
using AIUsage.Presentation.Charts;
using AIUsage.Presentation.Shared;
using AIUsage.Presentation.Views.Activity;
using static AIUsage.Core.Formatting.Formatters;

namespace AIUsage;

public partial class MainWindow
{
    private void SelectPeriod(object sender, RoutedEventArgs e)
    {
        var period = (string)((Button)sender).Tag;
        if (period == activePeriod) return;
        activePeriod = period;
        Current.ModelEffortPager.Reset();
        hierarchySelections[activeProvider].ResetAll();
        UpdatePeriodButtons();
        RenderCostAnalytics();
        RenderAnalyticsPage();
    }

    private void UpdatePeriodButtons() =>
        Ui.ApplySegmentedSelection(activePeriod, ActivityUi.AnPeriod24hBtn, ActivityUi.AnPeriod7dBtn, ActivityUi.AnPeriod30dBtn);

    private void SelectComparisonMetric(object sender, RoutedEventArgs e)
    {
        var metric = (string)((Button)sender).Tag;
        userPickedMetric = true;
        if (metric == activeComparisonMetric) return;
        activeComparisonMetric = metric;
        UpdateMetricButtons();
        RenderAnalyticsPage();
    }

    private void SelectAnalyticsBlockWindow(object sender, RoutedEventArgs e)
    {
        var minutes = int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        if (minutes == analyticsBlockMinutes) return;
        analyticsBlockMinutes = minutes;
        hierarchySelections[activeProvider].ResetAll();
        UpdateAnalyticsBlockWindowButtons();
        RenderAnalyticsPage();
    }

    private void UpdateAnalyticsBlockWindowButtons()
    {
        if (AggregateUi.BlockWin5hBtn is null) return;
        Ui.ApplySegmentedSelection(analyticsBlockMinutes.ToString(CultureInfo.InvariantCulture), AggregateUi.BlockWin5hBtn, AggregateUi.BlockWinWeekBtn);
    }

    private void UpdateMetricButtons() =>
        Ui.ApplySegmentedSelection(activeComparisonMetric, AggregateUi.MetricDrop5hBtn, AggregateUi.MetricDropWeekBtn);

    private void RenderCostAnalytics()
    {
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        if (period.ValueKind != JsonValueKind.Object)
        {
            AggregateUi.ApiCostValue.Text = AggregateUi.QuotaRateValue.Text = AggregateUi.CacheSavingsValue.Text = AggregateUi.PaceValue.Text = "—";
            AggregateUi.CostBarChart.Children.Clear();
            AggregateUi.CostBarEmpty.Visibility = Visibility.Visible;
            return;
        }

        var apiCost = period.Get("apiCost");
        var usd = apiCost.Number("usd");
        AggregateUi.ApiCostValue.Text = Money(usd);
        AggregateUi.ApiCostSub.Text = usd.HasValue
            ? $"{Number(apiCost.Count("pricedRequests"))} de {Number(apiCost.Count("totalRequests"))} llamadas tarifadas"
            : "Sin prompts tarifados";

        // Empirical calibration for user's actual plan (falls back to avg/active day until isolated drops are measured)
        var qa = period.Get("quotaAverages");
        var p30Qa = Current.CurrentAnalytics.Get("periods").Get("30d").Get("quotaAverages");
        var usdPer1Pct5h = qa.Number("usdPer1Pct5h") ?? p30Qa.Number("usdPer1Pct5h");
        var calCount5h = qa.Number("usdPer1Pct5h").HasValue ? (qa.Count("calibrated5hTurns") ?? 0) : (p30Qa.Count("calibrated5hTurns") ?? 0);
        var usdPer1PctW = qa.Number("usdPer1PctWeek") ?? p30Qa.Number("usdPer1PctWeek");
        var calCountW = qa.Number("usdPer1PctWeek").HasValue ? (qa.Count("calibratedWeekTurns") ?? 0) : (p30Qa.Count("calibratedWeekTurns") ?? 0);
        var avgDay = qa.Number("avgUsdPerActiveDay");
        var activeDays = qa.Count("activeDays") ?? 0;

        var windows = Current.QuotaFor();
        if (usdPer1Pct5h.HasValue && windows.HasFiveHours)
        {
            AggregateUi.QuotaRateTitle.Text = "Valor de 1 % (5 h)";
            AggregateUi.QuotaRateValue.Text = Money(usdPer1Pct5h);
            AggregateUi.QuotaRateSub.Text = $"{Number(calCount5h)} prompts"
                + (avgDay.HasValue ? $" · {Money(avgDay)}/día" : "");
            AggregateUi.QuotaRateCard.ToolTip = $"Calibración empírica de tu plan:\n"
                + $"• 1 % de 5 h ≈ {Money(usdPer1Pct5h)} ({Number(calCount5h)} prompts aislados)"
                + (usdPer1PctW.HasValue && windows.HasWeekly ? $"\n• 1 % semanal ≈ {Money(usdPer1PctW)}" : "")
                + (avgDay.HasValue ? $"\n• Promedio diario ({activeDays} d): {Money(avgDay)}" : "");
        }
        else if (usdPer1PctW.HasValue && windows.HasWeekly)
        {
            AggregateUi.QuotaRateTitle.Text = "Valor de 1 % (semanal)";
            AggregateUi.QuotaRateValue.Text = Money(usdPer1PctW);
            AggregateUi.QuotaRateSub.Text = $"{Number(calCountW)} prompts"
                + (avgDay.HasValue ? $" · {Money(avgDay)}/día" : "");
            AggregateUi.QuotaRateCard.ToolTip = $"Calibración empírica de tu plan:\n"
                + $"• 1 % semanal ≈ {Money(usdPer1PctW)} ({Number(calCountW)} prompts aislados)"
                + (avgDay.HasValue ? $"\n• Promedio diario ({activeDays} d): {Money(avgDay)}" : "");
        }
        else
        {
            AggregateUi.QuotaRateTitle.Text = "Promedio por día activo";
            AggregateUi.QuotaRateValue.Text = Money(avgDay);
            AggregateUi.QuotaRateSub.Text = activeDays > 0
                ? $"{Number(activeDays)} {(activeDays == 1 ? "día" : "días")} con uso"
                : "Sin días con uso";
            AggregateUi.QuotaRateCard.ToolTip = "Al registrar prompts con baja de cuota aislada, mostrará el equivalente API de cada 1 % de tu plan.";
        }

        var saved = apiCost.Number("cacheSavingsUsd");
        var hitRate = apiCost.Number("cacheHitRatePct");
        AggregateUi.CacheSavingsValue.Text = Money(saved);
        AggregateUi.CacheHitRateLabel.Text = hitRate.HasValue ? $"{hitRate.Value.ToString("0.#", Locale)} % hit" : "—";
        AggregateUi.CacheHitBar.Value = hitRate ?? 0;

        var prompts = period.Count("observedTurns") ?? 0;
        var steps = period.Count("observedRequests") ?? 0;
        var avgPrompt = period.Number("avgCostPerTurnUsd");
        var avgSteps = qa.Number("avgStepsPerTurn");
        AggregateUi.PaceValue.Text = avgPrompt.HasValue ? $"{Money(avgPrompt)} / prompt" : $"{Number(prompts)} prompts";
        AggregateUi.PaceSub.Text = $"{Number(prompts)} prompts · {avgSteps?.ToString("0.#", Locale) ?? "—"} pasos/prompt ({Number(steps)} pasos)";

        // Daily spend chart: show clean daily bars for 7d/30d; in 24h show 7d daily trend so it's always useful and never noisy
        var trendPeriodKey = activePeriod == "24h" ? "7d" : activePeriod;
        var trendPeriod = Current.CurrentAnalytics.Get("periods").Get(trendPeriodKey);
        AggregateUi.CostChartTitle.Text = trendPeriodKey == "30d" ? "Tendencia diaria de gasto (30 días)" : "Tendencia diaria de gasto (7 días)";
        AggregateUi.CostChartSub.Text = $"Total: {Money(trendPeriod.Get("apiCost").Number("usd"))}";

        if (AggregateUi.CostBarChart.IsVisible && trendPeriod.ValueKind == JsonValueKind.Object)
            ChartRenderer.DrawCostBarChart(AggregateUi.CostBarChart, AggregateUi.CostBarEmpty, trendPeriod);
    }

    private void RenderUsageRanking(JsonElement[]? precomputedBlocks = null)
    {
        if (AggregateUi.UsageHierarchyPanel is null) return;
        UpdateAnalyticsBlockWindowButtons();
        var weeklyOnly = IsWeeklyOnly(Current);
        var minutes = weeklyOnly ? 10080 : analyticsBlockMinutes;
        var weekly = minutes == 10080;
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        var projectFilter = SelectedProjectFilter();

        var titleBase = weekly ? "Consumo semanal" : "Consumo por ventanas de 5 h";
        AggregateUi.UsageRankingTitle.Text = projectFilter is not null ? $"{titleBase} · {projectFilter}" : titleBase;

        var weeks = HierarchyRenderer.VisibleWeeks(period.Rows("quotaHierarchy"), projectFilter, weekly);
        var sel = hierarchySelections[activeProvider];
        HierarchyRenderer.Render(AggregateUi.UsageHierarchyPanel, AggregateUi.UsageHierarchyEmpty, weeks, sel,
            showPool: activeProvider == ProviderKind.Antigravity,
            onSelectionChanged: () => RenderUsageRanking(),
            weekly: weekly,
            projectFilter: projectFilter,
            onOpenChat: OpenChatFromExplorer);
        var blocks = precomputedBlocks ?? GetScopedQuotaBlocks(period, minutes, projectFilter, weeks);
        DrawUsageQuotaChart(blocks, minutes, projectFilter is not null);
    }

    private static JsonElement[] GetScopedQuotaBlocks(JsonElement period, int minutes, string? projectFilter, JsonElement[]? precomputedWeeks = null) =>
        InteractionAnalyticsService.ComputeScopedQuotaBlocks(period, minutes, projectFilter, precomputedWeeks);

    private void DrawUsageQuotaChart(IEnumerable<JsonElement> blocks, int minutes, bool projectScoped)
    {
        if (!AggregateUi.QuotaBlocksChart.IsVisible) return;
        var selection = hierarchySelections[activeProvider];
        var key = minutes == 10080 ? selection.WeekKey : selection.BlockKey;
        ChartRenderer.DrawQuotaBlocksChart(AggregateUi.QuotaBlocksChart, AggregateUi.QuotaBlocksEmpty, AggregateUi.QuotaBlocksLegend,
            blocks, minutes, key, projectScoped,
            block => SelectBlockFromChart(block, minutes));
    }

    private JsonElement SelectedModelEffortScope(JsonElement period) =>
        ActivityUi.ProjectPicker?.SelectedItem is ProjectOption { Reference: not "*" } project
            ? period.Get("byProjectModelEffort").Get(project.Reference)
            : period;

    private static void RenderWindowAverage(TextBlock title, TextBlock value, TextBlock subtitle, bool weekly,
        IEnumerable<double?> usage)
    {
        title.Text = weekly ? "Promedio por semana" : "Promedio por ventana de 5 h";
        var stats = InteractionAnalyticsService.ComputeWindowAverage(usage);
        var windows = weekly
            ? (stats.MeasuredCount == 1 ? "semana" : "semanas")
            : (stats.MeasuredCount == 1 ? "ventana" : "ventanas");
        value.Text = stats.Average.HasValue ? Percent(stats.Average) : "—";
        subtitle.Text = stats.MeasuredCount > 0
            ? $"Pico {Percent(stats.Peak)} · {Number(stats.MeasuredCount)} {windows}"
            : "Sin " + windows + " medidas";
    }

    private void RenderAnalyticsPage()
    {
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        var activeMinutes = IsWeeklyOnly(Current) ? 10080 : analyticsBlockMinutes;
        var weekly = activeMinutes == 10080;
        var projectFilter = SelectedProjectFilter();
        AggregateUi.KpiPromptTitle.Text = weekly ? "Promedio / prompt (sem.)" : "Promedio / prompt (5 h)";
        if (period.ValueKind != JsonValueKind.Object)
        {
            RenderUsageRanking([]);
            RenderWindowAverage(AggregateUi.KpiWindowAvgTitle, AggregateUi.KpiWindowAvgValue, AggregateUi.KpiWindowAvgSub, weekly, []);
            AggregateUi.KpiPromptValue.Text = AggregateUi.KpiActivityValue.Text = "—";
            AggregateUi.KpiPromptSub.Text = AggregateUi.KpiActivitySub.Text = "";
            if (projectFilter is null)
                RenderAccountQuotaKpi(activeMinutes);
            else
            {
                AggregateUi.KpiLiveTitle.Text = "Cuota del proyecto";
                AggregateUi.KpiLiveValue.Text = "—";
                AggregateUi.KpiLiveSub.Text = "Esperando análisis";
            }
            AggregateUi.ModelEffortGrid.ItemsSource = null;
            AggregateUi.ModelEffortPagerBar.Visibility = Visibility.Collapsed;
            AggregateUi.QuotaBlocksChart.Children.Clear();
            AggregateUi.QuotaBlocksEmpty.Visibility = Visibility.Visible;
            ChartRenderer.DrawModelComparisonChart(AggregateUi.ModelComparisonChart, AggregateUi.ModelComparisonEmpty, [], activeComparisonMetric);
            ChartRenderer.DrawContextImpactChart(AggregateUi.ContextImpactChart, AggregateUi.ContextImpactEmpty, AggregateUi.ContextImpactInsight, []);
            ChartRenderer.DrawEffortComparisonChart(AggregateUi.EffortImpactChart, AggregateUi.EffortImpactEmpty, AggregateUi.EffortImpactInsight, []);
            return;
        }

        var blockRows = GetScopedQuotaBlocks(period, activeMinutes, projectFilter);
        RenderUsageRanking(blockRows);

        var liveBlock = blockRows.FirstOrDefault(b => b.Get("active").ValueKind == JsonValueKind.True);
        if (projectFilter is not null)
        {
            AggregateUi.KpiLiveTitle.Text = weekly ? "Semana en curso (proyecto)" : "Ventana en curso (proyecto)";
            if (liveBlock.ValueKind == JsonValueKind.Object)
            {
                var used = liveBlock.Number("usedPct");
                var prm = liveBlock.Count("prompts") ?? 0;
                AggregateUi.KpiLiveValue.Text = used.HasValue ? Percent(used) : "Sin baja medida";
                AggregateUi.KpiLiveSub.Text = prm > 0
                    ? $"{Number(prm)} {(prm == 1 ? "prompt" : "prompts")} en la ventana actual"
                    : "Sin consumo atribuido ahora";
            }
            else
            {
                AggregateUi.KpiLiveValue.Text = "—";
                AggregateUi.KpiLiveSub.Text = "Sin actividad en la ventana actual";
            }
        }
        else RenderAccountQuotaKpi(activeMinutes);

        RenderWindowAverage(AggregateUi.KpiWindowAvgTitle, AggregateUi.KpiWindowAvgValue, AggregateUi.KpiWindowAvgSub, weekly,
            blockRows.Select(block => block.Number("usedPct")));

        var scope = SelectedModelEffortScope(period);
        var rows = scope.Rows("byModelEffort").ToArray();
        var quota = scope.Get("quotaAverages");
        var weeklyAvg = quota.Number("avgWeekPerTurnPp");
        var promptAvg = weekly ? weeklyAvg : quota.Number("avg5hPerTurnPp");
        var measured = quota.Count(weekly ? "measuredWeekTurns" : "measured5hTurns") ?? 0;
        AggregateUi.KpiPromptValue.Text = Percent(promptAvg);
        AggregateUi.KpiPromptSub.Text = measured > 0
            ? $"{Number(measured)} {(measured == 1 ? "prompt medido" : "prompts medidos")}"
                + (!weekly && weeklyAvg.HasValue ? $" · {Percent(weeklyAvg)} sem." : "")
            : "Sin bajas aisladas en este período";

        var chatCount = scope.Count("observedSessions") ?? 0;
        var promptCount = scope.Count("observedQuestions") ?? 0;
        var chats = $"{Number(chatCount)} {(chatCount == 1 ? "chat" : "chats")}";
        if (projectFilter is not null)
        {
            AggregateUi.KpiActivityTitle.Text = $"Actividad · {projectFilter}";
            AggregateUi.KpiActivityValue.Text = chats;
            AggregateUi.KpiActivitySub.Text = $"{Number(promptCount)} {(promptCount == 1 ? "prompt" : "prompts")} en el período";
        }
        else
        {
            var measuredTokens = period.Count("tokenSamples") ?? 0;
            var tokensText = measuredTokens == 0 ? "Sin tokens" : $"{ShortNumber(period.Count("tokensObserved"))} tok";
            var hitRate = period.Get("apiCost").Number("cacheHitRatePct");
            AggregateUi.KpiActivityTitle.Text = "Actividad del período";
            AggregateUi.KpiActivityValue.Text = $"{chats} · {Number(promptCount)} pr.";
            AggregateUi.KpiActivitySub.Text = tokensText + (hitRate.HasValue ? $" · caché {hitRate.Value.ToString("0.#", Locale)} %" : "");
        }

        var (pagedRawModels, _) = Current.ModelEffortPager.Slice(rows);
        AggregateUi.ModelEffortGrid.ItemsSource = FormatComparisonRows(pagedRawModels);
        Paginator.RenderBar(AggregateUi.ModelEffortPagerBar, AggregateUi.ModelEffortPager, AggregateUi.ModelEffortPageInfo,
            rows.Length, Current.ModelEffortPager, Paginator.CompactTableSizes, RenderAnalyticsPage);

        if (AggregateUi.ContextImpactChart.IsVisible)
            ChartRenderer.DrawContextImpactChart(AggregateUi.ContextImpactChart, AggregateUi.ContextImpactEmpty, AggregateUi.ContextImpactInsight, period.Rows("contextBuckets"));
        if (AggregateUi.EffortImpactChart.IsVisible)
            ChartRenderer.DrawEffortComparisonChart(AggregateUi.EffortImpactChart, AggregateUi.EffortImpactEmpty,
                AggregateUi.EffortImpactInsight, period.Rows("byEffort"), Current.QuotaFor());
        if (AggregateUi.ModelComparisonChart.IsVisible)
            ChartRenderer.DrawModelComparisonChart(AggregateUi.ModelComparisonChart, AggregateUi.ModelComparisonEmpty, rows,
                activeComparisonMetric, Current.QuotaFor());
    }

    private void RenderAccountQuotaKpi(int minutes)
    {
        var sample = Current.LatestSample;
        var pool = activeProvider == ProviderKind.Antigravity ? "gemini" : null;
        var left = sample?.Left(minutes, pool);
        var title = minutes == 10080 ? "Semana en curso" : "Ventana en curso";
        AggregateUi.KpiLiveTitle.Text = pool is null ? title : title + " · Gemini";
        if (left is null)
        {
            AggregateUi.KpiLiveValue.Text = "—";
            AggregateUi.KpiLiveSub.Text = "Esperando lectura";
            return;
        }
        AggregateUi.KpiLiveValue.Text = $"{Percent(Math.Clamp(100 - left.Value, 0, 100))} usado";
        var reset = sample?.Window(minutes, pool).Date("resetsAt");
        AggregateUi.KpiLiveSub.Text = !Current.LatestSucceeded || (sample is not null && sample.At.AddSeconds(2 * Collector.IntervalSeconds) < DateTimeOffset.UtcNow)
            ? $"Lectura anterior · {ClockTime(sample!.At)}"
            : $"{Percent(left)} disp." + (reset.HasValue ? $" · {FormatCountdown(reset.Value)}" : "");
    }

    private void SelectBlockFromChart(JsonElement clickedBlock, int minutes)
    {
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        if (period.ValueKind != JsonValueKind.Object) return;
        var weekly = minutes == 10080;
        var selection = hierarchySelections[activeProvider];
        var key = HierarchyRenderer.WindowKey(clickedBlock, minutes);
        if (weekly)
        {
            selection.WeekKey = key;
            selection.BlockKey = null;
        }
        else
        {
            selection.BlockKey = key;
        }
        selection.ChatFilterKey = null;
        selection.PromptPager.Reset();
        RenderUsageRanking();
    }

    private static object[] FormatComparisonRows(IEnumerable<JsonElement> rows) =>
        rows.Select(r =>
        {
            var effRaw = r.Text("effort");
            var eff = effRaw == "unspecified" || string.IsNullOrEmpty(effRaw) ? "Sin especificar" : EffortLabel(effRaw);
            var d5 = r.Number("avg5hDropPp");
            var m5 = r.Count("measured5hTurns") ?? 0;
            var dw = r.Number("avgWeekDropPp");
            var mw = r.Count("measuredWeekTurns") ?? 0;
            var avgSteps = r.Number("avgStepsPerTurn");
            return (object)new
            {
                Model = r.Text("model") ?? "—",
                Effort = eff,
                Turns = Number(r.Count("turns")),
                AvgSteps = avgSteps.HasValue ? avgSteps.Value.ToString("0.#", Locale) : "—",
                Cache = Percent(r.Number("cacheHitRatePct")),
                Drop5h = d5.HasValue ? $"{Percent(d5)} ({m5})" : "—",
                DropWeek = dw.HasValue ? $"{Percent(dw)} ({mw})" : "—",
            };
        }).ToArray();
}

using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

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
        Ui.ApplySegmentedSelection(activePeriod, AggregateUi.AnPeriod24hBtn, AggregateUi.AnPeriod7dBtn, AggregateUi.AnPeriod30dBtn);

    private void SelectAnalyticsUnit(object sender, RoutedEventArgs e)
    {
        var unit = (string)((Button)sender).Tag;
        var quota = Current.QuotaFor();
        var nextMode = unit == "api" || !quota.Any
            ? "api"
            : lastAnalyticsQuotaWindow == "week" && quota.HasWeekly
                ? "week"
                : quota.HasFiveHours ? "5h" : "week";
        ApplyAnalyticsModeChange(nextMode);
    }

    private void SelectAnalyticsWindow(object sender, RoutedEventArgs e)
    {
        var window = (string)((Button)sender).Tag;
        if (window is not ("5h" or "week")) return;
        lastAnalyticsQuotaWindow = window;
        ApplyAnalyticsModeChange(window);
    }

    private void ApplyAnalyticsModeChange(string mode)
    {
        userPickedAnalyticsMode = true;
        if (mode == activeAnalyticsMode) return;
        var prevWasQuota = activeAnalyticsMode != "api";
        var nextIsQuota = mode != "api";
        activeAnalyticsMode = mode;
        if (nextIsQuota)
        {
            lastAnalyticsQuotaWindow = mode;
            hierarchySelections[activeProvider].ResetAll();
        }
        UpdateAnalyticsModeButtons();
        ApplyAnalyticsModeLayout(animate: prevWasQuota != nextIsQuota);
        RenderCostAnalytics();
        RenderAnalyticsPage();
        _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
    }

    private void UpdateAnalyticsModeButtons()
    {
        if (AggregateUi.AnalyticsUnitQuotaBtn is null) return;
        var quota = Current.QuotaFor();
        var isApi = activeAnalyticsMode == "api" || !quota.Any;
        AggregateUi.AnalyticsUnitQuotaBtn.Visibility = VisibleWhen(quota.Any);
        Ui.ApplySegmentedSelection(isApi ? "api" : "quota",
            AggregateUi.AnalyticsUnitQuotaBtn, AggregateUi.AnalyticsUnitApiBtn);

        AggregateUi.AnalyticsWindowToggleBox.Visibility = VisibleWhen(!isApi && quota.HasFiveHours && quota.HasWeekly);
        Ui.ApplySegmentedSelection(activeAnalyticsMode == "week" ? "week" : "5h",
            AggregateUi.AnalyticsWindow5hBtn, AggregateUi.AnalyticsWindowWeekBtn);
    }

    private void ApplyAnalyticsModeLayout(bool animate)
    {
        if (AggregateUi.QuotaKpiRow is null) return;
        var quota = Current.QuotaFor();
        var isApi = activeAnalyticsMode == "api" || !quota.Any;
        var isWeek = !isApi && (activeAnalyticsMode == "week" || !quota.HasFiveHours);

        AggregateUi.QuotaKpiRow.Visibility = VisibleWhen(!isApi);
        AggregateUi.UsageRankingCard.Visibility = VisibleWhen(!isApi);
        AggregateUi.ApiKpiRow.Visibility = VisibleWhen(isApi);
        AggregateUi.ApiOverviewSection.Visibility = VisibleWhen(isApi);

        AggregateUi.ModelEffortCol5h.Visibility = VisibleWhen(!isApi && !isWeek && quota.HasFiveHours);
        AggregateUi.ModelEffortColWeek.Visibility = VisibleWhen(!isApi && isWeek && quota.HasWeekly);
        AggregateUi.ModelEffortColApi.Visibility = VisibleWhen(isApi);
        AggregateUi.ModelEffortColApiTotal.Visibility = VisibleWhen(isApi);

        var unit = isApi ? "API ($) / prompt" : isWeek ? "Semanal / prompt" : "Cuota 5 h / prompt";
        AggregateUi.ContextImpactUnit.Text = unit;
        AggregateUi.ModelComparisonUnit.Text = isApi
            ? "Equivalente API / prompt"
            : isWeek ? "Promedio / prompt (semanal)" : "Promedio / prompt (5 h)";
        if (AggregateUi.ModelTableUnit is not null)
            AggregateUi.ModelTableUnit.Text = isApi ? "Tarifas públicas de referencia" : "";

        if (animate)
        {
            Motion.RevealView(isApi ? (FrameworkElement)AggregateUi.ApiOverviewSection : AggregateUi.UsageRankingCard, 8, 170);
        }
    }

    private void RenderCostAnalytics()
    {
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        if (period.ValueKind != JsonValueKind.Object)
        {
            AggregateUi.ApiCostCard.Value = AggregateUi.QuotaRateCard.Value = AggregateUi.CacheSavingsCard.Value = AggregateUi.PaceCard.Value = "—";
            AggregateUi.CostBarChart.Children.Clear();
            AggregateUi.CostBarEmpty.Visibility = Visibility.Visible;
            AggregateUi.TokenCompositionChart?.Children.Clear();
            if (AggregateUi.TokenCompositionEmpty is not null) AggregateUi.TokenCompositionEmpty.Visibility = Visibility.Visible;
            return;
        }

        var apiCost = period.Get("apiCost");
        var usd = apiCost.Number("usd");
        AggregateUi.ApiCostCard.Value = Money(usd);
        AggregateUi.ApiCostCard.Subtitle = usd.HasValue
            ? $"{Number(apiCost.Count("pricedRequests"))} de {Number(apiCost.Count("totalRequests"))} llamadas tarifadas"
            : "Sin prompts tarifados";

        // Keep API KPI purely in USD; preserve empirical plan-quota calibration inside the tooltip
        var qa = period.Get("quotaAverages");
        var p30Qa = Current.CurrentAnalytics.Get("periods").Get("30d").Get("quotaAverages");
        var usdPer1Pct5h = qa.Number("usdPer1Pct5h") ?? p30Qa.Number("usdPer1Pct5h");
        var calCount5h = qa.Number("usdPer1Pct5h").HasValue ? (qa.Count("calibrated5hTurns") ?? 0) : (p30Qa.Count("calibrated5hTurns") ?? 0);
        var usdPer1PctW = qa.Number("usdPer1PctWeek") ?? p30Qa.Number("usdPer1PctWeek");
        var avgDay = qa.Number("avgUsdPerActiveDay");
        var activeDays = qa.Count("activeDays") ?? 0;

        var windows = Current.QuotaFor();
        AggregateUi.QuotaRateCard.Title = "Promedio por día activo";
        AggregateUi.QuotaRateCard.Value = Money(avgDay);
        AggregateUi.QuotaRateCard.Subtitle = activeDays > 0
            ? $"{Number(activeDays)} {(activeDays == 1 ? "día" : "días")} con uso"
            : "Sin días con uso";
        var rateTip = avgDay.HasValue
            ? $"Promedio diario equivalente a tarifa API: {Money(avgDay)}/día ({Number(activeDays)} {(activeDays == 1 ? "día activo" : "días activos")})."
            : "Promedio diario equivalente a tarifa API en días con actividad.";
        if (usdPer1Pct5h.HasValue && windows.HasFiveHours)
            rateTip += $"\n• Referencia calibrada: 1 % de 5 h ≈ {Money(usdPer1Pct5h)} ({Number(calCount5h)} prompts)";
        if (usdPer1PctW.HasValue && windows.HasWeekly)
            rateTip += $"\n• Referencia calibrada: 1 % semanal ≈ {Money(usdPer1PctW)}";
        AggregateUi.QuotaRateCard.ToolTip = rateTip;

        var saved = apiCost.Number("cacheSavingsUsd");
        var hitRate = apiCost.Number("cacheHitRatePct");
        AggregateUi.CacheSavingsCard.Value = Money(saved);
        AggregateUi.CacheSavingsCard.BadgeLabel.Text = hitRate.HasValue ? $"{hitRate.Value.ToString("0.#", Locale)} % hit" : "—";
        Motion.AnimateProgress(AggregateUi.CacheSavingsCard.Bar, hitRate ?? 0);

        var prompts = period.Count("observedTurns") ?? 0;
        var steps = period.Count("observedRequests") ?? 0;
        var avgPrompt = period.Number("avgCostPerTurnUsd");
        var avgSteps = qa.Number("avgStepsPerTurn");
        AggregateUi.PaceCard.Value = avgPrompt.HasValue ? $"{Money(avgPrompt)}" : $"{Number(prompts)} prompts";
        AggregateUi.PaceCard.Subtitle = $"{Number(prompts)} prompts · {avgSteps?.ToString("0.#", Locale) ?? "—"} pasos/prompt ({Number(steps)} pasos)";

        // Daily spend chart: show clean daily bars for 7d/30d; in 24h show 7d daily trend so it's always useful and never noisy
        var trendPeriodKey = activePeriod == "24h" ? "7d" : activePeriod;
        var trendPeriod = Current.CurrentAnalytics.Get("periods").Get(trendPeriodKey);
        AggregateUi.CostChartTitle.Text = trendPeriodKey == "30d" ? "Tendencia diaria de gasto (30 días)" : "Tendencia diaria de gasto (7 días)";
        AggregateUi.CostChartSub.Text = $"Total: {Money(trendPeriod.Get("apiCost").Number("usd"))}";

        if (AggregateUi.CostBarChart.IsVisible && trendPeriod.ValueKind == JsonValueKind.Object)
            ChartRenderer.DrawCostBarChart(AggregateUi.CostBarChart, AggregateUi.CostBarEmpty, trendPeriod);
        if (AggregateUi.TokenCompositionChart is not null && AggregateUi.TokenCompositionChart.IsVisible)
            ChartRenderer.DrawTokenCompositionDonut(AggregateUi.TokenCompositionChart, AggregateUi.TokenCompositionLegend, AggregateUi.TokenCompositionEmpty, period);
    }

    private void RenderUsageRanking(JsonElement[]? precomputedBlocks = null)
    {
        if (AggregateUi.UsageHierarchyPanel is null) return;
        UpdateAnalyticsModeButtons();
        var minutes = ActiveAnalyticsMinutes;
        var weekly = minutes == 10080;
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        var projectFilter = SelectedProjectFilter();

        AggregateUi.UsageRankingTitle.Text = weekly ? "Semanas de cuota" : "Ventanas de 5 h";

        var weeks = HierarchyRenderer.VisibleWeeks(period.Rows("quotaHierarchy"), projectFilter, weekly);
        var sel = hierarchySelections[activeProvider];
        IReadOnlyList<BenchmarkRun> benchmarkRuns;
        try { benchmarkRuns = BenchmarkStore.ReadSnapshot().Runs; }
        catch { benchmarkRuns = []; }

        HierarchyRenderer.Render(AggregateUi.UsageHierarchyPanel, AggregateUi.UsageHierarchyEmpty, weeks, sel,
            provider: activeProvider,
            showPool: activeProvider == ProviderKind.Antigravity,
            onSelectionChanged: () => RenderUsageRanking(),
            weekly: weekly,
            projectFilter: projectFilter,
            onOpenChat: OpenChatFromExplorer,
            onOpenPrompt: OpenPromptFromExplorer,
            onHoverChat: HighlightExplorerChat,
            benchmarkRuns: benchmarkRuns,
            onOpenBenchmarks: () => SelectPage("benchmarks"));
        var blocks = precomputedBlocks ?? GetScopedQuotaBlocks(period, minutes, projectFilter, weeks);
        DrawUsageQuotaChart(blocks, minutes, projectFilter is not null, benchmarkRuns);
    }

    private (ProviderKind Provider, string? AccountScope, long Revision, string Period, int Minutes, string? Project)? scopedQuotaBlocksCacheKey;
    private JsonElement[] scopedQuotaBlocksCacheValue = [];

    private JsonElement[] GetScopedQuotaBlocks(JsonElement period, int minutes, string? projectFilter, JsonElement[]? precomputedWeeks = null)
    {
        var cacheKey = (activeProvider, Current.AccountScope, Current.AnalyticsRevision, activePeriod, minutes, projectFilter);
        if (scopedQuotaBlocksCacheKey == cacheKey)
            return scopedQuotaBlocksCacheValue;
        var blocks = InteractionAnalyticsService.ComputeScopedQuotaBlocks(period, minutes, projectFilter, precomputedWeeks);
        scopedQuotaBlocksCacheKey = cacheKey;
        scopedQuotaBlocksCacheValue = blocks;
        return blocks;
    }

    private void DrawUsageQuotaChart(
        IEnumerable<JsonElement> blocks,
        int minutes,
        bool projectScoped,
        IReadOnlyList<BenchmarkRun>? preloadedBenchmarks = null)
    {
        if (!AggregateUi.QuotaBlocksChart.IsVisible) return;
        var selection = hierarchySelections[activeProvider];
        var key = minutes == 10080 ? selection.WeekKey : selection.BlockKey;
        var weekly = minutes == 10080;
        var blockArray = blocks as JsonElement[] ?? blocks.ToArray();
        var bmRuns = preloadedBenchmarks ?? (BenchmarkStore.ReadSnapshot().Runs);
        var provider = activeProvider;

        selection.ViewportStart = ChartRenderer.DrawQuotaBlocksChart(
            AggregateUi.QuotaBlocksChart,
            AggregateUi.QuotaBlocksEmpty,
            AggregateUi.QuotaBlocksLegend,
            blockArray,
            minutes,
            key,
            projectScoped,
            block => SelectBlockFromChart(block, minutes),
            viewportStart: selection.ViewportStart,
            followSelection: selection.FollowSelection,
            onPanViewport: nextStart =>
            {
                selection.ViewportStart = nextStart;
                selection.FollowSelection = false;
                DrawUsageQuotaChart(blockArray, minutes, projectScoped, bmRuns);
            },
            benchmarkSummaryForBlock: projectScoped ? null : block =>
            {
                var summary = BenchmarkWindowMatcher.MatchForWindow(
                    bmRuns, provider, block.Text("pool"),
                    block.Date("startsAt"), block.Date("endsAt"), block.Date("resetsAt"), weekly);
                return (summary.AttributedDropPp, summary.Runs.Length, summary.RunningCount);
            });
    }

    private JsonElement SelectedModelEffortScope(JsonElement period) =>
        Current.SelectedProject is { } projRef && projRef != "*"
            ? period.Get("byProjectModelEffort").Get(projRef)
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
        ApplyAnalyticsModeLayout(animate: false);
        var period = Current.CurrentAnalytics.Get("periods").Get(activePeriod);
        var activeMinutes = ActiveAnalyticsMinutes;
        var weekly = activeMinutes == 10080;
        var isApi = activeAnalyticsMode == "api" || !Current.QuotaFor().Any;
        var chartMode = isApi ? "api" : activeAnalyticsMode;
        var projectFilter = SelectedProjectFilter();
        AggregateUi.KpiPromptCard.Title = weekly ? "Promedio / prompt (sem.)" : "Promedio / prompt (5 h)";

        if (period.ValueKind != JsonValueKind.Object)
        {
            if (!isApi)
            {
                RenderUsageRanking([]);
                RenderWindowAverage(AggregateUi.KpiWindowAvgCard.TitleLabel, AggregateUi.KpiWindowAvgCard.ValueLabel, AggregateUi.KpiWindowAvgCard.SubtitleLabel, weekly, []);
                AggregateUi.KpiPromptCard.Value = AggregateUi.KpiActivityCard.Value = "—";
                AggregateUi.KpiPromptCard.Subtitle = AggregateUi.KpiActivityCard.Subtitle = "";
                if (projectFilter is null)
                    RenderAccountQuotaKpi(activeMinutes);
                else
                {
                    AggregateUi.KpiLiveCard.Title = "Cuota del proyecto";
                    AggregateUi.KpiLiveCard.Value = "—";
                    AggregateUi.KpiLiveCard.Subtitle = "Esperando análisis";
                    AggregateUi.KpiLiveCard.ShowBar = false;
                }
            }
            AggregateUi.ModelEffortGrid.ItemsSource = null;
            AggregateUi.ModelEffortPagerBar.Visibility = Visibility.Collapsed;
            AggregateUi.QuotaBlocksChart.Children.Clear();
            AggregateUi.QuotaBlocksEmpty.Visibility = Visibility.Visible;
            ChartRenderer.DrawModelComparisonChart(AggregateUi.ModelComparisonChart, AggregateUi.ModelComparisonEmpty, [], ActiveComparisonMetric);
            ChartRenderer.DrawContextImpactChart(AggregateUi.ContextImpactChart, AggregateUi.ContextImpactEmpty, AggregateUi.ContextImpactInsight, [], chartMode);
            return;
        }

        if (!isApi)
        {
            var blockRows = GetScopedQuotaBlocks(period, activeMinutes, projectFilter);
            RenderUsageRanking(blockRows);

            var liveBlock = blockRows.FirstOrDefault(b => b.Get("active").ValueKind == JsonValueKind.True);
            if (projectFilter is not null)
            {
                AggregateUi.KpiLiveCard.Title = weekly ? "Semana en curso (proyecto)" : "Ventana en curso (proyecto)";
                AggregateUi.KpiLiveCard.PaceTrack.Visibility = Visibility.Collapsed;
                if (liveBlock.ValueKind == JsonValueKind.Object)
                {
                    var used = liveBlock.Number("usedPct");
                    var prm = liveBlock.Count("prompts") ?? 0;
                    AggregateUi.KpiLiveCard.Value = used.HasValue ? Ui.FormatDropText(used) : "Sin baja medida";
                    AggregateUi.KpiLiveCard.Subtitle = prm > 0
                        ? $"{Number(prm)} {(prm == 1 ? "prompt" : "prompts")} en la ventana actual"
                        : "Sin consumo atribuido ahora";
                    if (used.HasValue)
                    {
                        var barBrushKey = used >= 85 ? "AccentDanger" : used >= 70 ? "AccentAmber" : (weekly ? "AccentSecondary" : "AccentPrimary");
                        AggregateUi.KpiLiveCard.ValueLabel.SetResourceReference(TextBlock.ForegroundProperty, barBrushKey);
                        AggregateUi.KpiLiveCard.Bar.SetResourceReference(ProgressBar.ForegroundProperty, barBrushKey);
                        Motion.AnimateProgress(AggregateUi.KpiLiveCard.Bar, Math.Clamp(used.Value, 0, 100));
                        AggregateUi.KpiLiveCard.ShowBar = true;
                    }
                    else
                    {
                        AggregateUi.KpiLiveCard.ShowBar = false;
                    }
                }
                else
                {
                    AggregateUi.KpiLiveCard.Value = "—";
                    AggregateUi.KpiLiveCard.ValueLabel.SetResourceReference(TextBlock.ForegroundProperty, weekly ? "AccentSecondary" : "AccentPrimary");
                    AggregateUi.KpiLiveCard.Subtitle = "Sin actividad en la ventana actual";
                    AggregateUi.KpiLiveCard.ShowBar = false;
                }
            }
            else RenderAccountQuotaKpi(activeMinutes);

            RenderWindowAverage(AggregateUi.KpiWindowAvgCard.TitleLabel, AggregateUi.KpiWindowAvgCard.ValueLabel, AggregateUi.KpiWindowAvgCard.SubtitleLabel, weekly,
                blockRows.Select(block => block.Number("usedPct")));
        }

        var scope = SelectedModelEffortScope(period);
        var rows = scope.Rows("byModelEffort").ToArray();
        if (!isApi)
        {
            var quota = scope.Get("quotaAverages");
            var weeklyAvg = quota.Number("avgWeekPerTurnPp");
            var promptAvg = weekly ? weeklyAvg : quota.Number("avg5hPerTurnPp");
            var measured = quota.Count(weekly ? "measuredWeekTurns" : "measured5hTurns") ?? 0;
            AggregateUi.KpiPromptCard.Value = Ui.FormatDropText(promptAvg);
            AggregateUi.KpiPromptCard.Subtitle = measured > 0
                ? $"{Number(measured)} {(measured == 1 ? "prompt medido" : "prompts medidos")}"
                : "Sin bajas aisladas en este período";

            var chatCount = scope.Count("observedSessions") ?? 0;
            var promptCount = scope.Count("observedQuestions") ?? 0;
            var chats = $"{Number(chatCount)} {(chatCount == 1 ? "chat" : "chats")}";
            if (projectFilter is not null)
            {
                AggregateUi.KpiActivityCard.Title = $"Actividad · {projectFilter}";
                AggregateUi.KpiActivityCard.Value = chats;
                AggregateUi.KpiActivityCard.Subtitle = $"{Number(promptCount)} {(promptCount == 1 ? "prompt" : "prompts")} en el período";
            }
            else
            {
                var measuredTokens = period.Count("tokenSamples") ?? 0;
                var tokensText = measuredTokens == 0 ? "Sin tokens" : $"{ShortNumber(period.Count("tokensObserved"))} tok";
                var hitRate = period.Get("apiCost").Number("cacheHitRatePct");
                AggregateUi.KpiActivityCard.Title = "Actividad del período";
                AggregateUi.KpiActivityCard.Value = $"{chats} · {Number(promptCount)} pr.";
                AggregateUi.KpiActivityCard.Subtitle = tokensText + (hitRate.HasValue ? $" · caché {hitRate.Value.ToString("0.#", Locale)} %" : "");
            }
        }

        var (pagedRawModels, _) = Current.ModelEffortPager.Slice(rows);
        AggregateUi.ModelEffortGrid.ItemsSource = FormatComparisonRows(pagedRawModels);
        Paginator.RenderBar(AggregateUi.ModelEffortPagerBar, AggregateUi.ModelEffortPager, AggregateUi.ModelEffortPageInfo,
            rows.Length, Current.ModelEffortPager, Paginator.CompactTableSizes, RenderAnalyticsPage);

        if (AggregateUi.ContextImpactChart.IsVisible)
            ChartRenderer.DrawContextImpactChart(AggregateUi.ContextImpactChart, AggregateUi.ContextImpactEmpty,
                AggregateUi.ContextImpactInsight, period.Rows("contextBuckets"), chartMode);
        if (AggregateUi.ModelComparisonChart.IsVisible)
            ChartRenderer.DrawModelComparisonChart(AggregateUi.ModelComparisonChart, AggregateUi.ModelComparisonEmpty, rows,
                ActiveComparisonMetric, Current.QuotaFor());

        RenderWasteAlerts(period, isApi, weekly);
    }

    private void RenderWasteAlerts(JsonElement period, bool isApi, bool isWeek)
    {
        if (AggregateUi.WasteAlertsCard is null || AggregateUi.WasteAlertTiles is null || AggregateUi.WasteAlertExamplesPanel is null)
            return;

        var waste = period.Get("wasteSummary");
        if (waste.ValueKind != JsonValueKind.Object)
        {
            AggregateUi.WasteAlertsCard.Visibility = Visibility.Collapsed;
            return;
        }

        var cacheBust = waste.Get("cacheBust");
        var longCtx = waste.Get("longContext");
        var toolLoop = waste.Get("toolLoop");
        var cCount = cacheBust.Count("count") ?? 0;
        var lCount = longCtx.Count("count") ?? 0;
        var tCount = toolLoop.Count("count") ?? 0;
        var total = cCount + lCount + tCount;

        if (total == 0)
        {
            AggregateUi.WasteAlertsCard.Visibility = Visibility.Collapsed;
            return;
        }

        AggregateUi.WasteAlertsCard.Visibility = Visibility.Visible;
        var thresholdK = (waste.Count("longContextThreshold") ?? 200_000) / 1000;

        if (AggregateUi.WasteAlertHeaderBadges is not null)
        {
            AggregateUi.WasteAlertHeaderBadges.Children.Clear();
            void AddHeaderBadge(long count, string text, string bgKey, string fgKey)
            {
                if (count <= 0) return;
                var pill = Ui.BuildBadge(text, bgKey, fgKey);
                pill.Margin = new Thickness(6, 0, 0, 0);
                AggregateUi.WasteAlertHeaderBadges.Children.Add(pill);
            }
            AddHeaderBadge(cCount, $"{Number(cCount)} caché roto", "BgDangerTint", "AccentDanger");
            AddHeaderBadge(lCount, $"{Number(lCount)} ctx >{thresholdK}k", "BgWarningTint", "AccentAmber");
            AddHeaderBadge(tCount, $"{Number(tCount)} {(tCount == 1 ? "bucle" : "bucles")}", "BgWarningTint", "AccentAmber");
        }

        AggregateUi.WasteAlertTiles.Children.Clear();
        AggregateUi.WasteAlertExamplesPanel.Children.Clear();

        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var surfaceBg = Ui.Theme("BgSurface");
        var hoverBg = Ui.Theme("BgHover");
        var borderSubtle = Ui.Theme("BorderSubtle");
        var accentFg = Ui.Theme("AccentPrimary");
        var warnFg = Ui.Theme("AccentAmber");
        var dangerFg = Ui.Theme("AccentDanger");
        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");

        void AddWasteTile(string title, string iconKey, long count, JsonElement bucket, string fallbackSub, string hint, bool isDanger)
        {
            var hasHits = count > 0;
            var accentBrush = hasHits ? (isDanger ? dangerFg : warnFg) : muted;
            var metric = !hasHits
                ? "Sin casos detectados"
                : isApi
                    ? $"{Money(bucket.Number("totalUsd"))} equiv. API"
                    : bucket.Number("avg5hDropPp") is { } d5 && !isWeek
                        ? $"Prom. {Percent(d5)} / prompt (5 h)"
                        : fallbackSub;

            var stripe = new Border
            {
                Width = 3.5, CornerRadius = new CornerRadius(2),
                Background = hasHits ? accentBrush : borderSubtle,
                Margin = new Thickness(0, 1, 10, 1), VerticalAlignment = VerticalAlignment.Stretch,
            };
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var headRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            headRow.Children.Add(Ui.Icon(iconKey, accentBrush, size: 12, margin: new Thickness(0, 0, 6, 0)));
            headRow.Children.Add(new TextBlock { Text = title, FontSize = 11.5, Foreground = accentBrush, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(headRow);
            sp.Children.Add(new TextBlock { Text = hasHits ? $"{Number(count)} {(count == 1 ? "prompt" : "prompts")}" : "0", FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = hasHits ? primary : muted, Margin = new Thickness(0, 3, 0, 1) });
            sp.Children.Add(new TextBlock { Text = metric, FontSize = 11, Foreground = muted });

            var dock = new DockPanel();
            DockPanel.SetDock(stripe, Dock.Left);
            dock.Children.Add(stripe);
            dock.Children.Add(sp);

            var tile = new Border
            {
                Background = surfaceAlt,
                BorderBrush = borderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 9, 12, 9),
                Margin = new Thickness(5, 0, 5, 0),
                ToolTip = hint,
                Child = dock,
            };
            AggregateUi.WasteAlertTiles.Children.Add(tile);
        }

        AddWasteTile("Caché roto (<50 % hit)", "IconBoltGeo", cCount, cacheBust,
            "Menos de la mitad del caché reutilizado",
            "Prompts con ≥3 pasos y ≥40k tokens de entrada donde se perdió más de la mitad del caché.", isDanger: true);
        AddWasteTile($"Contexto largo (>{thresholdK}k)", "IconLayersGeo", lCount, longCtx,
            "Tramo de contexto más costoso",
            $"Prompts que superaron {thresholdK}k tokens de contexto (tramo más costoso en cuota y API).", isDanger: false);
        AddWasteTile("Bucles largos (>15 pasos)", "IconRefreshGeo", tCount, toolLoop,
            "Turnos con más de 15 llamadas seguidas",
            "Prompts que encadenaron más de 15 llamadas/herramientas en un solo turno.", isDanger: false);

        var examples = new List<(string Tag, bool Danger, JsonElement Ex)>();
        foreach (var ex in cacheBust.Rows("topExamples").Take(2)) examples.Add(("Caché roto", true, ex));
        foreach (var ex in longCtx.Rows("topExamples").Take(2)) examples.Add(($"Contexto >{thresholdK}k", false, ex));
        foreach (var ex in toolLoop.Rows("topExamples").Take(2)) examples.Add(("Bucle largo", false, ex));

        var shownExamples = examples.Take(5).ToArray();
        if (AggregateUi.WasteAlertExamplesFrame is not null)
            AggregateUi.WasteAlertExamplesFrame.Visibility = VisibleWhen(shownExamples.Length > 0);

        for (var i = 0; i < shownExamples.Length; i++)
        {
            var (tag, isDanger, ex) = shownExamples[i];
            var sessionRef = ex.Text("session");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var head = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var pill = Ui.BuildBadge(tag, isDanger ? "BgDangerTint" : "BgWarningTint", isDanger ? "AccentDanger" : "AccentAmber");
            pill.Margin = new Thickness(0, 0, 8, 0);
            head.Children.Add(pill);
            head.Children.Add(new TextBlock
            {
                Text = ex.Text("title") ?? "Chat local",
                FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = primary,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            Grid.SetColumn(head, 0);
            grid.Children.Add(head);

            var detailParts = new List<string>();
            if (ex.Text("project") is { Length: > 0 } proj) detailParts.Add(proj);
            if (ex.Count("steps") is { } st) detailParts.Add($"{Number(st)} pasos");
            if (ex.Count("maxContextTokens") is > 0 and var ctx) detailParts.Add($"{ShortNumber(ctx)} ctx");
            if (ex.Number("cacheHitPct") is { } ch) detailParts.Add($"caché {Percent(ch)}");
            if (isApi && ex.Number("usd") is { } usd) detailParts.Add(Money(usd));
            else if (!isApi && !isWeek && ex.Number("drop5hPp") is { } d5) detailParts.Add($"{Ui.FormatDropText(d5)} (5 h)");
            else if (!isApi && isWeek && ex.Number("dropWeekPp") is { } dw) detailParts.Add($"{Ui.FormatDropText(dw)} (sem.)");

            var metaLabel = new TextBlock
            {
                Text = string.Join(" · ", detailParts),
                FontSize = 11, Foreground = muted, Margin = new Thickness(12, 0, 12, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(metaLabel, 1);
            grid.Children.Add(metaLabel);

            var arrow = !string.IsNullOrEmpty(sessionRef)
                ? new TextBlock
                {
                    Text = "↗", FontSize = 12, Foreground = muted, VerticalAlignment = VerticalAlignment.Center,
                }
                : null;
            if (arrow is not null)
            {
                Grid.SetColumn(arrow, 2);
                grid.Children.Add(arrow);
            }

            var rowBorder = new Border
            {
                Background = surfaceBg,
                BorderBrush = i < shownExamples.Length - 1 ? borderSubtle : System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, i < shownExamples.Length - 1 ? 1 : 0),
                Padding = new Thickness(10, 7.5, 12, 7.5),
                Child = grid,
                Cursor = !string.IsNullOrEmpty(sessionRef) ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow,
                ToolTip = !string.IsNullOrEmpty(sessionRef) ? "Clic para abrir este chat" : null,
            };
            rowBorder.MouseEnter += (_, _) =>
            {
                rowBorder.Background = hoverBg;
                if (arrow is not null) arrow.Foreground = accentFg;
            };
            rowBorder.MouseLeave += (_, _) =>
            {
                rowBorder.Background = surfaceBg;
                if (arrow is not null) arrow.Foreground = muted;
            };
            if (!string.IsNullOrEmpty(sessionRef))
                rowBorder.MouseLeftButtonUp += (_, _) => OpenChatFromExplorer(sessionRef);
            AggregateUi.WasteAlertExamplesPanel.Children.Add(rowBorder);
        }
    }

    private void RenderAccountQuotaKpi(int minutes)
    {
        var sample = Current.LatestSample;
        var pool = activeProvider == ProviderKind.Antigravity ? "gemini" : null;
        var left = sample?.Left(minutes, pool);
        var isWeek = minutes == 10080;
        var defaultBrushKey = isWeek ? "AccentSecondary" : "AccentPrimary";
        var title = isWeek ? "Semana en curso" : "Ventana en curso";
        AggregateUi.KpiLiveCard.Title = pool is null ? title : title + " · Gemini";
        if (left is null)
        {
            AggregateUi.KpiLiveCard.Value = "—";
            AggregateUi.KpiLiveCard.ValueLabel.SetResourceReference(TextBlock.ForegroundProperty, defaultBrushKey);
            AggregateUi.KpiLiveCard.Subtitle = "Esperando lectura";
            AggregateUi.KpiLiveCard.ShowBar = false;
            AggregateUi.KpiLiveCard.PaceTrack.Visibility = Visibility.Collapsed;
            return;
        }
        var used = Math.Clamp(100.0 - left.Value, 0, 100);
        var brushKey = used >= 85 ? "AccentDanger" : used >= 70 ? "AccentAmber" : defaultBrushKey;
        AggregateUi.KpiLiveCard.Value = $"{Percent(used)} usado";
        AggregateUi.KpiLiveCard.ValueLabel.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        AggregateUi.KpiLiveCard.Bar.SetResourceReference(ProgressBar.ForegroundProperty, brushKey);
        Motion.AnimateProgress(AggregateUi.KpiLiveCard.Bar, used);
        AggregateUi.KpiLiveCard.ShowBar = true;

        var reset = sample?.Window(minutes, pool).Date("resetsAt");
        if (isWeek && reset is { } rAt && rAt > DateTimeOffset.UtcNow && (rAt - DateTimeOffset.UtcNow).TotalHours is > 0.5 and < 167.5 and var remainingHours)
        {
            var idealUsedPct = (168.0 - remainingHours) / 168.0 * 100.0;
            Ui.SetProportionalMarker(AggregateUi.KpiLiveCard.PaceTrack, idealUsedPct,
                $"Ritmo ideal a esta altura de la semana: {Percent(Math.Clamp(idealUsedPct, 2.0, 98.0))} usado");
        }
        else
        {
            Ui.SetProportionalMarker(AggregateUi.KpiLiveCard.PaceTrack, null);
        }

        AggregateUi.KpiLiveCard.Subtitle = !Current.LatestSucceeded || (sample is not null && sample.At.AddSeconds(2 * Collector.IntervalSeconds) < DateTimeOffset.UtcNow)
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
        selection.FollowSelection = true;
        selection.PromptPager.Reset();
        RenderUsageRanking();
    }

    private static object[] FormatComparisonRows(IEnumerable<JsonElement> rows) =>
        rows.Select(r =>
        {
            var effRaw = r.Text("effort");
            var eff = effRaw == "unspecified" || string.IsNullOrEmpty(effRaw) ? "—" : EffortLabel(effRaw);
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
                Drop5h = d5.HasValue ? $"{Ui.FormatDropText(d5)} ({m5})" : "—",
                DropWeek = dw.HasValue ? $"{Ui.FormatDropText(dw)} ({mw})" : "—",
                AvgUsd = Money(r.Number("avgCostPerTurnUsd")),
                TotalUsd = Money(r.Number("usd")),
            };
        }).ToArray();
}

using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Pricing;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private bool IsValueTabVisible => activePage == "overview" && PlanPanel.Visibility == Visibility.Visible;
    private BenchmarkValueTabView ValueUi => (BenchmarkValueTabView)PlanContent.Content;

    private void ShowOverviewPlan(bool open)
    {
        if (open && PlanContent.Content == null)
        {
            var plan = new BenchmarkValueTabView();
            plan.ClickTranslatePresetRequested += ClickTranslatePreset;
            plan.SelectValueProviderRequested += SelectValueProvider;
            plan.SelectValueCalibSourceRequested += SelectValueCalibSource;
            plan.EditBenchmarkValueMonthlyRequested += EditBenchmarkValueMonthly;
            plan.EditValueTranslateUsdRequested += EditValueTranslateUsd;
            PlanContent.Content = plan;
        }
        OverviewPanel.Visibility = VisibleWhen(!open);
        PlanPanel.Visibility = VisibleWhen(open);
        MainScroll.ScrollToTop();
        if (open)
        {
            SyncPlanProviders();
            if (IsValueTabVisible) RenderBenchmarkValueTab();
        }
        else DrawVisibleCharts();
    }

    private void SyncPlanProviders()
    {
        var count = providers.Values.Count(p => p.Detected);
        OverviewUi.OpenPlanValue.Visibility = VisibleWhen(count > 0);
        if (PlanContent.Content == null) return;
        if (count == 0 && IsValueTabVisible) ShowOverviewPlan(false);
        ValueUi.ValueProviderPicker.Visibility = VisibleWhen(count > 1);
        ValueUi.ValProvCodexBtn.Visibility = VisibleWhen(providers[ProviderKind.Codex].Detected);
        ValueUi.ValProvAgBtn.Visibility = VisibleWhen(providers[ProviderKind.Antigravity].Detected);
        ValueUi.ValProvClaudeBtn.Visibility = VisibleWhen(providers[ProviderKind.ClaudeCode].Detected);
    }

    private sealed record ValueRow(
        string Task,
        string ModelEffort,
        string Skills,
        string SkillsHint,
        string ApiPerRun,
        string ApiHint,
        string Real5h,
        string RunsPer5h,
        string RealWeek,
        string RunsPerWeek,
        string WindowHint,
        string PlanMultiple,
        string MultipleHint);

    private readonly Dictionary<string, BenchmarkApiCost> benchmarkApiCosts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BenchmarkTokenUsage?> billingTokenCache = new(StringComparer.Ordinal);
    private string? benchmarkApiCostsKey;
    private int benchmarkPriceRevision;
    private BenchmarkRun[]? pricedSnapshot;
    private string? pricedStamp;
    private string? benchmarkValueKey;
    private ValueScope[] valueScopes = [];
    private ValueSummary[] valueSummaries = [];
    private Dictionary<string, double>? monthlyPlanPrices;
    private ProviderKind valueProvider = ProviderKind.Codex;
    private bool updatingBenchmarkPrice;

    private Dictionary<string, double> EnsureMonthlyPricesLoaded() =>
        monthlyPlanPrices ??= AppSettings.Load().MonthlyPlanPrices;

    private void SelectValueProvider(object sender, RoutedEventArgs e)
    {
        var next = ProviderKindExtensions.FromTag((string)((Button)sender).Tag);
        if (next == valueProvider || !providers[next].Detected) return;
        valueProvider = next;
        RenderBenchmarkValueTab();
    }

    private void SelectValueCalibSource(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && IsValueTabVisible) RenderValueKpisAndTranslator();
    }

    private void EditValueTranslateUsd(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && IsValueTabVisible) RenderValueKpisAndTranslator();
    }

    private void ClickTranslatePreset(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } && ValueUi.ValTranslateUsdBox is not null)
        {
            ValueUi.ValTranslateUsdBox.Text = raw;
            RenderValueKpisAndTranslator();
        }
    }

    private System.Windows.Threading.DispatcherTimer? monthlyPriceSaveTimer;

    private void ScheduleMonthlyPriceSave(Dictionary<string, double> prices)
    {
        var snapshot = new Dictionary<string, double>(prices, StringComparer.OrdinalIgnoreCase);
        monthlyPriceSaveTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        monthlyPriceSaveTimer.Stop();
        monthlyPriceSaveTimer.Tag = snapshot;
        monthlyPriceSaveTimer.Tick -= FlushMonthlyPriceSave;
        monthlyPriceSaveTimer.Tick += FlushMonthlyPriceSave;
        monthlyPriceSaveTimer.Start();
    }

    private void FlushMonthlyPriceSave(object? sender, EventArgs e)
    {
        if (monthlyPriceSaveTimer is null) return;
        monthlyPriceSaveTimer.Stop();
        if (monthlyPriceSaveTimer.Tag is Dictionary<string, double> snapshot)
            _ = Task.Run(() => AppSettings.SaveMonthlyPlanPrices(snapshot));
    }

    private void EditBenchmarkValueMonthly(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || updatingBenchmarkPrice || ValueUi.BenchmarkValueMonthly is null) return;
        var prices = EnsureMonthlyPricesLoaded();
        var (planKey, _) = DetectProviderPlanKeyAndLabel(valueProvider);
        var raw = ValueUi.BenchmarkValueMonthly.Text.Trim();
        if (TryParseUserDecimal(raw, out var price) && price >= 0)
        {
            prices[planKey] = price;
            ScheduleMonthlyPriceSave(prices);
        }
        else if (string.IsNullOrWhiteSpace(raw))
        {
            prices.Remove(planKey);
            ScheduleMonthlyPriceSave(prices);
        }
        RenderValueKpisAndTranslator();
        RenderBenchmarkValueRows();
    }

    private (string PlanKey, string PlanLabel) DetectProviderPlanKeyAndLabel(ProviderKind kind)
    {
        var sample = providers[kind].LatestSample;
        if (kind == ProviderKind.Codex)
        {
            var rawPlan = sample?.Quota.Text("plan");
            if (string.IsNullOrWhiteSpace(rawPlan))
            {
                rawPlan = BenchmarkStore.Read()
                    .Where(r => r.Attempt.IsProvider(kind) && r.BelongsTo(providers[kind].AccountScope))
                    .OrderByDescending(r => r.Attempt.Sent)
                    .Select(r => r.Attempt.PlanForValue)
                    .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
            }
            var label = sample is not null
                ? FormatPlanLabel(rawPlan, sample.IsWeeklyOnly, ProviderKind.Codex)
                : !string.IsNullOrWhiteSpace(rawPlan) ? FormatPlanLabel(rawPlan, false, ProviderKind.Codex) : "Codex (detectando…)";
            var key = !string.IsNullOrWhiteSpace(rawPlan) ? $"Codex|{rawPlan.Trim().ToLowerInvariant()}" : "Codex";
            return (key, label);
        }
        else if (kind == ProviderKind.ClaudeCode)
        {
            var rawPlan = sample?.Quota.Text("plan");
            var label = sample is not null
                ? FormatPlanLabel(rawPlan, sample.IsWeeklyOnly, ProviderKind.ClaudeCode)
                : !string.IsNullOrWhiteSpace(rawPlan) ? FormatPlanLabel(rawPlan, false, ProviderKind.ClaudeCode) : "Claude Code (chats locales)";
            var key = !string.IsNullOrWhiteSpace(rawPlan) ? $"ClaudeCode|{rawPlan.Trim().ToLowerInvariant()}" : "ClaudeCode";
            return (key, label);
        }
        else
        {
            var weeklyOnly = sample is not null && sample.IsWeeklyOnly;
            var label = sample is null
                ? "Antigravity (detectando…)"
                : $"Antigravity · {AntigravityQuotaLabel(sample)}";
            var key = sample is null ? "Antigravity" : weeklyOnly ? "Antigravity|weekly" : "Antigravity|paid";
            return (key, label);
        }
    }

    private double ResolveMonthlyUsd(ProviderKind kind)
    {
        var (planKey, _) = DetectProviderPlanKeyAndLabel(kind);
        var sample = providers[kind].LatestSample;
        var fallback = AppSettings.DefaultMonthlyUsd(kind, sample?.Quota.Text("plan") ?? planKey.Split('|').Last(),
            sample?.IsWeeklyOnly == true);
        return PlanComparison.MonthlyPrice(EnsureMonthlyPricesLoaded(), planKey, fallback);
    }

    private void RenderBenchmarkValueTab()
    {
        if (ValueUi.ValDetectedPlanText is null) return;
        Ui.ApplySegmentedSelection(valueProvider.Tag(), ValueUi.ValProvCodexBtn, ValueUi.ValProvAgBtn, ValueUi.ValProvClaudeBtn);
        var (planKey, planLabel) = DetectProviderPlanKeyAndLabel(valueProvider);
        var planChanged = ValueUi.SetPlanContext(planKey, providers[valueProvider].AccountScope);
        ValueUi.ValDetectedPlanText.Text = planLabel;
        ValueUi.ValDetectedPlanText.ToolTip = valueProvider switch
        {
            ProviderKind.Codex => "Plan detectado automáticamente desde tu cuenta de Codex.",
            ProviderKind.ClaudeCode => "Plan detectado automáticamente desde Claude Code.",
            _ => "Detectado automáticamente según las ventanas activas reportadas por Antigravity.",
        };

        if (planChanged || !ValueUi.BenchmarkValueMonthly.IsKeyboardFocusWithin)
        {
            var monthly = ResolveMonthlyUsd(valueProvider);
            updatingBenchmarkPrice = true;
            try { ValueUi.BenchmarkValueMonthly.Text = monthly.ToString("0.##", Locale); }
            finally { updatingBenchmarkPrice = false; }
        }

        RenderValueKpisAndTranslator();
        _ = RefreshBenchmarkValueTableAsync();
    }

    private void RenderValueKpisAndTranslator()
    {
        if (ValueUi.ValKpiRealizedCard is null) return;

        List<BenchmarkRun> allRuns;
        try { allRuns = BenchmarkStore.Read().Where(IsCurrentBenchmark).ToList(); }
        catch { allRuns = []; }

        var cal = PlanValueEngine.ComputeCalibration(
            valueProvider, providers[valueProvider].CurrentAnalytics, allRuns, benchmarkApiCosts,
            ValueUi.ValCalibSourcePicker?.SelectedIndex ?? 0);
        var windows = providers[valueProvider].QuotaFor();
        cal = cal with
        {
            Short5h = windows.HasFiveHours ? cal.Short5h : null,
            Week = windows.HasWeekly ? cal.Week : null,
        };
        ValueUi.ValKpi5hCard.Visibility = ValueUi.ValTrans5hCard.Visibility = VisibleWhen(windows.HasFiveHours);
        ValueUi.ValKpiWeekCard.Visibility = ValueUi.ValKpiCeilingCard.Visibility =
            ValueUi.ValTransWeekCard.Visibility = ValueUi.ValTransEffCard.Visibility = VisibleWhen(windows.HasWeekly);
        ValueUi.ValueShortCol.Visibility = ValueUi.ValueRunsShortCol.Visibility = VisibleWhen(windows.HasFiveHours);
        ValueUi.ValueWeekCol.Visibility = ValueUi.ValueRunsWeekCol.Visibility = ValueUi.ValuePlanCol.Visibility = VisibleWhen(windows.HasWeekly);
        var monthly = ResolveMonthlyUsd(valueProvider);
        ValueUi.Translator.Visibility = VisibleWhen(windows.Any);

        var realized = cal.Realized30d;
        var realizedCard = ValueUi.ValKpiRealizedCard;
        realizedCard.Value = MoneyCompact(realized.Usd);
        realizedCard.Subtitle = realized.CoverageLabel ?? "Cobertura desconocida";
        if (realized.Usd is { } realizedUsd)
        {
            var amountDescription = realized.IsPartial
                ? "Subtotal de las llamadas tarifadas de los últimos 30 días"
                : "Equivalente a tarifa API en los últimos 30 días";
            var comparison = monthly > 0 ? $" · {Fixed(realizedUsd / monthly, "0.0")}× tu abono mensual" : "";
            realizedCard.ToolTip = $"{amountDescription} · {Money(realizedUsd)}{comparison}";
        }
        else
        {
            realizedCard.ToolTip = realized.TotalRequests is > 0
                ? "Las llamadas registradas no tienen un equivalente API disponible."
                : null;
        }

        // Hero KPI 2: Monthly plan capacity (SemiAnalysis ceiling)
        if (cal.Week is { } bandW)
        {
            var monthLow = bandW.Low * 100.0 * PlanValueEngine.WeeksPerMonth;
            var monthHigh = bandW.High * 100.0 * PlanValueEngine.WeeksPerMonth;
            ValueUi.ValKpiCeilingCard.Value = MoneyRange(monthLow, monthHigh);
            ValueUi.ValKpiCeilingCard.Subtitle = monthly > 0
                ? $"{PlanValueEngine.FormatMultipleRange(monthLow / monthly, monthHigh / monthly)} tu abono (al 100 % semanal)"
                : "Al 100 % de cuota semanal";
            ValueUi.ValKpiCeilingCard.ToolTip = $"Capacidad mensual teórica (metodología SemiAnalysis): valor de 100 % semanal × {Fixed(PlanValueEngine.WeeksPerMonth, "0.00")} semanas/mes.\n"
                + $"Calibrado con {bandW.Samples} {(bandW.Samples == 1 ? "lectura" : "lecturas")} ({bandW.SourceLabel}).";
        }
        else
        {
            ValueUi.ValKpiCeilingCard.Value = "—";
            ValueUi.ValKpiCeilingCard.Subtitle = "Requiere lecturas semanales";
            ValueUi.ValKpiCeilingCard.ToolTip = "Se calcula automáticamente al registrar al menos una baja semanal aislada.";
        }

        // KPI 3: Full 5h window value
        if (cal.Short5h is { } band5h)
        {
            ValueUi.ValKpi5hCard.Value = band5h.Format(100);
            ValueUi.ValKpi5hCard.Subtitle = $"{band5h.Format()} por cada 1 %";
            ValueUi.ValKpi5hCard.ToolTip = $"Valor equivalente API de una ventana de 5 h completa.\nBase: {band5h.Samples} {(band5h.Samples == 1 ? "lectura aislada" : "lecturas aisladas")} ({band5h.SourceLabel}).";
        }
        else
        {
            ValueUi.ValKpi5hCard.Value = "—";
            ValueUi.ValKpi5hCard.Subtitle = "Sin bajas de 5 h medidas";
            ValueUi.ValKpi5hCard.ToolTip = null;
        }

        // KPI 4: Full weekly quota value
        if (cal.Week is { } bandW2)
        {
            ValueUi.ValKpiWeekCard.Value = bandW2.Format(100);
            ValueUi.ValKpiWeekCard.Subtitle = $"{bandW2.Format()} por cada 1 %";
            ValueUi.ValKpiWeekCard.ToolTip = $"Valor equivalente API de tu cuota semanal completa.\nBase: {bandW2.Samples} {(bandW2.Samples == 1 ? "lectura aislada" : "lecturas aisladas")} ({bandW2.SourceLabel}).";
        }
        else
        {
            ValueUi.ValKpiWeekCard.Value = "—";
            ValueUi.ValKpiWeekCard.Subtitle = "Sin bajas semanales medidas";
            ValueUi.ValKpiWeekCard.ToolTip = null;
        }

        // Visual Plan Break-Even Bar (1.0x reference marker)
        if (ValueUi.ValBreakEvenCard is not null)
        {
            if (realized.IsComplete && realized.Usd is { } amount && monthly > 0)
            {
                var scaleMax = Math.Max(amount, monthly * 1.5);
                var fillPct = Math.Clamp(amount / scaleMax * 100.0, 0.0, 100.0);
                var breakEvenPct = Math.Clamp(monthly / scaleMax * 100.0, 0.0, 100.0);
                var mult = amount / monthly;
                var barKey = mult >= 1.0 ? "AccentSecondary" : "AccentPrimary";

                ValueUi.ValBreakEvenCard.Visibility = Visibility.Visible;
                ValueUi.ValBreakEvenBar.SetResourceReference(ProgressBar.ForegroundProperty, barKey);
                Motion.AnimateProgress(ValueUi.ValBreakEvenBar, fillPct);

                Ui.SetProportionalMarker(ValueUi.ValBreakEvenMarkerTrack, breakEvenPct,
                    $"Punto de equilibrio (1,0× = {MoneyCompact(monthly)}/mes)");

                ValueUi.ValBreakEvenLeftLabel.Text = "La marca indica el abono mensual";
                ValueUi.ValBreakEvenRightLabel.Text = MoneyCompact(scaleMax);
            }
            else
            {
                ValueUi.ValBreakEvenCard.Visibility = Visibility.Collapsed;
            }
        }

        // Interactive Artificial Analysis -> Plan Translator
        var validUsd = TryParseUserDecimal(ValueUi.ValTranslateUsdBox?.Text, out var refUsd) && refUsd > 0;

        if (!validUsd)
        {
            ValueUi.ValTrans5hPct.Text = ValueUi.ValTransWeekPct.Text = ValueUi.ValTransEffUsd.Text = "—";
            ValueUi.ValTrans5hSub.Text = ValueUi.ValTransWeekSub.Text = ValueUi.ValTransEffSub.Text = "Ingresá un monto en USD";
        }
        else
        {
            if (cal.Short5h is { } b5)
            {
                ValueUi.ValTrans5hPct.Text = PlanValueEngine.FormatPctImpact(refUsd / b5.High, refUsd / b5.Low);
                var perWin = (b5.Mid * 100.0) / refUsd;
                ValueUi.ValTrans5hSub.Text = perWin >= 1
                    ? $"≈ {Math.Floor(perWin).ToString("0", Locale)} {(Math.Floor(perWin) == 1 ? "tarea" : "tareas")} por ventana"
                    : $"≈ {(1.0 / perWin).ToString("0.0", Locale)} ventanas de 5 h";
            }
            else
            {
                ValueUi.ValTrans5hPct.Text = "—";
                ValueUi.ValTrans5hSub.Text = "Sin datos de 5 h";
            }

            if (cal.Week is { } bw)
            {
                ValueUi.ValTransWeekPct.Text = PlanValueEngine.FormatPctImpact(refUsd / bw.High, refUsd / bw.Low);
                var perWeek = (bw.Mid * 100.0) / refUsd;
                ValueUi.ValTransWeekSub.Text = perWeek >= 1
                    ? $"≈ {Math.Floor(perWeek).ToString("0", Locale)} {(Math.Floor(perWeek) == 1 ? "tarea" : "tareas")} por semana"
                    : $"≈ {(1.0 / perWeek).ToString("0.0", Locale)} semanas";
            }
            else
            {
                ValueUi.ValTransWeekPct.Text = "—";
                ValueUi.ValTransWeekSub.Text = "Sin datos semanales";
            }

            if (cal.Week is { } bwEff && monthly > 0)
            {
                var mult = (bwEff.Mid * 100.0 * PlanValueEngine.WeeksPerMonth) / monthly;
                ValueUi.ValTransEffUsd.Text = MoneyCompact(refUsd / mult);
                ValueUi.ValTransEffSub.Text = $"{mult.ToString("0.0", Locale)}× de valor API por dólar de abono";
            }
            else if (monthly <= 0)
            {
                ValueUi.ValTransEffUsd.Text = "$0";
                ValueUi.ValTransEffSub.Text = "Sin abono mensual";
            }
            else
            {
                ValueUi.ValTransEffUsd.Text = "—";
                ValueUi.ValTransEffSub.Text = "Sin datos semanales";
            }
        }

        var lines = new List<string>();
        if (cal.Short5h is { } m5)
            lines.Add($"5 h · {m5.Samples} {(m5.Samples == 1 ? "lectura" : "lecturas")} · {m5.SourceLabel}");
        if (cal.Week is { } mw)
            lines.Add($"Semanal · {mw.Samples} {(mw.Samples == 1 ? "lectura" : "lecturas")} · {mw.SourceLabel}");
        lines.Add("El estimado mensual supone agotar la cuota cada semana. El equivalente API varía según modelo, esfuerzo y caché.");
        if (cal.Short5h?.Samples is 1 or 2 || cal.Week?.Samples is 1 or 2)
            lines.Add("* Proyección preliminar con una o dos lecturas.");
        ValueUi.ValMethodologyDetails.Text = string.Join("\n", lines);
    }

    private async Task EnsureBenchmarkApiCostsAsync(IReadOnlyList<BenchmarkRun> runs)
    {
        var pricingStamp = BenchmarkApiCostCache.ComputePricingFingerprint();
        // The store reuses the same snapshot until history changes.
        if (benchmarkApiCostsKey != null && ReferenceEquals(pricedSnapshot, runs) && pricedStamp == pricingStamp) return;
        var eligible = runs.Where(r => r.RunId is not null).ToArray();
        pricedSnapshot = runs as BenchmarkRun[];
        pricedStamp = pricingStamp;
        var key = pricingStamp + "|" + string.Join(';', eligible.OrderBy(r => r.RunId, StringComparer.Ordinal)
            .Select(r => $"{r.RunId}@{BenchmarkApiCostCache.ComputeRunInputKey(r, null)}:{r.Attempt.Ended.UtcTicks}:{r.Attempt.TokensTotal}"));
        if (benchmarkApiCostsKey == key) return;
        benchmarkApiCostsKey = key;
        benchmarkApiCosts.Clear();
        benchmarkPriceRevision++;

        if (eligible.Length == 0) return;

        BenchmarkApiCost?[] priced;
        try
        {
            priced = await Task.Run(() => PlanValueEngine.EstimateRunsApiCostAsync(eligible, ReadCachedBillingTokens)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or JsonException or OperationCanceledException or Win32Exception or InvalidOperationException)
        {
            await Dispatcher.InvokeAsync(() => { if (benchmarkApiCostsKey == key) benchmarkApiCostsKey = null; });
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (benchmarkApiCostsKey != key) return;
            benchmarkPriceRevision++;
            for (var i = 0; i < Math.Min(eligible.Length, priced.Length); i++)
            {
                if (priced[i] is { } cost && eligible[i].RunId is { } id)
                    benchmarkApiCosts[id] = cost;
            }
            if (activePage == "benchmarks")
            {
                if (IsVersusVisible) RenderVersus();
                if (BenchmarksUi.BmDetailTab.IsSelected && BenchmarksUi.Journal.Attempts.SelectedItem is JournalAttempt attempt)
                    RenderExperimentAttempt(attempt);
                if (BenchmarksUi.BmResultsTab.IsSelected || BenchmarksUi.BmLibraryTab.IsSelected) RenderBenchmarks();
            }
            else if (IsValueTabVisible) RenderValueKpisAndTranslator();
        });
    }

    private async Task RefreshBenchmarkValueTableAsync()
    {
        if (ValueUi.BenchmarkValueGrid is null || !IsValueTabVisible) return;

        List<BenchmarkRun> allRuns;
        try { allRuns = BenchmarkStore.Read().Where(IsCurrentBenchmark).ToList(); }
        catch { allRuns = []; }
        _ = EnsureBenchmarkApiCostsAsync(allRuns);

        // Strictly scope to the selected provider — never leak Codex runs under Antigravity!
        var scoped = allRuns.Where(r => r.Passed.HasValue && r.RunId is not null
            && r.Attempt.IsProvider(valueProvider)).ToArray();

        var scopes = scoped
            .GroupBy(run => (
                run.Task,
                run.TaskVersion,
                run.Evaluation?.Total,
                run.Attempt.Provider,
                run.Attempt.Model,
                Effort: EffortLabel(run.Attempt.Effort),
                Skills: run.Attempt.NormalizedSkills,
                run.Attempt.SkillsHash,
                Plan: run.Attempt.ComparisonPlan is { Length: > 0 } plan ? plan : run.Attempt.Provider,
                run.Attempt.Pool,
                run.Attempt.ExecutionMode))
            .OrderByDescending(g => g.Max(r => r.Attempt.Sent))
            .Select(g =>
            {
                var arr = g.ToArray();
                var med5h = BenchmarkLeaderboardEngine.MedianObserved(arr, weekly: false);
                var planLabel = valueProvider switch
                {
                    ProviderKind.Codex => FormatPlanLabel(g.Key.Plan, false, ProviderKind.Codex),
                    ProviderKind.ClaudeCode => FormatPlanLabel(g.Key.Plan, false, ProviderKind.ClaudeCode),
                    _ => $"Antigravity · {g.Key.Plan}",
                };
                var (skillsShort, skillsTip) = PlanValueEngine.CompactSkills(g.Key.Skills);
                return new ValueScope(
                    VersusEngine.ShortTaskName(g.Key.Task),
                    $"{g.Key.Model} · {g.Key.Effort}",
                    skillsShort,
                    skillsTip,
                    g.Key.Provider,
                    planLabel,
                    med5h,
                    arr);
            }).ToArray();

        var key = BenchmarkApiCostCache.ComputePricingFingerprint() + "|" + valueProvider + "|" + string.Join(';', scopes.Select(scope =>
            $"{scope.Task}/{scope.ModelEffort}/{scope.SkillsShort}/{scope.PlanLabel}/"
            + string.Join(',', scope.Runs.Select(r => $"{r.RunId}@{r.Attempt.Ended.UtcTicks}"))));
        if (benchmarkValueKey == key)
        {
            RenderBenchmarkValueRows();
            return;
        }

        benchmarkValueKey = key;
        valueScopes = scopes;
        valueSummaries = [];
        RenderBenchmarkValueRows();

        if (scopes.Length == 0)
        {
            ValueUi.BenchmarkValueTableFrame.Visibility = Visibility.Collapsed;
            ValueUi.BenchmarkValueEmpty.Visibility = Visibility.Visible;
            ValueUi.BenchmarkValueEmpty.Text = $"Todavía no corriste benchmarks evaluados con {valueProvider.DisplayName()}. Los indicadores de arriba usan tu actividad real en chats.";
            ValueUi.BenchmarkValueStatus.Text = "";
            return;
        }

        ValueUi.BenchmarkValueTableFrame.Visibility = Visibility.Visible;
        ValueUi.BenchmarkValueEmpty.Visibility = Visibility.Collapsed;
        ValueUi.BenchmarkValueStatus.Text = "Calculando…";

        ValueSummary[] summaries;
        try
        {
            summaries = await Task.Run(() => PlanValueEngine.EstimateBenchmarkValueAsync(scopes, ReadCachedBillingTokens)).ConfigureAwait(false);
            if (summaries.Length != scopes.Length) throw new InvalidDataException("Cantidad de resultados inválida.");
        }
        catch (Exception error) when (error is IOException or JsonException or OperationCanceledException or Win32Exception or InvalidOperationException)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (benchmarkValueKey == key)
                    ValueUi.BenchmarkValueStatus.Text = "Error al calcular";
            });
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (benchmarkValueKey != key) return;
            valueSummaries = summaries;
            RenderBenchmarkValueRows();
            ValueUi.BenchmarkValueStatus.Text = summaries.Any(s => s.Samples > 0)
                ? $"{scopes.Length} {(scopes.Length == 1 ? "configuración" : "configuraciones")}"
                : "Sin tarifas disponibles";
        });
    }

    private BenchmarkTokenUsage? ReadCachedBillingTokens(BenchmarkRun run)
    {
        if (run.Attempt.BillingTokens is { } stored) return stored;
        if (run.RunId is null) return null;
        var cacheKey = $"{run.RunId}@{run.Attempt.Ended.UtcTicks}";
        lock (billingTokenCache)
        {
            if (billingTokenCache.TryGetValue(cacheKey, out var cached)) return cached;
        }
        var loaded = RecordedBillingTokens(run);
        lock (billingTokenCache)
        {
            if (billingTokenCache.Count > 512) billingTokenCache.Clear();
            billingTokenCache[cacheKey] = loaded;
        }
        return loaded;
    }

    private static BenchmarkTokenUsage? RecordedBillingTokens(BenchmarkRun run)
    {
        if (run.Attempt.BillingTokens is { } stored) return stored;
        if (BenchmarkStore.AttemptFile(run.RunId, ".json") is not { } path) return null;
        try
        {
            var saved = BenchmarkStore.ReadNativeResult(run, path);
            if (saved is null && BenchmarkCatalog.Tasks.FirstOrDefault(t => t.Id == run.Task) is { UsesDocker: true, HarborTask: { } harborTask })
                saved = BenchmarkExecutionService.ReadHarborAttempt(run, harborTask, taskRef: null);
            return saved?.Attempt.BillingTokens;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private void RenderBenchmarkValueRows()
    {
        if (ValueUi.BenchmarkValueGrid is null) return;
        if (valueScopes.Length == 0)
        {
            ValueUi.BenchmarkValueGrid.ItemsSource = null;
            return;
        }

        ValueUi.BenchmarkValueGrid.ItemsSource = valueSummaries.Select((summary, index) =>
        {
            var scope = valueScopes[index];
            var prov = ProviderKindExtensions.TryParseName(scope.ProviderName, out var parsedRowProv)
                ? parsedRowProv : ProviderKind.Codex;
            var monthly = ResolveMonthlyUsd(prov);
            var windows = providers[prov].QuotaFor();

            var apiText = summary.PerRun is null ? "—" : MoneyRange(summary.PerRun.Low, summary.PerRun.High);
            var apiHint = summary.PerRun is null
                ? "Faltan tokens detallados o tarifa para este modelo."
                : $"Costo API equivalente por corrida ({summary.Samples} {(summary.Samples == 1 ? "muestra" : "muestras")}).";

            var blockSrc = windows.HasFiveHours
                ? summary.Block.Low.HasValue ? summary.Block : summary.BlockEstimate
                : null;
            var blockPrelim = !summary.Block.Low.HasValue && blockSrc?.Low is not null;
            var runsPer5h = blockSrc?.Attempts is { } att
                ? $"≈ {Fixed(att, "0")}{(blockPrelim ? "*" : "")}"
                : "—";

            var weekSrc = windows.HasWeekly
                ? summary.Week.Low.HasValue ? summary.Week : summary.WeekEstimate
                : null;
            var weekPrelim = !summary.Week.Low.HasValue && weekSrc?.Low is not null;
            var runsPerWeek = weekSrc?.Attempts is { } weekAttempts
                ? $"≈ {Fixed(weekAttempts, "0")}{(weekPrelim ? "*" : "")}"
                : "—";

            var winTipLines = new List<string>();
            if (blockSrc?.Low is not null)
                winTipLines.Add($"100 % de ventana 5 h ≈ {MoneyRange(blockSrc.Low, blockSrc.High)} ({Fixed(blockSrc.Attempts ?? 0, "0")} corridas{(blockPrelim ? ", preliminar" : "")}).");
            if (weekSrc?.Low is not null)
                winTipLines.Add($"100 % semanal ≈ {MoneyRange(weekSrc.Low, weekSrc.High)} ({Fixed(weekSrc.Attempts ?? 0, "0")} corridas{(weekPrelim ? ", preliminar" : "")}).");
            if (winTipLines.Count == 0)
                winTipLines.Add("Requiere al menos una lectura aislada con baja positiva.");

            var multiple = "—";
            var multipleHint = "Requiere cuota semanal medida y abono mensual > $0.";
            if (monthly > 0 && weekSrc?.Low is { } wLow && weekSrc.High is { } wHigh)
            {
                var multText = PlanValueEngine.FormatMultipleRange(
                    wLow * PlanValueEngine.WeeksPerMonth / monthly,
                    wHigh * PlanValueEngine.WeeksPerMonth / monthly);
                multiple = weekPrelim ? $"{multText}*" : multText;
                multipleHint = $"Valor mensual al 100 % semanal ({MoneyRange(wLow * PlanValueEngine.WeeksPerMonth, wHigh * PlanValueEngine.WeeksPerMonth)}) / abono {MoneyCompact(monthly)}."
                    + (weekPrelim ? "\n* Estimación preliminar (n < 3 lecturas)." : "");
            }

            return new ValueRow(
                scope.Task,
                scope.ModelEffort,
                string.Equals(scope.SkillsShort, "Sin skills", StringComparison.OrdinalIgnoreCase) ? "—" : scope.SkillsShort,
                scope.SkillsTooltip,
                apiText,
                apiHint,
                scope.Median5h.HasValue ? Percent(scope.Median5h) : "—",
                runsPer5h,
                Percent(BenchmarkLeaderboardEngine.MedianObserved(scope.Runs, weekly: true)),
                runsPerWeek,
                string.Join("\n", winTipLines),
                multiple,
                multipleHint);
        }).ToArray();
    }
}

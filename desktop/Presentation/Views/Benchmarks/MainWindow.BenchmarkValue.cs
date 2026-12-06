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
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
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
        UpdateValueProviderButtons();
        RenderBenchmarkValueTab();
    }

    private void UpdateValueProviderButtons()
    {
        if (ValueUi.ValProvCodexBtn is null || ValueUi.ValProvAgBtn is null) return;
        Ui.ApplySegmentedSelection(valueProvider.Tag(), ValueUi.ValProvCodexBtn, ValueUi.ValProvAgBtn, ValueUi.ValProvClaudeBtn);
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
        var amount = ValueUi.BenchmarkValueMonthly.Text.Trim().Replace(',', '.');
        if (double.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price)
            && double.IsFinite(price) && price >= 0)
        {
            prices[planKey] = price;
            prices[valueProvider.ToString()] = price;
            ScheduleMonthlyPriceSave(prices);
        }
        else if (string.IsNullOrWhiteSpace(amount))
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
                    .Where(r => string.Equals(r.Attempt.Provider, "Codex", StringComparison.OrdinalIgnoreCase))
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
            var key = weeklyOnly ? "Antigravity|weekly" : "Antigravity|paid";
            return (key, label);
        }
    }

    private double ResolveMonthlyUsd(ProviderKind kind, string? rawPlanOverride = null)
    {
        var prices = EnsureMonthlyPricesLoaded();
        var (planKey, _) = DetectProviderPlanKeyAndLabel(kind);
        if (!string.IsNullOrWhiteSpace(rawPlanOverride))
        {
            var explicitKey = $"{kind}|{rawPlanOverride.Trim().ToLowerInvariant()}";
            if (prices.TryGetValue(explicitKey, out var exact)) return exact;
        }
        if (prices.TryGetValue(planKey, out var stored)) return stored;
        if (prices.TryGetValue(kind.ToString(), out var provStored)) return provStored;
        var sample = providers[kind].LatestSample;
        return AppSettings.DefaultMonthlyUsd(kind, rawPlanOverride ?? sample?.Quota.Text("plan"), sample?.IsWeeklyOnly == true);
    }

    private void RenderBenchmarkValueTab()
    {
        if (ValueUi.ValDetectedPlanText is null) return;
        UpdateValueProviderButtons();
        var (_, planLabel) = DetectProviderPlanKeyAndLabel(valueProvider);
        ValueUi.ValDetectedPlanText.Text = planLabel;
        ValueUi.ValDetectedPlanPill.ToolTip = valueProvider switch
        {
            ProviderKind.Codex => "Plan detectado automáticamente desde tu cuenta de Codex.",
            ProviderKind.ClaudeCode => "Plan detectado automáticamente desde Claude Code.",
            _ => "Detectado automáticamente según las ventanas activas reportadas por Antigravity.",
        };

        var monthly = ResolveMonthlyUsd(valueProvider);
        updatingBenchmarkPrice = true;
        try { ValueUi.BenchmarkValueMonthly.Text = monthly.ToString("0.##", Locale); }
        finally { updatingBenchmarkPrice = false; }

        RenderValueKpisAndTranslator();
        _ = RefreshBenchmarkValueTableAsync();
    }

    private void RenderValueKpisAndTranslator()
    {
        if (ValueUi.ValKpiRealizedValue is null) return;

        List<BenchmarkRun> allRuns;
        try { allRuns = BenchmarkStore.Read(); }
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
        var (_, planLabel) = DetectProviderPlanKeyAndLabel(valueProvider);

        // Hero KPI 1: Realized API-equivalent usage (last 30d)
        if (cal.Realized30dUsd is > 0)
        {
            ValueUi.ValKpiRealizedValue.Text = MoneyCompact(cal.Realized30dUsd);
            ValueUi.ValKpiRealizedSub.Text = monthly > 0
                ? $"{(cal.Realized30dUsd.Value / monthly).ToString("0.0", Locale)}× tu abono de {MoneyCompact(monthly)}"
                : "Consumo equivalente API (30 d)";
            ValueUi.ValKpiRealizedCard.ToolTip = $"Equivalente a precio de lista API de tu uso real en los últimos 30 días ({Money(cal.Realized30dUsd)}).";
        }
        else
        {
            ValueUi.ValKpiRealizedValue.Text = "—";
            ValueUi.ValKpiRealizedSub.Text = "Sin uso medido en 30 d";
            ValueUi.ValKpiRealizedCard.ToolTip = null;
        }

        // Hero KPI 2: Monthly plan capacity (SemiAnalysis ceiling)
        if (cal.Week is { } bandW)
        {
            var monthLow = bandW.Low * 100.0 * PlanValueEngine.WeeksPerMonth;
            var monthHigh = bandW.High * 100.0 * PlanValueEngine.WeeksPerMonth;
            ValueUi.ValKpiCeilingValue.Text = MoneyRange(monthLow, monthHigh);
            ValueUi.ValKpiCeilingSub.Text = monthly > 0
                ? $"{PlanValueEngine.FormatMultipleRange(monthLow / monthly, monthHigh / monthly)} tu abono (al 100 % semanal)"
                : "Al 100 % de cuota semanal";
            ValueUi.ValKpiCeilingCard.ToolTip = $"Capacidad mensual teórica (metodología SemiAnalysis): valor de 100 % semanal × {PlanValueEngine.WeeksPerMonth:0.00} semanas/mes.\n"
                + $"Calibrado con {bandW.Samples} {(bandW.Samples == 1 ? "lectura" : "lecturas")} ({bandW.SourceLabel}).";
        }
        else
        {
            ValueUi.ValKpiCeilingValue.Text = "—";
            ValueUi.ValKpiCeilingSub.Text = "Requiere lecturas semanales";
            ValueUi.ValKpiCeilingCard.ToolTip = "Se calcula automáticamente al registrar al menos una baja semanal aislada.";
        }

        // KPI 3: Full 5h window value
        if (cal.Short5h is { } band5h)
        {
            ValueUi.ValKpi5hValue.Text = band5h.Format(100);
            ValueUi.ValKpi5hSub.Text = $"{band5h.Format()} por cada 1 %";
            ValueUi.ValKpi5hCard.ToolTip = $"Valor equivalente API de una ventana de 5 h completa.\nBase: {band5h.Samples} {(band5h.Samples == 1 ? "lectura aislada" : "lecturas aisladas")} ({band5h.SourceLabel}).";
        }
        else
        {
            ValueUi.ValKpi5hValue.Text = "—";
            ValueUi.ValKpi5hSub.Text = "Sin bajas de 5 h medidas";
            ValueUi.ValKpi5hCard.ToolTip = null;
        }

        // KPI 4: Full weekly quota value
        if (cal.Week is { } bandW2)
        {
            ValueUi.ValKpiWeekValue.Text = bandW2.Format(100);
            ValueUi.ValKpiWeekSub.Text = $"{bandW2.Format()} por cada 1 %";
            ValueUi.ValKpiWeekCard.ToolTip = $"Valor equivalente API de tu cuota semanal completa.\nBase: {bandW2.Samples} {(bandW2.Samples == 1 ? "lectura aislada" : "lecturas aisladas")} ({bandW2.SourceLabel}).";
        }
        else
        {
            ValueUi.ValKpiWeekValue.Text = "—";
            ValueUi.ValKpiWeekSub.Text = "Sin bajas semanales medidas";
            ValueUi.ValKpiWeekCard.ToolTip = null;
        }

        // Visual Plan Break-Even Bar (1.0x reference marker)
        if (ValueUi.ValBreakEvenCard is not null)
        {
            if (cal.Realized30dUsd is > 0 && monthly > 0)
            {
                var ceilingMid = cal.Week is { } bw ? bw.Mid * 100.0 * PlanValueEngine.WeeksPerMonth : (double?)null;
                var scaleMax = Math.Max(Math.Max(cal.Realized30dUsd.Value, monthly * 1.5), ceilingMid ?? 0);
                var fillPct = Math.Clamp(cal.Realized30dUsd.Value / scaleMax * 100.0, 2.0, 100.0);
                var breakEvenPct = Math.Clamp(monthly / scaleMax * 100.0, 2.0, 96.0);
                var mult = cal.Realized30dUsd.Value / monthly;
                var barKey = mult >= 1.0 ? "AccentSecondary" : "AccentPrimary";

                ValueUi.ValBreakEvenCard.Visibility = Visibility.Visible;
                ValueUi.ValBreakEvenSummary.Text = $"{MoneyCompact(cal.Realized30dUsd)} API / {MoneyCompact(monthly)} abono ({mult.ToString("0.0", Locale)}×)";
                ValueUi.ValBreakEvenSummary.SetResourceReference(TextBlock.ForegroundProperty, mult >= 1.0 ? "AccentSuccess" : "AccentPrimary");
                ValueUi.ValBreakEvenBar.SetResourceReference(ProgressBar.ForegroundProperty, barKey);
                Motion.AnimateProgress(ValueUi.ValBreakEvenBar, fillPct);

                ValueUi.ValBreakEvenMarkerTrack.ColumnDefinitions[0].Width = new GridLength(breakEvenPct, GridUnitType.Star);
                ValueUi.ValBreakEvenMarkerTrack.ColumnDefinitions[1].Width = new GridLength(100.0 - breakEvenPct, GridUnitType.Star);
                ValueUi.ValBreakEvenMarkerTrack.ToolTip = $"Punto de equilibrio (1,0× = {MoneyCompact(monthly)}/mes)";
                ValueUi.ValBreakEvenMarkerTrack.Visibility = Visibility.Visible;

                ValueUi.ValBreakEvenLeftLabel.Text = $"Equilibrio (1,0×): {MoneyCompact(monthly)}";
                ValueUi.ValBreakEvenRightLabel.Text = ceilingMid is > 0
                    ? $"Capacidad est.: {MoneyCompact(ceilingMid)}/mes"
                    : $"Escala: {MoneyCompact(scaleMax)}";
            }
            else
            {
                ValueUi.ValBreakEvenCard.Visibility = Visibility.Collapsed;
            }
        }

        // Interactive Artificial Analysis -> Plan Translator
        var rawUsd = (ValueUi.ValTranslateUsdBox?.Text ?? "").Trim().Replace(',', '.');
        var validUsd = double.TryParse(rawUsd, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var refUsd)
            && double.IsFinite(refUsd) && refUsd > 0;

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
                ValueUi.ValTransEffSub.Text = $"{mult.ToString("0.0", Locale)}× menos que API";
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

        // Collapsible methodology details (clean, out of the way until needed)
        var lines = new List<string>
        {
            $"Plan activo: {planLabel} · abono configurado: {MoneyCompact(monthly)}/mes.",
        };
        if (cal.Short5h is { } m5)
            lines.Add($"• Calibración 5 h: {m5.Format()} por 1 % ({m5.Samples} {(m5.Samples == 1 ? "lectura" : "lecturas")}, {m5.SourceLabel}).");
        if (cal.Week is { } mw)
            lines.Add($"• Calibración semanal: {mw.Format()} por 1 % ({mw.Samples} {(mw.Samples == 1 ? "lectura" : "lecturas")}, {mw.SourceLabel}).");
        lines.Add("• El traductor convierte costos API externos proporcionalmente a tu plan real; la cifra exacta puede variar según la tasa de caché y el esfuerzo del modelo.");
        lines.Add("• En la tabla de benchmarks, un asterisco (*) indica proyección preliminar basada en 1–2 lecturas (se estabiliza con 3 o más).");
        ValueUi.ValMethodologyDetails.Text = string.Join("\n", lines);
    }

    private async Task EnsureBenchmarkApiCostsAsync(IReadOnlyList<BenchmarkRun> runs)
    {
        var eligible = runs.Where(r => r.RunId is not null).ToArray();
        var key = string.Join(';', eligible.OrderBy(r => r.RunId, StringComparer.Ordinal)
            .Select(r => $"{r.RunId}@{r.Attempt.Ended.UtcTicks}:{r.Attempt.TokensTotal}"));
        if (benchmarkApiCostsKey == key) return;
        benchmarkApiCostsKey = key;

        if (eligible.Length == 0)
        {
            benchmarkApiCosts.Clear();
            return;
        }

        BenchmarkApiCost?[] priced;
        try
        {
            priced = await Task.Run(() => PlanValueEngine.EstimateRunsApiCostAsync(eligible, ReadCachedBillingTokens)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or JsonException or OperationCanceledException or Win32Exception or InvalidOperationException)
        {
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (benchmarkApiCostsKey != key) return;
            benchmarkApiCosts.Clear();
            for (var i = 0; i < Math.Min(eligible.Length, priced.Length); i++)
            {
                if (priced[i] is { } cost && eligible[i].RunId is { } id)
                    benchmarkApiCosts[id] = cost;
            }
            if (activePage == "benchmarks")
            {
                if (IsVersusVisible) RenderVersus();
                if (ReferenceEquals(BenchmarksUi.BenchmarksTabControl?.SelectedItem, BenchmarksUi.BmResultsTab)) RenderBenchmarks();
                if (IsValueTabVisible) RenderValueKpisAndTranslator();
            }
        });
    }

    private async Task RefreshBenchmarkValueTableAsync()
    {
        if (ValueUi.BenchmarkValueGrid is null || !IsValueTabVisible) return;

        List<BenchmarkRun> allRuns;
        try { allRuns = BenchmarkStore.Read(); }
        catch { allRuns = []; }
        _ = EnsureBenchmarkApiCostsAsync(allRuns);

        // Strictly scope to the selected provider — never leak Codex runs under Antigravity!
        var provName = valueProvider.ToString();
        var scoped = allRuns.Where(r => r.Passed.HasValue && r.RunId is not null
            && string.Equals(r.Attempt.Provider, provName, StringComparison.OrdinalIgnoreCase)).ToArray();

        var scopes = scoped
            .GroupBy(run => (
                run.Task,
                run.Attempt.Provider,
                run.Attempt.Model,
                Effort: EffortLabel(run.Attempt.Effort),
                Skills: run.Attempt.NormalizedSkills,
                Plan: run.Attempt.PlanForValue ?? run.Attempt.Provider,
                run.Attempt.Pool,
                run.Attempt.ExecutionMode))
            .OrderByDescending(g => g.Max(r => r.Attempt.Sent))
            .Select(g =>
            {
                var arr = g.ToArray();
                var med5h = BenchmarkLeaderboardEngine.MedianObserved(arr.Select(r => r.Attempt.Short));
                var prov = ProviderKindExtensions.TryParseName(g.Key.Provider, out var parsedProv)
                    ? parsedProv : ProviderKind.Codex;
                var planLabel = prov switch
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

        var key = valueProvider + "|" + string.Join(';', scopes.Select(scope =>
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
            ValueUi.BenchmarkValueEmpty.Text = $"Todavía no corriste benchmarks evaluados con {provName}. Los indicadores de arriba usan tu actividad real en chats.";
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
                ? $"≈ {att:0}{(blockPrelim ? "*" : "")}"
                : "—";

            var weekSrc = windows.HasWeekly
                ? summary.Week.Low.HasValue ? summary.Week : summary.WeekEstimate
                : null;
            var weekPrelim = !summary.Week.Low.HasValue && weekSrc?.Low is not null;
            var runsPerWeek = weekSrc?.Attempts is { } weekAttempts
                ? $"≈ {weekAttempts:0}{(weekPrelim ? "*" : "")}"
                : "—";

            var winTipLines = new List<string>();
            if (blockSrc?.Low is not null)
                winTipLines.Add($"100 % de ventana 5 h ≈ {MoneyRange(blockSrc.Low, blockSrc.High)} ({blockSrc.Attempts:0} corridas{(blockPrelim ? ", preliminar" : "")}).");
            if (weekSrc?.Low is not null)
                winTipLines.Add($"100 % semanal ≈ {MoneyRange(weekSrc.Low, weekSrc.High)} ({weekSrc.Attempts:0} corridas{(weekPrelim ? ", preliminar" : "")}).");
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
                scope.SkillsShort,
                scope.SkillsTooltip,
                apiText,
                apiHint,
                scope.Median5h.HasValue ? Percent(scope.Median5h) : "—",
                runsPer5h,
                Percent(BenchmarkLeaderboardEngine.MedianObserved(scope.Runs.Select(run => run.Attempt.Week))),
                runsPerWeek,
                string.Join("\n", winTipLines),
                multiple,
                multipleHint);
        }).ToArray();
    }
}

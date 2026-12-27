using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using QuotaLab.Modules.Pricing;
using QuotaLab.Presentation.Views.Overview;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private ProviderKind planProvider = ProviderKind.Codex;
    private string? planPool;
    private bool IsPlanVisible => activePage == "overview" && PlanPanel.Visibility == Visibility.Visible;
    private PlanView PlanUi => (PlanView)PlanContent.Content;
    private Dictionary<string, double>? monthlyPlanPrices;
    private string currentPlanKey = "";
    private double? planPrice;
    private bool planHistoryError;
    private BenchmarkRun[] planRuns = [];
    private PlanCalibration? calibration;
    private DateTimeOffset? referencePrompt;

    private void ShowOverviewPlan(bool open)
    {
        if (open && PlanContent.Content == null)
        {
            var plan = new PlanView();
            PlanContent.Content = plan;
            plan.PlanAccount.Click += ChooseAccount;
            plan.UseLastPrompt.Click += UseLatestPrompt;
            plan.SavePrice.Click += (_, _) => CommitPlanPrice(reset: false);
            plan.ResetPrice.Click += (_, _) => CommitPlanPrice(reset: true);
            plan.CancelPrice.Click += (_, _) => ClosePriceEditor();
            plan.ValCalibSourcePicker.SelectionChanged += (_, _) => UpdatePlanCalibration();
            plan.ValTranslateUsdBox.TextChanged += (_, _) =>
            {
                referencePrompt = null;
                RenderSimulation();
            };
            plan.ShowEquivalences.Click += (_, _) => RefreshBenchmarkValueTable();
            plan.ShowGaps.Click += (_, _) => RefreshPriceGaps();
            plan.ShowCapacity.Click += (_, _) => RenderSimulation();
            plan.HowEstimate.Click += (_, _) => RenderSimulation();
        }
        OverviewPanel.Visibility = VisibleWhen(!open);
        PlanPanel.Visibility = VisibleWhen(open);
        MainScroll.ScrollToTop();
        if (open) RefreshPlan();
        else
        {
            ClosePriceEditor();
            RefreshOverview();
            DrawVisibleCharts();
            OverviewUi.OpenPlanValue.Focus();
        }
    }

    private void ChooseAccount(object sender, RoutedEventArgs e) =>
        ShowAccountMenu(PlanUi.PlanAccount, planProvider, planPool, group =>
        {
            planProvider = group.Provider;
            planPool = group.Pool;
            RefreshPlan();
        });

    private void ShowAccountMenu(UIElement target, ProviderKind provider, string? pool, Action<OverviewPool> select)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        foreach (var group in OverviewPools.Where(ShowOverviewGroup))
        {
            var option = new MenuItem
            {
                Header = group.Provider == ProviderKind.Antigravity ? $"Antigravity · {group.Label}" : group.Label,
                IsChecked = group.Provider == provider && group.Pool == pool
            };
            option.Click += (_, _) => select(group);
            menu.Items.Add(option);
        }
        if (menu.Items.Count > 1) menu.IsOpen = true;
    }

    private void RefreshPlan()
    {
        if (!IsPlanVisible || PlanContent.Content == null) return;
        var groups = OverviewPools.Where(ShowOverviewGroup).ToArray();
        if (groups.Length == 0)
        {
            ShowOverviewPlan(false);
            return;
        }
        var group = groups.FirstOrDefault(g => g.Provider == planProvider && g.Pool == planPool)
            ?? groups.FirstOrDefault(g => g.Provider == planProvider) ?? groups[0];
        planProvider = group.Provider;
        planPool = group.Pool;
        var state = providers[planProvider];
        var canChoose = groups.Length > 1;
        PlanUi.AccountArrow.Visibility = VisibleWhen(canChoose);
        PlanUi.PlanAccount.IsHitTestVisible = PlanUi.PlanAccount.Focusable = canChoose;
        PlanUi.PlanAccount.Cursor = canChoose ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;

        var sample = state.AccountBalance;
        var windows = sample?.AvailableWindows(planPool) ?? default;
        var plan = sample?.Quota.Text("plan");
        BenchmarkRun[] runs;
        try
        {
            runs = BenchmarkStore.ReadResultScopes().Local;
            planHistoryError = false;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            runs = [];
            planHistoryError = true;
        }
        if (state.Kind == ProviderKind.Codex && string.IsNullOrWhiteSpace(plan))
            plan = runs.Where(r => r.Attempt.IsProvider(planProvider) && r.BelongsTo(state.AccountScope)
                    && !string.IsNullOrWhiteSpace(r.Attempt.PlanForValue))
                .MaxBy(r => r.Attempt.Sent)?.Attempt.PlanForValue;
        currentPlanKey = planProvider switch
        {
            ProviderKind.Antigravity when sample != null => sample.IsWeeklyOnly ? "Antigravity|weekly" : "Antigravity|paid",
            ProviderKind.Antigravity => "Antigravity",
            _ when string.IsNullOrWhiteSpace(plan) => planProvider.ToString(),
            _ => $"{planProvider}|{plan.Trim().ToLowerInvariant()}"
        };
        if (PlanUi.SetPlanContext(currentPlanKey, state.AccountScope, planPool)) referencePrompt = null;
        var label = FormatPlanLabel(plan, windows.WeeklyOnly, planProvider);
        var provider = planProvider.DisplayName();
        PlanUi.PlanAccount.DataContext = group;
        PlanUi.PlanName.Text = planProvider == ProviderKind.Antigravity ? $"Antigravity · {group.Label}"
            : string.IsNullOrWhiteSpace(plan) ? provider
            : label.StartsWith(provider, StringComparison.OrdinalIgnoreCase) ? label : $"{provider}  ·  {label}";
        AutomationProperties.SetName(PlanUi.PlanAccount, PlanUi.PlanName.Text);
        PlanUi.PlanAccount.ToolTip = canChoose
            ? "Cambiar de cuenta o grupo" : PlanUi.PlanName.Text;
        PlanUi.SimulatorTitle.Text = planProvider == ProviderKind.Antigravity
            ? $"Simular una tarea · {group.Label}" : "Simular una tarea";
        PlanUi.PeriodTitle.Text = planProvider == ProviderKind.Antigravity
            ? "Últimos 30 días · toda la cuenta" : "Últimos 30 días";

        var identified = planProvider == ProviderKind.Antigravity ? windows.Any
            : !string.IsNullOrWhiteSpace(plan) && !plan.Equals("unknown", StringComparison.OrdinalIgnoreCase);
        double? fallback = identified ? AppSettings.DefaultMonthlyUsd(planProvider, plan, sample?.IsWeeklyOnly == true) : null;
        monthlyPlanPrices ??= AppSettings.Load().MonthlyPlanPrices;
        planPrice = PlanComparison.MonthlyPrice(monthlyPlanPrices, currentPlanKey, fallback);
        PlanUi.MonthlyValue.Text = planPrice is { } price ? PlanPresenter.Price(price) : "—";
        PlanUi.EditPrice.Content = planPrice == null ? "Indicar abono" : "Editar abono";
        PlanUi.MonthlyValue.ToolTip = planPrice == null ? "Todavía no se identificó el plan." : monthlyPlanPrices.ContainsKey(currentPlanKey)
            ? "Abono personalizado para el plan" : "Precio predeterminado del plan. Podés editarlo para indicar lo que pagás.";
        if (PlanUi.PriceEditor.Visibility != Visibility.Visible)
            PlanUi.BenchmarkValueMonthly.Text = planPrice?.ToString("0.##", Locale) ?? "";

        PlanUi.ShortRow.Height = new GridLength(windows.HasFiveHours ? 52 : 0);
        PlanUi.WeeklyRow.Height = new GridLength(windows.HasWeekly ? 52 : 0);
        PlanUi.ValueShortCol.Visibility = PlanUi.ValueRunsShortCol.Visibility =
            PlanUi.ValKpi5hCard.Visibility = VisibleWhen(windows.HasFiveHours);
        PlanUi.ValueWeekCol.Visibility = PlanUi.ValueRunsWeekCol.Visibility = PlanUi.ValuePlanCol.Visibility =
            PlanUi.ValKpiWeekCard.Visibility = PlanUi.ValKpiCeilingCard.Visibility = VisibleWhen(windows.HasWeekly);
        PlanUi.Simulator.Visibility = VisibleWhen(windows.Any);
        PlanUi.NoWindows.Visibility = VisibleWhen(!windows.Any);
        PlanUi.EstimateSource.Visibility = VisibleWhen(windows.Any);
        if (!windows.Any)
        {
            PlanUi.Method.Visibility = Visibility.Collapsed;
            PlanUi.HowEstimate.Content = "Cómo se estima";
        }
        planRuns = runs.Where(r => r.Passed.HasValue && r.RunId != null && r.Attempt.IsProvider(planProvider)
            && (planProvider != ProviderKind.Antigravity || r.Attempt.Pool == planPool)
            && IsCurrentBenchmark(r)).ToArray();
        if (planRuns.Length != 0) _ = EnsureBenchmarkApiCostsAsync(runs);
        UpdatePlanCalibration();
        RenderPriceOverview(state);
        RefreshBenchmarkValueTable();
    }

    private void ClosePriceEditor()
    {
        if (PlanContent.Content == null) return;
        PlanUi.CloseEditor();
        PlanUi.BenchmarkValueMonthly.Text = planPrice?.ToString("0.##", Locale) ?? "";
    }

    private void CommitPlanPrice(bool reset)
    {
        if (monthlyPlanPrices == null || PlanUi.PriceEditor.Visibility != Visibility.Visible) return;
        var draft = new Dictionary<string, double>(monthlyPlanPrices, StringComparer.OrdinalIgnoreCase);
        if (reset) draft.Remove(currentPlanKey);
        else if (TryParseUserDecimal(PlanUi.BenchmarkValueMonthly.Text, out var usd) && usd is >= 0 and <= 1e9
                 && Math.Abs(usd - Math.Round(usd, 2)) < 1e-8)
            draft[currentPlanKey] = Math.Round(usd, 2);
        else
        {
            PlanUi.PriceMessage.Text = "Ingresá un importe desde cero, con hasta dos decimales.";
            return;
        }
        try { AppSettings.SaveMonthlyPlanPrices(draft); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PlanUi.PriceMessage.Text = "No se pudo guardar el abono en este equipo. Volvé a intentarlo.";
            return;
        }
        monthlyPlanPrices = draft;
        PlanUi.CloseEditor();
        RefreshPlan();
        PlanUi.EditPrice.Focus();
    }

    private void RenderPriceOverview(ProviderState state)
    {
        var analytics = state.CurrentAnalytics;
        var through = analytics.Get("plan").Date("through")?.ToLocalTime();
        PlanUi.PlanDates.Text = through is { } at
            ? $"{at.AddDays(-29).ToString("d MMM", Locale)} – {at.ToString("d MMM", Locale)}" : "";
        PlanUi.PlanDates.ToolTip = through is { } end
            ? $"Últimos 30 días hasta el {end:dd/MM/yyyy HH:mm}" : null;
        var actual = calibration!.Realized30d;
        PlanUi.EquivalentValue.Text = UsdAmount(actual.Usd);
        PlanUi.EquivalentValue.ToolTip = actual.IsPartial ? "Subtotal de las llamadas con precio" : null;
        PlanUi.PricedCalls.Text = PlanPresenter.Calls(actual);
        PlanUi.CoverageValue.Text = PlanPresenter.Coverage(actual);
        var gaps = actual.TotalRequests - actual.PricedRequests;
        PlanUi.ShowGaps.Visibility = VisibleWhen(gaps > 0);
        PlanUi.CoverageNote.Visibility = VisibleWhen(gaps is not > 0);
        PlanUi.CoverageNote.Text = actual.IsComplete ? "Todas con precio"
            : actual.TotalRequests == 0 ? "Sin actividad" : "Sin desglose";
        if (gaps is > 0)
        {
            PlanUi.ShowGaps.Tag = $"Ver {Number(gaps)} sin precio";
            if (PlanUi.PriceGaps.Visibility == Visibility.Collapsed)
                PlanUi.ShowGaps.Content = PlanUi.ShowGaps.Tag;
            RefreshPriceGaps();
        }
        else PlanUi.PriceGaps.Visibility = Visibility.Collapsed;
    }

    private void RefreshPriceGaps()
    {
        if (PlanUi.PriceGaps.Visibility != Visibility.Visible || calibration == null) return;
        var period = providers[planProvider].CurrentAnalytics.Get("periods").Get("30d");
        var actual = calibration.Realized30d;
        PlanUi.GapReason.Text = ApiPriceCoverage.ExplainGap(period.Get("apiCost"))
            ?? "Estas llamadas quedaron fuera del equivalente API por falta de tarifa o de datos de uso.";
        PlanUi.GapModels.ItemsSource = PlanPresenter.MissingPrices(period, (actual.TotalRequests - actual.PricedRequests) ?? 0).ToArray();
    }
}

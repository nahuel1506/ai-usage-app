using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Pricing;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Overview;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private void UpdatePlanCalibration()
    {
        if (!IsPlanVisible) return;
        var state = providers[planProvider];
        var sample = state.AccountBalance;
        var windows = sample?.AvailableWindows(planPool) ?? default;
        var cal = PlanValueEngine.ComputeCalibration(planProvider, state.CurrentAnalytics, planRuns,
            benchmarkApiCosts, PlanUi.ValCalibSourcePicker.SelectedIndex, planPool, sample?.Quota.Text("plan"));
        calibration = cal with
        {
            Short5h = windows.HasFiveHours ? cal.Short5h : null,
            Week = windows.HasWeekly ? cal.Week : null
        };
        PlanUi.EstimateSource.Text = PlanPresenter.Source(calibration);
        RenderSimulation();
    }

    private JsonElement LastPlanPrompt => providers[planProvider].CurrentAnalytics.Get("plan")
        .Get("latest").Get(planPool ?? planProvider.DefaultPool());

    private void UseLatestPrompt(object sender, RoutedEventArgs e)
    {
        var prompt = LastPlanPrompt;
        if (prompt.Number("usd") is not (> 0 and var usd)) return;
        PlanUi.ValTranslateUsdBox.Text = Fixed(usd, "0.00##########");
        referencePrompt = prompt.Date("at")?.ToLocalTime();
        RenderSimulation();
    }

    private void RenderSimulation()
    {
        if (calibration is not { } cal || !IsPlanVisible) return;
        ScheduleBalanceExpiry();
        var state = providers[planProvider];
        var now = DateTimeOffset.UtcNow;
        var prompt = LastPlanPrompt;
        var latest = prompt.Date("at")?.ToLocalTime();
        var hasPrice = prompt.Number("usd") is > 0;
        PlanUi.UseLastPrompt.IsEnabled = hasPrice;
        PlanUi.UseLastPrompt.ToolTip = hasPrice ? $"Usar {UsdAmount(prompt.Number("usd"))} del {latest:dd/MM HH:mm}" : null;
        PlanUi.LastPromptNote.Text = (hasPrice, latest, referencePrompt) switch
        {
            (false, null, _) => "Sin prompts en los últimos 30 días.",
            (false, _, _) when prompt.Number("usd") == 0 => "El último prompt tiene un costo API de US$0.",
            (false, _, _) => "El último prompt no tiene un costo API completo.",
            (true, _, { } date) when date == latest && prompt.Get("complete").ValueKind == JsonValueKind.False =>
                $"{date:dd/MM HH:mm} · Costo hasta ahora",
            (true, _, { } date) => $"Referencia del {date:dd/MM HH:mm}",
            _ => ""
        };

        double? cost = TryParseUserDecimal(PlanUi.ValTranslateUsdBox.Text, out var usd) && usd is > 0 and <= 1e9 ? usd : null;
        var shortEstimate = PlanProjection.For(cal.Short5h, cost, state.FreshBalance(300, planPool, now));
        var weekEstimate = PlanProjection.For(cal.Week, cost, state.FreshBalance(10080, planPool, now));
        ShowProjection(shortEstimate, PlanUi.ShortImpact, PlanUi.ShortBar, PlanUi.ShortAfter);
        ShowProjection(weekEstimate, PlanUi.WeeklyImpact, PlanUi.WeeklyBar, PlanUi.WeeklyAfter);
        var missing = (PlanUi.ShortRow.Height.Value > 0 && shortEstimate is null) ||
                      (PlanUi.WeeklyRow.Height.Value > 0 && weekEstimate is null);
        PlanUi.EstimateNote.Text = (shortEstimate, weekEstimate) switch
        {
            _ when cost == null => "Ingresá un costo mayor que cero en US$.",
            (null, null) => "Faltan mediciones de cuota con precio para estimar el consumo.",
            ({ ExceedsBalance: true }, _) or (_, { ExceedsBalance: true }) =>
                "El consumo estimado supera el saldo disponible.",
            ({ After: null }, _) or (_, { After: null }) => "Hace falta una lectura actual para estimar el saldo.",
            _ when missing => "Una de las cuotas todavía no tiene mediciones suficientes.",
            _ => "La cuota puede variar según el modelo, el esfuerzo y la caché."
        };
        if (PlanUi.Method.Visibility == Visibility.Visible)
            PlanUi.ValMethodologyDetails.Text = PlanPresenter.Explanation(cal, cost);
        if (PlanUi.Capacity.Visibility == Visibility.Visible) RenderCapacity(cal, cost);
    }

    private static void ShowProjection(PlanProjection? result, TextBlock impact, ProgressBar bar, TextBlock after)
    {
        impact.Text = PlanPresenter.Estimate(result?.Usage);
        after.Text = PlanPresenter.Estimate(result?.After);
        bar.Visibility = result?.After == null ? Visibility.Hidden : Visibility.Visible;
        bar.Value = result?.After ?? 0;
        impact.ToolTip = result is { } p && p.Minimum != p.Maximum
            ? $"Entre {Percent(p.Minimum)} y {Percent(p.Maximum)}" : null;
    }

    private void RenderCapacity(PlanCalibration cal, double? cost)
    {
        static void WindowCapacity(KpiStatCard card, CalibrationBand? band, double? usd, string unit)
        {
            card.Value = band?.Format(100) ?? "—";
            card.Subtitle = band == null ? "Faltan mediciones" : $"{band.Format()} por cada 1 %";
            if (usd is > 0 && band != null)
            {
                var capacity = band.Mid * 100 / usd.Value;
                card.Subtitle += capacity >= 1
                    ? $" · ≈ {Fixed(Math.Floor(capacity), "N0")} {(capacity < 2 ? "tarea" : "tareas")}"
                    : $" · ≈ {Fixed(1 / capacity, "0.#")} {unit} por tarea";
            }
        }

        WindowCapacity(PlanUi.ValKpi5hCard, cal.Short5h, cost, "ventanas");
        WindowCapacity(PlanUi.ValKpiWeekCard, cal.Week, cost, "semanas");
        PlanUi.CapacityDescription.Text = "Importes equivalentes a tarifa API al usar el 100 % de cada cuota. Las ventanas se superponen y sus valores no se suman.";
        if (cal.Week is { } weekly)
        {
            var scale = 100 * PlanValueEngine.WeeksPerMonth;
            PlanUi.ValKpiCeilingCard.Value = weekly.Format(scale);
            PlanUi.ValKpiCeilingCard.Subtitle = planPrice is > 0 and var price
                ? $"{PlanValueEngine.FormatMultipleRange(weekly.Low * scale / price, weekly.High * scale / price)} tu abono"
                : planPrice == 0 ? "Sin abono mensual" : "Falta indicar el abono";
            PlanUi.CapacityDescription.Text += $" El mes equivale a {Fixed(PlanValueEngine.WeeksPerMonth)} semanas.";
            PlanUi.TaskCost.Text = planPrice == null ? "Indicá el abono mensual para calcular el costo por tarea." : cost is > 0
                ? $"Al agotar la cuota semanal, cada tarea de {UsdAmount(cost)} de referencia representaría ≈ {UsdAmount(cost * planPrice / (weekly.Mid * scale))} del abono."
                : "Ingresá el costo de referencia para calcular cuánto representa una tarea.";
        }
        else
        {
            PlanUi.ValKpiCeilingCard.Value = "—";
            PlanUi.ValKpiCeilingCard.Subtitle = "Requiere lecturas semanales";
            PlanUi.TaskCost.Text = "La capacidad mensual y el costo por tarea requieren una cuota semanal medida.";
        }

        var actual = cal.Realized30d;
        PlanUi.ValBreakEvenCard.Visibility = Visibility.Collapsed;
        if (!actual.IsComplete || actual.Usd is not { } amount || planPrice is not (> 0 and var monthly)) return;
        var scaleMax = Math.Max(amount, monthly * 1.5);
        PlanUi.ValBreakEvenCard.Visibility = Visibility.Visible;
        PlanUi.ValBreakEvenBar.Value = amount / scaleMax * 100;
        Ui.SetProportionalMarker(PlanUi.ValBreakEvenMarkerTrack, monthly / scaleMax * 100, $"Abono mensual · {UsdAmount(monthly)}");
        PlanUi.ValBreakEvenLeftLabel.Text = $"El equivalente de los últimos 30 días es {Fixed(amount / monthly, "0.0")}× tu abono. La marca indica el precio mensual.";
        PlanUi.ValBreakEvenRightLabel.Text = UsdAmount(scaleMax);
    }
}

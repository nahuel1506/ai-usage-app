using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed class PromptConsumptionController
{
    private readonly PromptConsumptionView view;
    private sealed record Metric(Geometry Icon, string Label, string Current, string? Typical);

    internal PromptConsumptionController(PromptConsumptionView view) => this.view = view;

    internal void Unavailable(string reason)
    {
        view.Visibility = Visibility.Visible;
        view.Activity.Visibility = Visibility.Collapsed;
        view.Metrics.ItemsSource = null;
        Explain("Comparar consumo", reason);
    }

    internal void Render(JsonElement turn, InteractionRow row, string? pool, string? account)
    {
        if (turn.Text("kind") != "question" || turn.Text("reference") != row.Key)
        {
            view.Reset();
            return;
        }
        var impact = InteractionAnalyticsService.TurnImpact(turn, row.Weekly ? 10080 : 300, pool);
        var comparison = impact.Get("comparison");
        view.Visibility = Visibility.Visible;
        view.Activity.Visibility = Visibility.Visible;
        if (row.Quota.Estimate is not null)
            Explain("Estimación compartida", "Las estimaciones de cuota quedan fuera de la detección de consumos inusuales.");
        else if (!row.Quota.Complete || impact.Text("status") != "observed" ||
                 impact.Number("deltaPp") != row.Quota.Value)
            Explain("Sin comparación", "Solo se comparan prompts completos con consumo medido de forma individual.");
        else if (string.IsNullOrWhiteSpace(account) || comparison.Count("samples") is not { } samples)
            Explain("Sin comparación", "No se pudo confirmar la cuenta, el plan, el modelo o el esfuerzo de este prompt.");
        else if (samples < 12)
            Explain("Pocas mediciones", $"Hay {samples} de las 12 lecturas completas necesarias con este modelo y esfuerzo.");
        else if (comparison.Number("medianPp") == 0)
            Explain("Mediana de 0 %", "La resolución de las lecturas no permite calcular cuántas veces se superó la mediana.");
        else if (comparison.Number("medianPp") is > 0 and var median &&
                 comparison.Number("p90Pp") is { } high && row.Quota.Value is { } value)
        {
            var unusual = comparison.Get("unusual").ValueKind == JsonValueKind.True;
            var accent = unusual ? "AccentAmber" : "AccentSecondary";
            view.Symbol.SetResourceReference(Shape.StrokeProperty, accent);
            view.Symbol.Data = Icon(unusual ? "IconTrendGeo" : "IconCheckGeo");
            view.Verdict.Text = unusual ? "Consumo inusual" : "Dentro de lo habitual";
            var window = row.Weekly ? "Cuota semanal" : "Cuota de 5 h";
            view.Reason.Text = window + " · " + (unusual
                ? $"{(value / median).ToString("0.#", Locale)} veces la mediana de los {samples} prompts anteriores con este modelo y esfuerzo."
                : $"Comparación con {samples} prompts anteriores con este modelo y esfuerzo.");
            view.Rule.Text = "Se toman hasta 30 prompts anteriores con la misma cuenta, plan, modelo, esfuerzo y tipo de cuota. " +
                $"Con al menos 12 lecturas completas, se marca un consumo inusual si alcanza el doble de la mediana ({Percent(2 * median)}) " +
                $"y supera el percentil 90 ({Percent(high)}).";
            view.Bars.Visibility = view.How.Visibility = Visibility.Visible;
            view.PromptBar.SetResourceReference(Control.ForegroundProperty, accent);
            view.PromptBar.Maximum = view.MedianBar.Maximum = Math.Max(value, median);
            view.PromptBar.Value = value;
            view.MedianBar.Value = median;
            view.PromptAmount.Text = Percent(value);
            view.MedianAmount.Text = Percent(median);
        }
        else Explain("Sin comparación", "Faltan datos del historial para evaluar este prompt.");

        ShowActivity(turn, view.Bars.Visibility == Visibility.Visible ? comparison.Get("activity") : default);
    }

    private void Explain(string heading, string reason)
    {
        view.Symbol.SetResourceReference(Shape.StrokeProperty, "TextMuted");
        view.Symbol.Data = Icon("IconInfoGeo");
        view.Verdict.Text = heading;
        view.Reason.Text = reason;
        view.Rule.Visibility = view.Bars.Visibility = view.How.Visibility = Visibility.Collapsed;
    }

    private Geometry Icon(string key) => (Geometry)view.FindResource(key);

    private void ShowActivity(JsonElement turn, JsonElement typical)
    {
        var compare = typical.ValueKind == JsonValueKind.Object;
        view.Activity.Header = compare ? "Comparar actividad" : "Datos de actividad";
        Grid.SetColumnSpan(view.CurrentHeader, compare ? 1 : 2);
        view.TypicalHeader.Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
        var actors = turn.Get("activity");
        var calls = turn.Count("observedRequests");
        var samples = turn.Count("tokenSamples");
        var api = ApiPriceCoverage.Read(turn);
        string? CountMedian(string key) => compare ? typical.Number(key)?.ToString("0.#", Locale) ?? "—" : null;
        long? Rounded(string key) => typical.Number(key) is { } n ? (long)Math.Round(n) : null;
        var tokens = samples is > 0 ? ShortNumber(turn.Count("tokensObserved")) + (samples < calls ? " · parcial" : "") : "—";
        view.Metrics.ItemsSource = new Metric[]
        {
            new(Icon("IconCommunityGeo"), "Agentes", actors.ValueKind == JsonValueKind.Array ? Number(actors.GetArrayLength()) : "—",
                CountMedian("agents")),
            new(Icon("IconListGeo"), "Llamadas", Number(calls), CountMedian("calls")),
            new(Icon("IconLayersGeo"), "Tokens", tokens, compare ? ShortNumber(Rounded("tokens")) : null),
            new(Icon("IconTimerGeo"), "Duración", PromptDuration(turn.Count("durationMs")),
                compare ? PromptDuration(Rounded("durationMs")) : null),
            new(Icon("IconDollarGeo"), "Equiv. API", UsdAmount(api.Usd, api.IsPartial),
                compare ? UsdAmount(typical.Number("apiUsd")) : null),
        };
        view.Note.Text = compare
            ? "Estos datos dan contexto. Solo se calcula la mediana de un indicador cuando hay datos para toda la muestra."
            : "Se muestran los datos del turno completo.";
    }
}

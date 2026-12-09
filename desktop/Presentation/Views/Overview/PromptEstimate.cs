using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Overview;

internal sealed record PromptEstimate(string Value, string Basis, string? Detail = null)
{
    private const int MinimumReadings = 8;

    // A range is meaningful only for the account, group and quota represented by the selected cell.
    internal static PromptEstimate For(ProviderState state, string? pool, int minutes, DateTimeOffset now)
    {
        if (state.LatestSample is not { } sample || sample.Left(minutes, pool) is not { } left ||
            !state.LatestSucceeded || (state.WatchProcess && !state.Recording) ||
            (now - sample.At).Duration().TotalSeconds > 2 * Modules.Collection.Collector.IntervalSeconds ||
            sample.Window(minutes, pool).Date("resetsAt") <= now)
            return new("", "Hace falta una lectura actual de cuota.");
        if (string.IsNullOrWhiteSpace(sample.AccountScope) || sample.AccountScope != state.AccountScope)
            return new("", "Falta verificar la cuenta para estimar cuántos prompts te quedan.");
        if (state.QuotaRevision != state.AnalyticsRevision)
            return new("", "Actualizando el historial de consumo…");

        var key = pool ?? state.Kind.DefaultPool();
        var profile = state.CurrentAnalytics.Rows("promptQuota")
            .FirstOrDefault(row => row.Text("pool") == key && row.Count("minutes") == minutes);
        return FromProfile(profile, left);
    }

    private static PromptEstimate FromProfile(JsonElement profile, double left)
    {
        var count = profile.Count("count") ?? 0;
        if (count < MinimumReadings)
            return new("", $"{Number(count)} de {MinimumReadings} prompts con medición completa para estimar el saldo.");
        if (profile.Number("low") is not { } low || low <= 0 ||
            profile.Number("high") is not { } high || high < low)
            return new("", "Las bajas medidas todavía no permiten calcular un rango de prompts.");

        var fewer = Math.Floor(left / high);
        var more = Math.Floor(left / low);
        if (more >= long.MaxValue) return new("", "La cuota se mide con precisión insuficiente para estimar un rango.");
        var range = fewer == more ? Number((long)fewer) : $"{Number((long)fewer)}–{Number((long)more)}";
        var noun = fewer == 1 && more == 1 ? "prompt" : "prompts";
        var basis = $"{Number(count)} prompts medidos en los últimos 30 días";
        if (profile.Number("typical") is { } typical) basis += $"  ·  Baja típica {Percent(typical)}";
        var detail = $"La mitad central de los prompts consumió entre {Percent(low)} y {Percent(high)} de cuota. "
            + "El rango divide el saldo por esas bajas. Depende de cómo sean tus próximas tareas.";
        var validation = profile.Get("validation");
        if (validation.Count("checked") is > 0 and var tested && validation.Number("meanAbsoluteErrorPp") is { } error)
        {
            basis += $"  ·  Error medio {Percent(error)} por prompt";
            detail += $"\nPrueba histórica con {Number(tested)} prompts posteriores. {Number(validation.Count("inside"))} quedaron dentro del rango de consumo.";
            var latest = validation.Get("latest");
            if (latest.Number("predictedPp") is { } predicted && latest.Number("actualPp") is { } actual)
                detail += $"\nÚltima predicción {Percent(predicted)} · Baja medida {Percent(actual)}.";
        }
        return new($"≈ {range} {noun}", basis, detail);
    }
}

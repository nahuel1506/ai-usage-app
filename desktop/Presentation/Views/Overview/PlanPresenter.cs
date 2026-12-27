using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Pricing;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Overview;

internal static class PlanPresenter
{
    internal static string Price(double usd) => "US$" + Fixed(usd, usd % 1 == 0 ? "N0" : "N2");

    internal static string Coverage(ApiPriceCoverage data)
    {
        if (data is not { TotalRequests: > 0 and var count, PricedRequests: >= 0 and var priced } || priced > count)
            return "—";
        var percent = 100d * priced / count;
        if (priced < count && percent >= 99.95) return "> 99,9 %";
        if (priced > 0 && percent < .05) return "< 0,1 %";
        return $"{Fixed(percent, "0.#")} %";
    }

    internal static string Calls(ApiPriceCoverage data) => (data.PricedRequests, data.TotalRequests) switch
    {
        (_, 0) => "Sin llamadas registradas",
        ({ } priced, { } total) when priced <= total =>
            $"{Number(priced)} de {CountLabel(total, "llamada", "llamadas")} con precio",
        _ => "Sin recuento de llamadas"
    };

    internal sealed record MissingPrice(string Model, string Count);

    internal static IEnumerable<MissingPrice> MissingPrices(JsonElement period, long total)
    {
        var missing = period.Rows("byModelEffort")
            .Where(row => row.Count("requests") > row.Count("pricedRequests"))
            .GroupBy(row => row.Text("model") is { Length: > 0 } name ? name : "Sin identificar")
            .Select(group => (Model: group.Key, Count: group.Sum(row =>
                (row.Count("requests") ?? 0) - (row.Count("pricedRequests") ?? 0))))
            .OrderByDescending(item => item.Count);
        foreach (var item in missing)
        {
            yield return new(item.Model, CountLabel(item.Count, "llamada"));
            total -= item.Count;
        }
        if (total > 0) yield return new("Sin desglose por modelo", CountLabel(total, "llamada"));
    }

    internal static string Estimate(double? percentage) => percentage switch
    {
        null => "—",
        > 0 and < .01 => "< 0,01 %",
        > 9999 => "> 9.999 %",
        _ => "≈ " + Percent(percentage)
    };

    internal static string Source(PlanCalibration cal)
    {
        var basis = new[] { cal.Short5h?.SourceLabel, cal.Week?.SourceLabel };
        var chats = basis.Any(x => x?.Contains("chats") == true);
        var tests = basis.Any(x => x?.Contains("benchmarks") == true);
        return (chats, tests) switch
        {
            (true, true) => "Basado en tus chats y benchmarks",
            (true, false) => "Basado en tus chats",
            (false, true) => "Basado en tus benchmarks",
            _ => "Sin mediciones comparables"
        };
    }

    internal static string Explanation(PlanCalibration cal, double? usd)
    {
        var lines = new List<string>
        {
            "Dividimos el costo de referencia por el valor API de un punto de cuota y restamos ese consumo del saldo actual. Cada ventana se calcula por separado."
        };
        void Add(string window, CalibrationBand? band)
        {
            if (band == null) return;
            var range = PlanProjection.For(band, usd, null) is { } p && p.Minimum != p.Maximum
                ? $" · entre {Percent(p.Minimum)} y {Percent(p.Maximum)} de consumo" : "";
            lines.Add($"{window} · {CountLabel(band.Samples, "lectura")} de {band.SourceLabel} · {band.Format()} por cada 1 %{range}");
        }
        Add("5 horas", cal.Short5h);
        Add("Semanal", cal.Week);
        if (cal.Short5h == null && cal.Week == null)
            lines.Add("Se necesitan llamadas con precio y una baja de cuota medible sin actividad simultánea en los últimos 30 días.");
        if (cal.Short5h?.Samples is 1 or 2 || cal.Week?.Samples is 1 or 2)
            lines.Add("Con una o dos lecturas la estimación es preliminar.");
        if (cal.Short5h is { } s && s.High > s.Low || cal.Week is { } w && w.High > w.Low)
            lines.Add("Cuando hay un rango de precios usamos su punto medio.");
        return string.Join("\n", lines);
    }

    internal static string Format(string active, string alternative, string tasks)
    {
        if (string.IsNullOrWhiteSpace(alternative))
            return "Ingresá el precio de otro plan para comparar el costo por tarea resuelta.";
        if (!TryParseUserDecimal(active, out var current) || current is not (>= 0.01 and <= 1e9)
            || !TryParseUserDecimal(alternative, out var other) || other is not (>= 0.01 and <= 1e9))
            return "Ingresá dos abonos de al menos USD 0,01. Con un plan gratuito no hay un costo equivalente.";
        int? completed = null;
        if (!string.IsNullOrWhiteSpace(tasks))
        {
            if (!int.TryParse(tasks, out var count) || count <= 0)
                return "Usá una cantidad entera de tareas mayor que cero.";
            completed = count;
        }
        var result = PlanComparison.Calculate((decimal)current, (decimal)other, completed)!;
        var difference = result.ExtraPercent switch
        {
            0 => "la misma cantidad de tareas",
            var d => $"un {Percent((double)Math.Abs(d))} {(d > 0 ? "más" : "menos")} de tareas"
        };
        var target = result.Target is { } total
            ? $" Con {completed} al mes, el mínimo sería {total.ToString("N0", Locale)} {(total == 1 ? "tarea" : "tareas")}." : "";
        return $"Para igualar el costo por tarea con la misma calidad, tendrías que resolver {difference}.{target} " +
            "El precio por sí solo no indica cuánta cuota incluye.";
    }
}

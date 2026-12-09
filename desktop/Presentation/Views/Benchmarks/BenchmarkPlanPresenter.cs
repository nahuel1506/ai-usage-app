using QuotaLab.Modules.Pricing;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchmarkPlanPresenter
{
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

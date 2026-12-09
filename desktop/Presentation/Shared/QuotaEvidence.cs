using System.Text.Json;
using QuotaLab.Core.Json;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Shared;

internal static class QuotaEvidence
{
    // The collector sees account readings. Benchmarks are matched later by the desktop app.
    // Without a unique intersection we can report affected turns, but cannot split the net remainder.
    internal static string? Describe(JsonElement window, double remainder, double benchmarks)
    {
        var info = window.Get("unassignedReasons");
        if (remainder <= 0 || info.ValueKind != JsonValueKind.Object) return null;
        var parts = new List<string>();
        var shared = info.Number("sharedPp") ?? 0;
        var initial = info.Number("initialPp") ?? 0;
        var unknown = info.Number("unknownPp") ?? 0;
        var reconciled = benchmarks == 0 && Math.Abs(initial + shared + unknown - remainder) < 0.005;
        if (reconciled)
        {
            if (initial > 0) parts.Add($"{Percent(initial)} ya usado en la primera lectura");
            if (shared > 0) parts.Add($"{Percent(shared)} entre lecturas que abarcan varios turnos");
            if (unknown > 0) parts.Add($"{Percent(unknown)} sin causa identificada");
        }
        else parts.Add("Sin datos para repartir el resto de la cuota");
        if (info.Count("simultaneousTurns") is > 0 and var simultaneous)
            parts.Add(simultaneous == 1 ? "1 turno con actividad simultánea" : $"{Number(simultaneous)} turnos con actividad simultánea");
        else if ((!reconciled || shared == 0) && info.Count("sharedTurns") is > 0 and var together)
            parts.Add(together == 1 ? "1 turno compartido" : $"{Number(together)} turnos compartidos");
        if (info.Count("crossedResets") is > 0 and var resets)
            parts.Add(resets == 1 ? "1 turno cruzó un reinicio" : $"{Number(resets)} turnos cruzaron un reinicio");
        if (info.Count("missingReadings") is > 0 and var missing)
            parts.Add(missing == 1 ? "1 turno sin lecturas comparables" : $"{Number(missing)} turnos sin lecturas comparables");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }
}

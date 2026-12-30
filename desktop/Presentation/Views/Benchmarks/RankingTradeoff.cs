using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal static class RankingTradeoff
{
    internal static Dictionary<string, string> Labels(Row[] rows, IReadOnlyDictionary<string, string> descriptions)
    {
        var labels = new Dictionary<string, string>();
        foreach (var group in rows.GroupBy(r => ModelName(r.Runs[0].Attempt), StringComparer.OrdinalIgnoreCase))
        {
            var counts = group.CountBy(r => r.Runs[0].Attempt.Effort ?? "").ToDictionary();
            foreach (var row in group)
            {
                var effort = row.Runs[0].Attempt.Effort;
                var label = group.Count() == 1 ? group.Key : ModelLabel(group.Key, effort);
                if (counts[effort ?? ""] > 1)
                    label += " · " + (descriptions[row.Id].Length > 0 ? descriptions[row.Id] : "Sin skills");
                labels.Add(row.Id, label);
            }
        }
        return labels;
    }

    // The frontier is ordered by cost. For a dominated row choose the cheapest
    // equal-or-better result. On the frontier compare with the adjacent step.
    internal static Row? Neighbor(Row row, Row[] rows, string axis,
        (string Id, string Label, double Cost, double Score)[] frontier)
    {
        if (row.Amounts.Metric(axis) is not double cost) return null;
        var neighbor = frontier.FirstOrDefault(p => p.Score >= row.ScorePct && p.Cost <= cost && p.Id != row.Id);
        if (neighbor.Id == null) neighbor = frontier.LastOrDefault(p => p.Cost < cost);
        if (neighbor.Id == null) neighbor = frontier.FirstOrDefault(p => p.Cost > cost);
        return neighbor.Id != null ? rows.First(r => r.Id == neighbor.Id)
            : rows.FirstOrDefault(r => r.Id != row.Id && r.Amounts.Metric(axis).HasValue);
    }

    internal static string Describe(Row current, Row other, string axis, IReadOnlyDictionary<string, string> descriptions)
    {
        var a = current.Runs[0].Attempt;
        var b = other.Runs[0].Attempt;
        var name = ModelName(b);
        if (ModelName(a) == name)
            name = a.Effort != b.Effort ? ModelLabel(name, b.Effort)
                : descriptions[other.Id].Length > 0 ? descriptions[other.Id] : "Sin skills";
        var score = other.ScorePct - current.ScorePct;
        var amount = other.Amounts.Metric(axis)!.Value - current.Amounts.Metric(axis)!.Value;
        var points = Math.Abs(score) < 1e-8 ? "iguala el puntaje"
            : $"{(score > 0 ? "suma" : "pierde")} {Points(score)}";
        var delta = Math.Abs(amount);
        var direction = amount > 0 ? "más" : "menos";
        var change = axis switch
        {
            "api" when delta == 0 => "cuesta lo mismo",
            "api" when delta < .0001 => "cuesta casi lo mismo",
            "api" when amount < 0 => $"ahorra {Api(delta, delta)}",
            "api" => $"cuesta {Api(delta, delta)} más",
            "time" when delta == 0 => "tarda lo mismo",
            "time" => $"tarda {Duration(delta * 60_000d)} {direction}",
            _ when delta == 0 => "consume la misma cuota",
            _ when delta < .01 => "consume casi la misma cuota",
            _ => $"consume {Points(delta)} de cuota {direction}"
        };
        return $"{name} {change} y {points}.".Replace("US$", "US\u2060$");
    }

    private static string Points(double value)
    {
        var number = Math.Abs(value) < .01 ? "menos de 0,01" : Fixed(Math.Abs(value));
        return number == "1" ? "1 punto" : number + " puntos";
    }
}

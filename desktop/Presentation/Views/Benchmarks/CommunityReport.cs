using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record CommunityReport(string Source, CommunitySelection Mine, CommunityEntry[] Received,
    CommunityReport.TaskChoice[] Tasks, int Count, int Sources)
{
    internal sealed record Line(string Model, string Sample, string Score, string Mine, string Short, string ShortCount,
        string Week, string WeekCount, string Duration, string Note);
    internal sealed record TaskChoice(string Id, string Label, Conditions[] Groups);
    internal sealed record Conditions(CommunityContext Context, string Choice, string Label, CommunityEntry[] Entries, Line[] Lines,
        bool ShowShort, bool ShowWeek, string Readings);
    private static readonly Lazy<Dictionary<string, string>> Labels = new(() =>
        BenchmarkCatalog.Tasks.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First().Label));

    internal static CommunityReport Create(string source, CommunitySelection mine, CommunityEntry[] received, bool includeMine)
    {
        var all = includeMine ? [.. received, .. mine.Entries] : received;
        var entries = all.ToLookup(e => e.Context);
        var own = mine.Entries.GroupBy(e => (e.Context, e.Model, e.Effort, e.Variant))
            .ToDictionary(g => g.Key, g => Percent(g.Average(e => 100d * e.Completed / e.Context.Total)));
        var tasks = CommunityRanking.Build(all).GroupBy(g => g.Context.Task)
            .Select(t => new TaskChoice(t.Key, Title(t.Key), Choices(t.Select(g =>
            {
                var c = g.Context;
                var rows = entries[c].ToArray();
                var compareMine = rows.Any(e => e.Source == source) && rows.Any(e => e.Source != source);
                var lines = g.Rows.Select(r =>
                {
                    var model = r.Model + (r.Effort == "unspecified" ? "" : " · " + EffortLabel(r.Effort));
                    var note = $"{model} · {r.Variant}\n{People(r.Sources)} · {Runs(r.Runs)}";
                    if (r.Short.Count > 0) note += $"\n5 h · {Sample(r.Short)}";
                    if (r.Week.Count > 0) note += $"\nSemanal · {Sample(r.Week)}";
                    var mineLabel = compareMine && own.TryGetValue((c, r.Model, r.Effort, r.Variant), out var score)
                        ? $"Yo · {score}" : "";
                    return new Line(model, $"{People(r.Sources)} · {Runs(r.Runs)}", Percent(r.Score), mineLabel,
                        Percent(r.Short.Typical), Meter(r.Short), Percent(r.Week.Typical), Meter(r.Week), Duration(r.TimeMs), note);
                }).ToArray();
                var showShort = c.PlanKind != "unknown" && rows.Any(e => e.Short.Status != "unavailable");
                var showWeek = c.PlanKind != "unknown" && rows.Any(e => e.Week.Status != "unavailable");
                var note = c.PlanKind == "unknown" ? "Resultado orientativo. Los planes pueden ser distintos. La cuota se excluye."
                    : !showShort && !showWeek ? "Sin lecturas de cuota para estas corridas."
                    : string.Join("    ·    ", new[] { showShort ? Quality("5 h", rows.Select(e => e.Short)) : null,
                        showWeek ? Quality("Semanal", rows.Select(e => e.Week)) : null }.OfType<string>());
                return new Conditions(c, "", Description(c), rows, lines, showShort, showWeek, note);
            }).ToArray()))).ToArray();
        return new(source, mine, received, tasks, all.Length, all.Select(e => e.Source).Distinct().Count());
    }

    // Only repeat the fields that distinguish these choices. Keep the full context below.
    private static Conditions[] Choices(Conditions[] groups)
    {
        if (groups.Length < 2) return groups;
        var parts = groups.Select(g => Fields(g.Context)).ToArray();
        var varying = Enumerable.Range(0, parts[0].Length)
            .Where(i => parts.Any(p => p[i] != parts[0][i])).ToArray();
        return groups.Select((g, n) => g with { Choice = string.Join(" · ", varying.Select(i => parts[n][i])) }).ToArray();
    }

    internal static string Title(string task) => Labels.Value.GetValueOrDefault(task, task);
    internal static string CountLabel(int n, string one, string many) => $"{Number(n)} {(n == 1 ? one : many)}";
    internal static string Runs(int n) => CountLabel(n, "corrida", "corridas");
    internal static string People(int n) => CountLabel(n, "instalación", "instalaciones");
    private static string Sample(CommunityMeter m) => $"{People(m.Sources)}, {CountLabel(m.Count, "lectura", "lecturas")}";
    private static string Meter(CommunityMeter m) => m.Typical is null ? "" : CountLabel(m.Count, "lectura", "lecturas");
    private static string Duration(double ms) => ms < 1000 ? $"{Math.Round(ms)} ms" :
        ms < 86400000 ? FormatDuration((long)ms) : $"{(int)(ms / 86400000)} d {TimeSpan.FromMilliseconds(ms):hh\\:mm\\:ss}";

    internal static string Description(CommunityContext c) => string.Join(" · ", Fields(c).Take(7));

    private static string[] Fields(CommunityContext c)
    {
        var provider = c.Provider switch { "Antigravity" => $"Antigravity / {Ui.PoolLabel(c.Pool)}", "ClaudeCode" => "Claude Code", _ => c.Provider };
        var name = c.Plan switch
        {
            "prolite" => "Pro Lite", "max5x" => "Max 5×", "max20x" => "Max 20×",
            "googleaipro" => "Google AI Pro", "googleaiultra" => "Google AI Ultra",
            "googleaiplus" => "Google AI Plus", _ => char.ToUpperInvariant(c.Plan[0]) + c.Plan[1..]
        };
        var plan = c.PlanKind switch
        {
            "observed" => $"{name} (detectado)", "declared" => $"{name} (declarado)",
            _ => c.Plan switch { "weekly" => "Plan sin confirmar, semanal", "both" => "Plan sin confirmar, 5 h y semanal", _ => "Plan sin confirmar" }
        };
        var method = c.Method switch { "native" => "Nativo", "harbor-docker" => "Harbor Docker", _ => "Harbor entrega" };
        var skills = c.Skills is null ? "Sin skills" : $"Skills {c.Skills[..8]}";
        var time = c.TimeoutSeconds switch
        {
            null or 0 => "Sin límite",
            int s when s % 60 == 0 => $"Límite de {s / 60} min",
            int s => $"Límite de {s} s"
        };
        var mode = c.Mode == "agent" ? "Agente" : "Una respuesta";
        return [provider, plan, skills, time, mode, method, $"CLI {c.Cli}", CountLabel(c.Total, "criterio", "criterios"),
            $"Tarea {c.Version[7..15]}", $"Evaluación {c.Protocol[..8]}"];
    }

    private static string Quality(string label, IEnumerable<CommunityReading> readings)
    {
        var items = readings.ToArray();
        var reasons = items.Where(s => s.Drop is null).GroupBy(s => s.Status).Select(g =>
            $"{g.Count()} " + (g.Key switch { "reset" => "con reinicio", "shared" => "con otra actividad",
                "partial" => "incompletas", "unverified" => "sin verificar", _ => "sin datos" }));
        return $"{label} · {items.Count(s => s.Drop.HasValue)} de {items.Length} con medición"
            + (items.Any(s => s.Drop is null) ? $" ({string.Join(", ", reasons)})" : "");
    }
}

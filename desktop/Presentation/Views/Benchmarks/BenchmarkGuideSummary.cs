using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record BenchmarkGuideSummary(int Total, string Formula, string Settings, string Execution)
{
    internal static string Participants((string Provider, string Model, string Effort)[] entries)
    {
        if (entries.Length == 1) return "1 modelo";
        var models = entries.DistinctBy(x => (x.Provider, x.Model)).Count();
        if (models == entries.Length) return $"{models} modelos";
        return models == 1 && entries.Distinct().Count() == entries.Length
            ? $"{entries.Length} esfuerzos" : $"{entries.Length} configuraciones";
    }

    internal static BenchmarkGuideSummary Create(TaskTemplate[] tasks, (VersusOption Option, BenchmarkSkillMode SkillMode)[] slots,
        int rounds, bool parallel, int timeoutSeconds, double dockerHours)
    {
        var count = VersusEngine.BuildSchedule(slots, 1).Length;
        var total = tasks.Length * count * rounds;
        var models = Participants(slots.Select(s => (s.Option.Provider.ToString(), s.Option.Model, s.Option.EffortRaw)).ToArray());
        var tests = tasks.Length == 1 ? "1 prueba" : $"{tasks.Length} pruebas";
        var formula = rounds < 1 ? "Ingresá de 1 a 20 rondas"
            : count == slots.Length ? $"{models} × {tests}"
            : count == slots.Length * 2 ? $"{models} × {tests} × con y sin skills"
            : $"{count} configuraciones × {tests}";
        if (rounds > 1) formula += $" × {rounds} rondas";
        var repetitions = rounds == 1 ? "1 ronda" : $"{rounds} rondas";
        var settings = $"{repetitions} · {(parallel ? "En paralelo" : "En serie")}";
        var timeout = timeoutSeconds == 0 ? "Sin límite" : $"{timeoutSeconds / 60} min";
        if (tasks.Any(t => t.UsesDocker))
            timeout = (tasks.All(t => t.UsesDocker) ? "" : $"{timeout} nativas · ") + $"{dockerHours:0.#} h Docker";
        return new(total, formula, settings, $"{settings} · {timeout}");
    }
}

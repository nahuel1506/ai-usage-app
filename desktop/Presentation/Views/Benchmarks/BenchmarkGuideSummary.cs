using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record BenchmarkGuideSummary(Int128 Total, string Formula)
{
    internal static string RunsLabel(Int128 count) => count == 1 ? "1 ejecución" : $"{count} ejecuciones";
    internal static string StartLabel(Int128 count) => count == 0 ? "Iniciar prueba" : $"Iniciar {RunsLabel(count)}";

    internal static string Participants((string Provider, string Model, string Effort)[] entries)
    {
        if (entries.Length == 1) return "1 modelo";
        var models = entries.DistinctBy(x => (x.Provider, x.Model)).Count();
        if (models == entries.Length) return $"{models} modelos";
        return models == 1 && entries.Distinct().Count() == entries.Length
            ? $"{entries.Length} esfuerzos" : $"{entries.Length} configuraciones";
    }

    internal static BenchmarkGuideSummary Create(TaskTemplate[] tasks, (VersusOption Option, BenchmarkSkillMode SkillMode)[] slots,
        int rounds, bool includeProject = false)
    {
        if (rounds < 1) return new(0, BenchmarkRounds.InvalidMessage);
        var count = slots.LongLength + slots.Count(s => s.SkillMode == BenchmarkSkillMode.Compare);
        var total = ((Int128)tasks.Length + (includeProject ? 1 : 0)) * count * rounds;
        var models = Participants(slots.Select(s => (s.Option.Provider.ToString(), s.Option.Model, s.Option.EffortRaw)).ToArray());
        var tests = tasks.Length == 1 ? "1 prueba" : $"{tasks.Length} pruebas";
        if (includeProject) tests = $"({tests} + 1 proyecto)";
        var formula = count == slots.Length ? $"{models} × {tests}"
            : count == slots.LongLength * 2 ? $"{models} × {tests} × con y sin skills"
            : $"{count} configuraciones × {tests}";
        if (rounds > 1) formula += $" × {rounds} rondas";
        return new(total, formula);
    }
}

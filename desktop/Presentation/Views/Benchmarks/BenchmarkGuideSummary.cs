using QuotaLab.Modules.Benchmarks.Domain;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record GuideConfiguration(string Letter, string Model, string Condition);

internal sealed record BenchmarkGuideSummary(
    string TaskTitle, string TaskDetail, string ModelTitle, string Efforts, string Skills,
    GuideConfiguration[] Configurations, int Total, string Formula, string Execution)
{
    internal static BenchmarkGuideSummary Create(TaskTemplate[] tasks, (VersusOption Option, SkillMode SkillMode)[] slots,
        int skillCount, int rounds, bool parallel, int timeoutSeconds, double dockerHours)
    {
        var task = tasks.Length == 1 ? GuideTask.Describe(tasks[0]) : null;
        var title = task?.Name ?? (tasks.Length == 0 ? "Elegí una tarea" : $"{tasks.Length} tareas");
        var detail = task is null
            ? string.Join(" · ", tasks.Select(t => GuideTask.Describe(t).Name))
            : task.Verification.Length == 0 ? task.Detail
            : tasks[0].UsesDocker ? "Docker · Harbor" : $"{task.Verification} ocultas";
        var options = slots.Select(s => s.Option).ToArray();
        var showFamily = options.Select(o => o.Provider).Distinct().Count() > 1;
        string ModelName(VersusOption o) => showFamily ? $"{o.FamilyLabel} · {o.Model}" : o.Model;
        var models = options.Select(ModelName).Distinct().ToArray();
        var modelTitle = models.Length == 0 ? "Elegí un modelo" : string.Join(" · ", models);
        var efforts = string.Join(" · ", options.Select(o => o.EffortLabel).Distinct());
        var skillText = slots.Select(s => s.SkillMode).Distinct().ToArray() switch
        {
            [] => "",
            [SkillMode.Without] => "Sin skills",
            [SkillMode.With] => "Con skills",
            [SkillMode.Compare] => "A/B con y sin skills",
            _ => "Skills por modelo"
        };
        if (slots.Any(s => s.SkillMode != SkillMode.Without))
            skillText += skillCount == 1 ? " · 1 skill" : $" · {skillCount} skills";

        // The runner rotates the order each round. Reuse the real schedule and slot letters.
        var configs = VersusEngine.BuildSchedule(slots, 1).Select(t => new GuideConfiguration(
            VersusEngine.SlotLetters[t.Slot], $"{ModelName(t.Option)} · {t.Option.EffortLabel}",
            t.WithSkills ? "Con skills" : "Sin skills")).ToArray();
        var count = configs.Length;
        var total = tasks.Length * count * rounds;
        var formula = (tasks.Length > 1 ? $"{tasks.Length} tareas × " : "")
            + (count == 1 ? "1 configuración" : $"{count} configuraciones")
            + (rounds == 1 ? " × 1 ronda" : $" × {rounds} rondas");
        var timeout = timeoutSeconds == 0 ? "Sin límite" : $"{timeoutSeconds / 60} min";
        if (tasks.Any(t => t.UsesDocker))
            timeout = (tasks.All(t => t.UsesDocker) ? "" : $"{timeout} nativas · ") + $"{dockerHours:0.#} h Docker";
        var execution = (parallel ? "En paralelo" : "En serie") + $" · {timeout}";
        return new(title, detail, modelTitle, efforts, skillText, configs, total, formula, execution);
    }
}

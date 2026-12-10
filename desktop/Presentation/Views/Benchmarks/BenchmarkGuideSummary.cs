using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record BenchmarkGuideSummary(string TaskTitle, string TaskDetail, int Total, string Formula, string Execution)
{
    internal static BenchmarkGuideSummary Create(TaskTemplate[] tasks, (VersusOption Option, BenchmarkSkillMode SkillMode)[] slots,
        int rounds, bool parallel, int timeoutSeconds, double dockerHours)
    {
        var task = tasks.Length == 1 ? GuideTask.Describe(tasks[0]) : null;
        var title = task?.Name ?? (tasks.Length == 0 ? "Preparar prueba" : $"Lote de {tasks.Length} tareas");
        var detail = task is null ? string.Join(" · ", tasks.Select(t => GuideTask.Describe(t).Name))
            : tasks[0].UsesDocker ? "Docker · Harbor"
            : task.Verification.Length == 0 ? task.Detail : $"{task.Detail} · {task.Verification} ocultas";

        var count = VersusEngine.BuildSchedule(slots, 1).Length;
        var total = tasks.Length * count * rounds;
        var formula = (tasks.Length > 1 ? $"{tasks.Length} tareas × " : "")
            + (count == 1 ? "1 configuración" : $"{count} configuraciones")
            + (rounds == 1 ? " × 1 ronda" : $" × {rounds} rondas");
        var timeout = timeoutSeconds == 0 ? "Sin límite" : $"{timeoutSeconds / 60} min";
        if (tasks.Any(t => t.UsesDocker))
            timeout = (tasks.All(t => t.UsesDocker) ? "" : $"{timeout} nativas · ") + $"{dockerHours:0.#} h Docker";
        var execution = (parallel ? "En paralelo" : "En serie") + $" · {timeout}";
        return new(title, detail, total, formula, execution);
    }
}

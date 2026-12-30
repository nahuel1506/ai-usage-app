using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Modules.Benchmarks.Execution;

// La consigna solo vive en la tanda actual. La cola reanudable guarda únicamente tareas del catálogo.
internal sealed class PendingProject(LabSpec project, int libraryRuns)
{
    private int delivered;

    internal long Attempts => project.AttemptCount;

    internal void Record(BenchmarkRun run)
    {
        // Una prueba fallida es un resultado. Un error del agente no es una entrega.
        if (run.Passed.HasValue || run.RunStatus == BenchmarkRun.VisualReview)
            Interlocked.Increment(ref delivered);
    }

    internal LabSpec? AfterLibrary(bool stopped, CancellationToken token) =>
        !stopped && !token.IsCancellationRequested && Volatile.Read(ref delivered) == libraryRuns ? project : null;
}

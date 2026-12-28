namespace QuotaLab.Modules.Benchmarks.Domain;

// La cuota solo es aditiva dentro de la misma cuenta, plan, grupo y período.
internal static class BenchmarkBatch
{
    internal sealed record Usage(BenchmarkReading Short, BenchmarkReading Week, double? DurationMs, BenchmarkApiCost? Api);

    internal static (string Provider, string Plan, string Pool, string? Account) Scope(BenchmarkRun run) =>
        (run.Attempt.Provider, run.Attempt.ComparisonPlan, run.Attempt.Pool, run.AccountKey);

    // Reanudar puede dejar varios intentos de la misma corrida. El historial los conserva,
    // pero el informe y la clasificación usan solo la última entrega de cada condición.
    internal static BenchmarkRun[] Latest(IEnumerable<BenchmarkRun> suite) => suite
        .OrderByDescending(r => r.Attempt.Sent)
        .ThenBy(r => r.RunStatus is BenchmarkRun.Interrupted or "Cancelado")
        .DistinctBy(r => (r.Task, r.BatchId, r.Trial?.Slot, r.Trial?.Round, r.Attempt.HasSkills,
            Legacy: r.Trial == null ? r : null))
        .OrderBy(r => r.Attempt.Sent).ToArray();

    internal static string? IncompleteReason(BenchmarkRun[] latest)
    {
        if (latest.Any(r => r.RunStatus == BenchmarkRun.Running)) return "Tanda en curso";
        if (latest.Any(r => r.RunStatus is BenchmarkRun.Interrupted or "Cancelado")) return "Tanda detenida";
        return latest.Any(r => r.Trial?.SuiteSize > latest.Length) ? "Tanda incompleta" : null;
    }

    internal static BenchmarkRun[] ForAttempt(BenchmarkRun run, IEnumerable<BenchmarkRun> history)
    {
        if (run.Origin != BenchmarkRun.Suite) return [run];
        var suite = run.Trial?.SuiteId;
        var members = history.Where(other => other.Origin == BenchmarkRun.Suite && (
            !string.IsNullOrWhiteSpace(suite) ? other.Trial?.SuiteId == suite
            : !string.IsNullOrWhiteSpace(run.BatchId) && other.BatchId == run.BatchId && other.Task == run.Task))
            .ToArray();
        return members.Any(other => run.SameEntry(other)) ? Latest(members) : [run];
    }

    internal static double? Score(BenchmarkRun[] runs)
    {
        // Cada prueba pesa lo mismo, independientemente de su cantidad de casos o rondas.
        if (runs.Length == 0 || runs.Any(r => r.RunStatus is not (null or "" or "Tiempo agotado"))) return null;
        var tasks = runs.GroupBy(r => r.Task).ToArray();
        if (tasks.Select(g => g.First().IsOptimization).Distinct().Count() > 1 ||
            tasks.Any(task => task.Select(GeneralRanking.Revision).Distinct().Count() > 1)) return null;
        var scores = tasks.Select(g => g.Select(BenchmarkLeaderboardEngine.RunScorePct).ToArray()).ToArray();
        return scores.Any(group => group.Any(score => score == null)) ? null
            : scores.Average(group => group.Average());
    }

    internal static Usage Sum(BenchmarkRun[] runs, IReadOnlyDictionary<string, BenchmarkApiCost> costs,
        bool accountTotal = false)
    {
        var comparable = runs.Length > 0 && runs.Select(Scope).Distinct().Count() == 1;
        BenchmarkReading Reading(bool weekly)
        {
            if (!comparable) return BenchmarkReading.Unavailable;
            var readings = runs.Select(r => r.Attempt.Measurement(weekly)).ToArray();
            return accountTotal ? BenchmarkQuotaSplit.AccountTotal(readings) : BenchmarkReading.Combine(readings, false);
        }

        var api = BenchmarkApiCost.Sum(runs.Select(r => r.RunId != null ? costs.GetValueOrDefault(r.RunId) : null));
        double? duration = runs.Length > 0 && runs.All(r => r.Attempt.DurationMs > 0)
            ? runs.Sum(r => (double)r.Attempt.DurationMs) : null;
        return new(Reading(false), Reading(true), duration, api);
    }
}

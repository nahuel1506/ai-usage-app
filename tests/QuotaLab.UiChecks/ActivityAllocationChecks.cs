using System.Text.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;

internal static class ActivityAllocationChecks
{
    internal static void Run()
    {
        var window = JsonSerializer.SerializeToElement(new
        {
            usedPct = 31, unassignedPp = 7, active = true,
            projects = new object[]
            {
                new { projectReference = "a", project = "Página", drop5h = 12, prompts = 3,
                    weekDrops = new[] { new { resetsAt = "2026-12-07T12:00Z", deltaPp = 1.5 },
                        new { resetsAt = "2026-12-14T12:00Z", deltaPp = 0.25 } },
                    chats = new object[] {
                        new { session = "s", drop5h = 12, partial5hPp = 2 },
                        new { session = "zero", drop5h = 0 },
                        new { session = "shared", items = new[] { new { status5h = "shared" } } }
                    } },
                new { projectReference = "b", project = "Página", drop5h = 6,
                    weekDrops = new[] { new { resetsAt = "2026-12-07T12:00Z", deltaPp = 0.5 } } },
                new { projectReference = "c", project = "C", drop5h = 4 },
                new { projectReference = "d", project = "D", drop5h = 2 },
                new { projectReference = "e", project = "E", drop5h = 0 },
                new { projectReference = "f", project = "Sin lectura", prompts = 1 }
            }
        });
        var all = ActivityAllocationData.From(window, false, null, null, benchmarkPp: 1.5);
        if (all.Usage != 31 || all.Balance != 69 || all.Unassigned != 5.5 || all.Benchmarks != 1.5 || !all.Reconciles)
            throw new Exception("El reparto perdió el saldo, confundió proyectos homónimos o atribuyó una lectura ausente.");
        if (!all.WeeklyParts.Select(p => p.Usage).SequenceEqual([2.0, 0.25]))
            throw new Exception("Se mezclaron tramos con reinicios semanales distintos.");
        var pinned = ActivityAllocationData.From(window, false, "d", null);
        if (pinned.Usage != 2 ||
            pinned.Account != 31 || pinned.Unassigned != 7 || pinned.Balance != 69)
            throw new Exception("El proyecto seleccionado debe conservar el reparto de toda la cuenta.");
        var chat = ActivityAllocationData.From(window, false, "a", "s");
        if (chat.Usage != 12 || chat.State != ActivityReading.Partial || chat.Balance != 69 ||
            ActivityAllocationData.From(window, false, "a", "zero").Usage != 0 ||
            ActivityAllocationData.From(window, false, "a", "shared").State != ActivityReading.Shared ||
            ActivityAllocationData.From(window, false, "b", "s").State != ActivityReading.Inactive ||
            ActivityAllocationData.From(window, false, "f", null).State != ActivityReading.Missing)
            throw new Exception("Se perdió el alcance o la fiabilidad de la medición del chat.");

        var history = JsonSerializer.SerializeToElement(new
        {
            @short = new { questions = new { activities = 2, measured = 1, deltaPp = 7 }, automatic = new { activities = 2, measured = 1, deltaPp = 0 } },
            weekly = new[] { new { resetsAt = "2026-12-07T12:00Z", questions = new { activities = 1, deltaPp = 0.7 } },
                             new { resetsAt = "2026-12-14T12:00Z", questions = new { activities = 1, deltaPp = 0.1 } } }
        });
        var isolated = ActivityAllocationData.From(default, false, "a", "s", history);
        if (isolated.Usage != 7 || isolated.Account != null || isolated.Balance != null ||
            isolated.State != ActivityReading.Partial || !isolated.WeeklyParts.Select(p => p.Usage).SequenceEqual([0.7, 0.1]) ||
            ActivityAllocationData.From(window, false, "a", "s", history).Usage != 7)
            throw new Exception("El chat tomó la cuota de otras actividades o inventó datos de la cuenta.");
        var clipped = JsonSerializer.SerializeToElement(new
        {
            usedPct = 5, exactPp = 5, partialPp = 0, unassignedPp = 0,
            projects = new[] { new { project = "A", drop5h = 4 }, new { project = "B", drop5h = 3 } }
        });
        var conflict = ActivityAllocationData.From(clipped, false, null, null, benchmarkPp: 2);
        if (conflict.Reconciles || conflict.Balance != 95 || conflict.Benchmarks != 0 ||
            ActivityAllocationData.From(window, false, null, null, benchmarkPp: 12).Benchmarks != 7)
            throw new Exception("El reparto cambió el total observado o cobró dos veces una prueba.");
        var sharedHistory = JsonSerializer.SerializeToElement(new { @short = new { questions = new { activities = 1, measured = 0 } } });
        if (ActivityAllocationData.From(window, false, "a", "shared", sharedHistory).State != ActivityReading.Shared ||
            ActivityAllocationData.From(default, false, "a", "s").State != ActivityReading.Missing)
            throw new Exception("Se confundieron actividades compartidas con la falta de historial.");
        var week = JsonSerializer.SerializeToElement(new { hasOfficialWeek = true, usedPct = 20,
            weeklyProjects = new[] { new { project = "Semanal", dropWeek = 14, drop5h = 8 } } });
        var weekly = ActivityAllocationData.From(week, true, "Semanal", null);
        if (weekly.Usage != 14 || weekly.WeeklyParts.Length != 0 || weekly.Balance != 80 ||
            ActivityAllocationData.From(JsonSerializer.SerializeToElement(new { hasOfficialWeek = false }), true, null, null).Usage != null)
            throw new Exception("El modo semanal mezcló lecturas cortas o inventó una semana oficial.");

        var estimated = all with { Estimated = 2 };
        if (estimated.Unassigned != 5.5 || estimated.EstimatedAccount != 2 || estimated.RemainingAfterEstimates != 3.5 ||
            (all with { Estimated = 10 }).RemainingAfterEstimates != 0 || (all with { Estimated = 10 }).EstimatedAccount != 5.5)
            throw new Exception("Las estimaciones deben descontarse una sola vez del remanente y respetar los benchmarks.");
    }
}

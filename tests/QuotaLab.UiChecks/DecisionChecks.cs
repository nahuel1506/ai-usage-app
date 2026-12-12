using System.Text.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Benchmarks;
using QuotaLab.Modules.Pricing;
using QuotaLab.Modules.Collection;

internal static class DecisionChecks
{
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Account = new('c', 64);
    private static readonly string Digest = "sha256:" + new string('a', 64);

    private static BenchmarkRun RunOf(string task, string effort, int score, double shortDrop, double weekDrop,
        string? bundle = null, int index = 0)
    {
        var start = Now.AddHours(-3).AddMinutes(index * 3);
        var end = start.AddMinutes(2);
        var five = new BenchmarkReading("observed", shortDrop, start, end, Now.AddHours(1));
        var weekly = five with { Drop = weekDrop, Reset = Now.AddDays(3) };
        return new BenchmarkRun(task, score == 100, new BenchmarkCandidate(start, end, "Codex", "Plus", "codex",
            "Model", effort, 120000, 6, five, weekly, "Suite", SkillsHash: bundle, CliVersion: "v1", ExecutionMode: "Agéntico"),
            new BenchmarkEvaluation("Nativo", score, 100, Digest, null),
            RunId: Guid.NewGuid().ToString("N"), Origin: BenchmarkRun.Suite, AccountKey: Account);
    }

    private static QuotaSample Balance(int ageSeconds = 0)
    {
        var windows = new[] {
            new { pool = "codex", minutes = 300, usedPercent = 80d, resetsAt = Now.AddSeconds(60) },
            new { pool = "codex", minutes = 10080, usedPercent = 97d, resetsAt = Now.AddDays(2) }
        };
        return new QuotaSample(Now.AddSeconds(-ageSeconds), JsonSerializer.SerializeToElement(new {
            accountScope = Account, quota = new { plan = "Plus", windows }
        }), false, ProviderKind.Codex);
    }

    private static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    internal static void Run()
    {
        var low = RunOf("native/A", "Bajo", 60, 2, 1);
        var medium = RunOf("native/A", "Medio", 90, 5, 2);
        Require(PlanComparison.Calculate(20m, 35m, 11) is { ExtraPercent: 75m, Target: 20 }
            && PlanComparison.Calculate(0, 35, 11) == null && PlanComparison.Calculate(20, -1, 1) == null,
            "El umbral del abono debe redondear hacia arriba y requerir precios válidos.");
        var changed = RunOf("native/A", "Medio", 100, 2, 1, index: 1);
        changed = changed with { Evaluation = changed.Evaluation! with { TaskRef = "sha256:" + new string('b', 64) } };
        Require(BenchmarkDecisions.Difficulty([low, changed])?.Contains("· 0 % de criterios sin resolver") == true,
            "Se mezclaron revisiones de la misma tarea.");
        var timedOut = changed with { RunStatus = "Tiempo agotado", Passed = false };
        var binary = medium with { Task = "terminal-bench@4.1.0/sample", Passed = true,
            Evaluation = new BenchmarkEvaluation("Terminal-Bench · Docker", null, null, Digest, null) };
        var invalid = new[] { timedOut, low with { Passed = null }, low with { Task = "custom/one" },
            low with { Attempt = low.Attempt with { CliVersion = "" } }, low with { Origin = BenchmarkRun.Imported } };
        Require(BenchmarkDecisions.Difficulty(invalid) == null && BenchmarkDecisions.Difficulty([binary]) != null,
            "Un error, una importación o una consigna sin verificador versionado alteró el conjunto comparable.");
        Require(PlanComparison.Calculate(30m, 20m, 3)?.Target == 2,
            "El redondeo del cociente agregó una tarea de más al umbral del plan.");
        var allPass = new[] { RunOf("native/A", "Bajo", 100, 1, 1), RunOf("native/A", "Medio", 100, 1, 1) };
        Require(BenchmarkDecisions.Difficulty(allPass)?.Contains("no distinguió") == true &&
            BenchmarkDecisions.Difficulty([low, medium, medium with { RunId = "3" }])?.Contains("25 %") == true,
            "La dificultad debe detectar saturación y dar igual peso a cada configuración.");
        Require(BenchmarkDecisions.Difficulty([low, low with { Origin = BenchmarkRun.Imported }, medium])?.Contains("2 corridas") == true,
            "Las corridas importadas no deben contar para la dificultad personal.");
        var state = new ProviderState(ProviderKind.Codex) { LatestSample = Balance(ageSeconds: 20), AccountScope = Account };
        Require(state.AcceptBenchmarkBalance(Balance(), Now) && state.LatestSucceeded && state.LatestSample.At == Now &&
            !state.AcceptBenchmarkBalance(Balance(ageSeconds: 3), Now) && !state.AcceptBenchmarkBalance(Balance(), Now.AddMinutes(2)),
            "El saldo posterior al benchmark no se actualizó en pausa o se sobrescribió con una lectura vieja.");
        state.AccountScope = new string('d', 64);
        Require(!state.AcceptBenchmarkBalance(Balance(), Now), "Se aceptó el cierre de otra cuenta.");
        var prices = new Dictionary<string, double> { ["Codex"] = 25, ["Codex|plus"] = 25 };
        Require(PlanComparison.MonthlyPrice(prices, "Codex|free", 0) == 0 &&
            PlanComparison.MonthlyPrice(prices, "Codex|plus", 20) == 25, "Se usó el precio de otro plan.");
        var price = new BenchmarkValueTabView();
        price.SetPlanContext("Codex|plus", Account);
        price.BenchmarkValueMonthly.Text = "20";
        price.OtherPlanPrice.Text = "35,00";
        price.SuccessfulTasks.Text = "11";
        Require(price.PlanThreshold.Text.Contains("20 tareas") && price.PlanThreshold.Text.Contains("75 %"),
            "El cambio de precio no actualizó el umbral de tareas.");
        Require(!price.SetPlanContext("Codex|plus", Account), "La lectura de la misma cuenta no debe reiniciar la edición del precio.");
        Require(price.SuccessfulTasks.Text == "11", "Se perdieron los valores al actualizar la misma cuenta.");
        Require(price.SetPlanContext("Codex|plus", new string('d', 64)), "Al cambiar de cuenta debe actualizarse el precio.");
        Require(price.SuccessfulTasks.Text == "" && price.OtherPlanPrice.Text == "", "La comparación pasó a otra cuenta.");
        Require(!price.PlanThreshold.Text.Contains("20 tareas"), "Persistió el umbral anterior al borrar el precio.");
        Console.WriteLine("OK · Dificultad, saldo y cambio de abono");
    }
}

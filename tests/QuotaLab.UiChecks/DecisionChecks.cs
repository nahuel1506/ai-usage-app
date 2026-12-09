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
    private static readonly DecisionScope Scope = new(ProviderKind.Codex, "codex", "Plus", Account);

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

    private static QuotaSample Balance(bool weeklyOnly = false, int ageSeconds = 0, int resetIn = 60)
    {
        var windows = new[] {
            new { pool = "codex", minutes = 300, usedPercent = 80d, resetsAt = Now.AddSeconds(resetIn) },
            new { pool = "codex", minutes = 10080, usedPercent = 97d, resetsAt = Now.AddDays(2) }
        }.Skip(weeklyOnly ? 1 : 0);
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
        var extra = RunOf("native/B", "Bajo", 100, 1, 1);
        var skill = RunOf("native/A", "Bajo", 80, 2, 1, "x");
        var bad = low with { Attempt = low.Attempt with { Short = low.Attempt.Short with { Status = "shared" },
            Week = low.Attempt.Week with { After = low.Attempt.Sent } } };
        BenchmarkRun[] history = [low, medium, skill, extra, low with { Origin = BenchmarkRun.Imported },
            low with { Origin = BenchmarkRun.Capture }, low with { AccountKey = new string('d', 64) },
            low with { Attempt = low.Attempt with { Plan = "Max" } }, low with { Evaluation = low.Evaluation! with { TaskRef = null } }];
        var section = BenchmarkDecisions.Sections(history, Scope, _ => "Datos").Single();
        var common = section.Compare(null);
        Require(common.Tasks == 1 && common.Rows.Length == 3 && common.Rows.Sum(r => r.Count) == 3,
            "Una importación, otra cuenta o una tarea sin contraparte alteró la comparación.");
        var baseline = common.Rows.Single(r => r.Config.Effort == "low" && r.Config.Bundle == null);
        Require(baseline.Score == 60 && baseline.Short.PerPercent == 30 && baseline.Week.PerPercent == 60,
            "El rendimiento por unidad de cuota mezcló ventanas o tareas.");
        var effort = common.Changes.Single(d => !d.Skills);
        Require(effort.Score == 30 && effort.Short == 3 && effort.Week == 1 && common.Changes.Single(d => d.Skills).Score == 20,
            "No se aisló el efecto de una sola variable.");
        Require(section.Compare("native/B").Rows is [{ Score: 100 }] && common.Changes.Length == 2,
            "Se ocultó una tarea individual o se compararon dos variables simultáneas.");
        var mixed = BenchmarkDecisions.Sections([bad, medium], Scope, _ => "Datos").Single().Compare(null);
        Require(mixed.Rows.Single(r => r.Config.Effort == "low").Short.PerPercent is null
            && mixed.Changes.Single() is { Short: null, Week: null }, "Se aceptó una lectura intermedia o compartida.");
        var batch = Enumerable.Range(0, 3).Select(i => RunOf("native/A", "Bajo", 80, 4, 1, index: i)).ToArray();
        var reliable = BenchmarkDecisions.Sections(batch, Scope, _ => "Datos").Single().Compare(null).Rows.Single();
        Require(BenchmarkDecisions.Capacity(reliable, Scope, Balance(), Now) is { FiveHours: 5, Week: 3, Remaining: 3 }
            && BenchmarkDecisions.Capacity(reliable, Scope, Balance(true), Now) is { FiveHours: null, Week: 3, Remaining: 3 },
            "El saldo debe respetar el límite que se agota primero y los planes solo semanales.");
        Require(BenchmarkDecisions.Capacity(baseline, Scope, Balance(), Now).Remaining is null
            && BenchmarkDecisions.Capacity(reliable, Scope, Balance(ageSeconds: 900), Now).Remaining is null
            && BenchmarkDecisions.Capacity(reliable, Scope, Balance(resetIn: -2), Now).Remaining is null
            && BenchmarkDecisions.Capacity(reliable, Scope with { Account = new string('b', 64) }, Balance(), Now).Remaining is null,
            "Se proyectó con datos insuficientes, antiguos, vencidos o de otra cuenta.");
        Require(BenchmarkDecisions.Sections([low, low with { Attempt = low.Attempt with { CliVersion = "v2" } }], Scope,
            _ => "Datos").All(s => s.Compare(null).Rows.Length == 1), "Se compararon versiones de CLI distintas.");
        var weighted = BenchmarkDecisions.Sections([.. batch, extra], Scope, _ => "Datos").Single().Compare(null).Rows.Single();
        Require(weighted.Score == 90 && weighted.Short.PerPercent == 36, "Repetir una tarea le dio más peso que al resto.");
        var zeros = BenchmarkDecisions.Sections([RunOf("native/A", "Bajo", 70, 0, 0)], Scope, _ => "Datos").Single().Compare(null);
        Require(zeros.Rows.Single().Short.PerPercent is null, "Un cero redondeado prometió tareas gratis.");
        Require(PlanComparison.Calculate(20m, 35m, 11) is { ExtraPercent: 75m, Target: 20 }
            && PlanComparison.Calculate(0, 35, 11) == null && PlanComparison.Calculate(20, -1, 1) == null,
            "El umbral del abono debe redondear hacia arriba y requerir precios válidos.");
        var changed = RunOf("native/A", "Medio", 100, 2, 1, index: 1);
        changed = changed with { Evaluation = changed.Evaluation! with { TaskRef = "sha256:" + new string('b', 64) } };
        Require(BenchmarkDecisions.Sections([low, changed], Scope, _ => "Datos").Single().Compare(null).Rows
            is [{ Score: 100 }], "Se mezclaron revisiones de la misma tarea.");
        var timedOut = changed with { RunStatus = "Tiempo agotado", Passed = false };
        var resumed = medium with { Evaluation = medium.Evaluation! with { Method = "Nativo · reanudada" } };
        var binary = medium with { Task = "terminal-bench@4.1.0/sample", Passed = true,
            Evaluation = new BenchmarkEvaluation("Terminal-Bench · Docker", null, null, Digest, null) };
        var invalid = new[] { timedOut, low with { Passed = null }, low with { Task = "custom/one" },
            low with { Attempt = low.Attempt with { CliVersion = "" } } };
        Require(!invalid.Any(BenchmarkDecisions.Rated) && BenchmarkDecisions.Rated(binary) &&
            BenchmarkDecisions.Sections([low, resumed, timedOut], Scope, _ => "Datos").Single().Compare(null).Rows.Length == 2,
            "Un error, una pausa o una consigna sin verificador versionado alteró el conjunto comparable.");
        Require(PlanComparison.Calculate(30m, 20m, 3)?.Target == 2,
            "El redondeo del cociente agregó una tarea de más al umbral del plan.");
        var allPass = new[] { RunOf("native/A", "Bajo", 100, 1, 1), RunOf("native/A", "Medio", 100, 1, 1) };
        Require(BenchmarkDecisions.Difficulty(allPass)?.Contains("no distinguió") == true &&
            BenchmarkDecisions.Difficulty([low, medium, medium with { RunId = "3" }])?.Contains("25 %") == true,
            "La dificultad debe detectar saturación y dar igual peso a cada configuración.");
        var zeroTask = Enumerable.Range(0, 3).Select(i => RunOf("native/B", "Bajo", 100, 0, 0, index: i));
        var sparse = BenchmarkDecisions.Sections(batch.Concat(zeroTask), Scope, _ => "Datos").Single().Compare(null).Rows.Single();
        Require(BenchmarkDecisions.Capacity(sparse, Scope, Balance(), Now).Remaining == null,
            "Una mediana de cero quedó oculta detrás del promedio de otra tarea.");
        var view = new BenchmarkDecisionsView();
        var controller = new BenchmarkDecisionsController(view);
        var balance = Balance();
        controller.SetResults([section], false, _ => new(true, true), _ => balance, () => Now);
        Require(view.DecisionGrid.Items.Count == 3 && view.Differences.Items.Count == 2 &&
            view.ShortColumn.Visibility == System.Windows.Visibility.Visible, "El panel perdió filas o comparaciones.");
        view.TaskPicker.SelectedIndex = 2;
        Require(view.DecisionGrid.Items.Count == 1, "La selección por tarea no actualizó el panel.");
        var repeatSection = BenchmarkDecisions.Sections(batch, Scope, _ => "Datos").Single();
        balance = Balance(weeklyOnly: true);
        controller.SetResults([repeatSection], false, _ => new(false, true), _ => balance, () => Now);
        Require(view.ShortColumn.Visibility == System.Windows.Visibility.Collapsed &&
            view.WeekColumn.Visibility == System.Windows.Visibility.Visible &&
            view.DecisionGrid.Items[0] is BenchmarkDecisionsController.Result { Budget: "≈ 3" },
            "El panel no se adaptó al plan semanal.");
        view.Measure(new System.Windows.Size(756, 500));
        view.Arrange(new System.Windows.Rect(0, 0, 756, 500));
        view.UpdateLayout();
        view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var runsColumn = view.DecisionGrid.Columns.Single(c => c.Header?.ToString() == "Corridas");
        Require(runsColumn.ActualWidth >= 72 && runsColumn.MinWidth >= 72,
            "En vista angosta se cortó el contador de corridas.");
        balance = Balance(true, 121);
        controller.RefreshBalance();
        Require(view.DecisionGrid.Items[0] is BenchmarkDecisionsController.Result { Budget: "—" },
            "Persistió una proyección con una lectura antigua.");
        controller.SetResults([], true, _ => default, _ => null);
        Require(view.DecisionGrid.Items.Count == 0 && view.Differences.Items.Count == 0,
            "Al cambiar de cuenta quedaron resultados anteriores.");
        var local = Enumerable.Range(0, 3).SelectMany(i => new[] {
            RunOf("native/A", "Bajo", 60, 1, 1, index: i),
            RunOf("native/A", "Medio", 90, 2, 2, index: i) }).ToArray();
        var newRevision = changed with { Attempt = changed.Attempt with { Effort = "Alto", Sent = Now.AddMinutes(-10), Ended = Now.AddMinutes(-9) } };
        var import = newRevision with { Origin = BenchmarkRun.Imported, RunId = "import" };
        var importedOnly = extra with { Origin = BenchmarkRun.Imported, Attempt = extra.Attempt with { Effort = "Máximo" } };
        Require(BenchmarkDecisions.ForResults([.. local, importedOnly], _ => true, 3, true).Single().Compare(null).Rows.Length == 2
            && BenchmarkDecisions.ForResults([.. local, newRevision, import, import], _ => true, 3, false).Length == 0,
            "Se usó el mínimo o el filtro global del ranking antes de aislar la revisión vigente.");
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
        price.SetPlanContext("Codex|plus", Account);
        Require(price.SuccessfulTasks.Text == "11", "Se perdieron los valores al actualizar la misma cuenta.");
        price.SetPlanContext("Codex|plus", new string('d', 64));
        Require(price.SuccessfulTasks.Text == "" && price.OtherPlanPrice.Text == "", "La comparación pasó a otra cuenta.");
        Require(!price.PlanThreshold.Text.Contains("20 tareas"), "Persistió el umbral anterior al borrar el precio.");
        Console.WriteLine("OK · Comparación personal, esfuerzo, skills, saldo y cambio de abono");
    }
}

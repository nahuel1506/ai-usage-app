using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Views.Benchmarks;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;

internal static class GeneralRankingChecks
{
    internal static void Run()
    {
        CheckOptimization();
        var first = Trial("SQL", "sol", 1, 1, 10, 2);
        var latest = Trial("SQL", "sol", 2, 9, 10, 0);
        var other = Trial("B", "sol", 3, 1, 2, 1);
        var interrupted = Trial("SQL", "sol", 4, 0, 10, 10) with { RunStatus = BenchmarkRun.Interrupted };
        var incomplete = Trial("SQL", "astra", 5, 10, 10, 2);
        var shared = Trial("B", "astra", 6, 2, 2, null);
        var duplicatePlan = latest with { Attempt = latest.Attempt with { Plan = "Pro" } };
        var prices = new Dictionary<string, BenchmarkApiCost>
        {
            [latest.RunId!] = new(0.1, 0.2),
            [other.RunId!] = new(0.3, 0.5),
        };
        var board = GeneralRanking.Build([first, latest, interrupted, other, incomplete, duplicatePlan], prices);
        var sol = board.Ranked.Single();
        if (sol.ScorePct != 70 || sol.TotalWeek != 1 || sol.Total5h != 1
            || sol.TotalApiLow != 0.4 || sol.TotalApiHigh != 0.7 || sol.MeanDurationMs != 150000
            || GeneralRanking.Metric(sol, "time") != 2.5
            || board.Pending.Length != 2 || board.Pending.Any(p => p.MissingTasks is not ["B"])
            || board.Pending.Single(p => p.Entry.Model == "sol").QuotaScope == sol.QuotaScope)
            throw new InvalidOperationException("El ranking mezcló planes, repeticiones o ponderó por cantidad de tests.");

        var current = GeneralRanking.Build([incomplete, shared, latest, other], prices);
        if (current.Ranked[0] is not { ScorePct: 100, Total5h: null, TotalWeek: null, TotalApiLow: null }
            || current.Ranked[1].Id != sol.Id)
            throw new InvalidOperationException("Una cuota compartida o tarifa ausente alteró el ranking.");

        var changed = latest with { Evaluation = latest.Evaluation! with { TaskRef = "v2" } };
        var rejected = Trial("C", "astra", 9, 8, 10, 1) with { Protocol = new("p", "astra", 30, null, false) };
        var legacy = Trial("D", "astra", 8, 5, 10, 1) with { Evaluation = null };
        var revised = GeneralRanking.Build([first, changed, other, rejected, legacy], prices);
        if (revised.Ranked.Single().ScorePct != 70 || revised.Tasks.Length != 2
            || !GeneralRanking.ComparableRuns([first, changed]).SequenceEqual([changed])
            || GeneralRanking.Build([]).Ranked.Length != 0)
            throw new InvalidOperationException("El ranking mezcló revisiones o aceptó una auditoría inválida.");

        var codex = latest with { Protocol = new("codex-v2", "sol", 600, null, true) };
        var old = first with { Protocol = new("codex-v1", "sol", 600, null, true) };
        var gemini = incomplete with
        {
            Attempt = incomplete.Attempt with { Provider = "Antigravity", Model = "gemini", Pool = "gemini" },
            Protocol = new("agy-v1", "neon", 570, null, true)
        };
        var crossProvider = GeneralRanking.Build([old, codex, gemini]);
        if (crossProvider.Ranked.Length != 2 || crossProvider.Ranked.Any(r => r.Entry.Runs.Contains(old))
            || crossProvider.Ranked[0].QuotaScope == crossProvider.Ranked[1].QuotaScope)
            throw new InvalidOperationException("Los proveedores deben compartir la prueba y mantener sus cuotas separadas.");

        var frontier = GeneralRanking.Frontier([
            ("a", "", 2, 60), ("b", "", 1, 60), ("c", "", 3, 75),
            ("d", "", 3, 70), ("e", "", 3, 75), ("f", "", 0, 0), ("g", "", double.NaN, 100)
        ]);
        if (!frontier.Select(p => p.Id).SequenceEqual(["f", "b", "c", "e"]))
            throw new InvalidOperationException("La frontera omitió un empate eficiente o incluyó un punto dominado.");

        prices[incomplete.RunId!] = new(0.3, 0.4);
        CheckNavigation([first, latest, incomplete], prices);
    }

    private static void CheckOptimization()
    {
        const string id = "native/polyomino-layout-v1";
        var pending = Trial(id, "sol", 1, 0, 12, 1) with { RunStatus = BenchmarkRun.Running };
        var path = Path.GetTempFileName();
        try
        {
            BenchmarkRun Read(string quality, bool standard = false)
            {
                File.WriteAllText(path, $$"""
                    {"status":"ok","passed":false,"task_ref":"v1","tests_passed":9,"tests_total":12{{quality}}}
                    """);
                return BenchmarkStore.ReadNativeResult(standard ? pending with { Task = "SQL" } : pending, path)!;
            }
            var valid = Read(",\"quality_pct\":63.25");
            var detailed = Read(",\"quality_pct\":63.25,\"case_quality\":[80,80,80,80,80,80,80,99,100,null,null,null]");
            if (detailed.Evaluation?.HasCaseQuality != true || BenchmarkTestList.Build(detailed.Evaluation) is not StackPanel panel
                || Program.Descendants<TextBlock>(panel).Count(t => t.Text == "Inválido") != 3)
                throw new InvalidOperationException("El detalle debe identificar los casos inválidos sin confundirlos con cero.");
            if (Read(",\"quality_pct\":63.25,\"case_quality\":[0,0,0,0,0,0,0,0,0,null,null,null]").Evaluation?.CaseQuality != null)
                throw new InvalidOperationException("Se mostraron puntajes que no coinciden con la media.");
            var saved = JsonSerializer.Deserialize<BenchmarkRun>(JsonSerializer.Serialize(valid))!;
            var standard = Read(",\"quality_pct\":42", standard: true);
            if (saved.Evaluation is not { Completed: 9, Total: 12, QualityPct: 63.25 }
                || BenchmarkLeaderboardEngine.RunScorePct(saved) != 63.25
                || BenchmarkLeaderboardEngine.RunScorePct(standard) != 75 || standard.Evaluation?.QualityPct != null
                || BenchmarkLeaderboardEngine.RunScorePct(Read(",\"quality_pct\":0")) != 0)
                throw new InvalidOperationException("Se confundió la calidad con el porcentaje de instancias válidas.");

            foreach (var bad in new[] { "", ",\"quality_pct\":null", ",\"quality_pct\":-1", ",\"quality_pct\":76",
                         ",\"quality_pct\":\"42\"", ",\"quality_pct\":1e500" })
                if (BenchmarkLeaderboardEngine.RunScorePct(Read(bad)) != null)
                    throw new InvalidOperationException("Una calidad inválida se contó como puntaje.");

            var sql = Trial("SQL", "sol", 3, 9, 10, 1);
            var unscored = Trial(id, "astra", 4, 12, 12, 1);
            var perfect = unscored with { Evaluation = unscored.Evaluation! with { QualityPct = 100 } };
            var partial = valid with { Evaluation = valid.Evaluation! with { Completed = 1, QualityPct = 8.333333 } };
            foreach (var name in new[] { id, "native/cycle-scheduler-v1", "native/rail-network-v1" })
                if (BenchmarkLeaderboardEngine.RunScorePct(perfect with { Task = name }) != 100
                    || BenchmarkLeaderboardEngine.RunScorePct(partial with { Task = name }) != 8.333333
                    || BenchmarkLeaderboardEngine.RunScorePct(unscored with { Task = name }) != null)
                    throw new InvalidOperationException("Se perdió la precisión de los retos de optimización.");
            var board = GeneralRanking.Build([saved, sql, unscored, Trial("SQL", "astra", 5, 10, 10, 1)]);
            if (board.Ranked.Single().ScorePct != 76.625 || board.Pending.Single().MissingTasks is not [id]
                || BenchmarkLeaderboardEngine.ComputeLeaderboard([saved], "api", 1).Single().ScorePct != 63.25)
                throw new InvalidOperationException("El ranking ponderó dos veces la calidad o premió una medición ausente.");

            var library = new BenchmarkLibraryView();
            library.SetTasks([new LibraryTask(new TaskTemplate("SQL", "SQL", "", "", Category: "Datos")),
                new LibraryTask(new TaskTemplate(id, "Piezas", "", "", Category: "Optimización avanzada"))]);
            library.History.Update([saved, sql], [saved, sql], [], new Dictionary<string, BenchmarkApiCost>(), 1);
            library.RankingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Layout(library, 1024, 660);
            var filter = Program.Descendants<Button>(library.Results).Single(b => Equals(b.Content, "Optimización avanzada"));
            filter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Layout(library, 1024, 660);
            if (!Program.Descendants<TextBlock>(library.Results).Any(t => t.Text == "63,25 / 100"))
                throw new InvalidOperationException("El ranking de optimización debe excluir la prueba de SQL.");

            var option = new VersusOption("sol", ProviderKind.Codex, "gpt", "GPT", "sol", "low", "Bajo");
            var snap = VersusEngine.BuildSnapshot(0, option, [saved], id, "Todas");
            var matrix = VersusEngine.BuildBenchmarkMatrix([snap], true, _ => default);
            if (matrix[0].Metric != "Calidad" || !matrix[0].Values[0].Contains("63")
                || matrix[1].Values[0] != "9/12")
                throw new InvalidOperationException("La comparación confundió calidad y validez.");

            BenchmarkStore.ExportCsv([saved], path);
            if (!File.ReadAllLines(path)[1].EndsWith(",63.25", StringComparison.Ordinal)
                || BenchmarkStore.PrepareImport(saved).Evaluation?.QualityPct != 63.25)
                throw new InvalidOperationException("Se perdió la calidad en el intercambio de resultados.");
        }
        finally { File.Delete(path); }
    }

    private static void CheckNavigation(BenchmarkRun[] runs, Dictionary<string, BenchmarkApiCost> prices)
    {
        var library = new BenchmarkLibraryView();
        library.SetTasks([new LibraryTask(new TaskTemplate("SQL", "Depuración de SQL", "", ""))]);
        library.History.Update(runs, runs, [], prices, 1);
        void Layout() => Program.Layout(library, 1100, 680);
        IEnumerable<Button> Buttons() => Program.Descendants<Button>(library.Results);
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
        }
        Layout();
        Click(library.RankingButton);
        var initialChart = Program.Descendants<GeneralParetoChart>(library.Results).Single();
        if (!System.Windows.Automation.AutomationProperties.GetName(initialChart).Contains("semanal"))
            throw new InvalidOperationException("El gráfico debe priorizar la cuota si hay mediciones comparables.");
        Click(Buttons().Single(b => Equals(b.Content, "Tiempo")));
        var chart = Program.Descendants<GeneralParetoChart>(library.Results).Single();
        Click(Program.Descendants<Button>(chart).First());
        Click(Buttons().First(b => b.Content is Grid));
        Click(Buttons().Single(b => b.Content is TextBlock t && t.Text.StartsWith("Depuración de SQL")));
        if (!Buttons().Any(b => Equals(b.Content, "Nueva corrida")))
            throw new InvalidOperationException("La fila del ranking no abrió el detalle de la prueba.");
        var headings = Program.Descendants<TextBlock>(library.Results).Select(t => t.Text).ToArray();
        if (!headings.Contains("Uso 5 h") || !headings.Contains("Uso semanal") || !headings.Contains("0 %"))
            throw new InvalidOperationException("El historial debe mostrar ambas ventanas y conservar las mediciones de cero.");
        Click(library.BackButton);
        if (library.Results.Content is not GeneralRankingView)
            throw new InvalidOperationException("Se perdió el ranking de origen.");
        Click(library.BackButton);
        if (library.CatalogScroll.Visibility != Visibility.Visible)
            throw new InvalidOperationException("No se pudo volver a la biblioteca.");
    }

    private static BenchmarkRun Trial(string task, string model, int minute, int score, int total, double? drop)
    {
        var start = DateTimeOffset.UnixEpoch.AddMinutes(minute);
        var end = start.AddMinutes(minute);
        var read = new BenchmarkReading(drop.HasValue ? "observed" : "shared", drop, start, end, null);
        return new(task, score == total, new(start, end, "Codex", "Plus", "codex", model, "low",
            minute * 60000, 1, read, read, "Suite"), new("tests", score, total, "v1", null),
            RunId: $"run-{minute}", Origin: BenchmarkRun.Suite);
    }
}

using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;

internal static class GeneralRankingChecks
{
    internal static void Run()
    {
        CheckCore();
        CheckOptimization();
        CheckComparisonRules();
        CheckNavigation();
        CheckInlinePareto();
        CheckLabelsAndMethod();
        CheckScopeChanges();
        CheckPending();
        CheckCompletion();
        CheckSuite();
    }

    private const string Sql = "native/sql-engine-forensics";
    private const string Tree = "native/paged-btree-aries";
    private const string Reservations = "native/fulfillment-replay-v1";

    private static void CheckCore()
    {
        var latest = Trial(Sql, "sol", 3, 9, 10, 0);
        var previous = Trial(Sql, "sol", 1, 1, 10, 12);
        var tree = Trial(Tree, "sol", 2, 1, 2, 2);
        var reservations = Trial(Reservations, "sol", 4, 18, 20, 1);
        var unrelated = Trial("native/other", "other", 5, 10, 10, 3);
        var prices = new Dictionary<string, BenchmarkApiCost>
        {
            [latest.RunId!] = new(.1, .2), [tree.RunId!] = new(.4, .5), [reservations.RunId!] = new(.4, .5)
        };
        var partial = GeneralRanking.Build([previous, latest, tree]);
        if (partial.Ranked.Length != 0 || partial.Pending.Single().MissingTasks is not [Reservations])
            throw new InvalidOperationException("Falta Reservas. El ranking general no debe reducir la lista de pruebas al historial disponible.");
        var result = GeneralRanking.Build([latest, previous, reservations, tree, unrelated], prices);
        var row = result.Ranked.Single();
        if (result.Pending.Length != 0 || result.Tasks is not [Sql, Tree, Reservations] ||
            Math.Abs(row.ScorePct - 230d / 3) > 1e-8 || row.Amounts is not { FiveHours: 1, Weekly: 1, DurationMs: 180000 } ||
            row.Amounts.ApiLow is not double low || Math.Abs(low - .3) > 1e-8 ||
            row.Amounts.ApiHigh is not double high || Math.Abs(high - .4) > 1e-8)
            throw new InvalidOperationException("Cada una de las tres pruebas debe aportar solo su última corrida válida a todos los promedios.");
    }

    private static void CheckComparisonRules()
    {
        var a = Trial(Sql, "sol", 1, 14, 20, 0);
        var b = Trial(Sql, "sol", 2, 20, 20, 2);
        var latest = Trial(Sql, "sol", 3, 18, 20, 1);
        var other = Trial(Sql, "astra", 4, 19, 20, 4);
        var invalid = Trial(Sql, "sol", 5, 11, 20, 9);
        BenchmarkRun[] excluded =
        [
            invalid with { RunStatus = BenchmarkRun.Interrupted },
            invalid with { RunStatus = BenchmarkRun.Running },
            invalid with { RunStatus = "Error de ejecución" },
            invalid with { Protocol = new("v1", "model", 30, null, false) },
            invalid with { Origin = BenchmarkRun.Imported },
            invalid with { Origin = BenchmarkRun.Capture },
            invalid with { Evaluation = null },
        ];
        var costs = new Dictionary<string, BenchmarkApiCost>
        {
            [a.RunId!] = new(.8, .9), [b.RunId!] = new(1, 5), [latest.RunId!] = new(.4, 2),
            [other.RunId!] = new(.4, .1)
        };
        var board = GeneralRanking.Build([a, b, latest, other, .. excluded], costs, Sql);
        if (board.Ranked.Length != 2 || board.Ranked[0].Amounts.ApiLow != null
            || board.Ranked[1].Runs.Single() != latest || board.Ranked[1].ScorePct != 90
            || board.Ranked[1].Amounts is not { FiveHours: 1, Weekly: 1, ApiLow: .4, ApiHigh: 2, DurationMs: 180000 })
            throw new InvalidOperationException("El ranking por prueba debe usar la última corrida válida y su consumo exacto.");

        var secondPlan = latest with { Attempt = latest.Attempt with { Plan = "Pro" } };
        var secondAccount = latest with { AccountKey = new string('b', 64) };
        var skills = latest with { Attempt = latest.Attempt with { SkillsHash = "x" } };
        var effort = latest with { Attempt = latest.Attempt with { Effort = "high" } };
        var tied = GeneralRanking.Build([a, latest, secondPlan, secondAccount, skills, effort], costs, Sql);
        if (tied.Ranked.Length != 5 || tied.Ranked.Any(r => r.Rank != 1)
            || tied.Ranked.Select(r => r.QuotaScope).Distinct().Count() != 3)
            throw new InvalidOperationException("Los empates comparten puesto sin mezclar cuentas, planes, skills ni esfuerzos.");
        var renamed = skills with { Attempt = skills.Attempt with { SkillsLabel = "Todas las skills (4)" } };
        var revised = renamed with { Attempt = renamed.Attempt with { SkillsHash = "version-2" } };
        if (GeneralRanking.ConfigurationId(skills) != GeneralRanking.ConfigurationId(renamed)
            || GeneralRanking.ConfigurationId(renamed) == GeneralRanking.ConfigurationId(revised))
            throw new InvalidOperationException("La identidad de las skills debe seguir su contenido si cambia el nombre del grupo.");

        var changed = b with { Evaluation = b.Evaluation! with { TaskRef = "v2" } };
        var codex = latest with { Protocol = new("codex-v2", "sol", 600, null, true) };
        var variant = b with { Protocol = new("codex-v2", "sol-fast", 600, null, true) };
        var old = a with { Protocol = new("codex-v1", "sol", 600, null, true) };
        var gemini = other with
        {
            Attempt = other.Attempt with { Provider = "Antigravity", Model = "gemini", Pool = "gemini" },
            Protocol = new("agy-v1", "neon", 570, null, true)
        };
        var crossProvider = GeneralRanking.Build([old, codex, variant, gemini], taskId: Sql);
        if (!GeneralRanking.ComparableRuns([a, changed]).SequenceEqual([changed])
            || crossProvider.Ranked.Length != 3 || crossProvider.Ranked.Any(r => r.Runs.Contains(old))
            || crossProvider.Ranked.Select(r => r.QuotaScope).Distinct().Count() != 2)
            throw new InvalidOperationException("Se mezclaron versiones, protocolos, variantes o proveedores.");

        var unknown = latest with { Attempt = latest.Attempt with { Week = BenchmarkReading.Unavailable, DurationMs = 0 } };
        var shared = Trial(Tree, "sol", 7, 2, 2, null);
        var mixed = GeneralRanking.Build([latest, shared, Trial(Reservations, "sol", 8, 20, 20, 2)], costs);
        if (RankingAmounts.From(unknown, costs) is not { FiveHours: 1, Weekly: null, DurationMs: null }
            || mixed.Ranked.Single().Amounts is not { Weekly: null, FiveHours: null, ApiLow: null, ApiHigh: null, DurationMs: 360000 })
            throw new InvalidOperationException("Una medición ausente debe invalidar su métrica, sin alterar el resto.");

        var frontier = GeneralRanking.Frontier([
            ("a", "", 2, 60), ("b", "", 1, 60), ("c", "", 3, 75),
            ("d", "", 3, 70), ("e", "", 3, 75), ("f", "", 0, 0), ("g", "", double.NaN, 100)
        ]);
        if (!frontier.Select(p => p.Id).SequenceEqual(["f", "b", "c", "e"]))
            throw new InvalidOperationException("La frontera omitió un empate eficiente o incluyó un punto dominado.");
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
            var board = GeneralRanking.Build([saved, sql, unscored, Trial("SQL", "astra", 5, 10, 10, 1)], taskId: id);
            if (board.Ranked.Single().ScorePct != 63.25 || board.Pending.Length != 0
                || BenchmarkLeaderboardEngine.ComputeLeaderboard([saved], "api", 1).Single().ScorePct != 63.25)
                throw new InvalidOperationException("El ranking ponderó dos veces la calidad o premió una medición ausente.");

            var library = View([saved, sql]);
            library.Ranking.Open(id);
            Program.Layout(library, 1024, 660);
            var row = library.RankingRows.Children.OfType<Button>().Single();
            if (!Program.Descendants<TextBlock>(row).Any(t => t.Text == "63,25 / 100")
                || !Program.Descendants<TextBlock>(library.Results).Any(t => t.Text == "Calidad")
                || !AutomationProperties.GetName(row).Contains("63,25 / 100"))
                throw new InvalidOperationException("El ranking de optimización debe excluir la prueba de SQL.");

            var historyItem = library.HistoryList.Children.OfType<Button>().Single();
            if (BenchmarkBatch.Score([saved]) != 63.25 ||
                !Program.Descendants<TextBlock>(historyItem).Any(t => t.Text.Contains("9/12 válidos")) ||
                !Program.Descendants<TextBlock>(historyItem).Any(t => t.Text == "63,25 / 100"))
                throw new InvalidOperationException("El informe y la evidencia deben distinguir calidad de validez.");

            BenchmarkStore.ExportCsv([saved], path);
            if (!File.ReadAllLines(path)[1].EndsWith(",63.25", StringComparison.Ordinal)
                || BenchmarkStore.PrepareImport(saved).Evaluation?.QualityPct != 63.25)
                throw new InvalidOperationException("Se perdió la calidad en el intercambio de resultados.");
        }
        finally { File.Delete(path); }
    }

    private static BenchmarkLibraryView View(BenchmarkRun[] runs, JournalEntry[]? projects = null)
    {
        var library = new BenchmarkLibraryView();
        library.Ranking.SetTasks([new(Sql, "Depuración de SQL", "", ""), new(Tree, "Recuperación de B+Tree", "", ""),
            new(Reservations, "Reservas y despachos", "", "")]);
        library.Ranking.History.Update(runs, runs, projects ?? [], new Dictionary<string, BenchmarkApiCost>(), 1);
        Program.Layout(new ActivityDialogLayer { Children = { library } }, 880, 680);
        return library;
    }

    private static void CheckNavigation()
    {
        var first = Trial(Sql, "sol", 1, 20, 20, 1);
        var latest = Trial(Sql, "sol", 2, 19, 20, 0);
        var outside = Trial("retirada", "sol", 8, 2, 2, 2);
        var project = new JournalEntry("lab:1", "Proyecto", "Dos copias", DateTimeOffset.UnixEpoch.AddDays(1),
            "Por revisar · 2 propuestas", [], "IconFolderGeo", "AccentSecondary", "1");
        var runs = new[] { first, latest, Trial(Tree, "sol", 3, 14, 14, 1), Trial(Reservations, "sol", 4, 31, 32, 2), outside };
        var view = View(runs, [project]);
        void Click(Button b) => Program.ClickAndLayout(view, b);
        Button[] Entries() => view.HistoryList.Children.OfType<Button>().ToArray();
        if (Entries().Length != 4 || !ReferenceEquals(Entries()[0].Tag, project) || view.ScopePicker.SelectedValue as string != "")
            throw new InvalidOperationException("El historial general debe mezclar proyectos y corridas por fecha, con paginación.");
        Click(view.RankingRows.Children.OfType<Button>().Single());
        var details = Entries();
        if (!details.Take(3).Select(b => b.Tag).SequenceEqual([runs[3], runs[2], latest])
            || !AutomationProperties.GetName(details[2]).Contains("5 h 0 %")
            || !AutomationProperties.GetName(details[0]).Contains("Semanal 2 %"))
            throw new InvalidOperationException("La selección debe priorizar las tres corridas del ranking y exponer ambas cuotas.");
        BenchmarkRun? opened = null;
        view.Ranking.History.RunSelected += run => opened = run;
        Click(details[2]);
        if (opened != latest) throw new InvalidOperationException("Debe abrirse la corrida exacta.");
        Click(view.ClearFilterButton);
        if (!ReferenceEquals(Entries()[0].Tag, project)) throw new InvalidOperationException("No volvió el historial completo.");
        view.ScopePicker.SelectedValue = Sql;
        Program.Layout(view, 480, 740);
        if (Entries().Length != 2 || !AutomationProperties.GetName(Entries()[1]).Contains("Anterior")
            || !AutomationProperties.GetName(view.RankingRows.Children.OfType<Button>().Single()).Contains("19 / 20"))
            throw new InvalidOperationException("El ranking de una prueba debe incluir su historial anterior sin cambiar los aciertos.");
        view.Ranking.Open("retirada");
        if (!ReferenceEquals(Entries().Single().Tag, outside) || view.TaskButton.Visibility == Visibility.Visible)
            throw new InvalidOperationException("Una prueba retirada conserva su historial, sin ofrecer ejecución.");
        view.Ranking.OpenProjects();
        string? entry = null;
        view.Ranking.EntrySelected += id => entry = id;
        Click(Entries().Single());
        if (entry != project.Id || view.RankingRows.Children.Count > 0)
            throw new InvalidOperationException("El proyecto debe abrir sus copias sin sumarse al ranking.");
    }

    private static void CheckLabelsAndMethod()
    {
        var trial = Trial(Sql, "sol", 1, 18, 20, 2);
        var skills = trial with
        {
            Trial = new(0, 1, 1, false, SkillNames: ["implementar", "revisar-codigo"]),
            Attempt = trial.Attempt with { Short = BenchmarkReading.Unavailable, SkillsLabel = "implementar + revisar-codigo" }
        };
        var view = View([skills]);
        var layer = ActivityDialogLayer.For(view);
        Program.ClickAndLayout(layer, view.MethodButton);
        var core = Program.Descendants<Button>(layer.CurrentContent!).Where(b => b.Tag is string).ToArray();
        if (!core.Select(b => b.Tag).SequenceEqual([Sql, Tree, Reservations]))
            throw new InvalidOperationException("Los criterios deben permitir abrir el ranking de las tres pruebas comunes.");
        Program.ClickAndLayout(layer, core[0]);
        var entry = view.HistoryList.Children.OfType<Button>().Single();
        if (layer.IsOpen || view.ScopePicker.SelectedValue as string != Sql
            || AutomationProperties.GetName(entry).Contains("5 h")
            || !Program.Descendants<TextBlock>(view.RankingRows).Any(t => t.Text == "2 skills"))
            throw new InvalidOperationException("Deben resumirse las skills sin mostrar una ventana de cuota ausente.");
        var other = skills with
        {
            RunId = "other", Trial = skills.Trial! with { SkillNames = ["implementar", "prototipar"] },
            Attempt = skills.Attempt with { SkillsLabel = "implementar + prototipar" }
        };
        var labels = RankingTable.Descriptions(GeneralRanking.Build([skills, other], taskId: Sql).Ranked);
        if (labels.Values.Distinct().Count() != 2)
            throw new InvalidOperationException("Dos configuraciones con igual cantidad de skills deben distinguirse por nombre.");
        var candidate = new LabCandidate("Codex", "sol", "low", "codex", ["revisar-codigo", "implementar"]);
        var lab = new LabJournalItem("x", "Proyecto", "Tarea", DateTimeOffset.UnixEpoch, "Finalizado", 1, false, false);
        var blind = new JournalEntry("lab:x", "Proyecto", "", lab.Created, "", [], "IconFolderGeo", "AccentSecondary", "x")
            { ProjectInfo = lab with { AwaitingReview = true, Blind = true } };
        var match = blind with { Id = "lab:y", ProjectInfo = lab with { Candidates = [candidate] } };
        view.Ranking.History.Update([skills, other], [skills, other], [match, blind], new Dictionary<string, BenchmarkApiCost>(), 2);
        var rows = view.Ranking.History.Rank("").Pending;
        var filtered = view.Ranking.History.For("", rows.Single(r => r.Runs[0] == skills));
        if (filtered.Single(e => e.Project != null).Project != match
            || view.Ranking.History.For("", rows.Single(r => r.Runs[0] == other)).Any(e => e.Project != null))
            throw new InvalidOperationException("Las pruebas manuales solo corresponden si coinciden modelo, esfuerzo y skills sin romper una evaluación ciega.");
    }

    private static void CheckInlinePareto()
    {
        var runs = GeneralRanking.CoreTasks.SelectMany((task, index) => new[]
        {
            Trial(task, "Astra", 3*index+1, 20, 20, 2),
            Trial(task, "Sonnet", 3*index+2, 19, 20, 1),
            Trial(task, "Luna", 3*index+3, 17, 20, null)
        }).ToArray();
        var view = View(runs);
        var layer = ActivityDialogLayer.For(view);
        var graph = Program.Descendants<RankingComparison>(view).SingleOrDefault();
        if (graph == null || graph.Visibility != Visibility.Visible || layer.IsOpen)
            throw new Exception("El ranking general debe mostrar Pareto sin abrir una ventana.");
        var prices = runs.ToDictionary(r => r.RunId!, r => r.Attempt.Model switch
        {
            "Astra" => new BenchmarkApiCost(2, 2),
            "Sonnet" => new BenchmarkApiCost(1, 1),
            _ => new BenchmarkApiCost(3, 3)
        });
        view.Ranking.History.Update(runs, runs, [], prices, 2);
        graph.AxisPicker.SelectedValue = "api";
        Program.Layout(layer, 940, 680);
        var chart = (GeneralParetoChart)graph.ChartHost.Child;
        if (chart.Frontier.Length != 2 || Program.Descendants<Button>(chart).Count() != 3)
            throw new Exception("La frontera debe usar los mismos importes del ranking y conservar los puntos dominados.");
        var target = GeneralRanking.ConfigurationId(runs[1]);
        Program.ClickAndLayout(layer, Program.Descendants<Button>(chart).Single(b => Equals(b.Tag, target)));
        if (layer.IsOpen || view.ContentScroll.VerticalOffset != 0 ||
            !view.RankingRows.Children.OfType<Button>().Any(b => Equals(b.Tag, target) && System.Windows.Controls.Primitives.Selector.GetIsSelected(b)))
            throw new Exception("Elegir un punto debe seleccionar su fila sin desplazar u ocultar el gráfico.");
        var steps = chart.Children.OfType<System.Windows.Shapes.Polyline>().Single().Points;
        if (steps.Count != 3 || steps[0].Y != steps[1].Y || steps[1].X != steps[2].X)
            throw new Exception("La frontera no debe interpolar resultados entre configuraciones disponibles.");
        Program.ClickAndLayout(layer, graph.CompareButton);
        var comparison = (ModelComparisonView)layer.CurrentContent!;
        if (!Equals(comparison.Reference.SelectedValue, target) ||
            !Equals(comparison.Alternative.SelectedValue, GeneralRanking.ConfigurationId(runs[0])))
            throw new Exception("Comparar ambos debe abrir la pareja señalada por la frontera.");
        layer.Close();
        foreach (var axis in new[] { "time", "week", "5h" })
        {
            graph.AxisPicker.SelectedValue = axis;
            Program.Layout(layer, 575, 680);
            if (graph.FocusedRow?.Id != target || graph.ActualWidth <= 0 ||
                Program.Descendants<Button>(graph.ChartHost).Count() != (axis == "time" ? 3 : 2))
                throw new Exception("Cambiar el eje debe conservar la selección y omitir los puntos sin medición.");
        }
        var luna = GeneralRanking.ConfigurationId(runs[2]);
        Program.ClickAndLayout(layer, view.RankingRows.Children.OfType<Button>().Single(b => Equals(b.Tag, luna)));
        if (graph.FocusedRow?.Id != luna || graph.CostValue.Text != "Sin lectura" ||
            graph.CompareButton.Visibility == Visibility.Visible || view.ContentScroll.VerticalOffset != 0)
            throw new Exception("Una fila sin cuota no debe pasar por consumo cero ni desplazar el gráfico.");
        graph.AxisPicker.SelectedValue = "api";
        var recalculated = prices.ToDictionary(p => p.Key, _ => new BenchmarkApiCost(0, 0));
        view.Ranking.History.Update(runs, runs, [], recalculated, 3);
        Program.Layout(layer, 900, 720);
        if (graph.FocusedRow?.Id != luna || graph.CostValue.Text != "US$0" ||
            ((GeneralParetoChart)graph.ChartHost.Child).Frontier.Length != 1)
            throw new Exception("Actualizar las tarifas debe redibujar Pareto sin perder la selección.");
        view.Ranking.OpenProjects();
        if (graph.Visibility == Visibility.Visible) throw new Exception("El voto manual no es un puntaje comparable.");
    }

    private static void CheckScopeChanges()
    {
        var a = Trial(Sql, "sol", 1, 18, 20, 0) with { AccountKey = new string('a', 64) };
        var b = Trial(Sql, "neon", 2, 20, 20, 1) with { AccountKey = new string('b', 64) };
        var c = Trial(Sql, "astra", 3, 19, 20, 2) with { AccountKey = a.AccountKey };
        var view = View([a, b, c]);
        var layer = ActivityDialogLayer.For(view);
        view.Ranking.Open(Sql);
        var comparison = view.Comparison;
        if (comparison.Rows.Length != 3) throw new Exception("La vista inicial debe incluir todas las cuentas.");
        comparison.AxisPicker.SelectedValue = "week";
        Program.Layout(layer, 880, 680);
        var chart = (GeneralParetoChart)comparison.ChartHost.Child;
        if (Program.Descendants<Button>(chart).Count() != 1)
            throw new InvalidOperationException("El gráfico de cuota mezcló dos cuentas del mismo proveedor.");
        comparison.AccountPicker.SelectedIndex = 1;
        Program.Layout(layer, 880, 680);
        chart = (GeneralParetoChart)comparison.ChartHost.Child;
        if (Program.Descendants<Button>(chart).Count() != 2 || chart.Frontier.Length != 2 ||
            comparison.Rows.Length != 2 || view.RankingRows.Children.OfType<Button>().Any(button =>
                Equals(button.Tag, GeneralRanking.ConfigurationId(b))))
            throw new InvalidOperationException("No se actualizó la frontera al cambiar de cuenta o se excluyó el consumo cero.");
        Program.ClickAndLayout(layer, Program.Descendants<Button>(chart).Single(b => Equals(b.Tag, GeneralRanking.ConfigurationId(a))));
        Program.ClickAndLayout(layer, comparison.HistoryButton);
        if (layer.IsOpen || !ReferenceEquals(view.HistoryList.Children.OfType<Button>().Single().Tag, a))
            throw new InvalidOperationException("Ver corridas debe volver al historial de la configuración elegida en Pareto.");
        view.Ranking.History.Update([a, b, c], [c], [], new Dictionary<string, BenchmarkApiCost>(), 2);
        if (view.RankingRows.Children.OfType<Button>().Count() != 1 || view.HistoryList.Children.OfType<Button>().Count() != 3)
            throw new InvalidOperationException("El cambio de cuenta debe conservar el historial y quitar el filtro que ya no corresponde.");

        var weekly = b with { Attempt = b.Attempt with { Short = new("unavailable", null, null, null, null) } };
        view.Ranking.History.Update([a, weekly, c], [a, weekly, c], [], new Dictionary<string, BenchmarkApiCost>(), 3);
        comparison.AxisPicker.SelectedValue = "time";
        Program.ClickAndLayout(layer, view.RankingRows.Children.OfType<Button>().Single(button =>
            Equals(button.Tag, GeneralRanking.ConfigurationId(weekly))));
        comparison.AxisPicker.SelectedValue = "5h";
        Program.Layout(layer, 880, 680);
        if (comparison.Rows.Length != 2 || comparison.FocusedRow?.QuotaScope != comparison.Rows[0].QuotaScope
            || comparison.AccountPicker.Items.Count != 1 || view.HistoryModel.Visibility == Visibility.Visible)
            throw new InvalidOperationException("Una cuenta solo semanal no debe ocultar las mediciones de 5 h de otra cuenta.");
    }

    private static void CheckPending()
    {
        var incomplete = Enumerable.Range(1, 18).Select(i => Trial(i % 2 == 0 ? Sql : Tree, $"modelo {i}", i, 1, 2, 0)).ToArray();
        var view = View(incomplete);
        var layer = ActivityDialogLayer.For(view);
        if (view.RankingRows.Children.OfType<Button>().Any() || view.PendingRows.Children.Count != 1 ||
            view.Comparison.Visibility != Visibility.Visible || view.Comparison.Rows.Length != 0 ||
            Program.Descendants<Button>(view.Comparison.ChartHost).Any())
            throw new InvalidOperationException("Un resultado incompleto no debe inventar un puesto ni un punto en el gráfico.");
        BenchmarkRun? selected = null;
        string[] tasks = [];
        view.Ranking.ConfigurationRequested += (run, missing) => (selected, tasks) = (run, missing);
        Button Find(string name) => Program.Descendants<Button>(view).Single(b => Equals(b.Content, name));
        Program.ClickAndLayout(view, Find("Completar 2 pruebas"));
        if (selected != incomplete[^1] || !tasks.SequenceEqual([Tree, Reservations]))
            throw new InvalidOperationException("Completar debe conservar el modelo y solicitar solo las pruebas faltantes.");
        Program.ClickAndLayout(layer, Find("Ver 18 pendientes"));
        var before = Program.Descendants<Button>(layer.CurrentContent!).Where(b => b.Tag is string).Select(b => b.Tag).ToArray();
        if (before.Length == 0 || before.Length >= incomplete.Length)
            throw new InvalidOperationException("Solo deben cargarse los pendientes de la página actual.");
        Program.ClickAndLayout(layer, Program.Descendants<Button>(layer.CurrentContent!).Single(b => AutomationProperties.GetName(b) == "Siguiente página de pendientes"));
        var after = Program.Descendants<Button>(layer.CurrentContent!).Where(b => b.Tag is string).Select(b => b.Tag).ToArray();
        if (after.Length == 0 || after.Intersect(before).Any())
            throw new InvalidOperationException("Se repitieron las configuraciones pendientes.");
    }

    private static void CheckCompletion()
    {
        var old = Trial(Sql, "sol", 1, 15, 20, 2);
        var other = Trial(Sql, "astra", 2, 18, 20, 1);
        var newRun = Trial(Sql, "sol", 3, 19, 20, 0);
        var view = View([old, other, newRun]);
        view.Ranking.Open(Sql);
        view.Ranking.ShowCompleted([newRun]);
        if (!view.CompletionText.Text.Contains("del puesto 2 al 1"))
            throw new InvalidOperationException("El cambio de puesto debe referirse a la situación anterior a la tanda.");
        BenchmarkRun[] report = [];
        view.Ranking.BatchRequested += batch => report = batch;
        Program.ClickAndLayout(view, view.ViewBatchButton);
        if (report.Single() != newRun)
            throw new InvalidOperationException("El enlace del aviso debe abrir el informe de la tanda exacta.");
    }

    private static void CheckSuite()
    {
        var previous = Trial(Sql, "sol", 1, 15, 20, 1);
        var first = Trial(Sql, "sol", 2, 19, 20, 2) with
        {
            BatchId = "a", Trial = new(0, 1, 1, false, "suite", SuiteSize: 2)
        };
        var stopped = Trial(Tree, "sol", 3, 0, 14, null) with
        {
            BatchId = "b", Trial = new(0, 1, 1, false, "suite", SuiteSize: 2), RunStatus = "Cancelado"
        };
        var resumed = stopped with { RunId = "retry", RunStatus = null, Attempt = stopped.Attempt with { Sent = stopped.Attempt.Sent.AddMinutes(1) } };
        if (BenchmarkBatch.Score([first, first with { Evaluation = first.Evaluation! with { Total = 21 } }]) != null)
            throw new InvalidOperationException("No se deben promediar dos revisiones incompatibles de la misma prueba.");
        var view = View([first, previous]);
        view.Ranking.Open(Sql);
        void Verify(bool completed)
        {
            if ((view.Ranking.StatusFor(first) == "En el ranking") != completed || (view.Ranking.StatusFor(previous) == "En el ranking") == completed)
                throw new InvalidOperationException("La tanda interrumpida o retomada alteró la corrida que determina el puesto.");
        }
        Verify(false);
        view.Ranking.History.Update([first, stopped, previous], [first, previous], [], new Dictionary<string, BenchmarkApiCost>(), 1);
        Verify(false);
        view.Ranking.History.Update([first, resumed, stopped, previous], [first, previous], [], new Dictionary<string, BenchmarkApiCost>(), 1);
        Verify(true);
        foreach (var selected in new[] { first, stopped, resumed })
        {
            var report = BenchmarkBatch.ForAttempt(selected, [first, stopped, resumed, previous]);
            if (report.Length != 2 || !report.Contains(resumed) || report.Contains(stopped) || BenchmarkBatch.Score(report) == null)
                throw new InvalidOperationException("Reanudar debe sustituir solo el intento cancelado en el informe.");
        }
        if (view.Ranking.History.For(Tree, null).Length != 2)
            throw new InvalidOperationException("Los intentos reemplazados deben seguir en el historial.");
        view.Ranking.ShowCompleted([first, resumed]);
        view.Ranking.History.Update([], [], [], new Dictionary<string, BenchmarkApiCost>(), 2);
        if (view.Completion.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Al borrar el historial quedó un enlace al resultado eliminado.");
        var reportView = new BenchmarkBatchReport();
        reportView.Show([first], new Dictionary<string, BenchmarkApiCost>());
        if (!reportView.Metadata.Text.Contains("1 de 2") || reportView.RepeatButton.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("El informe incompleto debe indicar lo pendiente sin repetir una tanda parcial.");
        reportView.Clear();
        if (reportView.Runs.Length != 0 || reportView.Models.Children.Count != 0 || reportView.AccountTotals.Children.Count != 0)
            throw new InvalidOperationException("El informe conservó datos del historial eliminado.");
        var legacy = first with { Trial = null };
        var interrupted = stopped with { Trial = null, BatchId = "a", RunStatus = BenchmarkRun.Interrupted };
        view.Ranking.History.Update([legacy, interrupted], [legacy, interrupted], [], new Dictionary<string, BenchmarkApiCost>(), 1);
        if (view.Ranking.StatusFor(legacy) != "Tanda detenida")
            throw new InvalidOperationException("Se puntuó una tanda histórica interrumpida de manera explícita.");
        view.Ranking.History.Update([legacy], [legacy], [], new Dictionary<string, BenchmarkApiCost>(), 1);
        if (view.Ranking.StatusFor(legacy with { }) != "En el ranking")
            throw new InvalidOperationException("Una prueba histórica sin tamaño de tanda sigue siendo válida si no hay indicios de interrupción.");
        var unknown = legacy with { RunId = null };
        var oldStop = unknown with { RunStatus = BenchmarkRun.Interrupted, Attempt = previous.Attempt };
        if (!GeneralRanking.Unfinished([unknown, oldStop]).ContainsKey(unknown))
            throw new InvalidOperationException("Sin la identidad de ronda y modelo no se puede asumir que se reanudó una tanda detenida.");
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

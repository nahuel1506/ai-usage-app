using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using QuotaLab;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;
using static Program;

internal static class ModelPerformanceChecks
{
    private const string Sql = "native/sql-engine-forensics";
    private const string Latest = "GPT-6.3-Astra";

    internal static void Run()
    {
        var runs = History();
        ComparableEvidence(runs);
        Evolution(runs);
        Efforts(runs);
        Console.WriteLine("OK · Objetivo de aciertos, rondas y evolución con condiciones equivalentes");
    }

    private static BenchmarkRun[] History()
    {
        var rows = new List<BenchmarkRun>();
        void Series(string task, string model, string effort, int totalHits, double week, double shortQuota)
        {
            var batch = $"batch-{rows.Count}";
            for (int round = 1; round <= 5; round++)
            {
                var start = DateTimeOffset.UnixEpoch.AddHours(rows.Count);
                var end = start.AddMinutes(4);
                var hits = totalHits / 5 + (round <= totalHits % 5 ? 1 : 0);
                BenchmarkReading Reading(double value) => new("observed", value, start, end, null);
                rows.Add(new(task, hits == 20, new(start, end, "Codex", "Plus", "codex", model, effort,
                    240000, 1, Reading(shortQuota), Reading(round == 5 ? 12 : week), "Suite"),
                    new("tests", hits, 20, "v1", null), $"r{rows.Count}", BatchId: batch,
                    Trial: new(0, round, 5, false, SuiteSize: 5), AccountKey: new string('a', 64),
                    Origin: BenchmarkRun.Suite, Protocol: new("v1", model.ToLowerInvariant(), 300, null, true)));
            }
        }
        foreach (var task in GeneralRanking.CoreTasks)
        {
            Series(task, "GPT-6-Astra", "high", 70, .45, .5);
            Series(task, "GPT-6.2-Astra", "high", 90, .54, .7);
            Series(task, Latest, "high", task == Sql ? 95 : 98, .78, 1.2);
        }
        Series(Sql, Latest, "medium", 85, .42, .8);
        Series(Sql, Latest, "max", 96, 2.31, 1);
        Series(Sql, "GPT-6.4-Sol", "high", 100, .01, .1);
        return rows.ToArray();
    }

    private static void ComparableEvidence(BenchmarkRun[] runs)
    {
        var sql = runs.Where(r => r.Task == Sql && r.Attempt.Model == Latest).ToArray();
        static ModelPerformance.Efforts[] Groups(BenchmarkRun[] data) =>
            ModelPerformance.ByEffort(BenchmarkComparisons.LatestRounds(data, null));
        var groups = Groups(sql);
        var fallback = new EffortGuideController("GPT-6.1-Astra", QuotaLab.Core.Models.ProviderKind.Codex, true, id => id);
        fallback.Populate(groups, new Dictionary<string, BenchmarkApiCost>());
        Layout(fallback.View, 790, 570);
        Expect(fallback.View, "Faltan resultados comparables para GPT-6.1-Astra en Codex");
        if (groups is not [{ Rows.Length: 3 } levels] ||
            levels.Choice(95, true)?.Runs[0].Attempt.Effort != "high" ||
            levels.Choice(95, false)?.Runs[0].Attempt.Effort != "max" ||
            levels.Choice(100, false) != null)
            throw new Exception("El mínimo debe respetar la ventana y las medianas de las cinco rondas.");
        var shared = sql.Select((r,i) => i == 0 ? r with
        {
            Attempt = r.Attempt with { Week = r.Attempt.Week with { Status = "shared", Drop = 0 } }
        } : r).ToArray();
        if (Groups(shared).Single().Choice(95, true) != null || Groups(shared).Single().Choice(96, true) == null)
            throw new Exception("No se puede afirmar qué nivel consume menos si falta medir uno que alcanza el objetivo.");
        var pair = sql.Where(r => r.Attempt.Effort != "medium").ToArray();
        foreach (var other in new Func<BenchmarkRun, BenchmarkRun>[]
        {
            r => r with { AccountKey = new string('b', 64) },
            r => r with { Attempt = r.Attempt with { Plan = "Pro" } },
            r => r with { Attempt = r.Attempt with { Pool = "otra" } },
            r => r with { Attempt = r.Attempt with { CliVersion = "otra" } },
            r => r with { Trial = r.Trial! with { Parallelism = 3 } },
            r => r with { Trial = r.Trial! with { SkillNames = ["revisar"] } },
            r => r with { Protocol = r.Protocol! with { AuditClean = false } },
            r => r with { Origin = BenchmarkRun.Imported }
        })
            if (Groups(pair.Select(r => r.Attempt.Effort == "max" ? other(r) : r).ToArray()).Length != 0)
                throw new Exception("Se mezclaron muestras sin condiciones equivalentes.");
        if (Groups(pair.Skip(1).ToArray()).Length != 0) throw new Exception("Se comparó una tanda incompleta.");
        var agy = pair.Select(r => r with
        {
            Attempt = r.Attempt with { Provider = "Antigravity", Model = "Gemini 4 Neon", Pool = "gemini" },
            Protocol = r.Protocol! with { Variant = "gemini-4-neon-" + r.Attempt.Effort }
        }).ToArray();
        if (Groups(agy) is not [{ Rows.Length: 2 }]) throw new Exception("Antigravity incluye el esfuerzo en el ID.");
        var opus = runs.Where(r => r.Attempt.Model != Latest && r.Attempt.Model.EndsWith("Astra")).Select(r =>
        {
            var v = r.Attempt.Model == "GPT-6-Astra" ? "5.9" : "5.10";
            return r with
            {
                Attempt = r.Attempt with { Provider = "ClaudeCode", Model = "Claude Opus " + v, Pool = "claude" },
                Protocol = r.Protocol! with { Variant = "claude-opus-" + v.Replace('.', '-') }
            };
        }).ToArray();
        static ModelPerformance.Trend[] Trends(BenchmarkRun[] data) =>
            ModelPerformance.ByGeneration(BenchmarkComparisons.LatestRounds(data, null), "");
        if (Trends(opus) is not [{ Versions: [_, { Model: "Claude Opus 5.10" }] }] ||
            Trends(opus.Skip(1).ToArray()).Length != 0)
            throw new Exception("La evolución debe usar versiones numéricas y las mismas tres pruebas completas.");
    }

    private static Button Find(DependencyObject root, string name) => Descendants<Button>(root)
        .FirstOrDefault(b => AutomationProperties.GetName(b).StartsWith(name, StringComparison.Ordinal) || Equals(b.Content, name))
        ?? throw new Exception($"Falta la acción {name}.");
    private static void Expect(DependencyObject root, params string[] parts)
    {
        var text = string.Join(" | ", Descendants<TextBlock>(root).Select(x => x.Text));
        foreach (var part in parts)
            if (!text.Contains(part)) throw new Exception($"Falta «{part}» en {text}");
    }

    private static void Evolution(BenchmarkRun[] runs)
    {
        var view = new BenchmarkLibraryView();
        var layer = new ActivityDialogLayer { Children = { view } };
        view.Ranking.History.Update(runs, runs, [], new Dictionary<string, BenchmarkApiCost>(), 1);
        view.Ranking.Open();
        Layout(layer, 960, 700);
        Expect(view, "Comparar esfuerzos", "Probar una skill", "Evolución de modelos");
        ClickAndLayout(layer, Find(view, "Evolución"));
        var chart = layer.CurrentContent!;
        Expect(chart, "70 %", "90 %", "97 %", "+7 pp");
        ClickAndLayout(layer, Find(chart, "Usar GPT-6-Astra"));
        Expect(chart, "+27 pp");
        ClickAndLayout(layer, Find(chart, "Semanal"));
        Expect(chart, "0,45 %", "0,78 %", "+0,33 pp");
        var prices = runs.ToDictionary(r => r.RunId!, r => new BenchmarkApiCost(3, 3));
        view.Ranking.History.Update(runs, runs, [], prices, 2);
        Layout(layer, 690, 520);
        Expect(chart, "+0,33 pp");
        ClickAndLayout(layer, Find(chart, "Equiv. API"));
        Expect(chart, "US$3,00");
        view.Ranking.Open(Sql);
        if (layer.IsOpen) throw new Exception("Cambiar de prueba debe cerrar la comparación de generaciones.");
        ClickAndLayout(layer, Find(view, "Evolución"));
        Expect(layer.CurrentContent!, "95 %", "+5 pp");
        if (Descendants<TextBlock>(layer.CurrentContent!).Any(t => t.Text.Contains("Sol")))
            throw new Exception("Sol y Astra son líneas de modelos distintas.");
    }

    private static void Efforts(BenchmarkRun[] runs)
    {
        var file = BenchmarkStore.BenchmarkFile;
        if (Path.GetDirectoryName(file) != Environment.GetEnvironmentVariable("QUOTALAB_DATA_DIR") ||
            !Path.GetFullPath(file).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Se requiere un historial temporal.");
        var before = File.Exists(file) ? File.ReadAllBytes(file) : null;
        var window = new MainWindow();
        var layer = window.ActivityDialogs;
        try
        {
            var state = window.Current;
            state.AccountScope = runs[0].AccountKey;
            state.LatestSample = new(DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(
                new { accountScope = state.AccountScope, quota = new { plan = "Plus" } }), false, state.Kind);
            File.WriteAllText(file, JsonSerializer.Serialize(runs));
            var table = new StackPanel();
            HierarchyRenderer.AccountModels(table, [], new(5), () => { }, weekly: true);
            var origin = new Button();
            layer.Children.Add(origin);
            layer.Open(origin, "Modelos y esfuerzo", 780, table);
            Layout(layer, 920, 720);
            ClickAndLayout(layer, Find(table, "Comparar esfuerzos"));
            var guide = layer.CurrentContent!;
            var deadline = Environment.TickCount64 + 5000;
            while (!Descendants<Slider>(guide).Any(s => s.IsEnabled && s.Visibility == Visibility.Visible))
            {
                if (Environment.TickCount64 >= deadline) throw new Exception("No se pudo consultar el historial desde Chats.");
                layer.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
                Layout(layer, 920, 720);
                Thread.Sleep(5);
            }
            var goal = Descendants<Slider>(guide).Single();
            Expect(guide, "0,78 %", "95 %", "Alto es el nivel de menor consumo", "2,96 veces");
            goal.Value = 96;
            Expect(guide, "Máximo es el único");
            goal.Value = 100;
            Expect(guide, "Ningún nivel");
            goal.Value = 95;
            ClickAndLayout(layer, Find(guide, "5 h"));
            Expect(guide, "Máximo es el nivel de menor consumo");
            ClickAndLayout(layer, Find(guide, "Ver rondas"));
            Expect(guide, "95 / 100", "96 / 100");
            ClickAndLayout(layer, Find(guide, "Volver a modelos"));
            if (layer.CurrentContent != table) throw new Exception("El regreso debe conservar la lista de modelos.");
        }
        finally
        {
            window.Close();
            if (before == null) File.Delete(file);
            else File.WriteAllBytes(file, before);
        }
    }
}

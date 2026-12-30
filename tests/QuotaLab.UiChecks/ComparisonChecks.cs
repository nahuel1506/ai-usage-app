using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using QuotaLab;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;
using static Program;

internal static class ComparisonChecks
{
    private const string Sql = "native/sql-engine-forensics";
    private const string Tree = "native/paged-btree-aries";
    private const string Reservations = "native/fulfillment-replay-v1";
    private const string Skill = "pruebas-primero";

    internal static void Run()
    {
        SkillCases();
        RankingFlow();
        SkillNavigation();
        Console.WriteLine("OK · Comparar modelos, esfuerzos, rondas y versiones de una skill");
    }

    private static BenchmarkRun Attempt(int i, int passed, double? week, string effort = "high", string batch = "b",
        int round = 1, string? version = null, string task = Sql)
    {
        var start = DateTimeOffset.UnixEpoch.AddMinutes(30 * i);
        var end = start.AddMinutes(i);
        var reading = new BenchmarkReading(week.HasValue ? "observed" : "shared", week, start, end, null);
        return new(task, passed == 20, new(start, end, "Codex", "Plus", "codex", "gpt-6.3-astra", effort,
            i * 60000, 1, BenchmarkReading.Unavailable, reading, "Suite",
            SkillsLabel: version != null ? Skill : null, SkillsHash: version),
            new("tests", passed, 20, "v1", null), $"r{i}", BatchId: batch,
            Trial: new(effort == "high" ? 0 : 1, round, 2, true, SkillNames: version == null ? null : [Skill]),
            AccountKey: new string('a', 64), Origin: BenchmarkRun.Suite,
            Protocol: new("v1", "astra", 300, version, true));
    }

    private static Button Action(DependencyObject root, string name) =>
        Descendants<Button>(root).FirstOrDefault(b => AutomationProperties.GetName(b).StartsWith(name))
            ?? throw new Exception($"No se encontró la acción «{name}».");
    private static ComboBox Picker(DependencyObject root, string name) =>
        Descendants<ComboBox>(root).Single(b => AutomationProperties.GetName(b) == name);
    private static void Expect(DependencyObject panel, params string[] expected)
    {
        var lines = Descendants<TextBlock>(panel).Select(t => t.Text).ToArray();
        foreach (var line in expected)
            if (!lines.Contains(line)) throw new Exception($"Falta «{line}» en la comparación. {string.Join(" | ", lines)}");
    }

    private static void SkillCases()
    {
        var reference = Attempt(1, 14, 0, batch: "off");
        var old = Attempt(2, 15, 1, batch: "before", version: "old");
        var first = Attempt(3, 20, .5, version: "new");
        var second = Attempt(4, 14, null, round: 2, version: "new");
        var mix = Attempt(5, 20, 1, batch: "mix", version: "mix");
        var changed = Attempt(6, 0, 8, batch: "other", version: "different");
        BenchmarkRun[] rows = [first, second, reference, old,
            mix with { Trial = mix.Trial! with { SkillNames = [Skill, "otra"] } },
            changed with { AccountKey = new string('b', 64) },
            changed with { Attempt = changed.Attempt with { Effort = "max" } },
            changed with { Origin = BenchmarkRun.Imported },
            changed with { Protocol = changed.Protocol! with { AuditClean = false } }];
        var match = BenchmarkComparisons.ForSkill("Pruebas-Primero", rows, null).Single();
        if (match.Without?.Runs is not [var baseline] || baseline != reference ||
            match.Previous?.Runs is not [var prior] || prior != old ||
            match.Latest.Runs.Length != 2 || match.Latest.ScorePct != 85 ||
            match.Latest.Amounts is not { Weekly: null, DurationMs: 210000 } || match.Without.Amounts.Weekly != 0)
            throw new Exception("La skill necesita una sola versión por muestra, con pruebas y configuración equivalentes.");
        if (BenchmarkComparisons.ForSkill(Skill, [old, first], null).Single().Without != null ||
            BenchmarkComparisons.ForSkill(Skill, [reference, first], null).Single().Previous != null ||
            BenchmarkComparisons.ForSkill(Skill, [old, old with { RunId = "again" }], null).Length != 0 ||
            BenchmarkComparisons.ForSkill(Skill, [reference, first with { Evaluation = first.Evaluation! with { TaskRef = "v2" } }], null).Length != 0 ||
            BenchmarkComparisons.ForSkill("otra", rows, null).Length != 0)
            throw new Exception("La ficha no puede inventar una referencia ni atribuir un grupo a una sola skill.");
    }

    private static void RankingFlow()
    {
        var view = new BenchmarkLibraryView();
        var layer = new ActivityDialogLayer { Children = { view } };
        var other = Attempt(5, 20, 0, "low", "other") with { AccountKey = new string('b', 64) };
        BenchmarkRun[] all = [Attempt(1, 19, 0), Attempt(2, 20, 1, "max"),
            Attempt(3, 17, 1, round: 2), Attempt(4, 18, 3, "max", round: 2), other,
            Attempt(6, 0, 1, task: Tree), Attempt(7, 4, 7, "max", task: Tree),
            Attempt(8, 8, 3, task: Reservations), Attempt(9, 12, 5, "max", task: Reservations)];
        var costs = new Dictionary<string, BenchmarkApiCost>
        {
            ["r1"] = new(1, 1), ["r2"] = new(2, 2), ["r3"] = new(3, 3), ["r4"] = new(6, 6)
        };
        view.Ranking.History.Update(all, all, [], costs, 1);
        view.Ranking.Open(Sql);
        Layout(layer, 940, 690);
        var id = GeneralRanking.ConfigurationId(all[0]);
        var compare = Descendants<Button>(view.RankingRows).FirstOrDefault(b =>
            AutomationProperties.GetName(b).StartsWith("Comparar ") && Equals(b.CommandParameter, id))
            ?? throw new Exception("Cada configuración del ranking necesita una acción Comparar.");
        ClickAndLayout(layer, compare);
        var dialog = layer.CurrentContent!;
        Expect(dialog, "90 %", "95 %", "+5 pp", "0,5 %", "2 %", "US$2,00", "US$4,00");
        var a = Picker(dialog, "Referencia");
        var b = Picker(dialog, "Alternativa");
        if (!Equals(a.SelectedValue, id) || Equals(b.SelectedValue, id) || b.Items.Count != 2)
            throw new Exception("La alternativa debe excluir la referencia y priorizar el mismo modelo y cuenta.");
        ClickAndLayout(layer, Action(dialog, "Ver rondas"));
        Expect(dialog, "Ronda 1", "Ronda 2", "36 / 40", "38 / 40");
        // A late billing calculation must preserve the open comparison and the selected round view.
        costs["r4"] = new(8, 8);
        view.Ranking.History.Update(all, all, [], costs, 2);
        Layout(layer, 940, 690);
        Expect(dialog, "Ronda 2", "38 / 40");
        ClickAndLayout(layer, Action(dialog, "Ver indicadores"));
        Expect(dialog, "US$5,00");
        ClickAndLayout(layer, Action(dialog, "Intercambiar"));
        Expect(dialog, "−5 pp");
        b.SelectedValue = GeneralRanking.ConfigurationId(other);
        Layout(layer, 640, 580);
        Expect(dialog, "0 %");
        if (!Descendants<TextBlock>(dialog).Any(t => t.Text.Contains("misma cuenta, plan y grupo")) ||
            Descendants<TextBlock>(dialog).Any(t => t.Text == "−2 pp"))
            throw new Exception("No se deben restar cuotas de cuentas distintas.");
        Picker(dialog, "Prueba a comparar").SelectedValue = "";
        Layout(layer, 940, 690);
        ClickAndLayout(layer, Action(dialog, "Ver pruebas"));
        Expect(dialog, "17 / 20", "18 / 20", "8 / 20", "12 / 20");
        ClickAndLayout(layer, Action(dialog, "Volver al ranking"));
        if (layer.IsOpen || !Equals(view.ScopePicker.SelectedValue, Sql))
            throw new Exception("Volver debe conservar el ranking original.");
        view.Ranking.History.Update(all, [all[0]], [], costs, 3);
        if (Descendants<Button>(view.RankingRows).Any(b => AutomationProperties.GetName(b).StartsWith("Comparar ")))
            throw new Exception("La comparación requiere al menos dos configuraciones válidas.");
    }

    private static void SkillNavigation()
    {
        // Use the real local journal and dispatcher, without ever opening Benchmarks.
        var file = BenchmarkStore.BenchmarkFile;
        if (Path.GetDirectoryName(file) != Environment.GetEnvironmentVariable("QUOTALAB_DATA_DIR")
            || !Path.GetFullPath(file).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La prueba de la ficha requiere un historial temporal.");
        var before = File.Exists(file) ? File.ReadAllBytes(file) : null;
        var window = new MainWindow();
        BenchmarkRun[] runs = [Attempt(1, 14, 0, batch: "baseline"), Attempt(2, 15, 1, batch: "old", version: "old"),
            Attempt(3, 16, 2, version: "new"), Attempt(4, 18, 3, round: 2, version: "new")];
        runs = runs.Select(r => r with { Attempt = r.Attempt with { Short = r.Attempt.Week with { Drop = 7 } } }).ToArray();
        try
        {
            var state = window.Current;
            state.AccountScope = runs[0].AccountKey;
            state.LatestSample = new(DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(
                new { accountScope = state.AccountScope, quota = new { plan = "Plus" } }), false, state.Kind);
            File.WriteAllText(file, JsonSerializer.Serialize(runs));
            OpenSkill(window.ActivityDialogs);
        }
        finally
        {
            window.Close();
            if (before == null) File.Delete(file);
            else File.WriteAllBytes(file, before);
        }
    }

    private static void OpenSkill(ActivityDialogLayer layer)
    {
        SkillCardView LoadedCard()
        {
            var card = (SkillCardView)layer.CurrentContent!;
            var deadline = Environment.TickCount64 + 5000;
            while (card.BenchmarkSlot.Child is not SkillComparisonView)
            {
                if (Environment.TickCount64 >= deadline) throw new Exception("La ficha no cargó el historial de Benchmarks.");
                layer.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
                Thread.Sleep(5);
            }
            Layout(layer, 880, 790);
            return card;
        }
        var button = new Button();
        layer.Children.Add(button);
        var history = new SkillHistory([new SkillUsage(Skill, 1, 1, 0), new("documentar-api", 1, 0, 0)],
            3, 4, "Rentora", "Esta semana", name => [new("s", name, "Chat", null, DateTimeOffset.Now, "manual", name, default)]);
        string? filter = null;
        SkillCard.Open(layer, button, history, history.Skills[0], null, layer.Back, name => filter = name, true);
        var card = LoadedCard();
        Expect(card, "85 %", "70 %", "+15 pp", "Cuota de 5 h", "7 %", "Cuota semanal", "2,5 %");
        Picker(card, "Comparar la skill con").SelectedIndex = 1;
        Layout(layer, 650, 770);
        Expect(card, "75 %", "+10 pp");
        ClickAndLayout(layer, Action(card, "Ver rondas"));
        Expect(card, "Ronda 2", "15 / 20", "34 / 40");
        ClickAndLayout(layer, Action(card, "En Benchmarks"));
        if (card.Expanded?.Key != Skill) throw new Exception("Cerrar la comparación no debe alterar el prompt abierto.");
        var selector = Picker(card, "Skill de la ficha");
        selector.SelectedIndex = 1;
        var next = LoadedCard();
        if (next.Expanded?.Key != "documentar-api")
            throw new Exception("Cambiar de skill debe cambiar la actividad en la misma ficha.");
        Expect(next, "Todavía no hay pruebas comparables para esta skill.");
        ClickAndLayout(layer, Action(next, "Ver en Chats"));
        if (filter != "documentar-api") throw new Exception("El filtro debe seguir la selección de la ficha.");
    }
}

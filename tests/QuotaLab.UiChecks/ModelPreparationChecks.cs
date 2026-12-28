using System.IO;
using System.Windows;
using QuotaLab.Core.Config;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class ModelPreparationChecks
{
    internal static void Run()
    {
        var library = new BenchmarkTaskLibrary();
        var all = BenchmarkCatalog.Tasks.Where(t => t.CanRunIsolated).ToArray();
        library.SetCatalog(all, null, null);
        if (!GeneralRanking.CoreTasks.ToHashSet().SetEquals(library.SelectedTasks().Select(t => t.Id)))
            throw new InvalidOperationException("La primera prueba debe incluir los mismos casos del ranking general.");
        var changes = 0;
        library.Changed += () => changes++;
        library.Search.Text = "sql-engine-forensics";
        if (changes != 0 || library.Groups.Items.Count != 1 || library.SelectedTasks().Length != 3 ||
            !library.Summary.Text.Contains("fuera"))
            throw new InvalidOperationException("La búsqueda debe conservar y advertir sobre las pruebas fuera de la vista.");
        library.ClearButton.RaiseEvent(new(Button.ClickEvent));
        if (changes != 1 || library.SelectedTasks().Length != 0 || library.SelectTasks(["tarea-eliminada"]))
            throw new InvalidOperationException("No se puede sustituir una prueba eliminada por otra sin avisar.");
        library.CoreButton.RaiseEvent(new(Button.ClickEvent));
        if (changes != 2 || library.SelectedTasks().Length != 3 || library.Search.Text.Length != 0)
            throw new InvalidOperationException("Reponer la selección común debe emitir un solo cambio.");

        var skills = Enumerable.Range(1, 5).Select(i => new SkillOption($"test-{i}", $"carpeta/{i}", $"hash{i}", "test", "grupo")).ToArray();
        var chosen = skills.Take(4).ToArray();
        var previous = new BenchmarkTrial(0, 1, 1, false, "serie", chosen.Select(s => s.Name).ToArray());
        var digest = BenchmarkStore.SkillsDigest(chosen);
        if (BenchmarkStore.MatchPreviousSkills(skills, previous.SkillNames, null, digest)?.Length != 4 ||
            BenchmarkStore.MatchPreviousSkills(skills, previous.SkillNames, null, "invalido") != null ||
            BenchmarkStore.MatchPreviousSkills(skills, null, "test-1 + test-2", BenchmarkStore.SkillsDigest(skills[..2]))?.Length != 2)
            throw new InvalidOperationException("Reutilizar una configuración debe verificar el conjunto exacto de skills, incluidas las antiguas.");
        CheckTracking();
        CheckPreferences();
        CheckReport();
        Console.WriteLine("OK · Preparación por modelo, selección común, restauración de skills y tandas");
    }

    private static void CheckPreferences()
    {
        var before = AppSettings.Load().Benchmarks;
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "verificar", "SKILL.md");
            AppSettings.Update(state =>
            {
                state.Benchmarks.QueuedTaskIds = [];
                state.Benchmarks.Rounds = 125;
                state.Benchmarks.Parallelism = 3;
                state.Benchmarks.VersusSlots = [new("Codex", "ejemplo", "high", (int)BenchmarkSkillMode.Compare, [path])];
            });
            File.AppendAllText(AppSettings.FilePath, " ");
            var stored = AppSettings.Load().Benchmarks;
            if (stored.Parallelism != 3)
                throw new InvalidOperationException("El límite de ejecuciones simultáneas debe sobrevivir al reinicio.");
            if (stored.Rounds != 125)
                throw new InvalidOperationException("Después de reabrir la app deben conservarse las 125 rondas elegidas.");
            if (stored.QueuedTaskIds is not { Length: 0 } ||
                stored.VersusSlots?.Single().SkillPaths is not [var actual] || actual != path)
                throw new InvalidOperationException("Se perdieron las skills o la selección vacía al volver a leer las preferencias.");
            stored.VersusSlots[0].SkillPaths![0] = "cambio";
            if (AppSettings.Load().Benchmarks.VersusSlots![0].SkillPaths![0] != path)
                throw new InvalidOperationException("Una copia de las preferencias no debe modificar las skills guardadas.");
            var models = Enumerable.Range(1, 28).Select(i => $"modelo-{i}").ToArray();
            AppSettings.Update(s => s.Benchmarks.VersusSlots = models.Select(model =>
                new AppSettings.SavedVersusSlot("Codex", model, "high", (int)BenchmarkSkillMode.Compare, [path])).ToArray());
            File.AppendAllText(AppSettings.FilePath, " ");
            var reopened = AppSettings.Load().Benchmarks.VersusSlots!;
            if (!reopened.Select(s => s.ModelId).SequenceEqual(models) || reopened.Any(s => s.SkillPaths is not [var p] || p != path))
                throw new InvalidOperationException("Al reabrir la app deben recuperarse todos los modelos y sus skills en orden.");
            AppSettings.Update(s => s.Benchmarks.VersusSlots = []);
            AppSettings.Update(s => s.Benchmarks.Parallelism = 0);
            File.AppendAllText(AppSettings.FilePath, " ");
            if (AppSettings.Load().Benchmarks.Parallelism != 0)
                throw new InvalidOperationException("La preferencia de ejecutar toda la ronda debe conservarse.");
            if (AppSettings.Load().Benchmarks.VersusSlots is not { Length: 0 })
                throw new InvalidOperationException("Quitar el último modelo debe mantenerse al volver a abrir la app.");
        }
        finally
        {
            AppSettings.Update(s =>
            {
                s.Benchmarks.QueuedTaskIds = before.QueuedTaskIds;
                s.Benchmarks.Rounds = before.Rounds;
                s.Benchmarks.Parallelism = before.Parallelism;
                s.Benchmarks.VersusSlots = before.VersusSlots;
            });
        }
    }

    private static void CheckTracking()
    {
        var run = new BenchmarkRunTabView();
        var library = run.BenchmarkQueuePanel;
        library.SetCatalog(BenchmarkCatalog.Tasks.Where(t => t.CanRunIsolated).ToArray(), null, null);
        foreach (var height in new[] { 632d, 678d, 829d })
        {
            Program.Layout(run, 940, height);
            var viewport = library.Viewport;
            var rows = Program.Descendants<CheckBox>(library.Groups).Select(box =>
                box.TransformToAncestor(viewport).TransformBounds(new Rect(box.RenderSize))).ToArray();
            if (rows.Length < 5 || rows.Any(row => row.Top < viewport.ActualHeight && row.Bottom > viewport.ActualHeight))
                throw new InvalidOperationException("La biblioteca corta una prueba junto a sus acciones.");
        }
        var tasks = BenchmarkCatalog.Tasks.Where(t => GeneralRanking.CoreTasks.Contains(t.Id)).ToArray();
        var items = Enumerable.Range(0, 6).Select(i => new PersistedQueueItem(
            i.ToString(), tasks[i/2].Id, $"tarea-{i/2}", i%2, 1, "Codex", "codex",
            i%2 == 0 ? "GPT-6.3-Astra" : "GPT-6.2-Sol", "high", "Alto", "id", false, false, "pending")).ToArray();
        var efforts = new[] { items[0], items[0] with { Slot = 1, EffortRaw = "low", EffortLabel = "Bajo" } };
        var late = LiveTrialTracker.Create(new[] { 5, 6, 25, 26, 27 }.Select(slot => items[0] with { Slot = slot }), tasks, null);
        if (!late.Select(t => t.Letter).SequenceEqual(["F", "G", "Z", "27", "28"]))
            throw new InvalidOperationException("Al reanudar la cola, cada configuración debe conservar su identificador.");
        run.BeginTracking(LiveTrialTracker.Create(efforts, tasks, null), 1, false, _ => { });
        if (run.TrackingTitle.Text != "Comparando 2 esfuerzos")
            throw new InvalidOperationException("El mismo modelo con dos esfuerzos no cuenta como dos modelos.");
        var plan = LiveTrialTracker.Create(items, tasks, null);
        LiveTrialTracker? paused = null;
        run.BeginTracking(plan, 1, false, trial => paused = trial);
        run.SetRunning(true);
        run.BenchmarkLiveProgressPanel.Visibility = Visibility.Visible;
        plan[0].SupportsMidRunPause = true;
        plan[0].State = "running";
        run.RenderTracking([plan[0], plan[1]], false);
        Program.Layout(run, 840, 660);
        var row = Program.Descendants<Button>(run.BenchmarkLiveTrialsPanel).First(b => b.Tag == (object)plan[0]);
        row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (paused != plan[0] || run.TrackingTitle.Text != "Comparando 2 modelos" ||
            !run.TrackingCaption.Text.Contains("3 pruebas") || run.BenchmarkLiveTrialsPanel.Children.Count != 4 ||
            !Program.Descendants<TextBlock>(run.BenchmarkLiveTrialsPanel).Any(t => t.Text.StartsWith(plan[2].TaskName)))
            throw new InvalidOperationException("El seguimiento debe anticipar otras pruebas y pausar solo la corrida solicitada.");
        plan[4].State = "running";
        run.RenderTracking([plan[4], plan[5]], false);
        Program.Layout(run, 570, 650);
        if (run.BenchmarkLiveTrialsPanel.Children.Count != 2 ||
            !Program.Descendants<TextBlock>(run.BenchmarkLiveTrialsPanel).Any(t => t.Text.StartsWith(plan[4].TaskName)))
            throw new InvalidOperationException("La página visible no siguió el avance de la tanda.");
        if (Program.Descendants<Button>(run.BenchmarkLiveTrialsPanel).Any(b => b.Tag == (object)plan[4]))
            throw new InvalidOperationException("Los contenedores en ejecución no admiten pausa a mitad de la prueba.");
        run.RenderTracking([plan[4], plan[5]], true);
        if (!Program.Descendants<TextBlock>(run.BenchmarkLiveTrialsPanel).Any(t => t.Text == "En curso") ||
            !Program.Descendants<TextBlock>(run.BenchmarkLiveTrialsPanel).Any(t => t.Text == "En pausa"))
            throw new InvalidOperationException("En Docker, la pausa global debe indicar que las activas siguen y las pendientes esperan.");
        run.SetRunning(false);
        if (run.BenchmarkLiveTrialsPanel.Children.Count != 0)
            throw new InvalidOperationException("Se retuvo la cola visual al finalizar una tanda.");
    }

    private static void CheckReport()
    {
        var start = DateTimeOffset.Parse("2026-12-02T18:00:00Z");
        BenchmarkRun Run(int minute, string task, int passed, int total, string account = "uno")
        {
            var at = start.AddMinutes(minute);
            var usage = new BenchmarkReading("observed", 2, at, at.AddMinutes(1), start.AddHours(2));
            var attempt = new BenchmarkCandidate(at, at.AddMinutes(1), "Codex", "Pro", "codex", "Sol", "Alto",
                60000, 1, usage, BenchmarkReading.Unavailable, "Versus");
            return new(task, passed == total, attempt, new("Nativo", passed, total, null, null),
                RunId: minute.ToString(), BatchId: task, Trial: new(0, minute == 2 ? 2 : 1, 2, false, "tanda"),
                Origin: BenchmarkRun.Suite, AccountKey: account);
        }
        var first = Run(0, "a", 10, 20);
        var second = Run(1, "b", 4, 4);
        var third = Run(2, "a", 20, 20);
        var other = Run(3, "a", 0, 20, "dos");
        var different = Run(4, "a", 7, 20) with { Trial = new(0, 1, 2, false, "otra") };
        var suite = BenchmarkBatch.ForAttempt(first, [first, second, third, different]);
        if (suite.Length != 3 || !suite.Contains(second) || suite.Contains(different))
            throw new InvalidOperationException("El informe debe incluir todas y solo las pruebas de la tanda.");
        if (BenchmarkBatch.Score(suite) != 87.5)
            throw new InvalidOperationException("Las rondas se promedian dentro de cada prueba antes de promediar pruebas.");
        var amounts = BenchmarkBatch.Sum(suite, new Dictionary<string, BenchmarkApiCost> { ["0"] = new(1, 2) });
        if (amounts.Short.ObservedDrop != 6 || amounts.Api != null || amounts.DurationMs != 180000 ||
            BenchmarkBatch.Sum([first, other], new Dictionary<string, BenchmarkApiCost>()).Short.ObservedDrop != null ||
            BenchmarkBatch.Sum([first, first], new Dictionary<string, BenchmarkApiCost>()).Short.ObservedDrop != null)
            throw new InvalidOperationException("Consumo incompleto, cuentas diferentes o ventanas solapadas no deben producir totales.");
    }
}

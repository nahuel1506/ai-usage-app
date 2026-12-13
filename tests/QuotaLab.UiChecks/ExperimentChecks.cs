using System.IO;
using System.Reflection;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Benchmarks;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;

internal static class ExperimentChecks
{
    internal static void Run()
    {
        var file = BenchmarkStore.BenchmarkFile;
        if (Path.GetDirectoryName(file) != Environment.GetEnvironmentVariable("QUOTALAB_DATA_DIR")
            || !Path.GetFullPath(file).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Bitácora requiere un historial temporal.");
        var original = File.Exists(file) ? File.ReadAllBytes(file) : null;
        var window = new MainWindow();
        // Supply dependencies before navigation can start a real asynchronous scan.
        static RuntimeDiagnostic Ready(string id) =>
            new(id, id, true, "offline", null, "test", true, "offline", false, false, false, "OK");
        typeof(MainWindow).GetField("cachedRuntimeDiagnostics", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(window, new RuntimeDiagnostic[] { Ready("python"), Ready("node") });
        try
        {
            var end = DateTimeOffset.UtcNow.AddDays(-1);
            var reading = new BenchmarkReading("observed", 0, end.AddSeconds(-30), end, null);
            var attempt = new BenchmarkCandidate(end.AddSeconds(-30), end, "Codex", "Pro", "codex",
                "modelo", "Alto", 30000, 1, BenchmarkReading.Unavailable, reading, Scope: "Suite");
            var local = new BenchmarkRun("ejemplo", true, attempt, BatchId: "lote", Origin: BenchmarkRun.Suite);
            var second = local with { RunId = "second", Attempt = attempt with { Week = reading with { Status = "shared", Drop = null }, SkillsHash = "1234567890", SkillsLabel = "ejemplo" } };
            var captured = local with { Task = "manual", BatchId = null, Origin = BenchmarkRun.Capture, Attempt = attempt with { Scope = "Chat", Sent = end.AddHours(-5) } };
            var imported = local with { Task = "externa", Origin = BenchmarkRun.Imported };
            File.WriteAllText(file, JsonSerializer.Serialize(new[] { local, second, captured, imported }));
            ShellChecks.Navigate(window, "BenchmarksNav");
            var view = window.BenchmarksPanel.Open();
            if (view.BenchmarksTabControl.SelectedItem is not TabItem { Name: "BmLibraryTab" })
                throw new InvalidOperationException("Al entrar a Benchmarks debe verse la Biblioteca.");
            CheckQuality(local);
            CheckLibrary(view);
            view.BmDetailTab.IsSelected = true;
            ShellChecks.Navigate(window, "BenchmarksNav");
            var journal = view.Journal;
            var entries = view.Library.HistoryList;
            var runs = journal.Attempts;
            if (entries.Items.Count != 2 || runs.Items.Count != 2)
                throw new InvalidOperationException("Se perdió la captura, se mezcló una importación o se agrupó el A/B.");
            if (!runs.Items.Cast<JournalAttempt>().Any(row => row.Weekly == "0 %")
                || !runs.Items.Cast<JournalAttempt>().Any(row => row.Weekly.StartsWith("Compartid")))
                throw new InvalidOperationException("Hay que distinguir una baja real de cero de una lectura compartida.");
            if (journal.Comparison.Children.Count == 0 || runs.Items.Cast<JournalAttempt>().Any(r => r.Windows.HasFiveHours || !r.Windows.HasWeekly))
                throw new InvalidOperationException("Se ofreció la ventana de 5 h en un historial solo semanal.");
            foreach (var width in new[] { 600, 1180 })
            {
                Program.Layout(journal, width, 660);
                var open = Program.Descendants<Button>(journal.Comparison).Last(b => Equals(b.Content, "Ver detalle"));
                Click(open);
                Program.Layout(journal, width, 660);
                if (runs.SelectedIndex != 1 || journal.Review.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Se abrió otra corrida en la mesa de revisión.");
                var usage = Program.Descendants<TextBlock>(journal.Balances).Select(t => t.Text).ToArray();
                if (!usage.Contains("Uso semanal") || usage.Contains("Uso 5 h") || !usage.Contains("Compartido"))
                    throw new InvalidOperationException("El detalle perdió el uso compartido o inventó una ventana de 5 h.");
                runs.SelectedIndex = 0;
                Click(Program.Descendants<Button>(journal.Review).Single(b => Equals(b.Content, "←  Comparación")));
                if (journal.Comparison.Visibility != Visibility.Visible || runs.SelectedIndex != 0)
                    throw new InvalidOperationException("La comparación perdió la selección.");
            }
            Click(view.LibraryButton);
            view.Library.Search.Text = "manual";
            journal.SelectEntry(((JournalEntry)entries.Items[0]).Id);
            view.BmDetailTab.IsSelected = true;
            ShellChecks.Navigate(window, "BenchmarksNav");
            if (entries.Items.Count != 1 || journal.RepeatButton.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("El filtro de la Bitácora no respeta las capturas.");
            if (journal.Review.Visibility != Visibility.Visible || journal.ReviewRail.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Una sola corrida debe abrir directamente su evidencia.");
            journal.RequestRun(new(second));
            journal.Populate(ExperimentJournal.History([local, second, captured], []), null);
            if (runs.SelectedItem is not JournalAttempt { Run.RunId: "second" } || view.Library.Search.Text != "manual")
                throw new InvalidOperationException("No se abrió la corrida solicitada después de filtrar el historial.");
            journal.RequestRun(new(second));
            journal.Populate(ExperimentJournal.History([local, captured], []), null);
            if (journal.SelectedEntry != null || journal.ErrorNotice.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Una corrida ausente abrió otro resultado.");
            journal.Populate(ExperimentJournal.History([local, second, captured], []), null);
            journal.RequestRun(new(captured));
            journal.Populate(ExperimentJournal.History([local, second, captured], []), null);
            view.Library.Search.Clear();
            if (runs.Items.Count != 1) throw new InvalidOperationException("La captura heredó las corridas del lote.");
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(view.LibraryButton);
            if (view.Navigation.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("La biblioteca duplicó la navegación de resultados.");
            Click(view.Library.FilesButton);
            if (!view.BmResultsTab.IsSelected || !view.ResultsTab.BenchmarkRunsTab.IsSelected)
                throw new InvalidOperationException("No se puede acceder a los archivos.");
            Click(view.LibraryButton);
            Click(view.Library.RankingButton);
            Click(view.Library.CommunityButton);
            if (view.Library.Community.Visibility != Visibility.Visible || view.Library.ContentScroll.Visibility == Visibility.Visible)
                throw new InvalidOperationException("Falta Comunidad como fuente del ranking.");
            Click(view.Library.PersonalButton);
            Click(view.Library.BackButton);
            if (!view.BmLibraryTab.IsSelected) throw new InvalidOperationException("No se puede volver a la Biblioteca.");
            view.BmDetailTab.IsSelected = true;
            if (!view.BmDetailTab.IsSelected) throw new InvalidOperationException("No se puede volver a la Bitácora.");
            typeof(MainWindow).GetMethod("PrepareMatrixRun", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, ["tarea-retirada", "Codex", "modelo", "Alto", null]);
            if (!view.BmLibraryTab.IsSelected || view.Library.Notice.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Una tarea histórica ausente no debe preparar otra tarea por defecto.");
            view.BmDetailTab.IsSelected = true;
            CheckDraft(window, view, local, file);
            CheckProjectResult(window, view);
        }
        finally
        {
            window.Close();
            if (original is null) File.Delete(file);
            else File.WriteAllBytes(file, original);
        }
    }

    private static void CheckQuality(BenchmarkRun sample)
    {
        var task = "native/rail-network-v1";
        var run = sample with
        {
            Task = task,
            Evaluation = new BenchmarkEvaluation("native", 12, 12, "v1", "hash", QualityPct: 61.25)
        };
        var item = new JournalAttempt(run, 0, default);
        if (item.Score != "61,25 / 100" || item.Rate != "12/12 válidos")
            throw new InvalidOperationException("Doce salidas válidas no implican calidad perfecta.");
        var library = new BenchmarkLibraryView();
        library.SetTasks([new LibraryTask(new TaskTemplate(task, "Ferrocarril", "", ""))]);
        library.History.Update([run], [run], [], new Dictionary<string, BenchmarkApiCost>(), 0);
        BenchmarkRun? opened = null;
        library.History.RunSelected += clicked => opened = clicked;
        Program.Layout(library, 1180, 720);
        var history = Program.Descendants<Button>(library.OtherGroups).Single(b => Equals(b.Content, "1 corrida"));
        history.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.Layout(library, 1180, 720);
        var entry = Program.Descendants<Button>(library.Results).Single(b => b.Content is Grid);
        entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (opened != run) throw new InvalidOperationException("Una corrida única no necesita otro nivel de historial.");
    }

    private static void CheckLibrary(BenchmarksView view)
    {
        var library = view.Library;
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(library.Hard51Button);
        Program.Layout(library, 1200, 760);
        if (library.NativeGroups.Items.Count != 11 || !library.TaskCount.Text.Contains("51 de 51"))
            throw new InvalidOperationException("HARD-51 debe agrupar 51 casos por repositorio.");
        library.Search.Text = "NodeBB";
        Program.Layout(library, 1200, 760);
        Click(Program.Descendants<Button>(library.NativeGroups).Single(b => Program.Descendants<TextBlock>(b)
            .Any(t => t.Text.Contains("portada"))));
        if (view.RunTab.BenchmarkTaskPicker.SelectedItem is not TaskTemplate { NativeTask: "hard51-01" } ||
            !view.RunTab.BenchmarkTaskHint.Text.Contains("828 MiB"))
            throw new InvalidOperationException("Falta el requisito de descarga o no se seleccionó el caso.");
        Click(view.RunTab.BackToLibrary);
        Click(library.Hard51Button);
        library.Search.Text = "depuracion";
        Program.Layout(library, 900, 620);
        var buttons = Program.Descendants<Button>(library.NativeGroups).ToArray();
        var sql = buttons.Single(b => b.DataContext != null && Program.Descendants<TextBlock>(b).Any(t => t.Text == "Depuración de SQL"));
        if (library.GroupColumns != 2 || !Program.Descendants<TextBlock>(library.NativeGroups).Any(t => t.Text == "Bases de datos"))
            throw new InvalidOperationException("La Biblioteca debe encontrar la tarea por nombre, incluso sin tilde.");
        Click(sql);
        if (!view.BmRunTab.IsSelected || view.RunTab.MultipleTasks ||
            view.RunTab.BenchmarkTaskPicker.SelectedItem is not TaskTemplate { NativeTask: "sql-engine-forensics" })
            throw new InvalidOperationException("Una tarea de la Biblioteca debe abrir su propia configuración.");
        Click(view.RunTab.BackToLibrary);
        if (!view.BmLibraryTab.IsSelected || library.Search.Text != "depuracion")
            throw new InvalidOperationException("Volver desde la preparación debe conservar la búsqueda.");
        if (library.CustomButton.Visibility != Visibility.Visible)
            throw new InvalidOperationException("La tarea personalizada debe tener acceso directo.");
        Click(library.CustomButton);
        if (!view.BmRunTab.IsSelected || view.RunTab.BenchmarkTaskPicker.SelectedItem is not TaskTemplate { IsCustom: true })
            throw new InvalidOperationException("Crear prueba debe abrir la consigna personalizada.");
        Click(view.RunTab.BackToLibrary);
        library.Search.Text = "nada que coincida";
        if (library.Notice.Visibility != Visibility.Visible || library.NativeGroups.Items.Count != 0 || library.OtherGroups.Items.Count != 0)
            throw new InvalidOperationException("Una búsqueda sin resultados dejó tareas de la consulta anterior.");
        library.Search.Clear();
        Program.Layout(library, 560, 600);
        if (library.GroupColumns != 1 || library.NativeGroups.Items.Count < 2)
            throw new InvalidOperationException("La Biblioteca angosta debe mostrar los temas en una columna.");
        if (library.HistoryList.Items.Count != 2)
            throw new InvalidOperationException("El historial debe agrupar el lote sin perder la captura.");
        if (library.HistoryButton.Visibility != Visibility.Visible)
            throw new InvalidOperationException("La biblioteca angosta necesita acceso directo al historial.");
        Click(library.HistoryButton);
        if (!view.BmLibraryTab.IsSelected || library.HistoryPane.Visibility != Visibility.Visible)
            throw new InvalidOperationException("El acceso angosto no abrió el historial.");
        Click(view.LibraryButton);
        Click(library.RankingButton);
        if (library.Results.Content is not GeneralRankingView) throw new InvalidOperationException("No volvió al ranking.");
        Click(library.BackButton);
        Click(library.QueueButton);
        if (!view.BmRunTab.IsSelected || !view.RunTab.MultipleTasks)
            throw new InvalidOperationException("Preparar lote debe abrir la selección de varias tareas.");
        Click(view.RunTab.BackToLibrary);
        Click(library.ProjectButton);
        if (!view.BmLabTab.IsSelected) throw new InvalidOperationException("Usar mi proyecto no abrió el formulario.");
        view.LabTab.Prompt.Text = "Consigna en edición";
        Click(view.LabTab.ExitButton);
        if (!view.BmLibraryTab.IsSelected) throw new InvalidOperationException("Falta la vuelta desde el proyecto a la biblioteca.");
        Click(library.ProjectButton);
        if (!view.BmLabTab.IsSelected || view.LabTab.Prompt.Text != "Consigna en edición")
            throw new InvalidOperationException("Se perdió la consigna del proyecto al volver a la Biblioteca.");
        Click(view.LabTab.ExitButton);
    }

    private static void CheckDraft(MainWindow window, BenchmarksView view, BenchmarkRun sample, string file)
    {
        // Supply an offline catalog before enabling the provider. No process or account is used.
        FieldInfo Field(string name) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        Field("requestedVersusCatalogs").SetValue(window, true);
        Field("detectedCodexPath").SetValue(window, "offline");
        var providers = (Dictionary<ProviderKind, ProviderState>)Field("providers").GetValue(window)!;
        providers[ProviderKind.Codex].Detected = true;
        var catalogs = (Dictionary<ProviderKind, BenchmarkModelOption[]>)Field("versusLiveCatalogs").GetValue(window)!;
        catalogs[ProviderKind.Codex] = [new("sample", "Modelo de prueba", "codex", [new("low", "low-id"), new("high", "high-id")])];
        var testSkills = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(file)!, "skills-de-prueba"));
        var skill = testSkills.CreateSubdirectory("verificar");
        File.WriteAllText(Path.Combine(skill.FullName, "SKILL.md"), "# Verificar");
        Field("benchmarkSkillsFolder").SetValue(window, testSkills.FullName);
        var task = BenchmarkCatalog.Tasks.First(t => t.NativeTask != null);
        var run = sample with { Task = task.Id, Trial = new(0, 1, 2, false),
            Protocol = new(new string('a', 64), "high-id", 900, null, true),
            Attempt = sample.Attempt with { Model = "Nombre anterior", Effort = "Alto" } };
        File.WriteAllText(file, JsonSerializer.Serialize(new[] { run }));
        ShellChecks.Navigate(window, "OverviewNav");
        view.Journal.RequestRun(new(run));
        ShellChecks.Navigate(window, "BenchmarksNav");
        var editor = view.RunTab;
        editor.QueueSearch.Text = "no coincide";
        view.Journal.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.Layout(editor, 1040, 740);
        var effort = Program.Descendants<ListBox>(editor.VersusPickersGrid)
            .FirstOrDefault(list => System.Windows.Automation.AutomationProperties.GetName(list) == "Esfuerzo de A")?.SelectedItem as VersusOption;
        if (!view.BmRunTab.IsSelected || editor.BenchmarkSetup.Visibility != Visibility.Visible
            || editor.GuideTotal.Text != "2" || editor.QueueSearch.Text != ""
            || editor.BenchmarkTaskPicker.SelectedItem is not TaskTemplate selected || selected.Id != task.Id
            || effort?.VariantId != "high-id" || editor.TrackingPanel.Visibility != Visibility.Collapsed
            || BenchmarkStore.ReadResultScopes().Local.Length != 1)
            throw new InvalidOperationException($"Repetir debe recuperar el modelo por variante, las rondas y la tarea sin ejecutar. {effort?.VariantId} · {editor.BenchmarkSetupError.Text}");
        BenchmarkGuideChecks.CheckModelEditing(editor);
    }
    private static void CheckProjectResult(MainWindow window, BenchmarksView view)
    {
        var id = Guid.NewGuid().ToString("N");
        var folder = Path.Combine(Environment.GetEnvironmentVariable("QUOTALAB_DATA_DIR")!, "laboratory", id);
        Directory.CreateDirectory(folder);
        try
        {
            var experiment = new LabExperiment
            {
                Id = id, Created = DateTimeOffset.Now, Status = "Finalizado",
                Spec = new() { Source = "proyecto", Name = "Landing", Blind = true, Prompt = "Probar vista" },
                Results = [new() { Slot = "Original" }, new() { Slot = "A", Report = "Informe A", DurationMs = 7000 },
                    new() { Slot = "B", Report = "Informe B", DurationMs = 5000 }]
            };
            File.WriteAllBytes(Path.Combine(folder, "experiment.json"), JsonSerializer.SerializeToUtf8Bytes(experiment, LabWorker.Json));
            var controller = typeof(MainWindow).GetField("labEditor", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            typeof(LabEditorController).GetMethod("InvalidateJournal", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(controller, null);
            ShellChecks.Navigate(window, "OverviewNav");
            view.Journal.SelectProject(id);
            view.BmDetailTab.IsSelected = true;
            ShellChecks.Navigate(window, "BenchmarksNav");
            var journal = view.Journal;
            if (journal.SelectedEntry?.LabId != id)
                throw new Exception("El historial único debe incluir proyectos pendientes de evaluación.");
            if (!view.BmDetailTab.IsSelected || journal.FindName("ProjectResult") is not LabResultsView { Visibility: Visibility.Visible } result ||
                !result.Title.Text.Contains("Landing") || journal.FindName("ReviewButton") != null)
                throw new Exception("La selección debe abrir los resultados del proyecto en la misma pantalla.");
            journal.SelectEntry(view.Library.History.Entries.First(x => x.LabId == null).Id);
            ShellChecks.Navigate(window, "BenchmarksNav");
            if (result.Visibility == Visibility.Visible || journal.Attempts.Items.Count == 0)
                throw new Exception("Al elegir un lote deben volver sus corridas.");
        }
        finally { Directory.Delete(folder, true); }
    }
}

using System.IO;
using System.Reflection;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;
using QuotaLab.Presentation.Views.Activity;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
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
                "gpt-demo", "Alto", 30000, 1, BenchmarkReading.Unavailable, reading, Scope: "Suite");
            var local = new BenchmarkRun("ejemplo", true, attempt, BatchId: "lote", Origin: BenchmarkRun.Suite);
            CheckMixedBatch(local);
            var second = local with { RunId = "second", Attempt = attempt with { Week = reading with { Status = "shared", Drop = null }, SkillsHash = "1234567890", SkillsLabel = "ejemplo" } };
            var captured = local with { Task = "manual", BatchId = null, Origin = BenchmarkRun.Capture, Attempt = attempt with { Scope = "Chat", Sent = end.AddHours(-5) } };
            var imported = local with { Task = "externa", Origin = BenchmarkRun.Imported };
            File.WriteAllText(file, JsonSerializer.Serialize(new[] { local, second, captured, imported }));
            ShellChecks.Navigate(window, "BenchmarksNav");
            var view = window.BenchmarksPanel.Open();
            if (!view.BmRunTab.IsSelected || view.RunTab.BenchmarkQueuePanel.Catalog.Length == 0)
                throw new InvalidOperationException("Al entrar a Benchmarks deben verse Modelos y las pruebas disponibles.");
            CheckQuality(local);
            CheckComparison();
            CheckEditorDismissal();
            CheckLibrary(window, view);
            view.ResultsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ShellChecks.Navigate(window, "BenchmarksNav");
            Program.Layout(window.WindowChromeBorder, 1160, 790);
            var entries = view.Library.HistoryList.Children.OfType<Button>().ToArray();
            if (entries.Length != 3 || entries.Any(b => b.Tag is not BenchmarkRun or BenchmarkRun { Origin: BenchmarkRun.Imported }))
                throw new InvalidOperationException("Hay que conservar cada corrida local en el historial.");
            Click(entries.First(b => b.Tag is BenchmarkRun { Task: "ejemplo" }));
            Program.Layout(window.WindowChromeBorder, 1160, 790);
            if (window.ActivityDialogs.CurrentContent is not { } evidence)
                throw new InvalidOperationException("Al elegir una corrida debe abrirse su ficha.");
            Click(Program.Descendants<Button>(evidence).Single(b => Equals(b.Content, "Ver evidencia")));
            ShellChecks.Navigate(window, "BenchmarksNav");
            var journal = view.Journal;
            var runs = journal.Attempts;
            Program.Layout(window.WindowChromeBorder, 1160, 790);
            if (Program.Descendants<LabResultsView>(journal).Any())
                throw new InvalidOperationException("Consultar una corrida de Biblioteca no debe construir la revisión de proyectos.");
            if (!view.BmDetailTab.IsSelected || runs.Items.Count != 2)
                throw new InvalidOperationException("Se perdió la captura, se mezcló una importación o se agrupó el A/B.");
            if (!runs.Items.Cast<JournalAttempt>().Any(row => row.Weekly == "0 %")
                || !runs.Items.Cast<JournalAttempt>().Any(row => row.Weekly.StartsWith("Compartid")))
                throw new InvalidOperationException("Hay que distinguir una baja real de cero de una lectura compartida.");
            Program.Layout(journal, 1180, 660);
            if (journal.Review.Visibility == Visibility.Visible)
                Click(Program.Descendants<Button>(journal.Review).Single(b => Equals(b.Content, "←  Comparación")));
            if (journal.Comparison.Children.Count == 0 || runs.Items.Cast<JournalAttempt>().Any(r => r.Windows.HasFiveHours || !r.Windows.HasWeekly))
                throw new InvalidOperationException("Se ofreció la ventana de 5 h en un historial solo semanal.");
            foreach (var width in new[] { 600, 1180 })
            {
                Program.Layout(journal, width, 660);
                if (Program.Descendants<ModelMetadata>(journal.Comparison).Count(m => m.Model == "gpt-demo" && m.Effort == "Alto") != 2 ||
                    !Program.Descendants<System.Windows.Shapes.Path>(journal.Comparison).Any(p =>
                        p.Data == journal.FindResource("IconTimerGeo") && p.Stroke == journal.FindResource("AccentSecondary")))
                    throw new InvalidOperationException("La comparación debe identificar los dos modelos, su esfuerzo y la duración.");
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
            Click(view.ResultsButton);
            view.Library.Ranking.Open("manual");
            var current = view.Library.HistoryList.Children.OfType<Button>().Single();
            Click(current);
            Program.Layout(window.WindowChromeBorder, 1120, 770);
            Click(Program.Descendants<Button>(window.ActivityDialogs.CurrentContent!).Single(b => Equals(b.Content, "Ver evidencia")));
            ShellChecks.Navigate(window, "BenchmarksNav");
            if (current.Tag is not BenchmarkRun { Origin: BenchmarkRun.Capture } || journal.RepeatButton.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("El filtro del historial no respeta las capturas.");
            if (journal.Review.Visibility != Visibility.Visible || journal.ReviewRail.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Una sola corrida debe abrir directamente su evidencia.");
            journal.RequestRun(new(second));
            journal.Populate(ExperimentJournal.History([local, second, captured], []), null);
            if (runs.SelectedItem is not JournalAttempt { Run.RunId: "second" } || !Equals(view.Library.ScopePicker.SelectedValue, "manual") ||
                journal.Review.Visibility != Visibility.Visible || journal.Comparison.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("No se abrió la corrida solicitada después de filtrar el historial.");
            journal.RequestRun(new(second));
            journal.Populate(ExperimentJournal.History([local, captured], []), null);
            if (journal.SelectedEntry != null || journal.ErrorNotice.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Una corrida ausente abrió otro resultado.");
            journal.Populate(ExperimentJournal.History([local, second, captured], []), null);
            journal.RequestRun(new(captured));
            journal.Populate(ExperimentJournal.History([local, second, captured], []), null);
            if (runs.Items.Count != 1) throw new InvalidOperationException("La captura heredó las corridas del lote.");
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(view.ResultsButton);
            if (!view.BmLibraryTab.IsSelected || !Equals(view.Library.ScopePicker.SelectedValue, "manual"))
                throw new InvalidOperationException("La ficha perdió el filtro del historial.");
            Click(view.Library.FilesButton);
            if (!view.BmResultsTab.IsSelected || !view.ResultsTab.BenchmarkRunsTab.IsSelected)
                throw new InvalidOperationException("No se puede acceder a los archivos.");
            Click(view.ResultsButton);
            view.Library.Ranking.Open();
            if (!Equals(view.Library.ScopePicker.SelectedValue, "") || !view.BmLibraryTab.IsSelected)
                throw new InvalidOperationException("El acceso principal no abrió el ranking.");
            if (view.Library.Community.Child is not null)
                throw new InvalidOperationException("La Biblioteca y el ranking personal no necesitan crear la vista de Comunidad.");
            Click(view.Library.CommunityButton);
            if (view.Library.Community is not { Visibility: Visibility.Visible, Child: CommunityView shared } ||
                view.Library.ContentScroll.Visibility == Visibility.Visible)
                throw new InvalidOperationException("Falta Comunidad como fuente del ranking.");
            Click(view.Library.PersonalButton);
            Click(view.Library.CommunityButton);
            if (view.Library.Community.Child != shared)
                throw new InvalidOperationException("El cambio de fuente reconstruyó Comunidad y descartó su estado.");
            Click(view.Library.PersonalButton);
            Click(view.LibraryButton);
            if (!view.BmRunTab.IsSelected) throw new InvalidOperationException("No se puede volver a preparar una prueba.");
            view.BmDetailTab.IsSelected = true;
            if (!view.BmDetailTab.IsSelected) throw new InvalidOperationException("No se puede volver a la Bitácora.");
            typeof(MainWindow).GetMethod("PrepareHistoricConfiguration", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [local, new[] { "tarea-retirada" }]);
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
        if (new JournalAttempt(run with { Trial = new(26, 2, 2, false) }, 0, default).Letter != "27" ||
            new JournalAttempt(run with { Trial = null }, 26, default).Letter != "27")
            throw new InvalidOperationException("El historial debe identificar la configuración aunque cambie el orden de las rondas.");
        if (item.Score != "61,25 / 100" || item.Rate != "12/12 válidos")
            throw new InvalidOperationException("Doce salidas válidas no implican calidad perfecta.");
        var library = new BenchmarkLibraryView();
        library.Ranking.SetTasks([new TaskTemplate(task, "Ferrocarril", "", "")]);
        library.Ranking.History.Update([run], [run], [], new Dictionary<string, BenchmarkApiCost>(), 0);
        BenchmarkRun? opened = null;
        library.Ranking.History.RunSelected += clicked => opened = clicked;
        Program.Layout(library, 1180, 720);
        if (!Program.Descendants<TextBlock>(library.Results).Any(t => t.Text == "61,25 / 100"))
            throw new InvalidOperationException("La Biblioteca debe mostrar la calidad de la corrida.");
        var entry = library.HistoryList.Children.OfType<Button>().Single(b => ReferenceEquals(b.Tag, run));
        entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (opened != run) throw new InvalidOperationException("Una corrida única no necesita otro nivel de historial.");
    }

    private static void CheckComparison()
    {
        var library = new BenchmarkLibraryView();
        library.Ranking.SetTasks([new TaskTemplate("otra", "Otra", "", "", Category: "Datos"),
            new TaskTemplate("sql", "Consultas", "", "20 pruebas ocultas", Category: "Datos")]);
        static BenchmarkRun Run(string model, int round, int hits, double shortUse, double weekly, int duration)
        {
            var start = DateTimeOffset.UnixEpoch.AddMinutes(10 * round + (model == "Sol" ? 0 : 5));
            var end = start.AddSeconds(duration);
            var five = new BenchmarkReading("observed", shortUse, start, end, null);
            var attempt = new BenchmarkCandidate(start, end, "Codex", "Plus", "codex", model, "high", duration * 1000,
                1, five, five with { Drop = weekly }, "Suite");
            return new("sql", hits == 20, attempt, new("Pruebas", hits, 20, "v1", null),
                RunId: $"{model}-{round}", BatchId: "reciente", Origin: BenchmarkRun.Suite,
                Trial: new(model == "Sol" ? 0 : 1, round, 3, false, SuiteSize: 6));
        }
        var previous = Run("Anterior", 0, 20, 0, 0, 1) with { BatchId = "anterior", Trial = null };
        var runs = new[] { Run("Sol", 1, 12, 3.4, .82, 198), Run("Sol", 2, 18, 7, .9, 80),
            Run("Sol", 3, 19, 0, .6, 210), previous, Run("Astra", 1, 18, 2, .71, 166),
            Run("Astra", 2, 18, 4.6, 1, 180), Run("Astra", 3, 17, 5, .5, 160) };
        void Read(BenchmarkRun[] all, BenchmarkRun[] current)
        {
            library.Ranking.History.Update(all, current, [], new Dictionary<string, BenchmarkApiCost>(), 1);
            library.Ranking.Open("sql");
            Program.Layout(library, 1150, 760);
        }
        Read(runs, runs);
        var board = library.Ranking.History.Rank("sql");
        var sol = board.Ranked.Single(r => r.Runs[0].Attempt.Model == "Sol");
        if (board.Ranked.Length != 3 || sol.Runs.Single().RunId != "Sol-3" || sol.ScorePct != 95 ||
            sol.Amounts.FiveHours != 0 || sol.Amounts.Weekly != .6 || sol.Amounts.DurationMs != 210000)
            throw new InvalidOperationException("Se mezclaron mediciones de rondas anteriores en el ranking por prueba.");
        foreach (var width in new[] { 575, 835, 1100 })
        {
            Program.Layout(library, width, 660);
            var row = library.RankingRows.Children.OfType<Button>().Single(b => Equals(b.Tag, sol.Id));
            Program.ClickAndLayout(library, row);
            var items = library.HistoryList.Children.OfType<Button>().Select(b => (BenchmarkRun)b.Tag).ToArray();
            if (items.Length != 3 || items[0].RunId != "Sol-3" || items.Any(a => a.Attempt.Model != "Sol"))
                throw new InvalidOperationException("El ranking debe identificar la corrida vigente y conservar las rondas anteriores.");
            Program.ClickAndLayout(library, library.ClearFilterButton);
            if (!library.Ranking.History.For("sql", null).Any(i => i.Run == previous))
                throw new InvalidOperationException("Se perdió una configuración de otra tanda.");
        }
        var shared = runs.ToArray();
        var attempt = shared[2].Attempt;
        shared[2] = shared[2] with { Attempt = attempt with { Short = attempt.Short with { Status = "shared" } } };
        Read(shared, shared);
        var amounts = library.Ranking.History.Rank("sql").Ranked.Single(r => r.Id == sol.Id).Amounts;
        if (amounts.FiveHours != null || amounts.Weekly != .6 || amounts.DurationMs != 210000)
            throw new InvalidOperationException("La cuota compartida debe afectar solo a esa ventana.");
        Read(runs, runs.Where(r => r.Attempt.Model != "Sol").ToArray());
        if (library.Ranking.History.Rank("sql").Ranked.Any(r => r.Id == sol.Id) ||
            library.Ranking.StatusFor(runs[2]) != "Otra cuenta o plan")
            throw new InvalidOperationException("El ranking debe estar limitado a la cuenta actual.");
        Read(runs[..^1], runs[..^1]);
        if (library.Ranking.History.Rank("sql").Ranked is not [{ Runs: [{ Attempt.Model: "Anterior" }] }] ||
            library.Ranking.StatusFor(runs[0]) != "Tanda incompleta")
            throw new InvalidOperationException("Una tanda incompleta alteró el ranking.");
    }

    private static void CheckEditorDismissal()
    {
        using var surface = new System.Windows.Interop.HwndSource(new("Preparación", 1000, 660) { WindowStyle = 0 });
        var view = new BenchmarksView();
        var layer = new ActivityDialogLayer { Children = { view } };
        surface.RootVisual = layer;
        void Layout() => view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        void Escape(UIElement source) => source.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, surface, 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Layout();
        view.BmLabTab.IsSelected = true;
        var lab = view.LabTab;
        _ = new LabEditorController(lab, new LabService(null!));
        lab.Prompt.Text = "Borrador sin guardar";
        Layout();
        if (lab.FindName("SettingsToggle") != null || lab.FindName("Delivery") != null ||
            !lab.ProjectSchedule.IsAncestorOf(lab.ExecutionPicker.TimePreset) || !lab.ExecutionPicker.TimePreset.IsVisible || !lab.RulesPanel.IsVisible)
            throw new Exception("La consigna, reglas y tiempo deben estar a la vista.");
        lab.PreviewMessageButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout();
        if (!layer.IsOpen) throw new Exception("No se abrió el mensaje completo.");
        Escape(layer.CurrentContent!);
        Layout();
        if (layer.IsOpen || !view.BmLabTab.IsSelected || lab.Prompt.Text != "Borrador sin guardar")
            throw new Exception("Escape en una vista previa cambió el borrador.");
        lab.ExecutionPicker.TimeoutBox.Text = "95";
        Escape(lab.ExecutionPicker.TimeoutBox);
        if (layer.IsOpen || view.TryDismissEditor() || !view.BmLabTab.IsSelected || lab.Prompt.Text != "Borrador sin guardar")
            throw new Exception("Escape debe mantener la preparación y conservar el borrador.");
        if (!lab.CriteriaButton.IsVisible || !lab.Blind.IsVisible || lab.ExecutionPicker.TimeoutBox.Text != "95")
            throw new Exception("Los criterios y la votación deben estar a la vista sin perder el tiempo elegido.");
        lab.Blind.IsChecked = true;
        lab.EditorScroll.ScrollToEnd();
        Layout();
        lab.ExecutionPicker.TimeoutBox.Text = "1";
        lab.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout();
        var top = lab.ExecutionPicker.TimeoutBox.TranslatePoint(new(), lab.EditorScroll).Y;
        if (!lab.ExecutionPicker.TimeoutBox.IsKeyboardFocused || !lab.Message.Text.Contains("7200") || top < 0 ||
            top + lab.ExecutionPicker.TimeoutBox.ActualHeight > lab.EditorScroll.ActualHeight || layer.IsOpen)
            throw new Exception("La validación debe enfocar el tiempo de ejecución y mantenerlo en pantalla.");
        view.BmRunTab.IsSelected = true;
        Layout();
        view.RunTab.ExecutionPicker.RoundsInput.Text = "3";
        view.BmLabTab.IsSelected = true;
        Layout();
        if (lab.Blind.IsChecked != true || lab.ExecutionPicker.TimeoutBox.Text != "1" || lab.Prompt.Text != "Borrador sin guardar")
            throw new Exception("Cambiar de origen perdió los campos del proyecto.");
        view.BmRunTab.IsSelected = true;
        Layout();
        Escape(view.RunTab.ExecutionPicker.RoundsInput);
        if (!view.BmRunTab.IsSelected || view.RunTab.ExecutionPicker.RoundsInput.Text != "3")
            throw new Exception("Escape debe conservar las rondas del borrador y la preparación.");
        view.SetRunning(true, false);
        Layout();
        Escape(view.RunTab.ExecutionPicker.RoundsInput);
        if (!view.BmRunTab.IsSelected || view.TryDismissEditor())
            throw new Exception("Escape no debe cerrar el seguimiento activo.");
        surface.RootVisual = null;
    }

    private static void CheckLibrary(MainWindow window, BenchmarksView view)
    {
        var editor = view.RunTab;
        var library = editor.BenchmarkQueuePanel;
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Layout() => Program.Layout(window.WindowChromeBorder, 1200, 760);
        library.Search.Text = "hard51";
        Layout();
        if (Program.Descendants<Button>(library.Groups).Count(b => b.Tag is TaskTemplate { IsHard51: true }) != 51)
            throw new InvalidOperationException("La biblioteca debe incluir los 51 casos de HARD-51.");
        library.Search.Text = "NodeBB";
        Layout();
        var first = Program.Descendants<Button>(library.Groups).Single(b => b.Tag is TaskTemplate { NativeTask: "hard51-01" });
        Click(first);
        Layout();
        if (window.ActivityDialogs.CurrentContent is not { } criteria ||
            !Program.Descendants<TextBlock>(criteria).Any(t => t.Text.Contains("828 MiB")))
            throw new InvalidOperationException("Falta el requisito de descarga del caso.");
        window.ActivityDialogs.Close();
        library.ClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        library.Search.Text = "depuracion";
        Layout();
        var sql = Program.Descendants<Button>(library.Groups).Single(b => b.Tag is TaskTemplate { NativeTask: "sql-engine-forensics" });
        if (!Program.Descendants<TextBlock>(library.Groups).Any(t => t.Text == "Bases de datos"))
            throw new InvalidOperationException("La biblioteca debe agrupar por categoría y buscar sin tilde.");
        var check = Program.Descendants<CheckBox>(library.Groups).Single(b => b.DataContext == sql.DataContext);
        check.IsChecked = true;
        if (library.SelectedTasks() is not [{ NativeTask: "sql-engine-forensics" }])
            throw new InvalidOperationException("Marcar SQL no agregó exactamente una prueba.");
        Click(view.ResultsButton);
        Click(view.LibraryButton);
        if (!view.BmRunTab.IsSelected || library.Search.Text != "depuracion" || library.SelectedTasks().Length != 1)
            throw new InvalidOperationException("Volver a Biblioteca debe conservar la búsqueda y las pruebas elegidas.");
        if (library.CustomButton.Visibility != Visibility.Visible)
            throw new InvalidOperationException("La tarea personalizada debe tener acceso directo.");
        Click(library.CustomButton);
        if (!library.CustomSelected || editor.BenchmarkCustomPanel.Visibility != Visibility.Visible)
            throw new InvalidOperationException("No se pudo escribir una prueba propia.");
        Click(editor.BackToTasks);
        Click(library.CoreButton);
        if (!library.SelectedTasks().Select(t => t.Id).ToHashSet().SetEquals(GeneralRanking.CoreTasks))
            throw new InvalidOperationException("La selección general debe coincidir con las pruebas que respaldan el ranking.");
        Click(view.ProjectButton);
        if (!view.BmLabTab.IsSelected) throw new InvalidOperationException("Mi proyecto no abrió el editor.");
        Layout();
        view.LabTab.Prompt.Text = "Consigna en edición";
        Click(view.ResultsButton);
        if (!view.BmLibraryTab.IsSelected) throw new InvalidOperationException("Falta Resultados desde el proyecto.");
        Click(view.ProjectButton);
        if (!view.BmLabTab.IsSelected || view.LabTab.Prompt.Text != "Consigna en edición")
            throw new InvalidOperationException("Se perdió la consigna del proyecto al volver desde Resultados.");
        Click(view.LibraryButton);
        if (!view.BmRunTab.IsSelected || !library.SelectedTasks().Select(t => t.Id).ToHashSet().SetEquals(GeneralRanking.CoreTasks))
            throw new InvalidOperationException("Al cambiar de origen se perdieron las pruebas marcadas.");
    }

    private static void CheckDraft(MainWindow window, BenchmarksView view, BenchmarkRun sample, string file)
    {
        // Supply an offline catalog before enabling the provider. No process or account is used.
        FieldInfo Field(string name) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        Field("requestedVersusCatalogs").SetValue(window, true);
        var providers = (Dictionary<ProviderKind, ProviderState>)Field("providers").GetValue(window)!;
        providers[ProviderKind.Codex].Detected = true;
        providers[ProviderKind.Codex].SetCliPath("offline");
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
        var list = new StackPanel();
        var pager = new PaginatorState(4);
        var summary = new WindowBenchmarkSummary(Enumerable.Repeat(new WindowBenchmarkEntry(run, 1, "observed", false), 5).ToArray(), 5, 0);
        void Draw()
        {
            list.Children.Clear();
            HierarchyRenderer.RenderWindowBenchmarks(list, summary, pager, Draw, window.OpenBenchmarkResult);
            Program.Layout(list, 480, 540);
        }
        Draw();
        Button[] Actions() => Program.Descendants<Button>(list).Where(b => b.Content is DockPanel).ToArray();
        if (Actions().Length != 4 || Actions().Any(b => !b.Focusable))
            throw new InvalidOperationException("Cada corrida debe poder abrirse desde el teclado.");
        Program.Descendants<Button>(list).Single(b => AutomationProperties.GetName(b) == "Siguiente página de corridas")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Actions().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!view.BmDetailTab.IsSelected || view.Journal.SelectedEntry is not { } opened || !new JournalRequest(run).Matches(opened))
            throw new InvalidOperationException("El acceso de Chats no abrió la corrida elegida.");
        var editor = view.RunTab;
        editor.BenchmarkQueuePanel.Search.Text = "no coincide";
        view.Journal.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.Layout(editor, 1040, 740);
        var effort = Program.Descendants<CheckBox>(editor.Configurations)
            .SingleOrDefault(level => level.Tag is VersusOption && level.IsChecked == true)?.Tag as VersusOption;
        if (!view.BmRunTab.IsSelected || editor.BenchmarkSetup.Visibility != Visibility.Visible
            || editor.BenchmarkRunButton.Content as string != "Iniciar 2 ejecuciones" || editor.ExecutionPicker.RoundsInput.Text != "2" || editor.BenchmarkQueuePanel.Search.Text != ""
            || !window.SelectedExecutionTasks().Select(t => t.Id).SequenceEqual([task.Id])
            || effort?.VariantId != "high-id" || editor.TrackingPanel.Visibility != Visibility.Collapsed
            || BenchmarkStore.ReadResultScopes().Local.Length != 1)
            throw new InvalidOperationException($"Repetir debe recuperar el modelo por variante, las rondas y la tarea sin ejecutar. {effort?.VariantId} · {editor.BenchmarkSetupError.Text}");
        BenchmarkGuideChecks.CheckModelEditing(editor);
        var oldCatalog = catalogs[ProviderKind.Codex];
        catalogs[ProviderKind.Codex] = [new("nuevo", "Otro modelo", "codex", [new("high", "other-id")])];
        typeof(MainWindow).GetMethod("RenderVersus", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
        if (editor.BenchmarkRunButton.IsEnabled)
            throw new InvalidOperationException("Actualizar el catálogo no debe sustituir modelos que ya no están disponibles.");
        catalogs[ProviderKind.Codex] = oldCatalog;
        typeof(MainWindow).GetMethod("PrepareHistoricConfiguration", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(window, [run with { Protocol = run.Protocol! with { Variant = "faltante" } }, new[] { task.Id }]);
        if (editor.BenchmarkRunButton.IsEnabled || editor.BenchmarkSetupError.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Si no se puede recuperar la variante, Repetir no debe usar una anterior.");

        var models = Enumerable.Range(1, 28).Select(i =>
            new BenchmarkModelOption($"modelo-{i}", $"Modelo {i}", "codex", [new("high", $"modelo-{i}")])).ToArray();
        catalogs[ProviderKind.Codex] = models;
        var runs = models[..27].Select((m, i) => run with
        {
            RunId = m.Id, Trial = new(i, 1, 25, false, Parallelism: 4), Protocol = run.Protocol! with { Variant = m.Id },
            Attempt = run.Attempt with { Model = m.Label }
        }).ToArray();
        File.WriteAllText(file, JsonSerializer.Serialize(runs));
        window.OpenBenchmarkResult(runs[0]);
        ShellChecks.Navigate(window, "BenchmarksNav");
        view.Journal.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.Layout(editor, 1040, 740);
        if (editor.ExecutionPicker.Parallelism != 4 || editor.ExecutionPicker.Note.Visibility != Visibility.Visible ||
            !editor.ExecutionPicker.Notice.Text.Contains("Cuota compartida"))
            throw new InvalidOperationException("Repetir debe recuperar el paralelo y avisar si las ejecuciones comparten cuota.");
        if (editor.ExecutionPicker.RoundsInput.Text != "25" || !editor.BenchmarkRunButton.IsEnabled ||
            !Equals(editor.BenchmarkRunButton.Content, "Iniciar 675 ejecuciones") ||
            editor.Configurations.Cards.Count != 27 || !editor.AddVersusContenderBtn.IsEnabled ||
            !Program.Descendants<Button>(editor.VersusPickersGrid).Any(b => AutomationProperties.GetName(b) == "Otra variante de 27" && b.IsEnabled))
            throw new InvalidOperationException("Repetir debe restaurar las 27 configuraciones y sus 25 rondas y permitir agregar variantes.");
        Program.ClickAndLayout(editor, editor.AddVersusContenderBtn);
        if (editor.AddVersusContenderBtn.IsEnabled || !Equals(editor.BenchmarkRunButton.Content, "Iniciar 700 ejecuciones"))
            throw new InvalidOperationException("Agregar configuración debe seguir disponible hasta agotar el catálogo.");

        var project = (LabEditorController)Field("labEditor").GetValue(window)!;
        var options = VersusEngine.CollectOptions(new Dictionary<ProviderKind, JsonElement>(), [], catalogs);
        project.LoadCatalog = (_, _) => Task.FromResult((options, Array.Empty<SkillOption>(), ""));
        editor.ExecutionPicker.TimePreset.SelectedValue = "900";
        view.ResultsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.ProjectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.LabTab.Models.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.Layout(view.LabTab, 1040, 740);
        if (view.LabTab.ExecutionPicker.RoundsInput.Text != "25" || view.LabTab.ExecutionPicker.Parallelism != 4 ||
            view.LabTab.ExecutionPicker.TimeoutBox.Text != "900")
            throw new InvalidOperationException("Al cambiar de prueba se deben conservar rondas, paralelo y tiempo.");
        view.LabTab.ExecutionPicker.TimeoutBox.Text = "3600";
        view.LabTab.ExecutionPicker.Parallelism = 2;
        if (!view.BmLabTab.IsSelected || !project.CurrentChoices().Select(c => c.Option.VariantId).SequenceEqual(models.Select(m => m.Id)))
            throw new InvalidOperationException("Al pasar a Mi proyecto deben aparecer todos los modelos de Biblioteca.");
        Program.Descendants<LabCandidateRow>(view.LabTab.Models).First().RemoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.ResultsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.LibraryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ShellChecks.Navigate(window, "BenchmarksNav");
        if (!view.BmRunTab.IsSelected || editor.ExecutionPicker.Parallelism != 2 || !Equals(editor.ExecutionPicker.TimePreset.SelectedValue, "3600") ||
            !editor.Configurations.Cards.Select(c => c.Label).SequenceEqual(models.Skip(1).Select(m => m.Label)) ||
            !Equals(editor.BenchmarkRunButton.Content, "Iniciar 675 ejecuciones"))
            throw new InvalidOperationException("Al volver a Biblioteca deben respetarse los cambios de Mi proyecto y las rondas.");
        Program.ClickAndLayout(view, editor.IncludeProjectButton);
        if (!view.IncludesProject || !Equals(editor.BenchmarkRunButton.Content, "Iniciar 1350 ejecuciones") ||
            project.ExecutionCount != 675 || editor.BenchmarkRunButton.IsEnabled)
            throw new InvalidOperationException("La tanda debe contar las copias y bloquear el inicio si falta la carpeta.");
        editor.ExecutionPicker.RoundsInput.Text = "2";
        if (project.ExecutionCount != 54 || !Equals(editor.BenchmarkRunButton.Content, "Iniciar 108 ejecuciones"))
            throw new InvalidOperationException("Las rondas deben afectar a las dos partes de la tanda.");
        Program.ClickAndLayout(view, editor.RemoveProjectButton);
        if (view.IncludesProject || !editor.BenchmarkRunButton.IsEnabled || !Equals(editor.BenchmarkRunButton.Content, "Iniciar 54 ejecuciones"))
            throw new InvalidOperationException("Quitar el proyecto no debe bloquear las pruebas de biblioteca.");
    }
    private static void CheckMixedBatch(BenchmarkRun sample)
    {
        var project = new LabSpec { Prompt = "Usar el mismo filtro", Rounds = 3, Parallelism = 2 };
        var batch = new PendingProject(project, 2);
        batch.Record(sample);
        if (batch.AfterLibrary(false, CancellationToken.None) != null)
            throw new Exception("Mi proyecto comenzó antes de terminar la biblioteca.");
        batch.Record(sample with { Passed = false });
        if (batch.AfterLibrary(true, CancellationToken.None) != null ||
            batch.AfterLibrary(false, new CancellationToken(true)) != null ||
            batch.AfterLibrary(false, CancellationToken.None) != project)
            throw new Exception("Solo una tanda terminada, incluso con tests fallidos, permite iniciar el proyecto.");
        var failed = new PendingProject(project, 1);
        failed.Record(sample with { Passed = null, RunStatus = "Error de ejecución" });
        if (failed.AfterLibrary(false, CancellationToken.None) != null)
            throw new Exception("Un fallo del agente no debe iniciar otra fase.");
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
            if (!view.BmDetailTab.IsSelected || journal.ProjectResultHost.Visibility != Visibility.Visible ||
                journal.ProjectResultHost.Child is not LabResultsView result ||
                !result.Title.Text.Contains("Landing") || journal.FindName("ReviewButton") != null)
                throw new Exception("La selección debe abrir los resultados del proyecto en la misma pantalla.");
            result.Notes.Text = "Revisar en móvil";
            journal.SelectEntry(ExperimentJournal.History(BenchmarkStore.ReadResultScopes().Local, []).First().Id);
            ShellChecks.Navigate(window, "BenchmarksNav");
            if (journal.ProjectResultHost.Visibility == Visibility.Visible || journal.Attempts.Items.Count == 0)
                throw new Exception("Al elegir un lote deben volver sus corridas.");
            journal.SelectProject(id);
            ShellChecks.Navigate(window, "BenchmarksNav");
            if (journal.ProjectResultHost.Visibility != Visibility.Visible || journal.ProjectResultHost.Child != result ||
                result.Notes.Text != "Revisar en móvil")
                throw new Exception("Volver al mismo proyecto debe conservar la revisión en curso.");
        }
        finally { Directory.Delete(folder, true); }
    }
}

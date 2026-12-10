using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class LabGuideChecks
{
    internal static void Run()
    {
        var lab = new LabView();
        var service = new LabService(null!);
        var results = new LabResultsView();
        var statistics = new LabHistoryView();
        var editor = new LabEditorController(lab, service, results) { Statistics = statistics };
        var skillA = new SkillOption("Diseñar", "a/SKILL.md", "hash-a", "Local", "Diseño");
        var skillB = new SkillOption("Revisar", "b/SKILL.md", "hash-b", "Local", "Código");
        editor.LoadCatalog = (_, _) => Task.FromResult<(VersusOption[], SkillOption[])>(([
            new("a", ProviderKind.Codex, "gpt", "GPT", "Ejemplo", "low", "Bajo", "modelo"),
            new("b", ProviderKind.Codex, "gpt", "GPT", "Ejemplo", "medium", "Medio", "modelo")], [skillA, skillB]));
        T Find<T>(string name) where T : FrameworkElement => lab.FindName(name) as T
            ?? throw new Exception($"Falta {name} en el asistente de proyectos.");
        void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (lab.StartButton.Content as string != "Iniciar prueba" || lab.StartButton.Visibility != Visibility.Visible ||
            lab.ExitButton.Content as string != "Volver a la biblioteca" || lab.StartButton.IsEnabled)
            throw new Exception("El formulario debe ofrecer iniciar la prueba y volver a la biblioteca desde la primera vista.");
        foreach (var element in new FrameworkElement[] { lab.SourceBox, lab.CopiesDirBox, lab.Prompt, lab.CandidatesPanel, lab.StartButton })
            for (FrameworkElement? parent = element; parent != null; parent = parent.Parent as FrameworkElement)
                if (parent.Visibility != Visibility.Visible || parent is Expander { IsExpanded: false })
                    throw new Exception($"El formulario de proyecto oculta {element.Name} en otro paso.");
        if (lab.UseDocker.IsChecked == true || lab.DockerPanel.Visibility == Visibility.Visible)
            throw new Exception("El modo predeterminado debe trabajar con copias locales aisladas sin exigir Docker.");
        if (Find<Expander>("AutomatedChecks").IsExpanded || !lab.EvaluationHint.Text.Contains("tu entorno"))
            throw new Exception("La guía debe priorizar que el usuario pruebe las copias en su entorno.");
        if (lab.Blind.IsChecked != true || lab.UseCriteria.IsChecked == true || lab.ProjectTests.IsChecked == true ||
            lab.Timed.IsChecked == true || lab.Hidden.IsChecked == true || lab.Interactive.IsChecked == true || lab.Npm.IsChecked == true)
            throw new Exception("La comparación manual debe empezar a ciegas y sin activar notas, pruebas, descargas ni vistas previas.");
        foreach (var profile in new[] { 1, 2, 3, 0 })
        {
            lab.Recipe.SelectedIndex = profile;
            if (lab.ProjectTests.IsChecked == true || lab.Interactive.IsChecked == true || lab.Npm.IsChecked == true)
                throw new Exception("El perfil de entorno activó verificaciones o descargas sin pedirlas.");
        }
        Click("ReloadButton");
        Click("SaveButton");
        if (lab.Message.Visibility != Visibility.Visible || !lab.Message.Text.Contains("carpeta"))
            throw new Exception("El formulario omitió la carpeta requerida.");
        lab.SourceBox.Text = "proyecto";
        Click("SaveButton");
        if (!lab.Message.Text.Contains("modelos")) throw new Exception("El formulario omitió la consigna requerida.");
        lab.Prompt.Text = new string('a', 50) + " " + new string('z', 40);
        if (lab.ExperimentName.Text != new string('a', 50) + "…") throw new Exception("El título automático recortó una palabra por la mitad.");
        lab.Prompt.Text = "Reordenar los filtros";
        lab.BasePicker.SelectedIndex = 1;
        if (lab.ExperimentName.Text != "Reordenar los filtros") throw new Exception("La consigna debe sugerir el nombre sin exigir otro campo.");
        lab.ExperimentName.Text = "Ejemplo";
        lab.Prompt.Text = "Ajustá el orden";
        lab.Prompt.Text = "Reordenar los filtros";
        if (lab.ExperimentName.Text != "Ejemplo") throw new Exception("Una edición de la consigna pisó el nombre elegido.");
        // Verify native mode saves cleanly without requiring Docker and preserves custom CopiesDir
        var nativeCopiesDir = Path.Combine(Path.GetTempPath(), "quotalab-test-copies-" + Guid.NewGuid().ToString("N")[..8]);
        lab.CopiesDirBox.Text = nativeCopiesDir;
        Click("SaveButton");
        var nativeSaved = service.Templates().Single();
        if (nativeSaved.Mode != "native" || nativeSaved.Image.Length != 0 || nativeSaved.CopiesDir != nativeCopiesDir)
            throw new Exception("El borrador nativo debe usar mode='native', sin imagen Docker y conservar la carpeta de copias elegida.");
        File.Delete(Path.Combine(AppConfig.Current.DataDir, "laboratory", "templates.json"));

        // Enable optional Docker mode and verify Docker-specific validations
        lab.UseDocker.IsChecked = true;
        lab.Hidden.IsChecked = true;
        lab.HiddenFolder.Text = "pruebas";
        foreach (var command in new[] { "npm test", "pytest _hidden_eval_copia" })
        {
            lab.HiddenCommand.Text = command;
            Click("SaveButton");
            if (lab.StartButton.IsEnabled || !lab.Message.Text.Contains("_hidden_eval") || !lab.Message.Text.Contains("/lab"))
                throw new Exception("El comando de pruebas ocultas debe indicar la ruta a la carpeta inyectada desde /lab.");
        }
        lab.HiddenCommand.Text = "python3 -m unittest discover -s _hidden_eval";
        if (lab.StartButton.IsEnabled || !lab.SummaryCount.Text.Contains("2 copias"))
            throw new Exception("Con Docker activo hace falta validar Docker y contar las propuestas del catálogo.");
        var delivery = Find<ListBox>("Delivery");
        var mode = Find<ListBox>("Protocol");
        var steps = Find<TextBox>("MaxStepsBox");
        if (delivery.SelectedIndex != 0 || mode.SelectedIndex != 0 || !lab.SummaryEvaluation.Text.Contains("Voto"))
            throw new Exception("La comparación controlada debe estar disponible sin pruebas obligatorias.");
        if (mode.Visibility != Visibility.Visible) throw new Exception("Falta elegir el protocolo para los modelos de Codex.");
        mode.SelectedIndex = 1;
        lab.ProjectTests.IsChecked = lab.Hidden.IsChecked = lab.Timed.IsChecked = lab.Interactive.IsChecked = true;
        lab.Tests.Text = "deliberadamente sin usar";
        lab.Performance.Text = "no ejecutar";
        lab.Npm.IsChecked = true;
        lab.Setup.Text = "no preparar";
        delivery.SelectedIndex = 1;
        if (!lab.SummaryEvaluation.Text.Contains("informe", StringComparison.OrdinalIgnoreCase) ||
            lab.SummaryEvaluation.Text.Contains("Rendimiento"))
            throw new Exception("Un informe de solo lectura heredó la evaluación del código.");
        var templates = Path.Combine(AppConfig.Current.DataDir, "laboratory", "templates.json");
        if (File.Exists(templates)) throw new Exception("La prueba requiere un directorio de datos vacío.");
        try
        {
            steps.Text = "241";
            Click("SaveButton");
            if (File.Exists(templates) || !lab.Message.Text.Contains("240"))
                throw new Exception("El asistente debe validar el presupuesto de pasos.");
            steps.Text = "128";
            Click("SaveButton");
            var saved = service.Templates().Single();
            var raw = JsonSerializer.SerializeToElement(saved, LabWorker.Json);
            if (!raw.GetProperty("reviewOnly").GetBoolean() || raw.GetProperty("mode").GetString() != "session" ||
                raw.GetProperty("maxSteps").GetInt32() != 128 || saved.Tests.Length + saved.Performance.Length + saved.HiddenTests.Length +
                saved.HiddenDir.Length + saved.Preview.Length + saved.Setup.Length + saved.Criteria.Length != 0 || saved.Npm)
                throw new Exception("La revisión debe conservar sus límites sin ejecutar comandos de implementación.");
            delivery.SelectedIndex = mode.SelectedIndex = 0;
            steps.Text = "60";
            Click("LoadButton");
            if (delivery.SelectedIndex != 1 || mode.SelectedIndex != 1 || steps.Text != "128" || lab.UseCriteria.IsChecked == true)
                throw new Exception("La plantilla no restauró el tipo de entrega y el protocolo.");
            CheckCandidateRows(lab, editor, service, saved, skillA, skillB);
        }
        finally { File.Delete(templates); }
        var cancel = false;
        lab.CancelRequested += () => cancel = true;
        Click("ExitButton");
        editor.BeginEditor();
        if (!cancel || lab.Prompt.Text != "Reordenar los filtros" || lab.BasePicker.SelectedIndex != 1)
            throw new Exception("Volver a la biblioteca perdió los datos del proyecto.");
        lab.Tests.Text = "npm run smoke";
        lab.Preview.Text = "npm run preview";
        lab.Recipe.SelectedIndex = 3;
        if (lab.Tests.Text != "npm run smoke" || lab.Preview.Text != "npm run preview")
            throw new Exception("El perfil reemplazó comandos ingresados por el usuario.");
        var example = new LabExperiment
        {
            Id = Guid.NewGuid().ToString("N"),
            Created = DateTimeOffset.Now,
            Status = "Finalizado",
            Spec = new() { Blind = true, Preview = "demo", Name = "Ejemplo", Source = "proyecto", Candidates =
                [new("Codex", "secreto", "low"), new("Codex", "oculto", "high")] },
            Results = [new() { Slot = "Original" }, new() { Slot = "A", Candidate = new("Codex", "secreto", "low") },
                       new() { Slot = "B", Candidate = new("Codex", "oculto", "high") }]
        };
        var pending = LabJournalItem.From(example);
        if (!pending.AwaitingReview || pending.Proposals != 2 || pending.ToString().Contains("secreto")
            || LabJournalItem.From(example with { Review = new("B", []) }).AwaitingReview
            || LabJournalItem.From(example with { Results = [example.Results[0]] }).AwaitingReview)
            throw new Exception("La bitácora expuso modelos o confundió el estado de revisión.");
        // Program points the application at a new temporary data directory for these checks.
        var folder = Path.Combine(AppConfig.Current.DataDir, "laboratory", example.Id);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "experiment.json"), JsonSerializer.SerializeToUtf8Bytes(example, LabWorker.Json));
        var invalidId = Guid.NewGuid().ToString("N");
        var invalid = Directory.CreateDirectory(Path.Combine(AppConfig.Current.DataDir, "laboratory", invalidId));
        File.WriteAllBytes(Path.Combine(invalid.FullName, "experiment.json"),
            JsonSerializer.SerializeToUtf8Bytes(example with { Id = invalidId, Spec = null! }, LabWorker.Json));
        if (!editor.Journal().Any(e => e.Id == example.Id && e.AwaitingReview) || editor.Journal().Any(e => e.Id == invalidId))
            throw new Exception("No se encontró el experimento pendiente de revisión.");
        editor.OpenExperiment(example.Id);
        if (results.Proposals.Items.Count != 2 || results.TechnicalDetails.IsExpanded ||
            results.MetricsPanel.Visibility == Visibility.Visible || results.Metrics.ItemsSource is not null)
            throw new Exception("La revisión a ciegas debe mostrar las propuestas con los detalles cerrados.");
        var choose = (Button)((DataTemplate)results.Resources["QuickVote"]).LoadContent();
        choose.DataContext = results.QuickChoices.Items[1];
        choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!results.ReviewSection.IsExpanded || results.Vote.SelectedValue as string != "B" || results.MetricsPanel.Visibility == Visibility.Visible)
            throw new Exception("Elegir B debe preparar el voto sin revelar los modelos ni guardar automáticamente.");
        results.ReviewSection.IsExpanded = false;
        results.TieButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (results.Vote.SelectedValue as string != "tie" || results.RepeatButton.Visibility == Visibility.Visible)
            throw new Exception("El empate no debe revelar las configuraciones antes de confirmar.");
        bool refresh = false;
        editor.JournalChanged += () => refresh = true;
        results.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!refresh || editor.Journal().Single(e => e.Id == example.Id).AwaitingReview ||
            service.History().Single(e => e.Id == example.Id).Review?.Vote != "tie")
            throw new Exception("Al guardar el voto se debe actualizar el estado de la bitácora.");
        if (results.MetricsPanel.Visibility != Visibility.Visible || results.Metrics.Items.Count != 2)
            throw new Exception("Después del voto deben mostrarse las métricas de todas las propuestas.");
        foreach (var (protocol, report) in new[] { ("session", false), ("controlled", true) })
        {
            var id = Guid.NewGuid().ToString("N");
            var copy = Directory.CreateDirectory(Path.Combine(AppConfig.Current.DataDir, "laboratory", id));
            var variant = example with { Id = id, Review = new("tie", []), Spec = example.Spec with { Mode = protocol, ReviewOnly = report } };
            File.WriteAllBytes(Path.Combine(copy.FullName, "experiment.json"), JsonSerializer.SerializeToUtf8Bytes(variant, LabWorker.Json));
        }
        editor.RefreshStatistics();
        if (statistics.ModelStats.Items.Count != 6)
            throw new Exception("El historial no debe promediar las revisiones con las ediciones ni mezclar los protocolos.");
        CheckManualReview(example);
        CheckProjectSkillDiscovery();
        Console.WriteLine("OK · Laboratorio, proyecto en una vista y revisión a ciegas");
    }

    private static void CheckProjectSkillDiscovery()
    {
        var tempProj = Path.Combine(Path.GetTempPath(), "ql-skills-proj-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var claudeSkillDir = Path.Combine(tempProj, ".claude", "skills", "landing-redesign");
            var claudeCmdDir = Path.Combine(tempProj, ".claude", "commands");
            var agentsSkillDir = Path.Combine(tempProj, ".agents", "skills", "diseño-ui");
            Directory.CreateDirectory(claudeSkillDir);
            Directory.CreateDirectory(claudeCmdDir);
            Directory.CreateDirectory(agentsSkillDir);
            File.WriteAllText(Path.Combine(claudeSkillDir, "SKILL.md"), "# Landing Redesign\nUsar tipografía clara.");
            File.WriteAllText(Path.Combine(claudeCmdDir, "auditar-ux.md"), "# Auditar UX\nRevisar contraste.");
            File.WriteAllText(Path.Combine(agentsSkillDir, "SKILL.md"), "# Diseño UI\nMantener consistencia.");

            var discovered = QuotaLab.Modules.Benchmarks.Storage.BenchmarkStore.DiscoverSkills(projectFolder: tempProj);
            if (!discovered.Any(s => s.Name == "landing-redesign" && s.SourceLabel.StartsWith("Proyecto", StringComparison.Ordinal)))
                throw new Exception("DiscoverSkills no encontró .claude/skills del proyecto.");
            if (!discovered.Any(s => s.Name == "auditar-ux" && s.SourceLabel.StartsWith("Proyecto", StringComparison.Ordinal)))
                throw new Exception("DiscoverSkills no encontró .claude/commands/*.md del proyecto.");
            if (!discovered.Any(s => s.Name == "diseño-ui" && s.SourceLabel.StartsWith("Proyecto", StringComparison.Ordinal)))
                throw new Exception("DiscoverSkills no encontró .agents/skills con caracteres Unicode del proyecto.");
        }
        finally
        {
            if (Directory.Exists(tempProj)) Directory.Delete(tempProj, true);
        }
    }

    private static void CheckCandidateRows(LabView view, LabEditorController editor, LabService service, LabSpec saved,
        SkillOption skillA, SkillOption skillB)
    {
        var baseline = new LabCandidate("Codex", "modelo", "low", "codex", []);
        var candidates = new[] { baseline, baseline with { Skills = [skillA.FilePath] }, baseline with { Skills = [skillB.FilePath] } };
        editor.ImportProject(saved with { Candidates = candidates });
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void AssertCandidates(LabCandidate[] expected)
        {
            Click(view.SaveButton);
            var actual = service.Templates().Single().Candidates;
            if (actual.Length != expected.Length || !actual.Zip(expected).All(pair =>
                pair.First.Provider == pair.Second.Provider && pair.First.Model == pair.Second.Model &&
                pair.First.Effort == pair.Second.Effort && (pair.First.Skills ?? []).SequenceEqual(pair.Second.Skills ?? [])))
                throw new Exception($"El borrador mezcló configuraciones o skills de distintas filas. {view.Message.Text}");
        }
        AssertCandidates(candidates);
        Click(view.LoadButton);
        Click(view.ReloadButton);
        AssertCandidates(candidates);
        Click(view.AddButton);
        if (view.CandidatesPanel.Items.Count != 4) throw new Exception("No se agregó una fila al proyecto.");
        void Layout(double width)
        {
            view.Measure(new Size(width, 700));
            view.Arrange(new Rect(0, 0, width, 700));
            view.UpdateLayout();
        }
        LabCandidateRow Row(int i) => Descendants<LabCandidateRow>(view.CandidatesPanel).ElementAt(i);
        foreach (var width in new[] { 560, 1040 })
        {
            Layout(width);
            var compact = width == 560;
            var first = Row(0);
            if ((Grid.GetRow(first.EffortField) > 0) != compact || first.PickSkillsButton.ActualWidth < 80 ||
                first.ProviderPicker.ActualWidth < 80 || first.ModelPicker.ActualWidth < 80 ||
                first.EffortField.Children.OfType<ListBox>().Single().Items.Count != 2)
                throw new Exception($"No se pueden configurar proveedor, modelo, esfuerzo y skills a {width}px.");
        }
        var firstRow = Row(0);
        var firstParticipant = (LabParticipant)firstRow.DataContext;
        // Verify shared SkillPickerDialog filters, multi-selects, and shows selected chips at the bottom
        var picker = new SkillPickerDialog("Elegir skills", firstParticipant.AvailableSkills, [], allowApplyAll: true);
        picker.SearchBox.Text = "Diseñar";
        if (picker.SkillsGrid.Items.Count != 1 || picker.SelectedChipsScroll.Visibility == Visibility.Visible)
            throw new Exception("El modal de skills debe filtrar por texto y comenzar sin seleccionadas.");
        picker.ToggleVisibleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (picker.SelectedSkills.Length != 1 || picker.SelectedChipsScroll.Visibility != Visibility.Visible ||
            !picker.SelectedBarTitle.Text.Contains("(1)"))
            throw new Exception("Tildar en el modal debe mostrar las seleccionadas inmediatamente en la barra inferior.");
        firstParticipant.SetSkills(picker.SelectedSkills);
        Click(view.SaveButton);
        if (!view.Message.Text.Contains("idénticas")) throw new Exception("La skill seleccionada no se asignó a su configuración.");
        Layout(1000);
        Click(Descendants<Button>(firstRow).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Quitar skill Diseñar"));
        AssertCandidates([..candidates, baseline with { Effort = "medium" }]);
        Click(Row(1).RemoveButton);
        if (view.CandidatesPanel.Items.Count != 3) throw new Exception("No se quitó la fila seleccionada.");
        AssertCandidates([candidates[0], candidates[2], baseline with { Effort = "medium" }]);
        editor.ImportProject(saved with { Candidates = [baseline, baseline] });
        Click(view.SaveButton);
        if (!view.Message.Text.Contains("idénticas") || service.Templates().Single().Candidates.Length != 3)
            throw new Exception("Se aceptaron dos configuraciones idénticas.");
        editor.ImportProject(saved with { Candidates = candidates });
        var catalog = editor.LoadCatalog;
        editor.LoadCatalog = async (reload, project) => ((await catalog(reload, project)).Options, [skillB]);
        Click(view.ReloadButton);
        Click(view.SaveButton);
        if (!view.Message.Text.Contains("no están disponibles"))
            throw new Exception("Se perdió de forma silenciosa una skill del borrador al cambiar el catálogo.");
        editor.LoadCatalog = catalog;
        Click(view.ReloadButton);
        AssertCandidates(candidates);
        while (view.CandidatesPanel.Items.Count > 0)
        {
            Layout(1000);
            Click(Row(0).RemoveButton);
        }
        Click(view.ReloadButton);
        if (view.StartButton.IsEnabled || view.CandidatesPanel.Items.Count != 0 || !view.AddButton.IsEnabled)
            throw new Exception("Quitar la última configuración debe permitir elegir otra antes de iniciar.");
        editor.ImportProject(saved);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject element) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            var child = VisualTreeHelper.GetChild(element, index);
            if (child is T item) yield return item;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void CheckManualReview(LabExperiment example)
    {
        var view = new LabResultsView();
        var controller = new LabResultsController(view);
        var a = example.Results[1] with { DurationMs = 3600, Short = "2 % observado", Week = "0 % observado",
            Tokens = 900, Plan = "Plan privado", Files =
            [new("src/cobros.ts", "modified", ""), new("src/filtros.ts", "added", ""), new("src/anterior.ts", "deleted", ""),
                new("tests/cobros.test.ts", "added", ""), new("README.md", "modified", "")] };
        var b = example.Results[2] with { DurationMs = 7500, Week = "1 % observado", Tokens = 1400,
            Files = [new("demo/index.html", "added", "")] };
        var manual = example with { Spec = example.Spec with { Preview = "" }, Results = [example.Results[0], a, b] };
        void Show(LabExperiment experiment) => controller.ShowExperiment(new LabService(null!), experiment, _ => { }, () => { });
        Show(manual);
        if (view.SaveCopiesButton is not { Visibility: Visibility.Visible, IsEnabled: true } ||
            view.MetricsPanel.Visibility != Visibility.Collapsed ||
            view.FindName("CopyInstructions") is not FrameworkElement { Visibility: Visibility.Visible })
            throw new Exception("La revisión manual necesita las instrucciones y mediciones en las propuestas.");
        Border Card(int index)
        {
            var card = (Border)((DataTemplate)view.Resources["ProposalSummary"]).LoadContent();
            card.DataContext = view.Proposals.Items[index];
            card.Measure(new Size(420, 440));
            card.Arrange(new Rect(0, 0, 420, 440));
            card.UpdateLayout();
            return card;
        }
        static T Control<T>(Border card, string name) where T : FrameworkElement =>
            (T)(LogicalTreeHelper.FindLogicalNode(card, name) ?? throw new Exception($"Falta {name} en la propuesta."));
        static string Value(object row, string property) =>
            row.GetType().GetProperty(property)?.GetValue(row)?.ToString() ?? "";
        var first = Card(0);
        var metrics = Control<ItemsControl>(first, "MetricList").Items.Cast<object>().Select(x => Value(x, "Value")).ToArray();
        if (!metrics.SequenceEqual(["0:03", "2 % observado · 5 h", "0 % observado · sem.", "900 tok"]) ||
            Control<Button>(first, "FolderButton").Visibility != Visibility.Visible)
            throw new Exception($"La copia A debe mostrar sus métricas antes del voto sin exponer el plan. {string.Join(", ", metrics)}");
        var files = Control<ItemsControl>(first, "FilePreview").Items.Cast<object>().ToArray();
        if (files.Length != 4 || Value(files[1], "Status") != "Nuevo" || Value(files[2], "Status") != "Eliminado" ||
            !Control<Button>(first, "ChangesButton").Content.ToString()!.Contains("5 archivos"))
            throw new Exception("La propuesta debe mostrar una lista corta y el total real de archivos.");
        Control<Button>(first, "ChangesButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!view.TechnicalDetails.IsExpanded || !view.ChangesTab.IsSelected ||
            !ReferenceEquals(view.FileProposalPicker.SelectedItem, view.Proposals.Items[0]))
            throw new Exception("El detalle debe abrir directamente los cambios de la propuesta elegida.");
        if (Control<Button>(Card(1), "PageButton").Visibility != Visibility.Visible)
            throw new Exception("Una entrega HTML autónoma conserva el acceso a la página.");
        var stepsOnly = example.Results[1] with { Calls = 4 };
        Show(manual with { Results = [example.Results[0], stepsOnly] });
        if (Value(Control<ItemsControl>(Card(0), "MetricList").Items[0], "Value") != "4 pasos")
            throw new Exception("La vista debe mostrar los pasos medidos aun cuando falten otras lecturas.");
        foreach (var unavailable in new[]
        {
            manual with { Status = "En curso" },
            manual with { Results = [example.Results[0], a with { Error = "falló" }] },
            manual with { Spec = manual.Spec with { ReviewOnly = true } }
        })
        {
            Show(unavailable);
            if (view.SaveCopiesButton.Visibility == Visibility.Visible ||
                view.FindName("CopyInstructions") is not FrameworkElement { Visibility: Visibility.Collapsed } ||
                Control<Button>(Card(0), "FolderButton").Visibility != Visibility.Collapsed)
                throw new Exception("Se ofreció guardar carpetas sin una entrega disponible.");
        }
    }
}

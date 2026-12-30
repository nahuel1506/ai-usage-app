using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Views.Activity;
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
        var layer = new ActivityDialogLayer { Children = { lab } };
        var service = new LabService(null!);
        var results = new LabResultsView();
        var editor = new LabEditorController(lab, service);
        var skillA = new SkillOption("Diseñar", "a/SKILL.md", "hash-a", "Local", "Diseño");
        var skillB = new SkillOption("Revisar", "b/SKILL.md", "hash-b", "Local", "Código");
        editor.LoadCatalog = (_, _) => Task.FromResult<(VersusOption[], SkillOption[], string)>(([
            new("a", ProviderKind.Codex, "gpt", "GPT", "Ejemplo", "low", "Bajo", "modelo"),
            new("b", ProviderKind.Codex, "gpt", "GPT", "Ejemplo", "medium", "Medio", "modelo")], [skillA, skillB], "Modelo nuevo en Codex · Ejemplo"));
        T Find<T>(string name) where T : FrameworkElement => (lab.FindName(name) ?? lab.ExecutionPicker.FindName(name)) as T
            ?? throw new Exception($"Falta {name} en el asistente de proyectos.");
        void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void OpenDraft()
        {
            Program.Layout(layer, 1000, 700);
            Click("LoadButton");
            Program.Layout(layer, 1000, 700);
            var dialog = layer.CurrentContent ?? throw new Exception($"No se abrieron los borradores. {lab.Message.Text}");
            if (Program.Descendants<ComboBox>(dialog).Any() || Program.Descendants<TextBox>(dialog).Any())
                throw new Exception("Abrir un borrador no debe pedir un nombre ni un tipo de tarea.");
            var draft = Program.Descendants<Button>(dialog).Single(b => b.DataContext is LabSavedEntry);
            draft.RaiseEvent(new(Button.ClickEvent));
        }
        if (lab.StartButton.Content as string != "Iniciar prueba" || lab.StartButton.Visibility != Visibility.Visible ||
            lab.FindName("SourceSwitch") != null || lab.StartButton.IsEnabled)
            throw new Exception("El proyecto debe mostrar la acción de inicio sin repetir la navegación.");
        foreach (var element in new FrameworkElement[] { lab.ProjectButton, lab.Prompt, lab.RulesPanel, lab.ExecutionPicker.TimePreset, lab.SaveButton, lab.Models.CandidatesPanel, lab.StartButton })
            for (FrameworkElement? parent = element; parent != null; parent = parent.Parent as FrameworkElement)
                if (parent.Visibility != Visibility.Visible || parent is Expander { IsExpanded: false })
                    throw new Exception($"El formulario de proyecto oculta {element.Name} en otro paso.");
        var time = Find<ComboBox>("TimePreset");
        if (time.SelectedValue as string != "0" || lab.ExecutionPicker.TimeoutBox.Text != "0" ||
            time.SelectedItem is not ComboBoxItem { IsEnabled: true, Visibility: Visibility.Visible, Content: "Ilimitado" })
            throw new Exception("Cada ejecución debe empezar sin límite de tiempo.");
        time.SelectedValue = "300";
        if (lab.ExecutionPicker.TimeoutBox.Text != "300") throw new Exception("El selector no actualizó el límite de tiempo.");
        lab.ExecutionPicker.TimeoutBox.Text = "95";
        if (time.SelectedValue as string != "custom" || lab.ExecutionPicker.TimeoutBox.Text != "95" || lab.ExecutionPicker.CustomTimeout.Visibility != Visibility.Visible)
            throw new Exception("El selector perdió el tiempo personalizado.");
        time.SelectedValue = "0";
        if (lab.Blind.IsChecked == true || lab.CriteriaLabel.Text != "Agregar criterios")
            throw new Exception("La votación a ciegas y los criterios deben ser opcionales.");
        lab.Models.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (lab.Models.CatalogHint.Visibility != Visibility.Visible || lab.Models.CatalogHint.Text != "Modelo nuevo en Codex · Ejemplo")
            throw new Exception("El formulario debe mostrar el cambio de catálogo sin abrir otro diálogo.");
        var read = editor.LoadCatalog;
        var attempts = 0;
        editor.LoadCatalog = (reload, path) =>
        {
            if (++attempts == 1)
            {
                editor.InvalidateCatalog();
                return Task.FromResult<(VersusOption[], SkillOption[], string)>(([], [], "Cuenta anterior"));
            }
            return read(reload, path);
        };
        lab.Models.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (attempts != 2 || lab.Models.CatalogHint.Text != "Modelo nuevo en Codex · Ejemplo" || lab.Models.CandidatesPanel.Items.Count != 1)
            throw new Exception("Una lectura pendiente no puede reemplazar los modelos de la cuenta nueva.");
        editor.LoadCatalog = read;
        Click("SaveButton");
        if (lab.Message.Visibility != Visibility.Visible || !lab.Message.Text.Contains("carpeta"))
            throw new Exception("El formulario omitió la carpeta requerida.");
        editor.ChangeProject(Directory.CreateDirectory(Path.Combine(AppConfig.Current.DataDir, "proyecto")).FullName);
        Click("SaveButton");
        if (!lab.Message.Text.Contains("modelos")) throw new Exception("El formulario omitió la consigna requerida.");
        lab.Prompt.Text = new string('a', 50) + " " + new string('z', 40);
        if (editor.ExperimentName != new string('a', 50) + "…") throw new Exception("El título automático recortó una palabra por la mitad.");
        lab.Prompt.Text = "Reordenar los filtros";
        lab.BasePicker.SelectedIndex = 1;
        if (editor.ExperimentName != "Reordenar los filtros") throw new Exception("La consigna debe sugerir el nombre sin exigir otro campo.");
        editor.ExperimentName = "Ejemplo";
        lab.Prompt.Text = "Ajustá el orden";
        lab.Prompt.Text = "Reordenar los filtros";
        if (editor.ExperimentName != "Ejemplo") throw new Exception("Una edición de la consigna pisó el nombre elegido.");
        var nativeCopiesDir = Path.Combine(Path.GetTempPath(), "quotalab-test-copies-" + Guid.NewGuid().ToString("N")[..8]);
        editor.SetCopiesDirectory(nativeCopiesDir);
        Click("SaveButton");
        var nativeSaved = service.Templates().Single();
        if (nativeSaved.Parallelism != 1 || lab.ExecutionPicker.ParallelOption.IsEnabled)
            throw new Exception("Una única configuración debe guardarse en serie.");
        if (nativeSaved.Category != "") throw new Exception("No asignes una categoría inventada a un proyecto nuevo.");
        service.SaveTemplate(nativeSaved with { Category = "Diseño y UX" }, nativeSaved.Name);
        OpenDraft();
        if (nativeSaved.Mode != "native" || nativeSaved.Timeout != 0 || nativeSaved.Image.Length != 0 || nativeSaved.CopiesDir != nativeCopiesDir)
            throw new Exception("El borrador nativo debe usar mode='native', sin imagen Docker y conservar la carpeta de copias elegida.");
        lab.ExecutionPicker.TimeoutBox.Text = "95";
        Click("SaveButton");
        if (service.Templates().Single().Category != "Diseño y UX")
            throw new Exception("Actualizar un borrador anterior debe conservar su categoría histórica.");
        time.SelectedValue = "900";
        OpenDraft();
        if (lab.ExecutionPicker.TimeoutBox.Text != "95" || time.SelectedValue as string != "custom")
            throw new Exception("El borrador debe restaurar el límite exacto, incluso si está fuera de la lista.");
        time.SelectedValue = "0";
        if (lab.BasePicker.SelectedIndex != 1 || lab.BasePicker.Visibility != Visibility.Collapsed)
            throw new Exception("Una carpeta sin Git debe usar sus archivos actuales sin ofrecer un commit.");
        Directory.CreateDirectory(Path.Combine(lab.SourceBox.Text, ".git"));
        OpenDraft();
        if (lab.BasePicker.SelectedIndex != 1 || lab.BasePicker.Visibility != Visibility.Visible)
            throw new Exception("Al recuperar un borrador con Git debe conservarse la opción de cambiar de base.");
        CheckBox Low()
        {
            Program.Layout(layer, 760, 670);
            return Program.Descendants<CheckBox>(lab.Models.CandidatesPanel).Single(c => c.Tag is VersusOption { EffortRaw: "low" });
        }
        BenchmarkGuideChecks.Toggle(Low());
        Click("SaveButton");
        var compared = service.Templates().Single().Candidates;
        if (!lab.SummaryCount.Text.Contains("2 copias") || compared is not [{ Effort: "low" }, { Effort: "medium" }])
            throw new Exception("Cada esfuerzo del mismo modelo debe generar una ejecución.");
        OpenDraft();
        if (lab.Models.CandidatesPanel.Items.Count != 1 || !Low().IsChecked.GetValueOrDefault())
            throw new Exception("El borrador no recuperó ambos niveles en la misma tarjeta.");
        BenchmarkGuideChecks.Toggle(Low());
        if (!lab.SummaryCount.Text.Contains("1 copia")) throw new Exception("Quitar un nivel debe quitar una sola copia.");
        BenchmarkGuideChecks.Toggle(Low());
        if (!lab.SummaryCount.Text.Contains("2 copias")) throw new Exception("No se restauró el nivel en la tarjeta.");
        var rounds = Find<TextBox>("RoundsInput");
        if (rounds.Text != "1" || Find<Button>("RoundsDecBtn").IsEnabled)
            throw new Exception("Los proyectos existentes deben empezar con una ronda.");
        rounds.Text = "20";
        Click("RoundsIncBtn");
        if (rounds.Text != "21" || editor.ExecutionCount != 42 || editor.ReadCandidates().Length != 2 ||
            !lab.SummaryCount.Text.Contains("21 rondas") || !lab.SummaryCount.Text.Contains("42 copias") ||
            !Equals(lab.StartButton.Content, "Iniciar 42 ejecuciones"))
            throw new Exception("Las rondas deben multiplicar las copias de cada esfuerzo, sin duplicar la selección.");
        lab.ExecutionPicker.Mode.SelectedItem = lab.ExecutionPicker.ParallelOption;
        if (lab.ExecutionPicker.Parallelism != 2 || !lab.ExecutionPicker.Notice.Text.Contains("Cuota compartida") ||
            !lab.SummaryCount.Text.Contains("2 a la vez") || editor.ExecutionCount != 42)
            throw new Exception("El paralelo limita las copias por ronda sin afectar la cantidad de ejecuciones.");
        Click("CopiesButton");
        Program.Layout(layer, 900, 700);
        if (layer.CurrentContent is not { } plan || !Program.Descendants<TextBlock>(plan).Any(t => t.Text.Contains("2 a la vez")))
            throw new Exception("El plan de copias debe identificar la simultaneidad de cada ronda.");
        layer.Close();
        Click("SaveButton");
        lab.ExecutionPicker.Mode.SelectedItem = lab.ExecutionPicker.SerialOption;
        Click("RoundsDecBtn");
        if (editor.ExecutionCount != 40) throw new Exception("Restar una ronda no actualizó las copias.");
        OpenDraft();
        if (rounds.Text != "21" || editor.ExecutionCount != 42 || service.Templates().Single().Candidates.Length != 2)
            throw new Exception("El borrador no conservó las rondas y la selección por separado.");
        if (lab.ExecutionPicker.Parallelism != 2 || new LabService(null!).Templates().Single().Parallelism != 2)
            throw new Exception("Abrir el borrador debe recuperar el modo y el límite de ejecuciones simultáneas.");
        editor.ImportProject(service.Templates().Single() with { Parallelism = 0 });
        if (lab.ExecutionPicker.Parallelism != 0)
            throw new Exception("Repetir una prueba debe recuperar la elección de todas a la vez.");
        foreach (var badRounds in new[] { "0", "-1", "2,5", "999999999999999999", int.MaxValue.ToString() })
        {
            rounds.Text = badRounds;
            if (lab.StartButton.IsEnabled || lab.SaveButton.IsEnabled || lab.CopiesButton.IsEnabled)
                throw new Exception($"Se aceptó una cantidad de rondas inválida o un total fuera de rango ({badRounds}).");
        }
        rounds.Text = "1";
        if (editor.ExecutionCount != 2 || !lab.SaveButton.IsEnabled || !lab.CopiesButton.IsEnabled)
            throw new Exception("No se recuperó el editor al corregir la cantidad de rondas.");
        File.Delete(Path.Combine(AppConfig.Current.DataDir, "laboratory", "templates.json"));

        lab.ExecutionPicker.TimeoutBox.Text = "29";
        if (lab.Message.Visibility != Visibility.Visible || !lab.Message.Text.Contains("7200"))
            throw new Exception("Un tiempo inválido debe explicarse antes de guardar o iniciar.");
        Click("SaveButton");
        if (!lab.Message.Text.Contains("7200") || time.SelectedValue as string != "custom")
            throw new Exception("El tiempo personalizado debe estar entre 30 y 7200 segundos.");
        time.SelectedValue = "7200";
        if (lab.Message.Text.Contains("7200")) throw new Exception("El aviso siguió visible con un tiempo válido.");

        var templates = Path.Combine(AppConfig.Current.DataDir, "laboratory", "templates.json");
        if (File.Exists(templates)) throw new Exception("La prueba requiere un directorio de datos vacío.");
        try
        {
            var legacy = nativeSaved with
            {
                Mode = "controlled", Candidates = compared, Timeout = 7200, Tests = "npm test", Image = "anterior",
                Npm = true, Setup = "no preparar", HiddenDir = "privado", HiddenTests = "no evaluar",
                Preview = "no iniciar", Performance = "no medir", MaxSteps = 121, Port = 8888,
                Criteria = [new("Claridad", 100)], Blind = true
            };
            File.WriteAllBytes(templates, JsonSerializer.SerializeToUtf8Bytes(new[] { legacy }, LabWorker.Json));
            OpenDraft();
            if (lab.ExecutionPicker.Parallelism != 1)
                throw new Exception("Un borrador anterior debe volver a abrirse en serie.");
            if (!lab.Footer.IsAncestorOf(lab.LegacyNotice) || lab.LegacyNotice.Visibility != Visibility.Visible ||
                !lab.LegacyNotice.Text.Contains("Docker") ||
                lab.Blind.IsChecked != true || lab.CriteriaLabel.Text != "1 criterio" || !lab.SummaryCount.Text.Contains("2 copias"))
                throw new Exception("El borrador debe avisar del cambio de entorno y conservar las opciones de revisión.");
            if (service.Templates().Single().Mode != "controlled")
                throw new Exception("Abrir un borrador no debe reescribirlo.");
            Click("SaveButton");
            var saved = service.Templates().Single();
            if (saved is not { Mode: "native", ReviewOnly: false, Timeout: 7200, Blind: true, Image: "", Npm: false,
                    Tests: "", Setup: "", Performance: "", HiddenTests: "", HiddenDir: "", Preview: "" } ||
                saved.Criteria is not [{ Name: "Claridad" }] || saved.Candidates.Length != 2 ||
                saved.Message != legacy.Message || saved.CopiesDir != nativeCopiesDir)
                throw new Exception("El borrador migrado debe conservar la prueba sin reutilizar comandos ni imágenes.");
            OpenDraft();
            if (lab.LegacyNotice.Visibility == Visibility.Visible)
                throw new Exception("El aviso debe desaparecer al recuperar el borrador ya migrado.");
            editor.ImportProject(legacy with { Mode = "session", ParentId = "anterior", ParentSlot = "B" });
            if (lab.LegacyNotice.Visibility != Visibility.Visible || !lab.BaseHint.Text.Contains("B"))
                throw new Exception("Continuar desde una propuesta debe conservar la base y avisar del cambio de entorno.");
            editor.ImportProject(nativeSaved with { ReviewOnly = true });
            if (lab.LegacyNotice.Visibility != Visibility.Visible || !lab.LegacyNotice.Text.Contains("informe") ||
                !lab.SummaryCount.Text.Contains("copia"))
                throw new Exception("Repetir un informe debe indicar que ahora se editan copias.");
            editor.ImportProject(nativeSaved with { Setup = "no ejecutar", Tests = "no evaluar" });
            if (lab.LegacyNotice.Visibility != Visibility.Visible || !lab.LegacyNotice.Text.Contains("comandos"))
                throw new Exception("Incluso un proyecto nativo debe avisar si omite comandos de otra versión.");
            CheckArchivedModels(lab, editor, service, saved, skillA, skillB);
            editor.SetCopiesDirectory(service.DefaultCopiesBaseDir);
        }
        finally { File.Delete(templates); }
        editor.BeginEditor();
        if (lab.Prompt.Text != "Reordenar los filtros" || lab.BasePicker.SelectedIndex != 1)
            throw new Exception("Volver a abrir el editor perdió los datos del proyecto.");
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
        editor.OpenExperiment(example.Id, () => results);
        if (results.Proposals.Items.Count != 2 || results.TechnicalDetails.IsExpanded ||
            results.MetricsPanel.Visibility == Visibility.Visible || results.Metrics.ItemsSource is not null)
            throw new Exception("La revisión a ciegas debe mostrar las propuestas con los detalles cerrados.");
        var comparison = (Border)((DataTemplate)results.Resources["ProposalSummary"]).LoadContent();
        comparison.DataContext = results.Proposals.Items[1];
        var choose = (Button)LogicalTreeHelper.FindLogicalNode(comparison, "ChooseCopy");
        choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!results.ReviewSection.IsExpanded || results.Vote.SelectedValue as string != "B" || results.MetricsPanel.Visibility == Visibility.Visible)
            throw new Exception("Elegir B debe preparar el voto sin revelar los modelos ni guardar automáticamente.");
        results.Vote.SelectedValue = "tie";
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
            Directory.CreateDirectory(Path.Combine(claudeCmdDir, "Diseño"));
            Directory.CreateDirectory(agentsSkillDir);
            File.WriteAllText(Path.Combine(claudeSkillDir, "SKILL.md"), "# Landing Redesign\nUsar tipografía clara.");
            File.WriteAllText(Path.Combine(claudeCmdDir, "auditar-ux.md"), "# Auditar UX\nRevisar contraste.");
            File.WriteAllText(Path.Combine(claudeCmdDir, "Diseño", "revisar-color.md"), "# Revisar color");
            File.WriteAllText(Path.Combine(agentsSkillDir, "SKILL.md"), "# Diseño UI\nMantener consistencia.");

            var discovered = QuotaLab.Modules.Benchmarks.Storage.BenchmarkStore.DiscoverSkills(projectFolder: tempProj);
            if (!SkillCategory.From(discovered).Any(group => group.Source == "Proyecto · Comandos" &&
                    group.Name == "Diseño" && group.Skills.Any(s => s.Name == "revisar-color")))
                throw new Exception("Un comando Markdown debe conservar su subcarpeta dentro del proyecto.");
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

    private static void CheckArchivedModels(LabView view, LabEditorController editor, LabService service, LabSpec saved,
        SkillOption skillA, SkillOption skillB)
    {
        var baseline = new LabCandidate("Codex", "modelo", "low", "codex", []);
        var candidates = new[] { baseline, baseline with { Skills = [skillA.FilePath] }, baseline with { Skills = [skillB.FilePath] } };
        editor.ImportProject(saved with { Candidates = candidates, Name = "Variantes guardadas" });
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void AssertCandidates()
        {
            Click(view.SaveButton);
            var actual = service.Templates().Single(t => t.Name == "Variantes guardadas").Candidates;
            if (actual.Length != candidates.Length || !actual.Zip(candidates).All(pair =>
                pair.First.Provider == pair.Second.Provider && pair.First.Model == pair.Second.Model &&
                pair.First.Effort == pair.Second.Effort && (pair.First.Skills ?? []).SequenceEqual(pair.Second.Skills ?? [])))
                throw new Exception($"El borrador mezcló variantes con distintas skills. {view.Message.Text}");
        }
        AssertCandidates();
        Click(view.Models.RefreshButton);
        AssertCandidates();
        if (view.Models.CandidatesPanel.Items.Count != 1)
            throw new Exception("Las variantes heredadas no deben duplicar las tarjetas.");
        var catalog = editor.LoadCatalog;
        editor.LoadCatalog = async (reload, project) => ((await catalog(reload, project)).Options, [skillB], "");
        Click(view.Models.RefreshButton);
        if (view.SaveButton.IsEnabled || !view.CandidateWarning.Text.Contains("no están disponibles"))
            throw new Exception("Se perdió de forma silenciosa una skill al cambiar el catálogo.");
        editor.LoadCatalog = catalog;
        Click(view.Models.RefreshButton);
        AssertCandidates();
        editor.ImportProject(saved with { Candidates = [baseline, baseline] });
        if (view.SaveButton.IsEnabled || !view.CandidateWarning.Text.Contains("idénticas"))
            throw new Exception("Se aceptaron dos configuraciones idénticas.");
        editor.ImportProject(saved with { Candidates = [baseline with { Model = "retirado" }] });
        if (view.SaveButton.IsEnabled || !view.CandidateWarning.Text.Contains("disponible"))
            throw new Exception("Un modelo retirado no se puede reemplazar por otro al abrir el borrador.");
        Program.Layout(view, 1000, 700);
        Click(Program.Descendants<LabCandidateRow>(view.Models.CandidatesPanel).Single().RemoveButton);
        Click(view.Models.RefreshButton);
        if (view.StartButton.IsEnabled || view.Models.CandidatesPanel.Items.Count != 0 || !view.Models.AddButton.IsEnabled)
            throw new Exception("Eliminar la última tarjeta debe permitir elegir otra antes de iniciar.");
        editor.ImportProject(saved);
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
            view.Verdict.Text != "Evaluación a ciegas")
            throw new Exception("La revisión manual debe habilitar copias sin revelar la identidad.");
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
        if (metrics.Length != 0 || Control<Button>(first, "FolderButton").Visibility != Visibility.Visible ||
            Value(view.Proposals.Items[0], "Summary") != "" || Value(view.Proposals.Items[0], "Model") != "" ||
            Value(view.Proposals.Items[0], "Effort") != "" || Program.Descendants<Image>(first).Any(i => i.Source != null))
            throw new Exception("La evaluación a ciegas debe ocultar modelos y consumo hasta votar.");
        if (!Control<Button>(first, "ChangesButton").Content.ToString()!.Contains("5 archivos"))
            throw new Exception("La comparación debe indicar el total de archivos.");
        Control<Button>(first, "ChangesButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!view.TechnicalDetails.IsExpanded || !view.ChangesTab.IsSelected ||
            !ReferenceEquals(view.FileProposalPicker.SelectedItem, view.Proposals.Items[0]))
            throw new Exception("El detalle debe abrir directamente los cambios de la propuesta elegida.");
        if (Control<Button>(Card(1), "PageButton").Visibility != Visibility.Visible)
            throw new Exception("Una entrega HTML autónoma conserva el acceso a la página.");
        Program.Layout(view, 1100, 700);
        if (view.Overview.Visibility != Visibility.Collapsed || view.BackToComparison.Visibility != Visibility.Visible)
            throw new Exception("La mesa de revisión debe reemplazar a la comparación.");
        view.FileProposalPicker.SelectedIndex = 1;
        Program.Layout(view, 1100, 700);
        var presenter = (ContentPresenter)System.Windows.Media.VisualTreeHelper.GetChild(view.FileDiff, 0);
        if (((DataGrid)view.FileDiff.ContentTemplate.FindName("AlignedLines", presenter)).Visibility != Visibility.Collapsed)
            throw new Exception("Un archivo nuevo no debe mostrar una columna vacía.");
        view.BackToComparison.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (view.Overview.Visibility != Visibility.Visible || view.TechnicalDetails.IsExpanded)
            throw new Exception("No volvió a la comparación.");
        manual = manual with { Review = new("B", []) };
        Show(manual);
        if (Control<ItemsControl>(Card(0), "MetricList").Items.Count != 5 || view.EditReview.Visibility != Visibility.Visible)
            throw new Exception("Faltan mediciones o la opción de editar después del voto.");
        var stepsOnly = example.Results[1] with { Calls = 4 };
        Show(manual with { Results = [example.Results[0], stepsOnly] });
        var stepMetric = Control<ItemsControl>(Card(0), "MetricList").Items[0];
        if (Value(stepMetric, "Label") != "Pasos" || Value(stepMetric, "Value") != "4")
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
                Control<Button>(Card(0), "FolderButton").Visibility != Visibility.Collapsed)
                throw new Exception("Se ofreció guardar carpetas sin una entrega disponible.");
        }
    }
}

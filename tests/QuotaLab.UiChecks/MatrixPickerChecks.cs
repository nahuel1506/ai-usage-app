using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class MatrixPickerChecks
{
    private static VersusOption Option(string model, string effort, ProviderKind provider = ProviderKind.Codex) =>
        new($"{provider}.{model}.{effort}", provider, "family", "Family", model, effort, effort, model);

    internal static void Run()
    {
        var low = Option("gpt-a", "low");
        var high = Option("gpt-a", "high");
        var gemini = Option("gemini-x", "high", ProviderKind.Antigravity);
        var claude = Option("claude-x", "high", ProviderKind.Antigravity);
        VersusOption[] options = [high, low, low, Option("gpt-b", "low"), Option("gpt-c", "low"), gemini, claude];
        var view = new BenchmarkRunTabView();
        var layer = new ActivityDialogLayer { Children = { view } };
        var models = view.Configurations;
        var controller = view.LibraryModels;
        var skill = new SkillOption("Probar", "probar/SKILL.md", "a", "Local", "Código");
        controller.LoadSkills = () => [skill];
        BenchmarkChoice[] selected = [new(low, [])];
        void Layout() => Program.Layout(layer, 920, 820);
        void Update() { controller.Update(options, selected, locked: false); Layout(); }
        controller.Changed += next => { selected = next; Update(); };
        void Press(Button b) { Click(b); Layout(); }
        T Dialog<T>(string name) where T : FrameworkElement =>
            Program.Descendants<T>(layer.CurrentContent!).Single(c => c.Name == name || AutomationProperties.GetName(c) == name);
        void Select(string name) => BenchmarkGuideChecks.Toggle(Dialog<CheckBox>(name));
        void Apply() => Press(Dialog<Button>("ApplyButton"));
        CheckBox Level(VersusOption option) => Program.Descendants<CheckBox>(models).Single(c => Equals(c.Tag, option));
        Update();
        var levels = Program.Descendants<CheckBox>(models).Where(c => c.Tag is VersusOption).ToArray();
        if (levels.Length != 2 || levels.Any(c => c.ActualWidth < 1 || AutomationProperties.GetName(c).Length == 0))
            throw new Exception("La tarjeta debe mostrar cada esfuerzo de su modelo una sola vez.");
        Press(models.AddButton);
        if (Dialog<CheckBox>(low.Model).IsEnabled) throw new Exception("La biblioteca dejó repetir el mismo modelo.");
        Select(gemini.Model);
        Select(claude.Model);
        Apply();
        if (!selected.Select(c => c.Option).SequenceEqual([low, gemini, claude]) || models.Cards.Count != 3)
            throw new Exception("Agregar modelos debe respetar el primer esfuerzo y los grupos de cuota.");

        var provider = ProviderKind.Antigravity;
        var windows = new[]
        {
            new { pool = "gemini", minutes = 300, usedPercent = 13 },
            new { pool = "claude_gpt", minutes = 10080, usedPercent = 81 },
        };
        var quota = JsonSerializer.SerializeToElement(new { quota = new { windows } });
        models.SetQuota(new(DateTimeOffset.UtcNow, quota, false, provider), provider);
        Layout();
        if (models.Cards[1].Quota is not [{ Label: "5 h", Left: 87 }] ||
            models.Cards[2].Quota is not [{ Label: "Semanal", Left: 19 }] || Program.Descendants<ProgressBar>(models).Count() != 2)
            throw new Exception("Se mezclaron los saldos de Antigravity o se inventó una ventana.");
        models.SetQuota(null, provider);
        Layout();
        if (Program.Descendants<ProgressBar>(models).Any()) throw new Exception("Quedaron saldos obsoletos en las tarjetas.");
        Press(Program.Descendants<LabCandidateRow>(models).Last().RemoveButton);
        Press(Program.Descendants<LabCandidateRow>(models).Last().RemoveButton);
        if (selected.Length != 1 || selected[0].Option != low)
            throw new Exception("Quitar tarjetas cambió el primer modelo.");

        Press(models.SkillsButton);
        Select("Probar · Todos");
        Apply();
        Toggle(Level(high));
        if (selected.Length != 2 || selected.Any(c => c.Compare || !c.Skills.SequenceEqual([skill.FilePath])))
            throw new Exception("Las skills deben heredarse sin agregar corridas de comparación.");
        Press(Program.Descendants<LabCandidateRow>(models).Single().PickSkillsButton);
        Select("CompareCheck");
        Apply();
        if (selected.Length != 2 || selected.Any(c => !c.Compare) || models.Cards.Single().Count != 4)
            throw new Exception("La biblioteca espera una sola configuración por esfuerzo al comparar.");

        var copies = BenchmarkChoice.ForProject(selected);
        if (copies.Length != 4 || copies.Count(c => c.Skills.Length == 0) != 2 || copies.Any(c => c.Compare) ||
            !BenchmarkChoice.ForLibrary(copies).SequenceEqual(selected))
            throw new Exception("La comparación debe conservarse al cambiar de biblioteca a proyecto y volver.");
        var medium = Option(low.Model, "medium");
        var extras = Enumerable.Range(1, 9).Select(i => Option($"extra-{i}", "high")).ToArray();
        options = [.. options, medium, .. extras];
        Update();
        Press(models.AddButton);
        foreach (var extra in extras) Select(extra.Model);
        Apply();
        if (!selected.Select(c => c.Option).SequenceEqual([low, high, .. extras]) ||
            !models.SkillsButton.IsEnabled || !models.AddButton.IsEnabled || !Level(medium).IsEnabled)
            throw new Exception("Agregar nueve modelos debe conservar las variantes y permitir seguir agregando niveles y modelos.");
        Toggle(Level(medium));
        if (selected.Length != 12 || selected.Any(c => !c.Compare || !c.Skills.SequenceEqual([skill.FilePath])) ||
            models.Cards.Sum(c => c.Count) != 24)
            throw new Exception("Todos los niveles deben heredar la comparación con y sin skills.");

        selected = copies;
        Update();
        Toggle(Level(high));
        if (selected.Length != 2 || selected.Any(c => c.Option != low))
            throw new Exception("Desmarcar un esfuerzo importado debe conservar las dos variantes del otro.");
        controller.Update(options, selected, locked: true);
        if (models.SkillsButton.IsEnabled || models.AddButton.IsEnabled || Level(low).IsEnabled)
            throw new Exception("El bloqueo de las tarjetas dejó acciones activas.");

        selected = [new(low, [skill.FilePath]), new(high, ["otra/SKILL.md"])];
        Update();
        Press(models.AddButton);
        Select("gpt-b");
        Apply();
        if (selected.Length != 3 || selected[0].Skills.Single() != skill.FilePath || selected[1].Skills is not ["otra/SKILL.md"] ||
            selected[2].Skills.Length != 0)
            throw new Exception("Agregar otro modelo no puede cambiar las variantes personalizadas.");
        selected = [new(high, [skill.FilePath], true)];
        Update();
        Press(Program.Descendants<LabCandidateRow>(models).Single().ModelButton);
        Press(Dialog<Button>(claude.Model));
        if (selected is not [{ Compare: true }] || selected[0].Option != claude || selected[0].Skills.Single() != skill.FilePath)
            throw new Exception("Cambiar de proveedor debe conservar el esfuerzo compatible y el par con y sin skills.");
        Press(Program.Descendants<LabCandidateRow>(models).Single().RemoveButton);
        if (selected.Length != 0 || models.Cards.Count != 0 || !models.AddButton.IsEnabled || models.SkillsButton.IsEnabled)
            throw new Exception("Quitar el último modelo deja un formulario vacío y permite agregar otro.");
        Press(models.AddButton);
        Select("gpt-a");
        Apply();
        if (selected is not [{ Compare: false, Skills.Length: 0 }])
            throw new Exception("Al empezar de nuevo no pueden reaparecer skills ni comparaciones del último modelo eliminado.");
        selected = [new(high, [skill.FilePath]), new(low, [skill.FilePath]), new(medium, [skill.FilePath]),
            new(gemini, [skill.FilePath]), new(claude, [skill.FilePath])];
        Update();
        Press(models.SkillsButton);
        Select("CompareCheck");
        if (!Dialog<Button>("ApplyButton").IsEnabled)
            throw new Exception("La Biblioteca debe permitir comparar todos los modelos con y sin skills.");
        Apply();
        if (selected.Length != 5 || selected.Any(c => !c.Compare) || models.Cards.Sum(c => c.Count) != 10)
            throw new Exception("Se recortaron las corridas con y sin skills en Biblioteca.");
        CheckSkillGroups();
        CheckPicker();
    }

    private static void CheckSkillGroups()
    {
        var anchor = new Button();
        var layer = new ActivityDialogLayer { Children = { anchor } };
        var options = new[] { Option("gpt-a", "high"), Option("gpt-b", "low") };
        var cards = LabModelChoice.Catalog(options).Select(m =>
            new LabModelCard(m, [LabModelChoice.Candidate(m.Default, [])])).ToArray();
        var aws = new SkillOption("aws-compute", "compute/SKILL.md", "a", "Agentes", "Agentes");
        var iam = new SkillOption("aws-iam", "iam/SKILL.md", "b", "Agentes", "Agentes");
        var loose = new SkillOption("prototipar", "ui/SKILL.md", "c", "Agentes", "Agentes");
        var nested = new SkillOption("aws-tests", "tests/SKILL.md", "d", "Proyecto", "Proyecto · Calidad");
        void Layout() => Program.Layout(layer, 1040, 900);
        Layout();
        LabSelectionDialog.PickSkills(anchor, cards, null, [aws, iam, loose, nested, aws], [], (_, apply) => apply());
        Layout();
        var dialog = (LabSelectionDialog)layer.CurrentContent!;
        T? Find<T>(string name) where T : FrameworkElement => Program.Descendants<T>(dialog.Matrix)
            .SingleOrDefault(c => AutomationProperties.GetName(c) == name);
        CheckBox Cell(string name) => Find<CheckBox>(name) ?? throw new Exception($"Falta la casilla {name}.");
        void Set(string name) { BenchmarkGuideChecks.Toggle(Cell(name)); Layout(); }
        void Fold() { Click(Find<Button>("Agentes · AWS")!); Layout(); }
        const string group = "Agentes · AWS · Todos (grupo)";
        if (Find<Button>("Agentes · AWS") == null || Find<Button>("Agentes · Sin categorizar") == null ||
            Find<Button>("Proyecto · Calidad") == null)
            throw new Exception("La tabla debe agrupar las skills por origen, subcarpeta o prefijo y separar las sueltas.");
        Toggle(Cell("Agentes · AWS · gpt-a (grupo)"));
        Layout();
        if (Cell("aws-iam · gpt-a").IsChecked != true || Cell("aws-compute · gpt-b").IsChecked != false ||
            Cell(group).IsChecked != null || Cell("Agentes · gpt-a (grupo)").IsChecked != null)
            throw new Exception("Elegir un subgrupo debe afectar una sola columna y reflejar la selección parcial.");
        Toggle(Cell(group));
        Layout();
        if (Cell(group).IsChecked != true || Cell("aws-iam · gpt-b").IsChecked != true)
            throw new Exception("Marcar un grupo parcial debe completar la selección.");
        Set("Agentes · AWS · gpt-b (grupo)");
        Fold();
        if (Find<CheckBox>("aws-iam · gpt-a") != null) throw new Exception("Plegar AWS dejó visibles sus skills.");
        dialog.SearchBox.Text = "compute";
        Layout();
        Set(group);
        if (Cell("aws-compute · Todos").IsChecked != true || Find<CheckBox>("aws-iam · gpt-a") != null)
            throw new Exception("Buscar debe desplegar solo coincidencias y limitar las acciones del grupo.");
        dialog.SearchBox.Clear();
        Layout();
        if (Find<CheckBox>("aws-compute · Todos") != null || Cell(group).IsChecked != null)
            throw new Exception("Limpiar la búsqueda debe recuperar el plegado y las selecciones originales.");
        Fold();
        Set("Proyecto · Todos (grupo)");
        Set("Agentes · Sin categorizar · gpt-b (grupo)");
        Click(dialog.ApplyButton);
        if (!cards[0].Active.Single().Sets.Single().ToHashSet().SetEquals([aws.FilePath, iam.FilePath, nested.FilePath]) ||
            !cards[1].Active.Single().Sets.Single().ToHashSet().SetEquals([aws.FilePath, loose.FilePath, nested.FilePath]))
            throw new Exception("Se mezclaron modelos, grupos o elementos ocultos al confirmar las skills.");

        var other = aws with { SourceLabel = "Otro", Group = "Otro", FilePath = "otro/SKILL.md", ContentHash = "e" };
        LabSelectionDialog.PickSkills(anchor, cards, null, [aws, iam, loose, nested, other], [], (_, apply) => apply());
        Layout();
        dialog = (LabSelectionDialog)layer.CurrentContent!;
        dialog.SearchBox.Text = "Otro";
        Layout();
        Set("Otro · gpt-b (grupo)");
        if (dialog.ApplyButton.IsEnabled || !dialog.Status.Text.Contains("aws-compute"))
            throw new Exception("El selector aceptó dos versiones distintas de la misma skill en un modelo.");
        dialog.SearchBox.Text = "Agentes";
        Layout();
        Set("aws-compute · Agentes · AWS · gpt-b");
        if (!dialog.ApplyButton.IsEnabled)
            throw new Exception("Dos modelos deben poder usar versiones distintas de una skill.");
        Click(dialog.CancelButton);
    }

    private static void CheckPicker()
    {
        var a = new SkillOption("Probar", "pruebas/SKILL.md", "a", "Local", "Código");
        var b = new SkillOption("Revisar", "revisar/SKILL.md", "b", "Local", "Código");
        var c = new SkillOption("Diseñar", "ui/SKILL.md", "c", "Local", "Interfaz");
        var picker = new SkillPickerDialog("Skills", [a, b, c, c], []);
        Program.Layout(picker.Backdrop, 800, 620);
        var skill = Program.Descendants<CheckBox>(picker.SkillsGrid).First();
        Toggle(skill);
        if (picker.SelectedSkills.Length != 1 || picker.SelectionCount.Text != "1 skill")
            throw new Exception("Seleccionar una skill debe actualizar el contador incluso con automatización de accesibilidad.");
        var group = Program.Descendants<Button>(picker.SkillsGrid)
            .Single(b => AutomationProperties.GetName(b) == "Usar grupo Local · Código");
        Click(group);
        if (!picker.SelectedSkills.SequenceEqual([a, b]))
            throw new Exception("El selector de grupo debe actuar solo sobre las skills del grupo.");
        picker.SearchBox.Text = "Interfaz";
        Click(picker.ToggleVisibleButton);
        if (!picker.SelectedSkills.SequenceEqual([a, b, c]))
            throw new Exception("Las rutas repetidas en el catálogo deben usarse una sola vez.");
        Click(picker.ToggleVisibleButton);
        picker.SearchBox.Clear();
        if (picker.SelectedSkills.Length != 2 || picker.SkillsGrid.Items.Count != 2 ||
            picker.SelectionCount.Text != "2 skills")
            throw new Exception("El filtro perdió las skills elegidas o se duplicó una ruta.");
        Click(picker.ClearAllSelectedButton);
        if (picker.SelectedSkills.Length != 0)
            throw new Exception("Limpiar la selección debe volver al modo sin skills.");
        picker.Close();

        var single = new SkillPickerDialog("Skills", [a, b], [a.FilePath]);
        if (!single.ApplyButton.IsEnabled || !single.SelectedSkills.SequenceEqual([a]))
            throw new Exception("Editar una sola variante debe conservar las skills sin ofrecer una comparación.");
        single.Close();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Toggle(CheckBox level)
    {
        var peer = new CheckBoxAutomationPeer(level);
        ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)!).Toggle();
    }
}

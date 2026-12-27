using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class MatrixPickerChecks
{
    private static VersusOption Option(string model, string effort, ProviderKind provider = ProviderKind.Codex) =>
        new($"{provider}.{model}.{effort}", provider, "family", "Family", model, effort, effort);

    internal static void Run()
    {
        var low = Option("gpt-a", "low");
        var high = Option("gpt-a", "high");
        var gemini = Option("gemini-x", "high", ProviderKind.Antigravity);
        var claude = Option("claude-x", "high", ProviderKind.Antigravity);
        VersusOption[] options = [high, low, low, Option("gpt-b", "low"), Option("gpt-c", "low"), gemini, claude];
        var matrix = new BenchmarkConfigurations();
        matrix.Update(options, [new(low, [])], 4, copies: false, locked: false);
        Program.Layout(matrix.SkillsPanel, 320, 100);
        Program.Layout(matrix, 480, 720);
        var levels = Program.Descendants<CheckBox>(matrix).Where(c => c.Tag is VersusOption).ToArray();
        if (levels.Length != 6 || levels.Any(c => c.ActualWidth < 1 || AutomationProperties.GetName(c).Length == 0))
            throw new Exception("Cada esfuerzo disponible debe tener una única casilla visible y accesible.");
        if (!Program.Descendants<TextBlock>(matrix).Any(t => t.Text == "—"))
            throw new Exception("La matriz debe distinguir los niveles no disponibles.");

        CheckBalances(matrix);
        CheckVariants(matrix, options, low, high);
        CheckPicker();
    }

    private static void CheckBalances(BenchmarkConfigurations matrix)
    {
        var provider = ProviderKind.Antigravity;
        var windows = new[]
        {
            new { pool = "gemini", minutes = 300, usedPercent = 13 },
            new { pool = "claude_gpt", minutes = 10080, usedPercent = 81 },
        };
        var quota = JsonSerializer.SerializeToElement(new { quota = new { windows } });
        matrix.SetQuota(new(DateTimeOffset.UtcNow, quota, false, provider), provider);
        string[] Balances() => Program.Descendants<TextBlock>(matrix).Select(t => t.Text).Where(t => t.Contains('%')).ToArray();
        if (!Balances().Order().SequenceEqual(new[] { "19 % semanal", "87 % en 5 h" }))
            throw new Exception("Se mezclaron los saldos de Antigravity o se inventó una ventana.");
        matrix.SetQuota(null, provider);
        if (Balances().Length != 0)
            throw new Exception("Al perder la lectura quedaron saldos viejos en la matriz.");
    }

    private static void CheckVariants(BenchmarkConfigurations matrix, VersusOption[] options, VersusOption low, VersusOption high)
    {
        BenchmarkChoice[] selected = [new(low, [])];
        bool project = false;
        void Update() => matrix.Update(options, selected, 3, project, locked: false);
        matrix.Changed += next => { selected = next; Update(); };
        var level = Program.Descendants<CheckBox>(matrix).Single(c => Equals(c.Tag, high));
        const string path = "probar/SKILL.md";
        matrix.PickSkills = (_, _, _) => ([path], false);
        Click(matrix.ChooseSkills);
        Toggle(level);
        if (selected.Length != 2 || selected.Any(c => c.Compare || c.Skills is not [path]))
            throw new Exception("Las skills deben heredarse sin agregar corridas de comparación.");
        matrix.PickSkills = (_, _, _) => ([path], true);
        Click(matrix.ChooseSkills);
        if (!matrix.Comparing || selected.Length != 2 || selected.Any(c => !c.Compare))
            throw new Exception("La biblioteca espera una sola configuración por esfuerzo al comparar.");

        var copies = BenchmarkConfigurations.ForProject(selected);
        if (copies.Length != 4 || copies.Count(c => c.Skills.Length == 0) != 2 || copies.Any(c => c.Compare) ||
            !BenchmarkConfigurations.ForLibrary(copies).SequenceEqual(selected))
            throw new Exception("La comparación debe conservarse al cambiar de biblioteca a proyecto y volver.");
        project = true;
        selected = copies[..2];
        Update();
        if (!matrix.Comparing || level.IsEnabled || !AutomationProperties.GetHelpText(level).Contains("3 copias"))
            throw new Exception("Al comparar copias se debe bloquear el nivel adicional e indicar el límite.");
        matrix.PickSkills = (_, _, _) => ([path], false);
        Click(matrix.ChooseSkills);
        Toggle(level);
        matrix.PickSkills = (_, _, allowed) => allowed ? throw new Exception("No entran cuatro copias.") : null;
        Click(matrix.ChooseSkills);
        if (selected.Length != 2 || !matrix.ChooseSkills.IsEnabled || matrix.Comparing || level.ToolTip != null)
            throw new Exception("El límite de copias no debe impedir editar las skills sin comparación.");
        matrix.Update(options, copies, 1, project, locked: false);
        Toggle(level);
        if (selected.Length != 2 || selected.Any(c => c.Option != low))
            throw new Exception("Una selección importada debe poder reducirse aun si sigue superando el límite.");
        matrix.Update(options, selected, 3, project, locked: true);
        if (matrix.ChooseSkills.IsEnabled || level.IsEnabled)
            throw new Exception($"El bloqueo de la matriz dejó acciones activas. Skills {matrix.ChooseSkills.IsEnabled}, esfuerzo {level.IsEnabled}.");

        selected = [new(low, [path]), new(high, ["otra/SKILL.md"])];
        Update();
        var extra = Program.Descendants<CheckBox>(matrix).First(c => c.Tag is VersusOption && c.IsChecked == false);
        Toggle(extra);
        if (selected.Length != 3 || selected[0].Skills is not [path] || selected[1].Skills is not ["otra/SKILL.md"] ||
            selected[2].Skills.Length != 0)
            throw new Exception("Agregar otro modelo no puede cambiar las variantes personalizadas.");
    }

    private static void CheckPicker()
    {
        var a = new SkillOption("Probar", "pruebas/SKILL.md", "a", "Local", "Código");
        var b = new SkillOption("Revisar", "revisar/SKILL.md", "b", "Local", "Código");
        var c = new SkillOption("Diseñar", "ui/SKILL.md", "c", "Local", "Interfaz");
        var picker = new SkillPickerDialog("Skills", [a, b, c, c], [], compare: false, runs: 3);
        if (picker.CompareCheck.IsEnabled)
            throw new Exception("No se debe comparar sin skills elegidas.");
        Program.Layout(picker.Backdrop, 800, 620);
        var skill = Program.Descendants<CheckBox>(picker.SkillsGrid).First();
        Toggle(skill);
        if (picker.SelectedSkills.Length != 1 || !picker.CompareCheck.IsEnabled || picker.SelectionCount.Text != "1 skill · 3 corridas")
            throw new Exception("Seleccionar una skill debe habilitar la comparación incluso con automatización de accesibilidad.");
        var group = Program.Descendants<Button>(picker.SkillsGrid)
            .Single(b => AutomationProperties.GetName(b) == "Usar grupo Código");
        Click(group);
        if (!picker.SelectedSkills.SequenceEqual([a, b]))
            throw new Exception("El selector de grupo debe actuar solo sobre las skills del grupo.");
        picker.SearchBox.Text = "Interfaz";
        Click(picker.ToggleVisibleButton);
        if (!picker.SelectedSkills.SequenceEqual([a, b, c]))
            throw new Exception("Las rutas repetidas en el catálogo deben usarse una sola vez.");
        Click(picker.ToggleVisibleButton);
        Toggle(picker.CompareCheck);
        picker.SearchBox.Clear();
        if (!picker.Compare || picker.SelectedSkills.Length != 2 || picker.SkillsGrid.Items.Count != 2 ||
            picker.SelectionCount.Text != "2 skills · 6 corridas")
            throw new Exception("El filtro perdió las skills elegidas o se duplicó una ruta.");
        Click(picker.ClearAllSelectedButton);
        if (picker.Compare || picker.CompareCheck.IsEnabled || picker.SelectedSkills.Length != 0)
            throw new Exception("Limpiar la selección debe volver al modo sin skills.");
        picker.Close();

        var full = new SkillPickerDialog("Skills", [a, b], [a.FilePath], compare: true, canCompare: false, runs: 4);
        if (full.Compare || full.CompareCheck.IsEnabled || !full.ApplyButton.IsEnabled || !full.SelectedSkills.SequenceEqual([a]))
            throw new Exception("Sin lugar para comparar, todavía se deben poder configurar las skills.");
        full.Close();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Toggle(CheckBox level)
    {
        var peer = new CheckBoxAutomationPeer(level);
        ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)!).Toggle();
    }
}

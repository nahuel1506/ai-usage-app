using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;
using static BenchmarkGuideChecks;
using static Program;

internal static class LabModelCardChecks
{
    internal static void Run()
    {
        var view = new LabView();
        var layer = new ActivityDialogLayer { Children = { view } };
        var editor = new LabEditorController(view, new LabService(null!), new LabResultsView());
        var shared = new SkillOption("revisar", "revisar/SKILL.md", "a", "Proyecto", "Código");
        var local = new SkillOption("prototipar", "proto/SKILL.md", "b", "Local", "UX");
        SkillOption[] skills = [shared, local];
        VersusOption Codex(string effort) => new(effort, ProviderKind.Codex, "GPT", "GPT", "GPT Prueba", effort,
            QuotaLab.Core.Formatting.Formatters.EffortLabel(effort), "gpt-prueba");
        var high = Codex("high");
        var medium = Codex("medium");
        var persistent = Codex("persistent");
        VersusOption[] options = [medium, high, persistent, high];
        editor.LoadCatalog = (_, _) => Task.FromResult((options, skills, ""));
        void Layout(double width = 1024) => Program.Layout(layer, width, 780);
        void Click(Button action) => ClickAndLayout(layer, action);
        Layout();
        Click(view.Models.RefreshButton);
        if (view.Models.CandidatesPanel.Items.Count != 1)
            throw new Exception("Varios esfuerzos del mismo modelo deben ocupar una única tarjeta.");

        CheckBox Level(string key) => Descendants<CheckBox>(view.Models.CandidatesPanel)
            .Single(c => c.Tag is VersusOption option && option.Key == key);
        LabCandidateRow Row(int index = 0) => Descendants<LabCandidateRow>(view.Models.CandidatesPanel).ElementAt(index);
        T Dialog<T>(string name) where T : FrameworkElement =>
            Descendants<T>(layer.CurrentContent!).Single(c => c.Name == name || AutomationProperties.GetName(c) == name);
        void Select(string name) => Toggle(Dialog<CheckBox>(name));
        void Apply() => Click(Dialog<Button>("ApplyButton"));

        if (editor.ReadCandidates() is not [{ Effort: "high" }] ||
            Descendants<CheckBox>(Row()).Count() != 3 || view.Models.AddButton.IsEnabled)
            throw new Exception("La tarjeta debe comenzar en Alto y mostrar cada esfuerzo real una sola vez.");
        Toggle(Level("persistent"));
        Toggle(Level("medium"));
        if (editor.ReadCandidates() is not [{ Effort: "medium" }, { Effort: "high" }, { Effort: "persistent" }] ||
            !editor.CurrentChoices().Select(c => c.Option).SequenceEqual([medium, high, persistent]))
            throw new Exception("Cada nivel, incluido Persistente, debe crear una ejecución en orden de esfuerzo.");
        foreach (var key in new[] { "medium", "high", "persistent" }) Toggle(Level(key));
        Click(view.Models.RefreshButton);
        if (editor.ExecutionCount != 0 || editor.ModelCount != 1 || view.StartButton.IsEnabled ||
            editor.CandidateError?.Contains(high.Model) != true || editor.LibraryChoices() != null)
            throw new Exception("Actualizar el catálogo reactivó un nivel desmarcado o permitió empezar sin esfuerzo.");
        Toggle(Level("high"));

        var gemini = new VersusOption("gem-hi", ProviderKind.Antigravity, "gem", "Gemini", "Gemini Prueba",
            "high", "Alto", "gemini-h", "gemini");
        var geminiLow = gemini with { Key = "gem-lo", EffortRaw = "low", EffortLabel = "Bajo", VariantId = "gemini-l" };
        var claude = new VersusOption("cl", ProviderKind.ClaudeCode, "claude", "Claude", "Claude Prueba", "low", "Bajo", "claude");
        options = [.. options, gemini, geminiLow, claude];
        Click(view.Models.RefreshButton);
        Click(view.Models.SkillsButton);
        Select("revisar · Todos");
        Apply();
        Click(view.Models.AddButton);
        if (Dialog<CheckBox>(high.Model).IsEnabled || Dialog<CheckBox>(high.Model).IsChecked != true ||
            Dialog<Button>("ApplyButton").IsEnabled)
            throw new Exception("El selector permitió volver a agregar un modelo existente.");
        Select(gemini.Model);
        Select(claude.Model);
        Click(Dialog<Button>("CancelButton"));
        if (editor.ModelCount != 1) throw new Exception("Cancelar agregó modelos.");
        Click(view.Models.AddButton);
        Select(gemini.Model);
        Apply();
        Toggle(Level("gem-lo"));
        if (editor.ModelCount != 2 || editor.ReadCandidates() is not [_, { Model: "gemini-l" }, { Model: "gemini-h" }] ||
            editor.ReadCandidates().Any(c => !(c.Skills ?? []).SequenceEqual([shared.FilePath])))
            throw new Exception("Se perdió la variante por nivel, su orden o la herencia de skills comunes.");
        Click(Row(1).PickSkillsButton);
        Select("prototipar · Gemini Prueba");
        var search = Dialog<TextBox>("SearchBox");
        search.Text = "revisar";
        Layout();
        if (Descendants<CheckBox>(layer.CurrentContent!).Any(c =>
            AutomationProperties.GetName(c).Contains("prototipar") && c.Visibility == Visibility.Visible))
            throw new Exception("La matriz de skills no filtró la búsqueda.");
        Apply();
        if (editor.CommonSkillCount != 1 || editor.ReadCandidates()[0].Skills?.Length != 1 ||
            editor.ReadCandidates().Skip(1).Any(c => !(c.Skills ?? []).SequenceEqual([shared.FilePath, local.FilePath])))
            throw new Exception("Editar una columna debe conservar los cambios filtrados y aplicarlos a todos sus esfuerzos.");
        Click(view.Models.SkillsButton);
        if (Dialog<CheckBox>("prototipar · Todos").IsChecked is not null)
            throw new Exception("Las skills parcialmente compartidas deben distinguirse.");
        Select("prototipar · Todos");
        Click(Dialog<Button>("CancelButton"));
        if (editor.CommonSkillCount != 1) throw new Exception("Cancelar la matriz cambió las skills.");
        Click(Row(1).ModelButton);
        if (Dialog<Button>(high.Model).IsEnabled) throw new Exception("Cambiar modelo permitió duplicar una tarjeta.");
        Click(Dialog<Button>(claude.Model));
        if (editor.ReadCandidates() is not [_, { Provider: "Claude", Effort: "low", Skills.Length: 2 }])
            throw new Exception("Al cambiar de modelo deben conservarse sus skills y solo los niveles compatibles.");
        var veryHigh = claude with { Key = "cl-xhigh", EffortRaw = "xhigh", EffortLabel = QuotaLab.Core.Formatting.Formatters.EffortLabel("xhigh") };
        var maximum = claude with { Key = "cl-max", EffortRaw = "max", EffortLabel = QuotaLab.Core.Formatting.Formatters.EffortLabel("max") };
        options = [.. options, maximum, veryHigh];
        Click(view.Models.RefreshButton);
        Toggle(Level(maximum.Key));
        Toggle(Level(veryHigh.Key));
        if (veryHigh.EffortLabel != "Muy alto" || maximum.EffortLabel != "Máximo" ||
            editor.ReadCandidates() is not [_, { Effort: "low" }, { Provider: "Claude", Effort: "xhigh" }, { Provider: "Claude", Effort: "max" }])
            throw new Exception("Claude Code debe permitir seleccionar Muy alto y Máximo como ejecuciones separadas.");
        Click(Row(1).RemoveButton);
        if (editor.ModelCount != 1 || editor.CurrentChoices() is not [{ Option.Provider: ProviderKind.Codex }])
            throw new Exception("No se quitó la tarjeta correcta.");

        var comparison = new BenchmarkChoice(high, [shared.FilePath], true);
        editor.BeginEditor([comparison]);
        Click(view.Models.RefreshButton);
        if (editor.ModelCount != 1 || editor.ReadCandidates() is not [{ Skills.Length: 0 }, { Skills.Length: 1 }] ||
            editor.LibraryChoices() is not [{ Compare: true, Skills.Length: 1 }])
            throw new Exception("Se perdió la comparación con y sin skills al pasar por el editor.");
        if (editor.CommonSkillCount != 1)
            throw new Exception("El contador de skills seleccionadas debería coincidir con la matriz al comparar con y sin ellas.");
        Toggle(Level("medium"));
        if (editor.ExecutionCount != 4) throw new Exception("Un nivel nuevo perdió la comparación con y sin skills.");
        editor.BeginEditor([new(high, [shared.FilePath]), new(medium, [local.FilePath]), new(high, [local.FilePath])]);
        Click(view.Models.RefreshButton);
        var restored = editor.ReadCandidates();
        if (restored.Length != 3 || !restored.Select(c => c.Skills!.Single()).SequenceEqual([local.FilePath, shared.FilePath, local.FilePath]))
            throw new Exception("Se mezclaron o descartaron combinaciones con skills diferentes al restaurar.");
        var pending = new TaskCompletionSource<SkillOption[]>();
        editor.DiscoverProjectSkills = _ => pending.Task;
        editor.ChangeProject("un-proyecto");
        if (editor.CandidateError == null || view.SaveButton.IsEnabled || view.Models.SkillsButton.IsEnabled)
            throw new Exception("Se aceptaron skills de otra carpeta antes de terminar la búsqueda.");
        editor.DiscoverProjectSkills = _ => Task.FromException<SkillOption[]>(new UnauthorizedAccessException());
        editor.ChangeProject("otro-proyecto");
        if (editor.CandidateError?.Contains("no están disponibles") != true)
            throw new Exception("Si falla la búsqueda, las skills de otra carpeta no son válidas.");
        pending.SetResult(skills);
        Layout();
        if (editor.CandidateError == null)
            throw new Exception("Una respuesta tardía volvió a habilitar las skills del proyecto anterior.");
        editor.DiscoverProjectSkills = null;
        skills = [local];
        Click(view.Models.RefreshButton);
        if (view.Message.Text.Contains("No se pudieron cargar las skills"))
            throw new Exception("Actualizar correctamente el catálogo debe retirar el aviso de carga de skills.");
        if (editor.CandidateError?.Contains("no están disponibles") != true || editor.LibraryChoices() != null)
            throw new Exception("Se aceptó un borrador con una skill que dejó de estar disponible.");
        skills = [shared, local];
        Click(view.Models.RefreshButton);
        if (editor.ReadCandidates()[1].Skills?.Single() != shared.FilePath)
            throw new Exception("Se descartó una skill mientras no estaba disponible.");
        Click(view.Models.SkillsButton);
        Apply();
        if (!editor.ReadCandidates().Select(c => c.Skills!.Single()).SequenceEqual([local.FilePath, shared.FilePath, local.FilePath]))
            throw new Exception("Abrir y confirmar la matriz descartó diferencias del borrador.");
        editor.BeginEditor([new(high, [shared.FilePath]), new(high, [shared.FilePath])]);
        Layout();
        Click(view.Models.SkillsButton);
        Click(Dialog<Button>("Quitar variante GPT Prueba · 2"));
        Apply();
        if (editor.ReadCandidates() is not [{ Effort: "high", Skills.Length: 1 }])
            throw new Exception("No se pudo corregir una variante repetida en la matriz.");
        Click(view.Models.SkillsButton);
        Toggle(Dialog<CheckBox>("CompareCheck"));
        Apply();
        if (editor.ReadCandidates() is not [{ Skills.Length: 0 }, { Skills.Length: 1 }])
            throw new Exception("La matriz no creó una copia de referencia sin skills.");
        editor.BeginEditor([new(high, ["retirada/SKILL.md"])]);
        Layout();
        Click(view.Models.SkillsButton);
        Select("retirada (no disponible) · Todos");
        Apply();
        if (editor.ReadCandidates() is not [{ Skills.Length: 0 }])
            throw new Exception("No se pudo retirar una skill ausente sin cambiar el modelo.");
        editor.BeginEditor([new(high, [local.FilePath])]);
        Layout();
        Click(Row().ModelButton);
        Click(Dialog<Button>(claude.Model));
        if (editor.ExecutionCount != 0 || editor.CandidateError?.Contains(claude.Model) != true)
            throw new Exception("Una sustitución sin niveles compatibles eligió otro esfuerzo por su cuenta.");
        Toggle(Level(claude.Key));
        if (editor.ReadCandidates().Single().Skills?.Single() != local.FilePath)
            throw new Exception("Una sustitución sin niveles compatibles descartó las skills.");
        options = [high];
        Click(view.Models.RefreshButton);
        editor.BeginEditor([new(gemini, [shared.FilePath]), new(geminiLow, [local.FilePath])]);
        if (editor.CandidateError == null) throw new Exception("Se aceptaron esfuerzos de un proveedor ausente.");
        options = [high, gemini, geminiLow, claude];
        Click(view.Models.RefreshButton);
        if (editor.ModelCount != 1 || editor.ReadCandidates() is not [{ Model: "gemini-l" }, { Model: "gemini-h" }] ||
            editor.ReadCandidates()[0].Skills?.Single() != local.FilePath)
            throw new Exception("Al recuperar el catálogo quedaron dos tarjetas para el mismo modelo.");
        var routed = claude with { Key = "agy-claude", VariantId = "agy-claude", Provider = ProviderKind.Antigravity, Pool = "claude_gpt" };
        options = [claude, routed];
        editor.BeginEditor([new(claude, []), new(routed, [])]);
        Click(view.Models.RefreshButton);
        Click(view.Models.SkillsButton);
        Select("revisar · Claude Prueba · Antigravity");
        Apply();
        if (editor.ReadCandidates() is not [{ Provider: "Claude", Skills.Length: 0 }, { Provider: "Antigravity", Skills.Length: 1 }])
            throw new Exception("Dos proveedores del mismo modelo deben poder distinguirse en la matriz.");
        options = [high, gemini];
        Click(view.Models.RefreshButton);
        editor.BeginEditor([new(high, []), new(high, [])]);
        if (editor.CandidateError?.Contains("idénticas") != true)
            throw new Exception("Las configuraciones duplicadas deben impedir el inicio.");

        editor.BeginEditor([new(high, [])]);
        options = [gemini];
        Click(view.Models.RefreshButton);
        if (editor.CandidateError?.Contains("disponible") != true || editor.LibraryChoices() != null)
            throw new Exception("Un modelo retirado fue reemplazado automáticamente.");
        options = [.. new[] { "none", "minimal", "low", "medium", "high", "xhigh", "max", "ultra", "persistent" }.Select(Codex), gemini];
        Click(view.Models.RefreshButton);
        editor.BeginEditor(options.Take(8).Select(o => new BenchmarkChoice(o, [])).ToArray());
        Layout();
        if (editor.ExecutionCount != 8 || !Level("persistent").IsEnabled || !view.Models.AddButton.IsEnabled)
            throw new Exception("Con ocho ejecuciones todavía se deben poder agregar modelos y esfuerzos.");
        Toggle(Level("persistent"));
        Click(view.Models.AddButton);
        Select(gemini.Model);
        Apply();
        if (editor.ExecutionCount != 10 || editor.CandidateError != null)
            throw new Exception("No se pudo iniciar una selección de diez ejecuciones distintas.");
        Click(view.Models.SkillsButton);
        Select("revisar · Todos");
        Toggle(Dialog<CheckBox>("CompareCheck"));
        if (!Dialog<Button>("ApplyButton").IsEnabled)
            throw new Exception("La comparación con y sin skills debe admitir más de ocho copias.");
        Apply();
        if (editor.ExecutionCount != 20 || editor.CandidateError != null || editor.LibraryChoices()?.Length != 10)
            throw new Exception("Al comparar las skills se perdieron ejecuciones o configuraciones.");
        editor.BeginEditor(options.Select(o => new BenchmarkChoice(o, [])).ToArray());
        Layout();
        if (editor.ReadCandidates().Length != 10 || editor.CandidateError != null)
            throw new Exception("Al recuperar la selección de Biblioteca se truncaron las ejecuciones.");

        editor.SetQuota(new QuotaSample(DateTimeOffset.Now, JsonSerializer.SerializeToElement(new
        {
            quota = new { windows = new[] {
                new { pool = "gemini", minutes = 10080, usedPercent = 22 },
                new { pool = "claude_gpt", minutes = 300, usedPercent = 17 }
            } }
        }), true, ProviderKind.Antigravity), ProviderKind.Antigravity);
        Layout();
        if (Descendants<ProgressBar>(Row(1)).ToArray() is not [{ Value: 78 }] || Descendants<ProgressBar>(Row()).Any())
            throw new Exception("Una tarjeta debe mostrar solo el saldo de su propio proveedor y grupo.");
        editor.SetQuota(null, ProviderKind.Antigravity);
        Layout();
        if (Descendants<ProgressBar>(Row(1)).Any()) throw new Exception("Quedó un saldo obsoleto al desconectar el proveedor.");

        var plan = new LabProjectPlan(Enumerable.Range(1, 28)
            .Select(i => new BenchmarkChoice(high with { Model = $"Modelo {i}" }, [])).ToArray(), false, null, rounds: 25);
        Program.Layout(plan, 760, 2000);
        var folders = Descendants<TextBlock>(plan).Select(t => t.Text).Where(t => t.EndsWith('\\')).ToArray();
        if (folders.Length != 28 || folders[8] != @"I\" || folders[25] != @"Z\" ||
            folders[26] != @"27\" || folders[27] != @"28\" || folders.Distinct().Count() != 28)
            throw new Exception("Cada copia debe tener una carpeta distinta y válida después de la H y de la Z.");
        Click(plan.NextRound);
        Program.Layout(plan, 760, 2000);
        var second = Descendants<TextBlock>(plan).Select(t => t.Text).Where(t => t.EndsWith('\\')).ToArray();
        if (plan.RoundLabel.Text != "Ronda 2 de 25" || second.Length != 28 || second[0] != @"29\" || second[^1] != @"56\")
            throw new Exception("El plan debe mostrar las carpetas de una sola ronda y respetar su numeración global.");
        if (folders.Any(f => !BenchmarkSlot.IsValid(f[..^1])) ||
            new[] { "", "a", "AA", "1", "26", "027", "+27", "27 ", "27.", "2147483648", @"..\A", "base", "Original" }
                .Any(BenchmarkSlot.IsValid))
            throw new Exception("El identificador de una copia debe ser canónico y nunca una ruta.");
    }
}

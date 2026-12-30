using System.IO;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class ProjectWorkflowChecks
{
    internal static void Run(string dataDir)
    {
        var source = Directory.CreateDirectory(Path.Combine(dataDir, "uno", "Rentora")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(dataDir, "dos", "Rentora")).FullName;
        var service = new LabService(null!);
        var defaultSource = Path.GetDirectoryName(service.DefaultCopiesBaseDir)!;
        try
        {
            service.ValidateCopiesDirectory(service.DefaultCopiesBaseDir, defaultSource, "");
            throw new Exception("El destino predeterminado no puede escribir en el proyecto.");
        }
        catch (InvalidOperationException) { }
        try
        {
            service.ValidateCopiesDirectory(Path.Combine(source, "copias"), source, "");
            throw new Exception("Un destino personalizado no puede escribir en el proyecto.");
        }
        catch (InvalidOperationException) { }
        service.ValidateCopiesDirectory(service.DefaultCopiesBaseDir, Path.Combine(service.DefaultCopiesBaseDir, "prueba", "A"), "");
        service.SaveCommonRules(source, ["Conservá las pruebas."]);
        service.SaveProjectRules(source, ["Mantené la API."]);
        service.SaveProjectRules(other, ["Usá la nueva API."]);
        var view = new LabView();
        var layer = new ActivityDialogLayer();
        layer.Children.Add(view);
        var editor = new LabEditorController(view, service, new LabResultsView());
        var medium = new VersusOption("1", ProviderKind.Codex, "gpt", "GPT", "GPT de prueba", "medium", "Medio", "gpt-test");
        var high = medium with { Key = "2", EffortRaw = "high", EffortLabel = "Alto" };
        var third = new VersusOption("3", ProviderKind.ClaudeCode, "claude", "Claude", "Claude de prueba", "high", "Alto", "claude-test");
        editor.LoadCatalog = (_, _) => Task.FromResult<(VersusOption[], SkillOption[], string)>(([medium, high, third], [], ""));
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Layout(layer, 1024, 790);
        }
        T Dialog<T>(string name) where T : FrameworkElement =>
            Program.Descendants<T>(layer.CurrentContent ?? throw new Exception("Falta el diálogo del proyecto.")).Single(x => x.Name == name);
        editor.BeginEditor([new(medium, []), new(high, []), new(third, [])]);
        Click(view.Models.RefreshButton);
        if (view.LoadButton.Visibility != Visibility.Collapsed)
            throw new Exception("No debe ofrecerse un selector de borradores vacío.");
        Click(view.RulesPanel.TemplatesButton);
        if (layer.CurrentContent is not LabRulesDialog)
            throw new Exception("La gestión de plantillas debe estar junto a las reglas.");
        layer.Close();
        editor.ChangeProject(source);
        view.Prompt.Text = "Agregá un filtro.";
        Program.Layout(layer, 1024, 790);
        if (view.Models.CandidatesPanel.Items.Count != 2 || view.SummaryCount.Text != "2 modelos · 3 copias aisladas" ||
            view.StartButton.Content as string != "Iniciar 3 ejecuciones" || view.SourceBox.Text != source ||
            view.BasePicker.SelectedIndex != 1 || view.ExecutionPicker.TimeoutBox.Text != "0")
            throw new Exception("Dos niveles del mismo modelo y otro modelo deben producir tres copias sin límite.");
        Click(view.PreviewMessageButton);
        var message = Dialog<TextBox>("FullMessage").Text;
        if (!message.Contains("Conservá las pruebas.") || !message.Contains("Mantené la API.") ||
            !message.EndsWith(view.Prompt.Text) || message.Contains(source))
            throw new Exception("La vista previa no corresponde a la carpeta, las reglas y la consigna.");
        layer.Close();
        Click(view.CopiesButton);
        if (Dialog<ItemsControl>("PlanRows").Items.Count != 3 ||
            !Program.Descendants<TextBlock>(layer.CurrentContent!).Any(x => x.Text == source))
            throw new Exception("El detalle de copias no representa el plan real.");
        layer.Close();
        view.Blind.IsChecked = true;
        Click(view.CopiesButton);
        if (Program.Descendants<TextBlock>(layer.CurrentContent!).Count(x => x.Text == "Por sortear") != 3)
            throw new Exception("El plan anticipó el orden de una votación a ciegas.");
        layer.Close();
        Click(view.CriteriaButton);
        Dialog<TextBox>("CriterionName").Text = "Criterio privado";
        Click(Dialog<Button>("ConfirmButton"));
        Click(view.SaveButton);
        if (view.LoadButton.Visibility != Visibility.Visible || view.SaveButton.Content as string != "Guardar cambios")
            throw new Exception("El primer guardado debe habilitar Borradores e identificar las actualizaciones.");
        var saved = new LabService(null!).Templates().Single();
        if (saved.Message.Replace("\r\n", "\n") != message.Replace("\r\n", "\n") ||
            saved.Candidates.Length != 3 || saved.Criteria is not [{ Name: "Criterio privado" }] ||
            saved.Message.Contains("privado") || !saved.Blind || saved.Prompt != view.Prompt.Text)
            throw new Exception("El borrador no representa el mensaje previsualizado y sus tres ejecuciones.");
        editor.ImportProject(saved with { Mode = "session", Tests = "npm test", Setup = "no copiar", HiddenDir = "privado" });
        if (view.LegacyNotice.Visibility != Visibility.Visible)
            throw new Exception("Falta el aviso para una prueba con comandos anteriores.");
        view.ExecutionPicker.TimePreset.SelectedValue = "120";
        editor.ChangeProject(other);
        try
        {
            service.SaveTemplate(saved with { Source = other }, originalName: null);
            throw new Exception("Se reemplazó el borrador de otra carpeta con una consigna del mismo nombre.");
        }
        catch (InvalidOperationException) { }
        service.SaveTemplate(saved with { Name = "Otro título", Source = Path.Combine(source, ".") }, originalName: saved.Name);
        if (new LabService(null!).Templates().Single().Name != "Otro título")
            throw new Exception("Cambiar el título generó un duplicado.");
        if (view.LegacyNotice.Visibility == Visibility.Visible || view.ExecutionPicker.TimeoutBox.Text != "120" ||
            view.Prompt.Text != saved.Prompt || editor.ExecutionCount != 3 || view.RulesPanel.ApplyTo(new()).ProjectRules is not ["Usá la nueva API."])
            throw new Exception("Cambiar de carpeta debe conservar modelos y consigna sin arrastrar comandos ni reglas.");
        editor.ImportProject(saved);
        if (view.ExecutionPicker.TimeoutBox.Text != "0" || view.RulesPanel.ApplyTo(new()).ProjectRules is not ["Mantené la API."] ||
            view.ProjectNameLabel.Text != "Rentora")
            throw new Exception("No se recuperaron las reglas de la prueba original.");
        if (Directory.EnumerateFileSystemEntries(source).Any() || Directory.EnumerateFileSystemEntries(other).Any())
            throw new Exception("La configuración escribió en la carpeta elegida.");
        Click(view.LoadButton);
        Click(Program.Descendants<Button>(layer.CurrentContent!).Single(b => b.DataContext is LabSavedEntry));
        Click(view.LoadButton);
        Click(Program.Descendants<Button>(layer.CurrentContent!).Single(b => b.Content as string == "Guardar como…"));
        Program.Descendants<TextBox>(layer.CurrentContent!).Single().Text = "Segunda versión";
        Click(Program.Descendants<Button>(layer.CurrentContent!).Single(b => b.Content as string == "Guardar una copia"));
        if (!service.Templates().Select(s => s.Name).SequenceEqual(["Segunda versión", "Otro título"]))
            throw new Exception("Guardar una copia debe conservar el borrador original.");
        editor.ChangeProject(other);
        if (view.SaveButton.Content as string != "Guardar borrador" || editor.ExperimentName != saved.Prompt)
            throw new Exception("Otra carpeta no debe seguir editando el borrador anterior.");
        editor.ImportProject(saved with
        {
            Mode = "controlled", ParentId = "anterior", ParentSlot = "A",
            ProjectRules = ["Regla histórica."], CopiesDir = Path.Combine(dataDir, "destino anterior")
        });
        editor.NewProject(source, "Prueba personalizada", "Creá una pantalla de inicio.");
        editor.BeginEditor([new(third, [])]);
        if (view.Prompt.Text != "Creá una pantalla de inicio." || editor.ExperimentName != "Prueba personalizada" ||
            view.BasePicker.SelectedIndex != 1 || view.BaseHint.Visibility == Visibility.Visible ||
            view.Blind.IsChecked != false || view.CriteriaLabel.Text != "Agregar criterios" ||
            view.LegacyNotice.Visibility == Visibility.Visible || editor.ExecutionCount != 1 ||
            view.RulesPanel.ApplyTo(new()).ProjectRules is not ["Mantené la API."])
            throw new Exception("Llevar una consigna de Biblioteca debe partir de los archivos y reglas actuales, incluso en una carpeta vacía.");
        Click(view.CopiesButton);
        if (Dialog<TextBlock>("Destination").Text != service.DefaultCopiesBaseDir)
            throw new Exception("Una nueva prueba no debe enviar archivos al destino privado de un borrador anterior.");
        layer.Close();
        File.Delete(Path.Combine(dataDir, "laboratory", "templates.json"));
        service.SaveCommonRules(source, []);
        service.SaveProjectRules(source, []);
        service.SaveProjectRules(other, []);
        Console.WriteLine("OK · Tres ejecuciones, reglas por carpeta, consigna, criterios privados y plan de copias.");
    }
}

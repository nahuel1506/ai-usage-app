using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class ProjectPreparationChecks
{
    internal static void Run()
    {
        var view = new LabView();
        var editor = new LabEditorController(view, new LabService(null!), new LabResultsView());
        Program.Layout(view, 1024, 700);
        foreach (var removed in new[] { "Delivery", "AdvancedConfigurations", "Configurations", "EvaluationMode",
                     "ProjectTests", "DockerOptions", "HiddenCommand", "AutomatedChecks", "EnableCopies" })
            if (view.FindName(removed) != null)
                throw new Exception("Mi proyecto todavía muestra el flujo anterior de " + removed);
        foreach (var name in new[] { "RulesPanel", "PreviewMessageButton", "CopiesButton", "CriteriaButton" })
            if (view.FindName(name) is not FrameworkElement { Visibility: Visibility.Visible })
                throw new Exception("Falta el acceso directo a " + name);
        if (view.FindName("HeaderTools") != null || view.LoadButton.Content as string != "Borradores" ||
            view.SaveButton.Content as string != "Guardar borrador")
            throw new Exception("Guardar y abrir borradores deben ser acciones con texto junto a la consigna.");
        var library = new BenchmarkRunTabView();
        if (library.FindName("VersusParallelCheck") != null || library.FindName("ExecutionPicker") is not UserControl picker ||
            view.FindName("ExecutionPicker") is not UserControl projectPicker || picker.GetType() != projectPicker.GetType())
            throw new Exception("Biblioteca y Mi proyecto deben ofrecer el mismo selector de ejecución.");
        CheckExecution(library.ExecutionPicker);
        var optionForCard = new VersusOption("one", ProviderKind.Codex, "gpt", "GPT", "Ejemplo", "high", "Alto", "modelo");
        library.LibraryModels.Update([optionForCard], [new(optionForCard, [])], false);
        foreach (var width in new[] { 1490, 1024, 740, 560, 420 })
        {
            Program.Layout(view, width, 700);
            Program.Layout(library, width, 700);
            var top = view.Models.TranslatePoint(new(), view).Y;
            var origin = library.Configurations.TranslatePoint(new(), library);
            var card = Program.Descendants<LabCandidateRow>(library).SingleOrDefault();
            if (width >= 740 && card is { ActualHeight: > 140 })
                throw new Exception("Una tarjeta de un solo esfuerzo debe dejar espacio para la prueba y los ajustes.");
            if (Math.Abs(top - origin.Y) > 1 || Math.Abs(origin.X - view.Models.TranslatePoint(new(), view).X) > 10 ||
                card == null || card.TranslatePoint(new(), library).Y <= origin.Y ||
                card.TranslatePoint(new(), library).Y >= library.BenchmarkQueuePanel.TranslatePoint(new(), library).Y)
                throw new Exception($"Ambas preparaciones deben empezar con las tarjetas de modelos alineadas a {width} px.");
            var models = view.Models.CandidatesPanel.TranslatePoint(new(), view).Y;
            var folder = view.ProjectButton.TranslatePoint(new(), view).Y;
            var prompt = view.Prompt.TranslatePoint(new(), view).Y;
            var rules = view.RulesPanel.TranslatePoint(new(), view).Y;
            if (view.SaveButton.TranslatePoint(new(), view).Y < folder ||
                view.SaveButton.TranslatePoint(new(view.SaveButton.ActualWidth, 0), view).X > width + 1)
                throw new Exception("Las acciones de la consigna se cortaron o invadieron la navegación.");
            if (!(top < models && models < folder && folder < prompt && prompt < rules) || view.StartButton.IsEnabled ||
                view.StartButton.TranslatePoint(new(view.StartButton.ActualWidth, view.StartButton.ActualHeight), view).X > width + 1)
                throw new Exception("La ficha debe ordenar modelos, carpeta, consigna y reglas, con el inicio visible y bloqueado.");
        }
        var option = new VersusOption("a", ProviderKind.Codex, "gpt", "GPT", "Ejemplo", "low", "Bajo", "modelo");
        var claude = new VersusOption("b", ProviderKind.ClaudeCode, "claude", "Claude", "Claude", "low", "Bajo", "claude");
        var gemini = new VersusOption("c", ProviderKind.Antigravity, "gemini", "Gemini", "Gemini", "low", "Bajo", "gemini", "gemini");
        var otherPool = new VersusOption("d", ProviderKind.Antigravity, "gpt", "GPT", "GPT", "low", "Bajo", "gpt", "claude_gpt");
        var skill = new SkillOption("Diseñar", "d/SKILL.md", "hash", "Local", "Diseño");
        editor.LoadCatalog = (_, _) => Task.FromResult<(VersusOption[], SkillOption[], string)>(([option, claude, gemini, otherPool], [skill], ""));
        view.Prompt.Text = "Borrador compartido";
        editor.BeginEditor([new(option, [skill.FilePath], true)]);
        view.Models.RefreshButton.RaiseEvent(new(Button.ClickEvent));
        if (editor.ExecutionCount != 2 ||
            editor.LibraryChoices() is not [{ Compare: true, Skills: [var path] }] || path != skill.FilePath)
            throw new Exception("Se perdió una variante al entrar desde Biblioteca antes de cargar el catálogo.");
        view.ExecutionPicker.Mode.SelectedItem = view.ExecutionPicker.ParallelOption;
        if (view.ExecutionPicker.Parallelism != 2 || !view.ExecutionPicker.Notice.Text.Contains("Cuota compartida") ||
            !view.ExecutionPicker.Notice.Text.Contains("resultados") || !view.ExecutionPicker.Notice.Text.Contains("API"))
            throw new Exception("Las variantes con y sin skills del mismo modelo comparten el consumo simultáneo.");
        editor.BeginEditor([new(option, []), new(claude, []), new(gemini, []), new(otherPool, [])]);
        view.ExecutionPicker.Limit.SelectedValue = 3;
        if (view.ExecutionPicker.Notice.Text.Contains("Cuota compartida") || view.ExecutionPicker.Parallelism != 3 ||
            !view.SummaryCount.Text.Contains("3 a la vez"))
            throw new Exception("Cuatro grupos de cuota independientes deben admitir tres a la vez sin advertencias.");
        CheckPickerLayout(view, view.ExecutionPicker, view.ExecutionPicker.RoundsIncBtn);
        CheckPickerLayout(library, library.ExecutionPicker, library.ExecutionPicker.RoundsIncBtn);
        editor.BeginEditor([]);
        if (editor.LibraryChoices() is not [] || view.Prompt.Text != "Borrador compartido")
            throw new Exception("Limpiar los modelos no debe descartar la consigna ni restaurar opciones predeterminadas.");
        editor.BeginEditor([new(option, ["retirada/SKILL.md"])]);
        if (editor.LibraryChoices() != null || view.StartButton.IsEnabled || view.CandidateWarning.Visibility != Visibility.Visible)
            throw new Exception("Una skill faltante debe poder corregirse sin perder la configuración.");
        var hidden = new LabExperiment
        {
            Spec = new() { Blind = true, Candidates = [new("Codex", "privado", "low", Skills: ["carpeta/d/SKILL.md"])] },
            Results = [new() { Slot = "A" }], Status = "Finalizado"
        };
        if (LabJournalItem.From(hidden).Candidates.Count != 0 ||
            LabJournalItem.From(hidden with { Review = new("A", []) }).Candidates is not [{ Model: "privado", Skills: ["d"] }])
            throw new Exception("El historial debe identificar modelos y skills solo al terminar la evaluación a ciegas.");
        editor.ImportProject(hidden.Spec);
        if (view.Blind.IsChecked != true) throw new Exception("Se perdió la decisión de evaluar a ciegas al restaurar el borrador.");
        editor.ImportProject(hidden.Spec with { Blind = false });
        if (view.Blind.IsChecked == true) throw new Exception("Se cambió el modo de evaluación al restaurar el borrador.");
        CheckCopies();
        Console.WriteLine("OK · Mi proyecto agrupa los esfuerzos por modelo y mantiene el control de la ejecución y el voto.");
    }

    private static void CheckExecution(BenchmarkExecutionPicker picker)
    {
        picker.Update(1, editable: true, sharesQuota: false);
        Program.Layout(picker, 310, 400);
        if (picker.Parallelism != 1 || picker.Mode.SelectedItem != picker.SerialOption || picker.ParallelOption.IsEnabled)
            throw new Exception("La ejecución inicial debe ser en serie y una sola configuración no admite simultaneidad.");
        var changes = 0;
        picker.Changed += () => changes++;
        picker.Update(12, true, true);
        picker.Mode.SelectedItem = picker.ParallelOption;
        if (picker.Parallelism != 2 || !picker.Notice.Text.Contains("Cuota compartida") || changes != 1)
            throw new Exception("El paralelo debe empezar con dos a la vez y advertir sobre la lectura compartida.");
        picker.Limit.SelectedValue = 11;
        picker.Update(2, true, false);
        picker.Update(12, true, false);
        if (picker.Parallelism != 11 || !Equals(picker.Limit.SelectedValue, 11) ||
            picker.Notice.Text.Contains("Cuota compartida") || changes != 2)
            throw new Exception("Cambiar la selección no debe borrar el límite elegido ni confundir cuotas independientes.");
        picker.Limit.SelectedValue = 0;
        picker.Update(1, true, true);
        if (picker.Parallelism != 0 || picker.Mode.SelectedItem != picker.SerialOption || picker.ParallelOption.IsEnabled)
            throw new Exception("Reducir a una configuración debe conservar la preferencia de ejecutar todas a la vez.");
        picker.Update(4, false, true, "Cada tarea usa un contenedor independiente.");
        if (picker.Mode.IsEnabled || picker.Limit.IsEnabled || picker.Mode.SelectedItem != picker.ParallelOption)
            throw new Exception("Bloquear la edición debe conservar el modo de las pruebas compatibles.");
        picker.Update(4, true, true);
        if (picker.Parallelism != 0 || !Equals(picker.Limit.SelectedValue, 0) || changes != 3)
            throw new Exception("Todas a la vez debe adaptarse a la cantidad actual de ejecuciones.");
    }

    private static void CheckPickerLayout(FrameworkElement view, BenchmarkExecutionPicker picker, Button rounds)
    {
        foreach (var width in new[] { 1490, 1024, 850, 740, 560, 420 })
        {
            Program.Layout(view, width, 700);
            foreach (var control in new FrameworkElement[] { picker.ParallelOption, picker.Limit, picker.Notice, rounds })
            {
                if (control.Visibility != Visibility.Visible) continue;
                var owner = control == rounds ? view : picker;
                var left = control.TranslatePoint(new(), owner).X;
                if (control.ActualWidth == 0 || left < -1 || left + control.ActualWidth > owner.ActualWidth + 1)
                    throw new Exception($"Se recortó {control.Name} en {view.GetType().Name} a {width} px.");
            }
        }
    }

    private static void CheckCopies()
    {
        var view = new LabResultsView();
        var controller = new LabResultsController(view);
        var layer = new ActivityDialogLayer();
        layer.Children.Add(view);
        var now = DateTimeOffset.UtcNow;
        var reading = new BenchmarkReading("observed", 3, now, now.AddMinutes(1), now.AddDays(3));
        var a = new LabResult { Slot = "A", Candidate = new("Codex", "gpt-test", "low"), DurationMs = 60_000, Tokens = 123, WeekReading = reading };
        var b = a with
        {
            Slot = "B", Candidate = new("Codex", "gpt-test", "high"), Tokens = 321,
            WeekReading = reading with { Before = now.AddMinutes(2), After = now.AddMinutes(3), Drop = 4 }
        };
        void Show(bool blind, params LabResult[] copies)
        {
            controller.ShowExperiment(new LabService(null!), new()
            {
                Spec = new() { Source = "Proyecto", Blind = blind, Prompt = "Corregir totales" },
                Results = copies, Status = "Finalizado"
            }, _ => { }, () => { });
            Program.Layout(layer, 910, 690);
        }
        string Value(string property) => view.ProviderTotals.Items[0].GetType().GetProperty(property)!
            .GetValue(view.ProviderTotals.Items[0])!.ToString()!;
        Show(false, a, b);
        if (view.ProviderTotals.Items.Count != 1 || Value("Week") != "7 %" || Value("UsageLabel") != "Tokens" || Value("UsageValue") != "444" ||
            view.CompareButton.Visibility != Visibility.Visible || view.Save.IsEnabled)
            throw new Exception("Se deben agrupar las lecturas compatibles y habilitar el voto solo tras elegir una entrega.");
        var open = Program.Descendants<Button>(view.Proposals).Last(button => button.Name == "TryCopy");
        open.RaiseEvent(new(Button.ClickEvent));
        Program.Layout(layer, 910, 690);
        if (layer.CurrentContent is not { } single ||
            Program.Descendants<Button>(single).Single(button => button.Name == "ChooseCopy").DataContext != view.Proposals.Items[1])
            throw new Exception("Probar debe abrir la entrega elegida sin lanzar código del proyecto.");
        layer.Close();
        Show(false, a, b with { WeekReading = reading });
        if (Value("Week").Contains('%')) throw new Exception("Se sumaron lecturas solapadas.");
        Show(false, a, b with { WeekReading = b.WeekReading! with { Reset = now.AddDays(8) } });
        if (Value("Week").Contains('%')) throw new Exception("Se sumaron cuotas de distintas semanas.");
        Show(false, a, b with { Plan = "Distinto" });
        if (Value("Week").Contains('%')) throw new Exception("Se sumaron cuotas con un cambio de plan.");
        Show(false, a, b with { Candidate = new("Desconocido", "gpt-test", "low", "codex") });
        if (view.ProviderTotals.Items.Count != 1 || Value("Week") != "3 %" || Value("UsageValue") != "123")
            throw new Exception("Una copia sin proveedor reconocido se imputó a la cuenta de Codex.");
        Show(false, a, b with { Candidate = new("Claude", "claude-test", "low") });
        if (view.ProviderTotals.Items.Count != 2)
            throw new Exception("Se mezclaron los saldos de distintos proveedores.");
        Show(false, a with { Candidate = new("Antigravity", "gemini-test", "low", "gemini") },
            b with { Candidate = new("Antigravity", "claude-test", "high", "claude_gpt") });
        if (view.ProviderTotals.Items.Count != 2)
            throw new Exception("Se mezclaron los grupos de cuota de Antigravity.");
        Show(true, a, b);
        if (view.ProviderTotals.Items.Count != 0 || view.RepeatButton.Visibility == Visibility.Visible)
            throw new Exception("La vista a ciegas reveló datos antes de votar.");
        view.CompareButton.RaiseEvent(new(Button.ClickEvent));
        Program.Layout(layer, 910, 690);
        if (layer.CurrentContent is not { } dialog)
            throw new Exception("Falta la comparación de copias en el modal de la aplicación.");
        var votes = Program.Descendants<Button>(dialog).Where(button => button.Name == "ChooseCopy").ToArray();
        if (votes.Length != 2 || Program.Descendants<TextBlock>(dialog).Any(t => t.Text.Contains("gpt-test")))
            throw new Exception("El modal debe permitir comparar y elegir sin ver el modelo.");
        votes[1].RaiseEvent(new(Button.ClickEvent));
        if (layer.IsOpen || view.Vote.SelectedValue as string != "B" || !view.Save.IsEnabled || view.ProviderTotals.Items.Count != 0)
            throw new Exception("Elegir una copia debe preparar el voto y cerrar el modal sin revelar los modelos.");
    }
}

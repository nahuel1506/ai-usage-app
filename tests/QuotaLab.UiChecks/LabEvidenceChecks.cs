using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class LabEvidenceChecks
{
    private static string Read(object row, string path)
    {
        var text = new TextBlock();
        text.SetBinding(TextBlock.TextProperty, new Binding(path) { Source = row });
        return text.Text;
    }

    internal static void Run()
    {
        var view = new LabResultsView();
        var controller = new LabResultsController(view);
        void Show(string json) => controller.ShowExperiment(new LabService(null!),
            JsonSerializer.Deserialize<LabExperiment>(json, LabWorker.Json)!, _ => { }, () => { });
        Show("""
            {"spec":{"blind":false},"results":[
              {"slot":"Original","checks":[
                {"name":"Proyecto","passed":true,"completed":4,"total":4},
                {"name":"Pruebas ocultas","passed":true,"completed":1,"total":1},
                {"name":"Rendimiento","passed":true,"durationMs":110,"samplesMs":[90,100,110,120,130]}]},
              {"slot":"A","checks":[
                {"name":"Proyecto","passed":true,"log":"proceso sin conteo"},
                {"name":"Pruebas ocultas","passed":false,"status":"error","reason":"Comando interrumpido"},
                {"name":"Rendimiento","passed":true,"durationMs":100,"samplesMs":[80,90,100,110,120]}]}]}
            """);
        object Pair(string name) => view.CheckPairs.Items.Cast<object>().Single(x => Read(x, "Name") == name);
        if (!Read(Pair("Proyecto"), "Right.Status").Contains("Sin verificar") ||
            Read(view.Metrics.Items[0], "Tests").Contains("aprobada") ||
            !Read(Pair("Pruebas ocultas"), "Right.Status").Contains("ejecución"))
            throw new Exception("Un conteo ausente o fallo de entorno se confundió con una verificación concluyente.");
        var detail = Read(Pair("Rendimiento"), "Right.Detail");
        if (!detail.Contains("100 ms") || !detail.Contains("80–120 ms") || !detail.Contains("5 muestras") ||
            !detail.Contains("no concluyente", StringComparison.OrdinalIgnoreCase))
            throw new Exception($"No se señaló el solapamiento entre mediciones. {detail}");

        Show("""
            {"spec":{"blind":false},"results":[
              {"slot":"Original","checks":[{"name":"Rendimiento","passed":true,"durationMs":500}]},
              {"slot":"B","checks":[{"name":"Rendimiento","passed":true,"durationMs":25}]}]}
            """);
        if (!Read(view.Metrics.Items[0], "Performance").Contains("no concluyente", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Una ejecución histórica no demuestra una mejora de rendimiento.");

        Show("""
            {"spec":{"blind":true,"reviewOnly":true,"mode":"session"},"results":[
              {"slot":"Original"},
              {"slot":"A","report":"Revisar importes negativos","candidate":{"model":"privado"}},
              {"slot":"B","report":"Revisar concurrencia","candidate":{"model":"otro"}}]}
            """);
        if (!view.Revision.Text.Contains("Sesión de Codex")) throw new Exception("Falta el modo de la comparación.");
        if (view.Proposals.Items.Count != 2 || view.TechnicalDetails.Visibility != Visibility.Collapsed ||
            Read(view.Proposals.Items[0], "Report") != "Revisar importes negativos" ||
            Read(view.Proposals.Items[1], "Report") != "Revisar concurrencia" ||
            Read(view.Proposals.Items[0], "Name").Contains("privado") ||
            view.ChangesTab.Visibility != Visibility.Collapsed || view.TestsTab.Visibility != Visibility.Collapsed ||
            view.MetricsPanel.Visibility != Visibility.Collapsed || view.Grades.Children.Count > 0)
            throw new Exception("La comparación de informes debe permitir un voto ciego, sin archivos ni puntuaciones.");
        var card = (Border)((DataTemplate)view.Resources["ProposalSummary"]).LoadContent();
        card.DataContext = view.Proposals.Items[1];
        var choose = (Button)LogicalTreeHelper.FindLogicalNode(card, "ChooseCopy");
        choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (view.Vote.SelectedValue as string != "B") throw new Exception("No se pudo elegir el informe de la derecha.");
        Show("""
            {"spec":{"blind":true},"results":[{"slot":"Original"},{"slot":"A"}]}
            """);
        if (!view.ChangesTab.IsSelected || Read(view.Proposals.Items[0], "Report").Length != 0 ||
            Read(view.Proposals.Items[0], "Name") != "Copia A" || view.Subtitle.Text.Contains("ronda") ||
            view.FindName("EvidenceScope") is not TextBlock scope || !scope.Text.Contains("manual"))
            throw new Exception("La evaluación manual debe identificar su alcance y limpiar el informe anterior.");
        Show("""
            {"spec":{"blind":false,"mode":"session"},"results":[{"slot":"Original"},{"slot":"A","operations":5,"tokens":122}]}
            """);
        if (!Read(view.Proposals.Items[0], "Metrics[1].Label").Equals("Operaciones") ||
            !Read(view.Proposals.Items[0], "Metrics[1].Value").Equals("5"))
            throw new Exception("Las operaciones de una sesión se distinguen de las llamadas al modelo.");
        CheckRounds();
        Console.WriteLine("OK · Laboratorio, evidencia, rondas, mediciones repetidas y revisión de informes");
    }

    private static void CheckRounds()
    {
        LabCandidate[] candidates = [new("Codex", "privado", "low"), new("Codex", "otro", "high")];
        var project = new LabExperiment
        {
            Status = "Finalizado",
            Spec = new() { Name = "Revisar el cálculo de importes negativos y los pagos en distintas monedas",
                Source = "Proyecto", Candidates = candidates, Rounds = 50, Blind = true, Preview = "demo" },
            Results = [new() { Slot = "Original" }, .. Enumerable.Range(0, 100).Reverse().Select(i => new LabResult
            {
                Slot = BenchmarkSlot.Label(i), Round = i / 2 + 1, Candidate = candidates[i % 2]
            })]
        };
        var pending = ExperimentJournal.Project(LabJournalItem.From(project));
        var row = TaskResults.Project(pending, true, false, () => { });
        Program.Layout(row, 720, 100);
        if (pending.Candidates.Count != 0 || !pending.Metadata.Contains("100 propuestas") || !pending.Metadata.Contains("50 rondas") ||
            !Program.Descendants<TextBlock>(row).Any(t => t.Text.StartsWith("100 copias · 50 rondas")))
            throw new Exception("El historial debe contar todas las rondas sin identificar las configuraciones antes del voto.");

        var view = new LabResultsView();
        var controller = new LabResultsController(view);
        void Show(LabExperiment experiment) => controller.ShowExperiment(new LabService(null!), experiment, _ => { }, () => { });
        Show(project);
        if (!view.Subtitle.Text.Contains("100 corridas") || !view.Subtitle.Text.Contains("50 rondas") ||
            Read(view.Proposals.Items[0], "Name") != "Copia A · Ronda 1/50" ||
            Read(view.Proposals.Items[25], "Name") != "Copia Z · Ronda 13/50" ||
            Read(view.Proposals.Items[26], "Name") != "Copia 27 · Ronda 14/50" ||
            Read(view.Proposals.Items[99], "Name") != "Copia 100 · Ronda 50/50" ||
            Read(view.LeftPicker.Items[^1], "Label") != "Original")
            throw new Exception("Las entregas deben seguir en orden de ejecución después de Z y distinguir su ronda de la base común.");

        var card = (Border)((DataTemplate)view.Resources["ProposalSummary"]).LoadContent();
        card.DataContext = view.Proposals.Items[26];
        Program.Layout(card, 440, 360);
        var choose = (Button)LogicalTreeHelper.FindLogicalNode(card, "ChooseCopy");
        choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!Program.Descendants<TextBlock>(card).Any(t => t.Text == "Copia 27 · Ronda 14/50") ||
            view.Vote.SelectedValue as string != "27" || Read(view.Vote.SelectedItem, "Label") != "Copia 27 · Ronda 14/50" ||
            view.Metrics.Items.Count != 0 || view.ProviderTotals.Items.Count != 0)
            throw new Exception("El detalle y el voto ciego deben identificar la ronda y conservar la clave de la copia.");

        var reviewed = project with { Review = new("27", []) };
        Show(reviewed);
        if (LabJournalItem.From(reviewed).Candidates.Count != 2 || !view.Verdict.Text.Contains("Copia 27 · Ronda 14/50") ||
            !view.Verdict.Text.Contains("privado") || !Read(view.Metrics.Items[26], "Label").Contains("Ronda 14/50"))
            throw new Exception("El voto y las mediciones deben revelar la configuración de la entrega sin duplicarla en el historial.");

        view.Review(view.ChangesTab);
        Program.Layout(view, 610, 650);
        view.FileProposalPicker.SelectedIndex = 99;
        Program.Layout(view, 610, 650);
        var picker = view.FileProposalPicker;
        if (picker.ItemContainerGenerator.ContainerFromItem(picker.SelectedItem) is not FrameworkElement selection ||
            selection.TranslatePoint(new(), picker).Y >= picker.ActualHeight ||
            view.FileDiff.TranslatePoint(new(), view).Y >= view.ActualHeight ||
            !Read(view.FileDiff.Content, "DiffTitle").Contains("100 · Ronda 50/50"))
            throw new Exception("La última copia seleccionada y sus cambios deben seguir a la vista con muchas rondas.");
        view.Review(view.PreviewTab);
        Program.Layout(view, 610, 650);
        if (view.PreviewBar.TranslatePoint(new(), view).Y >= view.ActualHeight)
            throw new Exception("Las dos listas de versiones deben dejar a la vista las acciones de comparación.");

        var partial = project with { Status = "Interrumpido", Results = [project.Results[0], .. project.Results.TakeLast(3)] };
        Show(partial);
        if (!ExperimentJournal.Project(LabJournalItem.From(partial)).Metadata.Contains("3 de 100 propuestas") ||
            !view.Subtitle.Text.Contains("3 de 100 corridas"))
            throw new Exception("Una interrupción debe distinguir los intentos guardados del total previsto sin contar la base.");
    }
}

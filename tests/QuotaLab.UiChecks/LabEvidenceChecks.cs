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
            view.FindName("EvidenceScope") is not TextBlock scope || !scope.Text.Contains("manual"))
            throw new Exception("La evaluación manual debe identificar su alcance y limpiar el informe anterior.");
        Show("""
            {"spec":{"blind":false,"mode":"session"},"results":[{"slot":"Original"},{"slot":"A","operations":5,"tokens":122}]}
            """);
        if (!Read(view.Proposals.Items[0], "Metrics[1].Label").Equals("Operaciones") ||
            !Read(view.Proposals.Items[0], "Metrics[1].Value").Equals("5"))
            throw new Exception("Las operaciones de una sesión se distinguen de las llamadas al modelo.");
        Console.WriteLine("OK · Laboratorio, evidencia, mediciones repetidas y revisión de informes");
    }
}

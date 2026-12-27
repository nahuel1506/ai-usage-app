using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Views.Benchmarks;
using QuotaLab.Modules.Pricing;

internal static class LabMeasurementsChecks
{
    internal static void Run()
    {
        CheckPricing();
        CheckComparison();
        CheckRubrics();
        Console.WriteLine("OK · Laboratorio, mediciones contra la base y criterios reutilizables");
    }

    private static string Read(object row, string path)
    {
        var text = new TextBlock();
        text.SetBinding(TextBlock.TextProperty, new Binding(path) { Source = row });
        return text.Text;
    }

    private static void CheckPricing()
    {
        var row = JsonSerializer.Deserialize<LabResult>("""
            {"slot":"A","candidate":{"provider":"Codex","model":"gpt","effort":"high"},
             "tokens":140,"calls":2,"measuredCalls":2,"billing":[
                {"input":90,"cacheRead":40,"cacheWrite":0,"output":10},
                {"input":30,"cacheRead":0,"cacheWrite":0,"output":10}]}
            """, LabWorker.Json)!;
        LabExperiment Project(string mode, params LabResult[] results) =>
            new() { Spec = new() { Mode = mode }, Created = DateTimeOffset.UtcNow, Results = results };
        var calls = PlanValueEngine.ProjectRequests(Project("controlled", row));
        if (calls.Length != 2 || calls[0].Tokens?.CacheRead != 40 || calls.Any(c => c.Calls != 1))
            throw new Exception("Cada petición del proyecto debe usar su propio contexto y caché.");
        foreach (var invalid in new[] { row with { Billing = null }, row with { Calls = 3 },
            row with { MeasuredCalls = 1 }, row with { Tokens = 180 }, row with { Error = "interrumpida" } })
            if (PlanValueEngine.ProjectRequests(Project("controlled", invalid)).Length != 0)
                throw new Exception("Se calculó un precio sin desglose completo.");
        var native = row with { Candidate = new("Claude", "opus", "high"), Billing = [new(70, 30, 20, 20)] };
        if (PlanValueEngine.ProjectRequests(Project("native", native)) is not [{ Calls: 2, Tokens.CacheWrite: 20 }])
            throw new Exception("La entrada de Claude se suma a la caché de lectura y creación.");
        var session = row with { Operations = 4, Calls = null, MeasuredCalls = null, Billing = [new(120, 20, 20)] };
        if (PlanValueEngine.ProjectRequests(Project("session", session)) is not [{ Calls: > 1 }])
            throw new Exception("Una sesión con contexto agregado requiere un intervalo de precios.");
        if (BenchmarkApiCost.Sum([new(1, 2), null]) != null ||
            BenchmarkApiCost.Sum([new(1, 2), new(2, 3)]) != new BenchmarkApiCost(3, 5))
            throw new Exception("Solo se suman importes completos.");
    }

    private static void CheckComparison()
    {
        var experiment = JsonSerializer.Deserialize<LabExperiment>("""
            {"spec":{"blind":true}, "results":[
                {"slot":"Original","checks":[
                    {"name":"Proyecto","passed":false,"completed":1,"total":2,"durationMs":300,"lineCoverage":60,"log":"private"},
                    {"name":"Pruebas ocultas","passed":true,"completed":3,"total":3,"durationMs":100,"log":"private"},
                    {"name":"Rendimiento","passed":true,"durationMs":200,"log":"private"}]},
                {"slot":"A","candidate":{"provider":"example","model":"private","effort":"none"},"checks":[
                    {"name":"Proyecto","passed":false,"completed":1,"total":2,"durationMs":120,"lineCoverage":75,
                     "compared":2,"regressions":1,"fixes":1,"log":"private"},
                    {"name":"Pruebas ocultas","passed":false,"completed":2,"total":2,"durationMs":50,"log":"private"},
                    {"name":"Rendimiento","passed":true,"durationMs":100,"log":"private"}]}]}
            """, LabWorker.Json)!;
        var view = new LabResultsView();
        var controller = new LabResultsController(view);
        void Show(LabExperiment e) => controller.ShowExperiment(new LabService(null!), e, _ => { }, () => { });
        Show(experiment);
        object Pair(string name) => view.CheckPairs.Items.Cast<object>().Single(p => Read(p, "Name") == name);
        string Proposal(object row, string field) =>
            Read(row, (Read(view.LeftPicker.SelectedItem, "Slot") == "A" ? "Left." : "Right.") + field);
        var project = Pair("Proyecto");
        var detail = Proposal(project, "Detail");
        if (!detail.Contains("1 regresión") || !detail.Contains("1 corrección") || !detail.Contains("75 %") ||
            !detail.Contains("+15 pp") || !detail.Contains("300 ms") || !detail.Contains("120 ms") ||
            detail.Contains("rendimiento", StringComparison.OrdinalIgnoreCase))
            throw new Exception($"Faltan señales frente al original en las pruebas. {detail}");
        var hidden = Pair("Pruebas ocultas");
        if (!Proposal(hidden, "Status").Contains("Regresión") || !Proposal(hidden, "Detail").Contains("3/3") ||
            Proposal(hidden, "Detail").Contains("Cobertura"))
            throw new Exception("Se perdió la regresión o se inventó cobertura para una verificación incompleta.");
        if (Read(project, "Left.Log") != "" || Read(project, "Right.Log") != "" ||
            view.MetricsPanel.Visibility != Visibility.Collapsed || view.Metrics.Items.Count != 0)
            throw new Exception("El modo ciego dejó datos de la ejecución a la vista.");
        Show(experiment with { Review = new("A", []) });
        var performance = Read(view.Metrics.Items[0], "Performance");
        if (!performance.Contains("100 ms") || !performance.Contains("-50 %") || Proposal(Pair("Proyecto"), "Log") != "private")
            throw new Exception($"No se recuperaron las mediciones tras votar. {performance}");
        var start = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
        var zero = new BenchmarkReading("observed", 0, start, start.AddMinutes(1), start.AddDays(1));
        var split = zero with { Status = "partial", Drop = 5,
            Rollover = new(start.AddSeconds(30), start.AddSeconds(29), 3, 2) };
        var measured = experiment.Results[1] with { Short = "5 % observado", ShortReading = split, WeekReading = zero };
        Show(experiment with { Review = new("A", []), Results = [experiment.Results[0], measured] });
        if (Read(view.Metrics.Items[0], "Short") != "Reinicio" || Read(view.Metrics.Items[0], "Week") != "0 % observado")
            throw new Exception("El laboratorio mezcló un reinicio de 5 h con el cero semanal.");
        var previous = measured with { Short = "2 % observado", ShortReading = null, WeekReading = zero with { After = null } };
        Show(experiment with { Review = new("A", []), Results = [experiment.Results[0], previous] });
        if (Read(view.Metrics.Items[0], "Short") != "2 % observado" || Read(view.Metrics.Items[0], "Week").Contains('%'))
            throw new Exception("El laboratorio perdió la etiqueta histórica o inventó una medición sin cierre.");
        var original = experiment.Results[0] with { Checks = [new("Rendimiento", false, "", 200)] };
        Show(experiment with { Review = new("A", []), Results = [original, experiment.Results[1]] });
        if (Read(view.Metrics.Items[0], "Performance").Contains('%') || Proposal(Pair("Proyecto"), "Detail").Contains("pp"))
            throw new Exception("Se calculó una diferencia sin referencia comparable.");
        var other = JsonSerializer.Deserialize<LabResult>("""
            {"slot":"B","checks":[{"name":"Proyecto","passed":false,"log":"private","durationMs":145,
                "completed":0,"total":1,"skipped":1,"lineCoverage":70}]}
            """, LabWorker.Json)!;
        Show(experiment with { Results = [.. experiment.Results, other] });
        if (!Read(Pair("Proyecto"), "Right.Detail").Contains("+10 pp") || view.Metrics.Items.Count != 0)
            throw new Exception("Ver dos propuestas cambió la base de cobertura o reveló las métricas anteriores.");
        if (!Read(Pair("Proyecto"), "Right.Detail").Contains("1 omitida") ||
            Read(view.RightPicker.SelectedItem, "ChecksTitle").Contains("1 test fallido"))
            throw new Exception("Se presentó una prueba omitida como un fallo de esa prueba.");
        var replacement = JsonSerializer.Deserialize<LabResult>("""
            {"slot":"B","checks":[{"name":"Proyecto","passed":false,"log":"private","durationMs":145,
                "completed":2,"total":2,"missing":1,"compared":1,"regressions":0,"fixes":0}]}
            """, LabWorker.Json)!;
        Show(experiment with { Results = [.. experiment.Results, replacement] });
        if (!Read(Pair("Proyecto"), "Right.Status").Contains("Falta 1 prueba original") ||
            !Read(view.RightPicker.SelectedItem, "ChecksTitle").Contains("incompleta"))
            throw new Exception("Se presentó como corrección el reemplazo de una prueba que fallaba.");
    }

    private static void CheckRubrics()
    {
        var service = new LabService(null!);
        var view = new LabView();
        _ = new LabEditorController(view, service, new LabResultsView());
        view.Recipe.SelectedIndex = 3;
        if (!view.Tests.Text.Split(' ').Contains("-v") || !view.HiddenCommand.Text.Split(' ').Contains("-v"))
            throw new Exception("La receta de Python no permite identificar los casos del proyecto y los ocultos.");
        view.Prompt.Text = "consigna que no debe guardarse";
        view.Blind.IsChecked = false;
        view.UseCriteria.IsChecked = true;
        view.RubricTools.IsExpanded = true;
        view.ApplyRubric.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TextBox Name() => ((DockPanel)view.CriteriaRows.Children[0]).Children.OfType<TextBox>().Last();
        Name().Text = "Resiliencia";
        view.RubricName.Text = "Prueba";
        view.SaveRubric.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var saved = new LabService(null!).Rubrics().Single();
        if (saved.Name != "Prueba" || saved.Criteria[0] != new LabCriterion("Resiliencia", 30) ||
            service.Templates().Count != 0 || File.ReadAllText(Path.Combine(AppConfig.Current.DataDir, "laboratory", "rubrics.json"))
                .Contains("consigna"))
            throw new Exception("Guardar criterios requirió datos del experimento o guardó la consigna.");
        Name().Text = "Otros";
        view.ApplyRubric.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Name().Text != "Resiliencia" || view.Prompt.Text != "consigna que no debe guardarse" || view.Blind.IsChecked != false)
            throw new Exception("Usar criterios modificó la consigna o la modalidad de evaluación.");
        Name().Text = "Accesibilidad";
        view.SaveRubric.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (service.Rubrics().Single().Criteria[0].Name != "Resiliencia")
            throw new Exception("Una rúbrica con criterios duplicados reemplazó la guardada.");
        service.SaveTemplate(new() { Name = "Modelo", Prompt = "otra consigna", Source = Path.Combine(AppConfig.Current.DataDir, "sample"),
            Criteria = [new("Estabilidad", 100)] });
        view.TemplatePicker.ItemsSource = service.Templates();
        view.RubricTools.IsExpanded = false;
        view.RubricTools.IsExpanded = true;
        view.RubricPicker.SelectedItem = view.RubricPicker.Items.Cast<object>().Single(c => Read(c, "Title") == "Plantilla · Modelo");
        view.ApplyRubric.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Name().Text != "Estabilidad" || view.Prompt.Text != "consigna que no debe guardarse" || view.SourceBox.Text.Length != 0)
            throw new Exception("No se pudieron aplicar solo los criterios de una plantilla.");
        foreach (var source in new[] { AppConfig.Current.DataDir, Path.GetPathRoot(AppConfig.Current.DataDir)! })
        {
            view.SourceBox.Text = source;
            view.RubricName.Text = "No guardar";
            view.SaveRubric.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (service.Rubrics().Count != 1 || !view.Message.Text.Contains("carpetas separadas"))
                throw new Exception("Se escribieron criterios dentro del proyecto.");
        }
    }
}

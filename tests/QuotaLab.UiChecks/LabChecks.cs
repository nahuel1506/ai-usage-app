using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class LabChecks
{
    internal static void Run()
    {
        CheckEmergencyCleanup();
        CheckSavedCopies();
        CheckExports();
        LabComparisonChecks.Run();
        LabMeasurementsChecks.Run();
        var partial = JsonSerializer.Deserialize<LabResult>(
            """{"Calls":3,"Tokens":null,"MeasuredTokens":150,"MeasuredCalls":2}""")!;
        if (LabResultsController.TokenSummary(partial) != "150 · parcial (2 de 3)")
            throw new Exception("Se perdió el subtotal o se mostró como si estuviera completo.");
        var failed = partial with { Calls = 2, Error = "Falló la extracción." };
        if (LabResultsController.TokenSummary(failed) != "150 · parcial (2 llamadas)")
            throw new Exception("Se perdió el consumo confirmado antes de fallar la entrega.");
        if (LabResultsController.TokenSummary(new() { Tokens = 180, Calls = 3 }) != "180" ||
            LabResultsController.TokenSummary(new() { Calls = 3 }) != "—")
            throw new Exception("Compatibilidad de lecturas anteriores.");
        if (new LabCandidate("Codex", "sample", "").QuotaGroup() != (ProviderKind.Codex, "codex") ||
            new LabCandidate("Claude", "sample", "").QuotaGroup() != (ProviderKind.ClaudeCode, "claude") ||
            new LabCandidate("Antigravity", "sample", "", "claude_gpt").QuotaGroup() != (ProviderKind.Antigravity, "claude_gpt") ||
            new LabCandidate("Antigravity", "unknown", "").QuotaGroup() is not null)
            throw new Exception("No imputar un modelo ambiguo a otra cuota.");
        var row = new LabScoreRow("A", "Criterio", 50, -1);
        if (row.Score != -1) throw new Exception("Se inventó una nota sin evaluar.");
        row.Increase.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (row.Score != 0) throw new Exception("No se distingue un cero de una nota ausente.");
        for (var i = 0; i < 15; i++)
            row.Increase.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (row.Score != 10) throw new Exception("La nota supera 10.");
        row.Score = -1;
        if (row.Score != -1) throw new Exception("No se pudo quitar la calificación.");
        Console.WriteLine("OK · Laboratorio, cuotas por grupo, tokens parciales y puntuación opcional");
    }

    private static void CheckExports()
    {
        var results = new LabResultsView();
        var template = (DataTemplate)results.Resources["ExportOptions"];
        var actions = (WrapPanel)template.LoadContent();
        actions.DataContext = new { CanShare = true, HasFiles = true };
        actions.Measure(new Size(420, 260));
        actions.Arrange(new Rect(0, 0, 420, 260));
        actions.UpdateLayout();
        var export = actions.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.Content as string == "Exportar");
        var target = actions.Children.OfType<StackPanel>().Single().Children.OfType<ComboBox>().Single();
        var requests = new List<string>();
        results.ExportRequested += (sender, _) => requests.Add(((Button)sender!).Tag as string ?? "");
        for (var i = 0; i < target.Items.Count; i++)
        {
            target.SelectedIndex = i;
            export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        if (!requests.SequenceEqual(["copy", "branch", "patch", "code"]))
            throw new Exception("Se confundió el destino de exportación del Laboratorio.");
        actions.DataContext = new { CanShare = false, HasFiles = false };
        if (actions.Visibility != Visibility.Collapsed)
            throw new Exception("No se puede exportar una propuesta a ciegas antes del voto.");
    }

    private static void CheckSavedCopies()
    {
        var root = AppConfig.Current.DataDir;
        if (!Path.GetFullPath(root).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new Exception("Las copias necesitan un directorio temporal de pruebas.");
        var id = Guid.NewGuid().ToString("N");
        var started = new DateTimeOffset(2026, 1, 1, 12, 10, 0, TimeSpan.Zero);
        var saved = Path.Combine(root, "Copias de pruebas", $"{started.LocalDateTime:yyyyMMdd-HHmm}-{id}");
        var folder = Directory.CreateDirectory(Path.Combine(saved, "A", "demo"));
        var second = Directory.CreateDirectory(Path.Combine(saved, "B"));
        var html = Path.Combine(folder.FullName, "index.html");
        File.WriteAllText(html, "Edición local");
        var experiment = new LabExperiment
        {
            Id = id, Created = started, Status = "Finalizado",
            Spec = new() { Source = Path.Combine(root, "Proyecto de prueba") },
            Results = [new() { Slot = "A" }, new() { Slot = "B" }, new() { Slot = "C", Error = "Falló" }]
        };
        var service = new LabService(null!);
        var same = service.SaveOrFindCopiesAsync(experiment).GetAwaiter().GetResult();
        if (same != saved || service.CopyFolder(experiment, "A") != folder.Parent!.FullName ||
            service.CopyFolder(experiment, "B") != second.FullName ||
            service.PageInCopy(experiment, "A", "demo/index.html") != html ||
            File.ReadAllText(html) != "Edición local")
            throw new Exception("Abrir las copias debe reutilizar los archivos editados.");
        foreach (var slot in new[] { "..", "../A", "Original", "C" })
        {
            try { service.CopyFolder(experiment, slot); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("Abrir carpeta solo admite una propuesta disponible en el experimento.");
        }
        foreach (var file in new[] { "../B/demo/index.html", "../../fuera.html", "C:/fuera.html", "demo/programa.exe" })
        {
            try { service.PageInCopy(experiment, "A", file); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("Ver página solo admite HTML dentro de su propuesta.");
        }
        try { service.ExistingCopies(experiment with { Spec = experiment.Spec with { Source = saved } }); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Se ofreció abrir el proyecto original como una copia.");
    }

    private static void CheckEmergencyCleanup()
    {
        const string id = "ql-lab-0123456789abcdef0123456789abcdef";
        var previous = Environment.GetEnvironmentVariable("DOCKER_CONTEXT");
        try
        {
            Environment.SetEnvironmentVariable("DOCKER_CONTEXT", "remote");
            foreach (var host in new[] { "npipe:////./pipe/dockerDesktopLinuxEngine", "unix:///var/run/docker.sock" })
            {
                var cleanup = DockerCleanup.Command("docker.exe", host, [id]);
                var hard = id.Replace("ql-lab-", "ql-hard-");
                if (!DockerCleanup.Command("docker.exe", host, [hard], hard51: true).ArgumentList.SequenceEqual(new[] { "rm", "-f", hard }))
                    throw new Exception("La cancelación de HARD-51 debe limpiar solo el intento asignado.");
                try
                {
                    DockerCleanup.Command("docker.exe", host, [id], hard51: true);
                    throw new Exception("HARD-51 aceptó el nombre del contenedor de otra clase de prueba.");
                }
                catch (System.IO.InvalidDataException) { }
                if (cleanup.Environment.ContainsKey("DOCKER_CONTEXT") || cleanup.Environment["DOCKER_HOST"] != host ||
                    !cleanup.ArgumentList.SequenceEqual(new[] { "rm", "-f", id }) || cleanup.UseShellExecute)
                    throw new Exception("La limpieza no quedó fijada al motor que recibió la copia.");
            }
            foreach (var host in new[] { "ssh://remote", "unix:////server/socket", "npipe:////./pipe/", "npipe:////./pipe/a\nb" })
            {
                try { DockerCleanup.Command("docker.exe", host, [id]); }
                catch (System.IO.InvalidDataException) { continue; }
                throw new Exception("Se aceptó un destino de limpieza sin verificar.");
            }
        }
        finally { Environment.SetEnvironmentVariable("DOCKER_CONTEXT", previous); }
    }
}

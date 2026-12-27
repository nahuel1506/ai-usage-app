using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;

internal static class LegacyScopeChecks
{
    internal static void Run()
    {
        var file = BenchmarkStore.BenchmarkFile;
        if (Path.GetDirectoryName(file) != Environment.GetEnvironmentVariable("QUOTALAB_DATA_DIR")
            || !Path.GetFullPath(file).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La prueba de importaciones requiere un historial temporal.");
        var original = File.Exists(file) ? File.ReadAllBytes(file) : null;
        var window = new MainWindow();
        try
        {
            var end = DateTimeOffset.UnixEpoch.AddYears(54);
            var reading = new BenchmarkReading("observed", 2, end.AddSeconds(-20), end, null);
            var attempt = new BenchmarkCandidate(end.AddSeconds(-20), end, "Codex", "Pro", "codex",
                "local", "Alto", 20000, 1, reading, reading, Scope: "Suite");
            var local = new BenchmarkRun("propia", true, attempt, BatchId: "compartido", Origin: BenchmarkRun.Suite,
                Protocol: new BenchmarkProtocol(new string('a', 64), "privada", 1800, new string('b', 64), true));
            var capture = new BenchmarkRun("captura", true, attempt with { Model = "chat", Scope = "Chat" },
                Origin: BenchmarkRun.Capture);
            var imported = new BenchmarkRun("externa", false, attempt with { Model = "externo" }, RunId: $"quotalab-{Guid.NewGuid():N}",
                BatchId: local.BatchId, Origin: BenchmarkRun.Imported);
            var log = BenchmarkStore.AttemptFile(imported.RunId, ".txt")!;
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.WriteAllText(log, "Registro local con el mismo ID");
            var older = new BenchmarkRun("antigua", true, attempt with { Model = "anterior" });
            File.WriteAllText(file, JsonSerializer.Serialize(new[] { local, capture, older, imported }));
            if (BenchmarkStore.PrepareImport(local).Protocol is not null)
                throw new InvalidOperationException("Una importación detallada conservó el protocolo de la máquina de origen.");

            var view = window.BenchmarksPanel.Open();
            var results = view.ResultsTab;
            void Open(TabItem tab)
            {
                ShellChecks.Navigate(window, "OverviewNav");
                tab.IsSelected = true;
                ShellChecks.Navigate(window, "BenchmarksNav");
            }

            Open(view.BmResultsTab);
            if (results.BenchmarkLeaderboardGrid.Items.Count != 3 || results.BenchmarkRunsGrid.Items.Count != 3
                || results.BenchmarkFilterTask.Items.Contains("externa") || !results.BenchmarkFilterTask.Items.Contains("captura")
                || !results.BenchmarkFilterTask.Items.Contains("antigua") || results.BmModelChoices.Children.Count != 3)
                throw new InvalidOperationException("Resultados mezcló importaciones con corridas locales o perdió capturas y registros antiguos.");
            if (results.FindName("BmResultSource") is not ListBox { SelectedIndex: 0, Visibility: Visibility.Visible } source)
                throw new InvalidOperationException("Falta el selector de resultados locales e importados.");
            CheckExports(window, "antigua", "captura", "propia");
            results.BenchmarkFilterTask.SelectedItem = "captura";
            CheckExports(window, "captura");
            results.BenchmarkRunsGrid.SelectedIndex = 0;
            source.SelectedIndex = 1;
            if (results.BenchmarkLeaderboardGrid.Items.Count != 1 || results.BenchmarkRunsGrid.Items.Count != 1
                || !results.BenchmarkFilterTask.Items.Contains("externa") || results.BenchmarkFilterTask.Items.Contains("propia")
                || results.BenchmarkRunDetailCard.Visibility == Visibility.Visible
                || results.BmUnitApiBtn.Visibility == Visibility.Visible)
                throw new InvalidOperationException("Importados heredó filtros, detalles o costos personales.");
            CheckExports(window, "externa");

            const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            typeof(MainWindow).GetField("lastSuiteBatchIds", fields)!.SetValue(window, new[] { "compartido" });
            typeof(MainWindow).GetField("pendingCompletion", fields)!.SetValue(window, true);
            Open(view.BmLibraryTab);
            if (view.Library.Completion.Visibility != Visibility.Visible || !Equals(view.Library.ScopePicker.SelectedValue, "propia"))
                throw new InvalidOperationException("Una importación alteró el resultado de una tanda local con el mismo ID.");
            view.Library.ViewBatchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!view.BmReportTab.IsSelected || view.Report.Runs is not [{ Task: "propia" }])
                throw new InvalidOperationException("El informe mezcló las fuentes del historial.");
            view.Report.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.Library.FilesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Open(view.BmResultsTab);
            if (source.SelectedIndex != 0 || results.BenchmarkRunsGrid.Items.Count != 3 || results.BenchmarkFilterTask.Items.Contains("externa"))
                throw new InvalidOperationException("Abrir los archivos no restauró el historial personal.");
            CheckExports(window, "antigua", "captura", "propia");

            source.SelectedIndex = 1;
            if (results.BmBatchFilter.Visibility == Visibility.Visible || !BenchmarkStore.Delete(imported))
                throw new InvalidOperationException("No se pudo salir del lote para consultar la importación.");
            if (!File.Exists(log)) throw new InvalidOperationException("Borrar la importación eliminó un registro local.");
            Open(view.BmResultsTab);
            if (source.Visibility == Visibility.Visible || source.SelectedIndex != 0 || results.BenchmarkRunsGrid.Items.Count != 3)
                throw new InvalidOperationException("El selector quedó activo después de eliminar la última importación.");
            foreach (var target in new[] { file, Path.Combine(Path.GetDirectoryName(file)!, "community.json") })
            {
                RejectOverwrite(() => BenchmarkStore.ExportCsv([local], target));
                RejectOverwrite(() => BenchmarkStore.ExportAnonymizedJson([local], target));
            }
        }
        finally
        {
            window.Close();
            if (original is null) File.Delete(file);
            else File.WriteAllBytes(file, original);
        }
    }

    private static void RejectOverwrite(Action save)
    {
        try { save(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Una exportación de Resultados pudo sobrescribir el historial de la app.");
    }

    private static void CheckExports(MainWindow window, params string[] tasks)
    {
        var rows = window.VisibleResultRuns();
        var prefix = Path.Combine(Path.GetDirectoryName(BenchmarkStore.BenchmarkFile)!, "legacy-scope");
        BenchmarkStore.ExportCsv(rows, prefix + ".csv");
        BenchmarkStore.ExportAnonymizedJson(rows, prefix + ".json");
        using var doc = JsonDocument.Parse(File.ReadAllText(prefix + ".json"));
        if (doc.RootElement.GetProperty("Runs").EnumerateArray().Any(row => row.TryGetProperty("Protocol", out _)))
            throw new InvalidOperationException("El JSON detallado expuso el protocolo de la prueba.");
        var json = doc.RootElement.GetProperty("Runs").EnumerateArray().Select(r => r.GetProperty("Task").GetString());
        var csv = File.ReadLines(prefix + ".csv").Skip(1).Select(line => line.Split(',')[5]);
        if (!json.Order().SequenceEqual(tasks) || !csv.Order().SequenceEqual(tasks))
            throw new InvalidOperationException("El JSON detallado o el CSV exportó tareas ajenas a la selección.");
    }
}

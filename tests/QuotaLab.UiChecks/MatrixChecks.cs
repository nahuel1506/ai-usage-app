using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class MatrixChecks
{
    internal static void Run()
    {
        var end = DateTimeOffset.UnixEpoch.AddYears(55);
        BenchmarkRun Trial(string task, string model, int score, int minute, double? drop, string version = "v1",
            string plan = "Plus", string? skills = null)
        {
            var at = end.AddMinutes(minute);
            var read = new BenchmarkReading(drop.HasValue ? "observed" : "shared", drop, at.AddMinutes(-1), at, null);
            return new BenchmarkRun(task, score == 10,
                new BenchmarkCandidate(at.AddMinutes(-1), at, "Codex", plan, "codex", model, "low",
                    60_000, 1, read, read, "Suite", SkillsHash: skills),
                new BenchmarkEvaluation("tests", score, 10, version, null), Origin: BenchmarkRun.Suite);
        }
        var runs = new[]
        {
            Trial("A", "sol", 1, 1, 10), Trial("A", "sol", 9, 2, 0),
            Trial("A", "sol", 4, 3, 10) with { RunStatus = BenchmarkRun.Interrupted },
            Trial("A", "sol", 10, 1, 0, plan: "Pro"),
            Trial("A", "sol", 7, 2, null, skills: "a"),
            Trial("B", "sol", 5, 4, 2), Trial("B", "sol", 9, 5, 1, skills: "a"),
            Trial("C", "sol", 8, 6, 4), Trial("C", "sol", 7, 7, 4, "v2", skills: "a"),
        };
        var groups = BenchmarkMatrix.Build(BenchmarkLeaderboardEngine.ComputeLeaderboard(runs, "5h", 1), null);
        var m = groups.Single(g => g.Scope.Plan == "Plus");
        if (groups.Length != 2 || m.Rows.Length != 4 || m.Columns.Length != 2
            || m.Rows.Single(r => r.Task.Name == "A").Entries.Single(e => !e.HasSkills) is not { ScorePct: 90, Median5h: 0 }
            || m.Rows.Where(r => r.Task.Name == "C").Any(r => r.Entries.Length != 1))
            throw new InvalidOperationException("Matriz mezcló planes, versiones, o no eligió el último resultado evaluado.");
        var common = m.CommonEntries;
        if (common.Length != 2 || common.Single(x => x.HasSkills) is not { ScorePct: 80, Median5h: null, DistinctTaskCount: 2 }
            || common.Single(x => !x.HasSkills) is not { ScorePct: 70, Median5h: 1 }
            || BenchmarkMatrix.Metric(common[0], "time") != 1)
            throw new InvalidOperationException("El promedio común cambió de muestra o convirtió una medición compartida en cero.");
        var protocol = new BenchmarkProtocol(new string('a', 64), "sol-a", 1800, null, true);
        var variants = new[]
        {
            Trial("A", "sol", 9, 4, 1) with { Protocol = protocol },
            Trial("A", "astra", 8, 4, 1) with { Protocol = protocol with { Variant = "astra-b" } },
            Trial("A", "sol", 7, 5, 2) with { Protocol = protocol with { Variant = "sol-b" } },
            Trial("A", "sol", 3, 7, 3) with { Protocol = protocol with { Version = new string('d', 64) } },
        };
        var separate = BenchmarkMatrix.Build(BenchmarkLeaderboardEngine.ComputeLeaderboard(variants, "time", 1), null).Single();
        if (separate.Columns.Length != 3 || separate.Rows.Length != 2 || separate.CommonEntries.Length != 3
            || separate.Rows.Single(row => row.Task.Protocol == protocol.Version).Entries.Length != 3)
            throw new InvalidOperationException("La variante pertenece a la columna de modelo, la versión del protocolo a la tarea.");

        CheckChart(m);
        var weekly = Trial("Semanal", "sol", 8, -1, 2, plan: "Free");
        CheckNavigation([.. variants, weekly with { Attempt = weekly.Attempt with { Short = BenchmarkReading.Unavailable } }]);
        var empty = BenchmarkMatrix.Build([], null);
        var results = new BenchmarkResultsTabView();
        if (empty.Length != 0 || results.AnalysisTabs.SelectedItem != results.MatrixTab)
            throw new InvalidOperationException("La matriz debe abrirse como vista inicial aun sin ejecuciones.");
        if (!results.AnalysisTabs.Items.Cast<TabItem>().SequenceEqual(
                [results.MatrixTab, results.BmRankingTab, results.BenchmarkRunsTab]))
            throw new InvalidOperationException("Resultados solo debe montar la matriz, la clasificación y los registros.");
    }

    private static void CheckChart(BenchmarkMatrix matrix)
    {
        var canvas = new Canvas();
        canvas.Measure(new Size(720, 260));
        canvas.Arrange(new Rect(0, 0, 720, 260));
        var row = matrix.Rows.Single(x => x.Task.Name == "A");
        var empty = new TextBlock();
        void Plot(string axis) => ChartRenderer.DrawBenchmarkScatterChart(canvas, empty, new TextBlock(), row.Entries,
            new Dictionary<string, SolidColorBrush>(), false, axis, true, null, null, "Aciertos", _ => { }, _ => { });
        Plot("5h");
        if (canvas.Children.OfType<Ellipse>().Count(dot => dot.Tag is string) != 1)
            throw new InvalidOperationException("Se perdió el cero medido o se inventó un punto de cuota compartida.");
        Plot("time");
        if (canvas.Children.OfType<Ellipse>().Count(dot => dot.Tag is string) != 2)
            throw new InvalidOperationException("Tiempo no incluyó los resultados sin cuota aislada.");
        Plot("api");
        if (empty.Visibility != Visibility.Visible || canvas.Children.Count != 0)
            throw new InvalidOperationException("Se conservaron puntos de otro eje cuando faltaba el costo API.");
    }

    private static void CheckNavigation(BenchmarkRun[] runs)
    {
        var file = BenchmarkStore.BenchmarkFile;
        if (System.IO.Path.GetDirectoryName(file) != Environment.GetEnvironmentVariable("QUOTALAB_DATA_DIR")
            || !System.IO.Path.GetFullPath(file).StartsWith(System.IO.Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La matriz requiere un historial temporal para las pruebas.");
        var before = File.Exists(file) ? File.ReadAllBytes(file) : null;
        var window = new MainWindow();
        try
        {
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            File.WriteAllText(file, JsonSerializer.Serialize(runs));
            var shell = window.BenchmarksPanel.Open();
            shell.BmResultsTab.IsSelected = true;
            Click((Button)window.FindName("BenchmarksNav"));
            var ui = shell.ResultsTab;
            if (ui.MatrixScopePicker.Items.Count != 2 || ui.MatrixGrid.ColumnDefinitions.Count != 4)
                throw new InvalidOperationException($"La matriz perdió configuraciones o mezcló planes ({ui.MatrixScopePicker.Items.Count}, {ui.MatrixGrid.ColumnDefinitions.Count}).");

            Click(ui.MatrixCommon);
            if (ui.BmScatterTitle.Text != "Tareas en común")
                throw new InvalidOperationException("La matriz no enfocó las tareas comunes.");
            Click(ui.MatrixGrid.Children.OfType<Button>().First(b => Grid.GetRow(b) == 4 && Grid.GetColumn(b) == 1));
            if (ui.BmScatterTitle.Text == "Tareas en común")
                throw new InvalidOperationException("Elegir una celda no enfocó su tarea.");
            Click(ui.BmTimeBtn);
            if (!ui.MatrixUnits.Text.Contains("tiempo") || ui.MatrixDetail.Children.Count == 0)
                throw new InvalidOperationException("El eje, las celdas y el detalle no avanzaron juntos.");
            Click(ui.BmWindow5hBtn);
            ui.MatrixScopePicker.SelectedIndex = 1;
            if (ui.BmWindow5hBtn.Visibility == Visibility.Visible || !ui.MatrixUnits.Text.Contains("semanal"))
                throw new InvalidOperationException("La matriz ofreció la cuota de otro plan.");
            Click(ui.BmFilterToggle);
            if (ui.BmResultFilters.Visibility != Visibility.Visible)
                throw new InvalidOperationException("No se pueden abrir los filtros de comparación.");
            ui.AnalysisTabs.SelectedItem = ui.BmRankingTab;
            if (ui.MatrixHeading.Visibility == Visibility.Visible || ui.BmWindow5hBtn.Visibility != Visibility.Visible
                || ui.BenchmarkLeaderboardGrid.Items.Count == 0)
                throw new InvalidOperationException("La clasificación heredó el plan o el título de la matriz.");
            ui.OpenResultFiles();
            if (ui.AnalysisTabs.SelectedItem != ui.BenchmarkRunsTab || ui.BenchmarkRunsGrid.Items.Count == 0)
                throw new InvalidOperationException("Se perdió el acceso a archivos e historial.");
        }
        finally
        {
            window.Close();
            if (before is null) File.Delete(file);
            else File.WriteAllBytes(file, before);
        }
    }
}

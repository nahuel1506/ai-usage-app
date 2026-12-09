using System.IO;
using System.Reflection;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Benchmarks;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;

internal static class ExperimentChecks
{
    internal static void Run()
    {
        var file = BenchmarkStore.BenchmarkFile;
        if (Path.GetDirectoryName(file) != Environment.GetEnvironmentVariable("QUOTALAB_DATA_DIR")
            || !Path.GetFullPath(file).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Bitácora requiere un historial temporal.");
        var original = File.Exists(file) ? File.ReadAllBytes(file) : null;
        var window = new MainWindow();
        try
        {
            var end = DateTimeOffset.UtcNow.AddDays(-1);
            var reading = new BenchmarkReading("observed", 0, end.AddSeconds(-30), end, null);
            var attempt = new BenchmarkCandidate(end.AddSeconds(-30), end, "Codex", "Pro", "codex",
                "modelo", "Alto", 30000, 1, BenchmarkReading.Unavailable, reading, Scope: "Suite");
            var local = new BenchmarkRun("ejemplo", true, attempt, BatchId: "lote", Origin: BenchmarkRun.Suite);
            var second = local with { Attempt = attempt with { Week = reading with { Status = "shared", Drop = null }, SkillsHash = "1234567890", SkillsLabel = "ejemplo" } };
            var captured = local with { Task = "manual", BatchId = null, Origin = BenchmarkRun.Capture, Attempt = attempt with { Scope = "Chat", Sent = end.AddHours(-5) } };
            var imported = local with { Task = "externa", Origin = BenchmarkRun.Imported };
            File.WriteAllText(file, JsonSerializer.Serialize(new[] { local, second, captured, imported }));
            ShellChecks.Navigate(window, "BenchmarksNav");
            var view = window.BenchmarksPanel.Open();
            if (view.BenchmarksTabControl.SelectedItem is not TabItem { Name: "BmJournalTab" })
                throw new InvalidOperationException("Benchmarks tiene que abrir la Bitácora.");
            var journal = view.Journal;
            var entries = journal.Experiments;
            var runs = journal.Attempts;
            if (entries.Items.Count != 2 || runs.Items.Count != 2)
                throw new InvalidOperationException("Se perdió la captura, se mezcló una importación o se agrupó el A/B.");
            if (!runs.Items.Cast<JournalAttempt>().Any(row => row.Weekly == "0 %")
                || !runs.Items.Cast<JournalAttempt>().Any(row => row.Weekly.StartsWith("Compartid")))
                throw new InvalidOperationException("Hay que distinguir una baja real de cero de una lectura compartida.");
            if (journal.FiveHeader.Visibility == Visibility.Visible || journal.WeekHeader.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Se ofreció la ventana de 5 h en un historial solo semanal.");
            journal.Search.Text = "manual";
            if (entries.Items.Count != 1 || journal.RepeatButton.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("El filtro de la Bitácora no respeta las capturas.");
            journal.Search.Clear();
            entries.SelectedIndex = 1;
            if (runs.Items.Count != 1) throw new InvalidOperationException("La captura heredó las corridas del lote.");
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(view.CompareButton);
            if (!view.BmResultsTab.IsSelected) throw new InvalidOperationException("Comparar no abre los resultados.");
            Click(view.LocalButton);
            if (!view.ResultsTab.BmRankingTab.IsSelected) throw new InvalidOperationException("Falta el acceso a los análisis detallados.");
            Click(view.CompareButton);
            if (!view.ResultsTab.MatrixTab.IsSelected) throw new InvalidOperationException("Comparar no vuelve a la matriz.");
            Click(view.CommunityButton);
            if (!view.BmCommunityTab.IsSelected) throw new InvalidOperationException("Falta el acceso a Comunidad.");
            Click(view.NewButton);
            if (!view.BmRunTab.IsSelected) throw new InvalidOperationException("Nueva prueba no abre la preparación.");
            Click(view.JournalButton);
            if (view.BenchmarksTabControl.SelectedIndex != 0) throw new InvalidOperationException("No se puede volver a la Bitácora.");
            CheckDraft(window, view, local, file);
            CheckProjectResult(window, view);
        }
        finally
        {
            window.Close();
            if (original is null) File.Delete(file);
            else File.WriteAllBytes(file, original);
        }
    }
    private static void CheckDraft(MainWindow window, BenchmarksView view, BenchmarkRun sample, string file)
    {
        // Supply an offline catalog before enabling the provider. No process or account is used.
        FieldInfo Field(string name) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        Field("requestedVersusCatalogs").SetValue(window, true);
        Field("detectedCodexPath").SetValue(window, "offline");
        var providers = (Dictionary<ProviderKind, ProviderState>)Field("providers").GetValue(window)!;
        providers[ProviderKind.Codex].Detected = true;
        var catalogs = (Dictionary<ProviderKind, BenchmarkModelOption[]>)Field("versusLiveCatalogs").GetValue(window)!;
        catalogs[ProviderKind.Codex] = [new("sample", "Modelo de prueba", "codex", [new("low", "low-id"), new("high", "high-id")])];
        var task = BenchmarkCatalog.Tasks.First(t => t.NativeTask != null);
        var run = sample with { Task = task.Id, Trial = new(0, 1, 2, false),
            Protocol = new(new string('a', 64), "high-id", 900, null, true),
            Attempt = sample.Attempt with { Model = "Nombre anterior", Effort = "Alto" } };
        File.WriteAllText(file, JsonSerializer.Serialize(new[] { run }));
        ShellChecks.Navigate(window, "OverviewNav");
        view.Journal.Search.Clear();
        ShellChecks.Navigate(window, "BenchmarksNav");
        var editor = view.RunTab;
        editor.QueueSearch.Text = "no coincide";
        view.Journal.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!view.BmRunTab.IsSelected || editor.ReviewStep.Visibility != Visibility.Visible
            || editor.GuideTotal.Text != "2" || editor.QueueSearch.Text != ""
            || editor.BenchmarkTaskPicker.SelectedItem is not TaskTemplate selected || selected.Id != task.Id
            || !editor.ReviewModels.Text.Contains("Alto") || editor.TrackingPanel.Visibility != Visibility.Collapsed
            || BenchmarkStore.ReadResultScopes().Local.Length != 1)
            throw new InvalidOperationException($"Repetir debe recuperar el modelo por variante, las rondas y la tarea sin ejecutar. {editor.ReviewModels.Text} · {editor.BenchmarkSetupError.Text}");
    }
    private static void CheckProjectResult(MainWindow window, BenchmarksView view)
    {
        var id = Guid.NewGuid().ToString("N");
        var folder = Path.Combine(Environment.GetEnvironmentVariable("QUOTALAB_DATA_DIR")!, "laboratory", id);
        Directory.CreateDirectory(folder);
        try
        {
            var experiment = new LabExperiment
            {
                Id = id, Created = DateTimeOffset.Now, Status = "Finalizado",
                Spec = new() { Source = "proyecto", Name = "Landing", Blind = true, Prompt = "Probar vista" },
                Results = [new() { Slot = "Original" }, new() { Slot = "A", Report = "Informe A", DurationMs = 7000 },
                    new() { Slot = "B", Report = "Informe B", DurationMs = 5000 }]
            };
            File.WriteAllBytes(Path.Combine(folder, "experiment.json"), JsonSerializer.SerializeToUtf8Bytes(experiment, LabWorker.Json));
            var controller = typeof(MainWindow).GetField("labEditor", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            typeof(LabEditorController).GetMethod("InvalidateJournal", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(controller, null);
            ShellChecks.Navigate(window, "OverviewNav");
            view.JournalButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ShellChecks.Navigate(window, "BenchmarksNav");
            var journal = view.Journal;
            if (journal.Experiments.Items.OfType<JournalEntry>().SingleOrDefault(e => e.LabId == id) is not { } entry)
                throw new Exception("El historial único debe incluir proyectos pendientes de evaluación.");
            journal.Experiments.SelectedItem = entry;
            if (!view.BmJournalTab.IsSelected || journal.FindName("ProjectResult") is not LabResultsView { Visibility: Visibility.Visible } result ||
                !result.Title.Text.Contains("Landing") || journal.FindName("ReviewButton") != null)
                throw new Exception("La selección debe abrir los resultados del proyecto en la misma pantalla.");
            journal.Experiments.SelectedItem = journal.Experiments.Items.OfType<JournalEntry>().First(x => x.LabId == null);
            if (result.Visibility == Visibility.Visible || journal.Attempts.Items.Count == 0)
                throw new Exception("Al elegir un lote deben volver sus corridas.");
        }
        finally { Directory.Delete(folder, true); }
    }
}

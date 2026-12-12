using System.Windows;
using System.Windows.Controls;
using static QuotaLab.Core.Formatting.Formatters;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;

namespace QuotaLab;

public partial class MainWindow
{
    private void WireExperimentJournal(BenchmarksView view)
    {
        var journal = view.Journal;
        view.Library.TaskRequested += id => PrepareSingleTask(id, allowCustom: true);
        view.Library.EntrySelected += id =>
        {
            journal.SelectEntry(id);
            view.BmDetailTab.IsSelected = true;
        };
        view.Library.History.RunSelected += run =>
        {
            journal.RequestRun(new(run));
            view.BmDetailTab.IsSelected = true;
        };
        view.Library.PendingButton.Click += (_, _) => OpenTracking();
        view.Library.QueueRequested += PrepareLibraryQueue;
        view.Library.ProjectRequested += BeginProjectBenchmark;
        view.TrackingRequested += OpenTracking;
        view.Library.FilesRequested += () =>
        {
            ResetResultFilters(imported: false);
            view.ResultsTab.OpenResultFiles();
            view.BmResultsTab.IsSelected = true;
        };
        view.RunTab.CancelRequested += OpenBenchmarkLibrary;
        view.LabTab.CancelRequested += OpenBenchmarkLibrary;
        journal.NewRequested += OpenBenchmarkLibrary;
        journal.TrackingRequested += OpenTracking;
        journal.ExperimentSelected += RenderExperiment;
        journal.AttemptSelected += RenderExperimentAttempt;
        journal.RepeatRequested += RepeatExperiment;
        LabJournalChanged += RefreshVisibleJournal;
    }

    private void OpenBenchmarkLibrary() => BenchmarksUi.BmLibraryTab.IsSelected = true;

    private bool PrepareSingleTask(string id, bool allowCustom)
    {
        if (benchmarkSuiteRunning) { OpenTracking(); return false; }
        var task = RunUi.BenchmarkTaskPicker.Items.OfType<TaskTemplate>().FirstOrDefault(item => item.Id == id);
        if (task == null || task.IsCustom && !allowCustom)
        {
            OpenBenchmarkLibrary();
            BenchmarksUi.Library.ShowNotice("La tarea ya no está disponible para los agentes detectados.");
            return false;
        }
        RunUi.QueueSearch.Clear();
        RunUi.TaskMode.SelectedIndex = 0;
        RunUi.BenchmarkTaskPicker.SelectedItem = task;
        OpenCatalogPreparation();
        return true;
    }

    private void PrepareLibraryQueue()
    {
        if (benchmarkSuiteRunning) { OpenTracking(); return; }
        RunUi.TaskMode.SelectedIndex = 1;
        OpenCatalogPreparation();
    }

    private void OpenCatalogPreparation()
    {
        preparedExperiment = null;
        BenchmarksUi.BmRunTab.IsSelected = true;
        RunUi.BenchmarkSetupError.Visibility = Visibility.Collapsed;
        RunUi.ShowPreparation();
    }

    private void OpenTracking()
    {
        var workspace = BenchmarksUi;
        if (labEditor?.IsRunning == true)
        {
            workspace.BmLabTab.IsSelected = true;
            return;
        }
        workspace.BmRunTab.IsSelected = true;
        RunUi.ShowTracking();
    }

    private void RefreshVisibleJournal()
    {
        if (activePage == "benchmarks" && MountedBenchmarks is { } view && (view.BmDetailTab.IsSelected || view.BmLibraryTab.IsSelected))
            RenderBenchmarks();
    }

    private void RenderExperimentJournal(BenchmarkRun[] local, string? error = null)
    {
        var journal = BenchmarksUi.Journal;
        journal.Populate(ExperimentJournal.History(local, GetLabJournal()), error);
    }

    private void RenderExperiment(JournalEntry entry)
    {
        var ui = BenchmarksUi.Journal;
        if (entry.LabId is { } project)
        {
            ui.ShowProject(!entry.LabRunning && labEditor.OpenExperiment(project), entry.LabRunning);
            return;
        }
        ui.ShowCatalog();
        ui.ExperimentName.Text = entry.Name;
        ui.Metadata.Text = entry.Metadata;
        ui.RepeatButton.Visibility = VisibleWhen(entry.Runs.Length > 0 && entry.Runs.All(r => r.Origin != BenchmarkRun.Capture)
            && BenchmarkCatalog.Tasks.Any(t => t.Id == entry.Runs[0].Task && t.CanRunIsolated && !t.IsCustom));
        var windows = RecordedBenchmarkWindows(entry.Runs);
        var requested = ui.TakeRequestedRun()?.Run;
        var previous = requested ?? (ui.Attempts.SelectedItem as JournalAttempt)?.Run;
        var rows = entry.Runs.Select((run, i) => new JournalAttempt(run, i, windows)).ToArray();
        ui.Attempts.ItemsSource = rows;
        ui.Attempts.SelectedItem = rows.FirstOrDefault(r => ReferenceEquals(r.Run, previous))
            ?? rows.FirstOrDefault(r => previous is not null && r.Run.SameEntry(previous)) ?? rows.FirstOrDefault();
        ui.ShowAttempts(entry.Id, requested != null);
    }

    private void RenderExperimentAttempt(JournalAttempt row)
    {
        var ui = BenchmarksUi.Journal;
        var run = row.Run;
        var attempt = run.Attempt;
        ui.Actions.Children.Clear();
        ui.Evidence.Children.Clear();
        ui.Balances.Children.Clear();
        AddMetric(run.IsOptimization ? "Calidad" : "Resultado", row.Score);
        if (row.Windows.HasFiveHours) AddBalance("Uso 5 h", attempt.Measurement(false));
        if (row.Windows.HasWeekly) AddBalance("Uso semanal", attempt.Measurement(true));
        AddMetric("Duración", row.Duration);
        ui.BalancePanel.Visibility = Visibility.Visible;
        var (verdict, color) = Ui.FormatVerdict(run);
        var condition = $"{row.Letter} · {row.Condition}";
        ui.Actions.Children.Add(new TextBlock
        {
            Text = row.Score == verdict ? condition : $"{condition}   {verdict}", Foreground = color, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 20, 4),
        });
        AddBenchmarkLogAction(ui.Actions, run, compact: false);
        Ui.AddArtifactGradeButtons(ui.Actions, run, OpenBenchmarkArtifact, GradeBenchmarkRun, compact: false);
        if (ui.Attempts.Items.Count > 1 && !string.IsNullOrWhiteSpace(run.BatchId))
        {
            var compare = new Button { Content = "Comparar lote", Style = Ui.FindStyle("SegmentButton") };
            SetBenchmarkActionIcon(compare, "IconCompareGeo");
            compare.Click += (_, _) =>
            {
                ResetResultFilters(imported: false);
                resultBatchIds = [run.BatchId];
                ResultsUi.AnalysisTabs.SelectedItem = ResultsUi.MatrixTab;
                BenchmarksUi.BmResultsTab.IsSelected = true;
                BenchmarksUi.BenchmarkResultsScroll.ScrollToTop();
            };
            ui.Actions.Children.Add(compare);
        }
        var tests = ui.TestEvidence(row);
        if (run.Evaluation?.Detail is { } detail && !string.IsNullOrWhiteSpace(detail))
        {
            // The runner appends individual failures after the summary. The test list already names them.
            var summary = tests is null ? detail : string.Join("\n", detail.Split('\n')
                .Where(line => !line.StartsWith("Fallaron:", StringComparison.Ordinal)));
            if (!string.IsNullOrWhiteSpace(summary)) AddNote(summary);
        }
        var lines = new List<string> { $"{attempt.Sent.ToLocalTime():dd/MM HH:mm:ss}" };
        if (attempt.PlanForValue is { } plan) lines.Add(plan);
        if (attempt.Calls is { } calls) lines.Add(calls == 1 ? "1 llamada" : $"{calls:N0} llamadas");
        if (attempt.TokensTotal is { } tokens) lines.Add($"{tokens:N0} tokens");
        AddNote(string.Join("  ·  ", lines));
        if (run.RunId is { } id && benchmarkApiCosts.TryGetValue(id, out var price))
            AddNote("Equivalente API estimado · " + price.FormatCompact() + " USD");
        if (attempt.HasSkills)
            AddNote(attempt.SkillsActivated is { Length: > 0 } used
                ? "Skills activadas · " + string.Join(", ", used)
                : "Skills disponibles · " + attempt.NormalizedSkills);
        if (tests is not null) ui.Evidence.Children.Add(tests);

        StackPanel AddMetric(string label, string value)
        {
            var line = new StackPanel { MinWidth = 132, Margin = new Thickness(0, 0, 28, 4) };
            line.Children.Add(new TextBlock { Text = label, Style = Ui.FindStyle("Meta") });
            line.Children.Add(new TextBlock
            {
                Text = value, FontSize = 18, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 2, 0, 2)
            });
            ui.Balances.Children.Add(line);
            return line;
        }

        void AddBalance(string label, BenchmarkReading reading)
        {
            var line = AddMetric(label, Ui.FormatReading(reading));
            if (reading is { Status: "observed" or "partial", Drop: not null, Available: { } balance }
                && balance.Before is >= 0 and <= 100 && balance.After is >= 0 and <= 100)
                line.Children.Add(new TextBlock
                {
                    Text = $"Saldo  {Percent(balance.Before)} → {Percent(balance.After)}",
                    Style = Ui.FindStyle("Meta")
                });
            if (reading.Before is { } start && reading.After is { } end)
                line.ToolTip = $"Lecturas · {start.ToLocalTime():HH:mm:ss} → {end.ToLocalTime():HH:mm:ss}";
        }

        void AddNote(string text) => ui.Evidence.Children.Add(new TextBlock
        {
            Text = text, Style = Ui.FindStyle("Meta"), FontSize = 12,
            Margin = new Thickness(0, 2, 0, 4), TextWrapping = TextWrapping.Wrap,
        });
    }
}

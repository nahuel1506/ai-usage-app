using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
        view.Library.QueueRequested += PrepareLibraryQueue;
        view.Library.ProjectRequested += BeginProjectBenchmark;
        view.TrackingRequested += OpenTracking;
        view.CompareRequested += () =>
        {
            if (resultBatchIds.Length > 0) ResetResultFilters(imported: false);
        };
        view.FilesRequested += () =>
        {
            view.BmResultsTab.IsSelected = true;
            view.ResultsTab.OpenResultFiles();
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
        if (activePage == "benchmarks" && MountedBenchmarks?.BmJournalTab.IsSelected == true)
            RenderBenchmarks();
    }

    private void RenderExperimentJournal(BenchmarkRun[] local, string? error = null)
    {
        var journal = BenchmarksUi.Journal;
        var tracking = benchmarkSuiteRunning && !labEditor.IsRunning;
        var pending = RunUi.PendingQueueBanner.Visibility == Visibility.Visible;
        journal.Resume.Visibility = VisibleWhen(tracking || pending);
        journal.ResumeTitle.Text = tracking && RunUi.BenchmarkTaskPicker.SelectedItem is TaskTemplate task && !RunUi.MultipleTasks
            ? task.QueueLabel ?? task.Label : tracking ? "Prueba en curso" : "Retomar cola";
        journal.LiveProgress.Visibility = VisibleWhen(tracking);
        if (tracking)
            journal.LiveProgress.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                new Binding("Value") { Source = RunUi.BenchmarkRunProgress, Mode = BindingMode.OneWay });
        journal.ResumeText.SetBinding(TextBlock.TextProperty, new Binding("Text")
        {
            Source = tracking ? RunUi.BenchmarkLiveHeadline : RunUi.PendingQueueSummaryText,
        });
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
        ui.FiveHeader.Visibility = VisibleWhen(windows.HasFiveHours);
        ui.WeekHeader.Visibility = VisibleWhen(windows.HasWeekly);
        var previous = (ui.Attempts.SelectedItem as JournalAttempt)?.Run;
        var rows = entry.Runs.Select((run, i) => new JournalAttempt(run, i, windows)).ToArray();
        ui.Attempts.ItemsSource = rows;
        ui.Attempts.SelectedItem = rows.FirstOrDefault(r => ReferenceEquals(r.Run, previous))
            ?? rows.FirstOrDefault(r => previous?.RunId != null && r.Run.SameEntry(previous)) ?? rows.FirstOrDefault();
    }

    private void RenderExperimentAttempt(JournalAttempt row)
    {
        var ui = BenchmarksUi.Journal;
        var run = row.Run;
        var attempt = run.Attempt;
        ui.Actions.Children.Clear();
        ui.Evidence.Children.Clear();
        ui.Balances.Children.Clear();
        if (row.Windows.HasFiveHours) AddBalance("5 h", attempt.Measurement(false));
        if (row.Windows.HasWeekly) AddBalance("Semanal", attempt.Measurement(true));
        ui.BalancePanel.Visibility = VisibleWhen(ui.Balances.Children.Count > 0);
        var (verdict, color) = Ui.FormatVerdict(run);
        ui.Actions.Children.Add(new TextBlock
        {
            Text = $"{row.Letter} · {row.Condition}   {verdict}", Foreground = color, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 20, 4),
        });
        AddBenchmarkLogAction(ui.Actions, run, compact: false);
        Ui.AddArtifactGradeButtons(ui.Actions, run, OpenBenchmarkArtifact, GradeBenchmarkRun, compact: false);
        if (!string.IsNullOrWhiteSpace(run.BatchId))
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
        var lines = new List<string> { $"{attempt.Sent.ToLocalTime():dd/MM HH:mm:ss}" };
        if (attempt.PlanForValue is { } plan) lines.Add(plan);
        if (attempt.Calls is { } calls) lines.Add(calls == 1 ? "1 llamada" : $"{calls:N0} llamadas");
        if (attempt.TokensTotal is { } tokens) lines.Add($"{tokens:N0} tokens");
        AddNote(string.Join("  ·  ", lines));
        if (attempt.HasSkills)
            AddNote(attempt.SkillsActivated is { Length: > 0 } used
                ? "Skills activadas · " + string.Join(", ", used)
                : "Skills disponibles · " + attempt.NormalizedSkills);
        if (BenchmarkTestList.Build(run.Evaluation) is { } tests) ui.Evidence.Children.Add(tests);
        else if (!string.IsNullOrWhiteSpace(run.Evaluation?.Detail)) AddNote(run.Evaluation.Detail);

        void AddBalance(string label, BenchmarkReading reading)
        {
            if (reading is not { Status: "observed" or "partial", Drop: not null, Available: { } balance }
                || balance.Before is < 0 or > 100 || balance.After is < 0 or > 100) return;
            var line = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            line.Children.Add(new TextBlock
            {
                Text = reading.Status == "partial" ? $"{label} · parcial" : label,
                Style = Ui.FindStyle("Meta"), Margin = new Thickness(0, 0, 12, 0),
            });
            line.Children.Add(new TextBlock
            {
                Text = $"{Percent(balance.Before)} → {Percent(balance.After)}", FontSize = 12,
                FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Right,
            });
            if (reading.Before is { } start && reading.After is { } end)
                line.ToolTip = $"Lecturas · {start.ToLocalTime():HH:mm:ss} → {end.ToLocalTime():HH:mm:ss}";
            ui.Balances.Children.Add(line);
        }

        void AddNote(string text) => ui.Evidence.Children.Add(new TextBlock
        {
            Text = text, Style = Ui.FindStyle("Meta"), FontSize = 12,
            Margin = new Thickness(0, 2, 0, 4), TextWrapping = TextWrapping.Wrap,
        });
    }
}

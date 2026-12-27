using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;

namespace QuotaLab;

public partial class MainWindow
{
    private string[] lastSuiteBatchIds = [];
    private bool pendingCompletion;

    private BenchmarkRun[] LastSuiteRuns()
    {
        var ids = lastSuiteBatchIds.ToHashSet(StringComparer.Ordinal);
        return BenchmarkBatch.Latest(estimateHistory.Where(r => r.Origin == BenchmarkRun.Suite &&
            r.BatchId != null && ids.Contains(r.BatchId)));
    }

    private void ShowPendingCompletion()
    {
        if (!pendingCompletion) return;
        var runs = LastSuiteRuns();
        if (runs.Length == 0) return;
        pendingCompletion = false;
        var results = BenchmarksUi.Library;
        var task = runs[0].Task;
        results.Ranking.Open(runs.All(r => r.Task == task) ? task : null);
        results.Ranking.ShowCompleted(runs);
    }

    private void JumpToBenchmarkResultsTab(object sender, RoutedEventArgs e)
    {
        var runs = LastSuiteRuns();
        if (runs.Length == 0) OpenBenchmarkLibrary();
        else OpenBatchReport(runs);
    }

    private void WireBatchReport(BenchmarksView view)
    {
        var report = view.Report;
        report.Back.Click += (_, _) => OpenBenchmarkLibrary();
        report.Criteria.Click += (_, _) => ShowBenchmarkCriteria(report.Criteria, report.Tasks);
        report.RepeatButton.Click += (_, _) => RepeatSuite(report.Runs);
        report.AttemptRequested += ShowHistoricAttempt;
    }

    private void OpenBatchReport(BenchmarkRun[] runs)
    {
        if (runs.Length == 0) return;
        var view = BenchmarksUi;
        view.Report.Show(runs, benchmarkApiCosts);
        view.BmReportTab.IsSelected = true;
    }

    private void ShowBenchmarkCriteria(FrameworkElement anchor, TaskTemplate[] tasks)
    {
        var title = tasks.Length == 1 ? GuideTask.Describe(tasks[0]).Name : "Criterios de evaluación";
        RankingDialog.Show(anchor, title, "", _ =>
        {
            var body = new StackPanel();
            foreach (var task in tasks)
            {
                var guide = GuideTask.Describe(task);
                if (tasks.Length > 1) body.Children.Add(Text(guide.Name, 15));
                body.Children.Add(Text(guide.Summary, 12, "TextMuted"));
                if (GuideTask.Goal(task.NativeTask) is { } summary)
                    body.Children.Add(Paragraph(summary, 14, "TextPrimary"));
                body.Children.Add(Paragraph(task.Checks, 13, "TextPrimary"));
                if (!string.IsNullOrWhiteSpace(task.EmpiricalSummary))
                    body.Children.Add(Paragraph(task.EmpiricalSummary, 12, "TextMuted"));
                if (Uri.TryCreate(task.Source, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                {
                    var source = Link("Fuente oficial", () =>
                    {
                        try
                        {
                            using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                        }
                        catch (System.ComponentModel.Win32Exception)
                        {
                            body.Children.Add(Text("No se pudo abrir la fuente en el navegador.", 12, "AccentDanger"));
                        }
                    });
                    source.HorizontalAlignment = HorizontalAlignment.Left;
                    body.Children.Add(source);
                }
                if (tasks.Length > 1) body.Children.Add(new Border { Height = 16 });
            }
            return body;
        }, 620);
    }

    private void ShowHistoricAttempt(BenchmarkRun run)
    {
        if (run.RunStatus == BenchmarkRun.Running) { OpenTracking(); return; }
        var anchor = Keyboard.FocusedElement is FrameworkElement { IsVisible: true } focused &&
            Window.GetWindow(focused) == this ? focused : (FrameworkElement)BenchmarksUi;
        var task = BenchmarkCatalog.Tasks.FirstOrDefault(t => t.Id == run.Task);
        var title = task == null ? run.Task : GuideTask.Describe(task).Name;
        var status = BenchmarksUi.Library.Ranking.StatusFor(run);
        RankingDialog.Show(anchor, title, "", _ => AttemptDetail(run, status), 608);
    }

    private StackPanel AttemptDetail(BenchmarkRun run, string status)
    {
        var attempt = run.Attempt;
        var body = new StackPanel();
        body.Children.Add(Model(attempt));
        var score = BenchmarkLeaderboardEngine.RunScorePct(run);
        var verdict = score == null ? Ui.FormatVerdict(run).Text : Score(run);
        var heading = new DockPanel { Margin = new Thickness(0, 11, 0, 6) };
        if (run.Evaluation is { Completed: { } done, Total: { } all } && done >= 0 && done <= all && all > 0)
        {
            var caption = run.IsOptimization ? $"{done} de {all} válidos" :
                all == done ? "Todos los casos aprobados" : all - done == 1 ? "1 fallo" : $"{all - done} fallos";
            var count = Text(caption, 12, "TextMuted");
            DockPanel.SetDock(count, Dock.Right);
            heading.Children.Add(count);
        }
        heading.Children.Add(Text(verdict, 20));
        body.Children.Add(heading);
        if (score.HasValue)
        {
            var bar = new ProgressBar { Value = score.Value, Maximum = 100, Height = 5, Margin = new Thickness(0, 0, 0, 12) };
            bar.SetResourceReference(Control.ForegroundProperty, "AccentSecondary");
            bar.SetResourceReference(Control.BackgroundProperty, "TrackBg");
            body.Children.Add(bar);
        }
        var failures = BenchmarkChecks.ExtractFailedTests(run.Evaluation);
        if (failures.Length > 0)
        {
            body.Children.Add(Text("Casos que fallaron", 13, strong: true));
            foreach (var test in failures.Take(5))
            {
                var row = new DockPanel { Margin = new Thickness(0, 7, 0, 3) };
                row.Children.Add(Ui.Icon("IconFailureGeo", "AccentAmber", 14, new Thickness(0, 0, 8, 0)));
                row.Children.Add(Text(BenchmarkChecks.HumanizeTestName(test)));
                body.Children.Add(row);
            }
            if (failures.Length > 5) body.Children.Add(Text($"Y {failures.Length - 5} más en la evidencia.", 12, "TextMuted"));
        }
        else if (score == null && !string.IsNullOrWhiteSpace(run.Evaluation?.Detail))
            body.Children.Add(Paragraph(run.Evaluation.Detail, 12, "TextMuted"));
        body.Children.Add(BenchmarkBatchReport.UsageStrip([run], benchmarkApiCosts));
        body.Children.Add(Text(attempt.HasSkills ? $"Skills disponibles · {attempt.NormalizedSkills}" : "Sin skills", 12, "TextMuted"));
        if (attempt.SkillsActivated is { Length: > 0 } used)
            body.Children.Add(Paragraph("Skills activadas · " + string.Join(", ", used), 12, "TextMuted"));
        body.Children.Add(Paragraph($"{attempt.Sent.ToLocalTime():dd MMM · HH:mm} · {status}", 12, "TextMuted"));

        var actions = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
        void Add(string label, Action action)
        {
            var open = Link(label, () => { ActivityDialogs.Close(); action(); });
            open.Margin = new Thickness(0, 0, 16, 0);
            AutomationProperties.SetName(open, label);
            actions.Children.Add(open);
        }
        Add("Ver evidencia", () => OpenBenchmarkResult(run));
        if (run.Origin == BenchmarkRun.Suite && !benchmarkSuiteRunning && BenchmarkCatalog.Tasks.Any(t => t.Id == run.Task && t.CanRunIsolated && !t.IsCustom))
            Add("Usar configuración", () => PrepareHistoricConfiguration(run, [run.Task]));
        if (!BenchmarksUi.BmReportTab.IsSelected && !string.IsNullOrWhiteSpace(run.BatchId) && run.Origin == BenchmarkRun.Suite)
            Add("Ver tanda", () => OpenBatchReport(BenchmarkBatch.ForAttempt(run, estimateHistory)));
        body.Children.Add(actions);
        return body;
    }

    private static TextBlock Paragraph(string value, double size, string color)
    {
        var text = Text(value, size, color);
        text.Margin = new Thickness(0, 7, 0, 5);
        return text;
    }
}

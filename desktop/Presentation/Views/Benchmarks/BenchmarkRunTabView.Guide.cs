using System.Windows;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkRunTabView
{
    private bool running;

    internal event Action? CancelRequested;

    internal void ShowPreparation()
    {
        if (running) { ShowTracking(); return; }
        BenchmarkQueuePanel.IsExpanded = MultipleTasks;
        SetTracking(false);
    }

    internal void ShowTracking() => SetTracking(true);

    private void SetTracking(bool tracking)
    {
        TrackingPanel.Visibility = Visible(tracking);
        BenchmarkSetup.Visibility = BenchmarkLaunchFooter.Visibility = OpenTracking.Visibility = Visible(!tracking);
        BenchmarkRunScroll.ScrollToTop();
    }

    internal void SetRunning(bool active)
    {
        running = active;
        ReturnToPreparation.Visibility = Visible(!active);
        BenchmarkRunFooter.Visibility = Visible(active);
        if (active) ShowTracking();
    }

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    private void ReturnToLibrary(object sender, RoutedEventArgs e) => CancelRequested?.Invoke();
    private void TrackRuns(object sender, RoutedEventArgs e) => ShowTracking();
    private void ReturnFromTracking(object sender, RoutedEventArgs e) => ShowPreparation();

    internal void UpdateGuide(BenchmarkGuideSummary summary, string[] selectedSkills, int availableSkills, bool withComparison)
    {
        GuideTaskTitle.Text = summary.TaskTitle;
        GuideTaskDetail.Text = summary.TaskDetail;
        RefreshCustomSummary();
        GuideTotal.Text = summary.Total.ToString();
        GuideTotalLabel.Text = summary.Total == 1 ? "corrida" : "corridas";
        BenchmarkSelectionSummary.Text = summary.Formula;
        GuideExecution.Text = summary.Execution;
        SkillsGuidance.Visibility = Visible(withComparison);
        SkillSelectionCount.Text = $"{selectedSkills.Length} de {availableSkills} skills seleccionadas";
        var names = string.Join(" · ", selectedSkills.Take(4));
        SkillSelectionNames.Text = selectedSkills.Length > 4 ? $"{names} y {selectedSkills.Length - 4} más" : names;
        SkillSelectionNames.Visibility = Visible(selectedSkills.Length > 0);
        if (selectedSkills.Length == 0 && BenchmarkSkillsPanel.Visibility == Visibility.Visible)
            BenchmarkSkillsPanel.IsExpanded = true;
    }

    private void RefreshCustomSummary()
    {
        if (MultipleTasks || BenchmarkCustomPanel.Visibility != Visibility.Visible) return;
        var id = CustomTaskIdBox.Text.Trim();
        GuideTaskTitle.Text = id.Length == 0 ? "Tarea personalizada" : id;
        GuideTaskDetail.Text = CustomEvalModePicker.SelectedIndex == 0
            ? "Evaluación automática con tests ocultos" : "Evaluación visual";
    }
}

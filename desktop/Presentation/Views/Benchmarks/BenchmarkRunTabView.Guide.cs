using System.Windows;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkRunTabView
{
    private int currentStep;
    private bool editSkills;
    private bool running;

    internal event Action? ProjectRequested;
    internal event Action? CancelRequested;

    internal void ShowStep(int index)
    {
        if (running) { ShowTracking(); return; }
        currentStep = Math.Clamp(index, 0, 2);
        GuideSteps.SetStep(currentStep);
        TrackingPanel.Visibility = Visibility.Collapsed;
        GuideSteps.Visibility = BenchmarkSetup.Visibility = BenchmarkLaunchFooter.Visibility = Visibility.Visible;
        TaskStep.Visibility = Visible(currentStep == 0);
        ModelsStep.Visibility = Visible(currentStep == 1);
        ReviewStep.Visibility = GuideReview.Visibility = BenchmarkRunButton.Visibility = Visible(currentStep == 2);
        GuidePreview.Visibility = GuideNext.Visibility = Visible(currentStep != 2);
        GuideNext.Content = currentStep == 0 ? "Elegir modelos" : "Revisar prueba";
        GuideBack.Content = currentStep == 0 ? "Cancelar" : "←  Atrás";
        GuideSummaryScroll.ScrollToTop();
        BenchmarkRunScroll.ScrollToTop();
    }

    internal void ShowTracking()
    {
        GuideSteps.Visibility = BenchmarkSetup.Visibility = BenchmarkLaunchFooter.Visibility = Visibility.Collapsed;
        TrackingPanel.Visibility = Visibility.Visible;
        BenchmarkRunScroll.ScrollToTop();
    }

    internal void SetRunning(bool active)
    {
        running = active;
        ReturnToGuide.Visibility = Visible(!running);
        BenchmarkRunFooter.Visibility = Visible(running);
        if (running) ShowTracking();
    }

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    private void EditTasks(object sender, RoutedEventArgs e) => ShowStep(0);
    private void EditModels(object sender, RoutedEventArgs e) => ShowStep(1);
    private void NextStep(object sender, RoutedEventArgs e) => ShowStep(currentStep + 1);
    private void BackStep(object sender, RoutedEventArgs e)
    {
        if (currentStep == 0) CancelRequested?.Invoke();
        else ShowStep(currentStep - 1);
    }

    private void CloseGuide(object sender, RoutedEventArgs e) => CancelRequested?.Invoke();
    private void TrackRuns(object sender, RoutedEventArgs e) => ShowTracking();
    private void ReturnFromTracking(object sender, RoutedEventArgs e) => ShowStep(currentStep);

    internal void UpdateGuide(BenchmarkGuideSummary summary, string[] selectedSkills, int availableSkills, bool withComparison)
    {
        GuideTaskTitle.Text = summary.TaskTitle;
        GuideTaskDetail.Text = summary.TaskDetail;
        RefreshCustomSummary();
        GuideModelTitle.Text = summary.ModelTitle;
        ReviewModels.Text = summary.Efforts.Length == 0 ? summary.ModelTitle : $"{summary.ModelTitle} · {summary.Efforts}";
        GuideEfforts.Text = summary.Efforts;
        GuideSkills.Text = summary.Skills;
        GuideTotal.Text = summary.Total.ToString();
        GuideTotalLabel.Text = summary.Total == 1 ? "corrida" : "corridas";
        BenchmarkSelectionSummary.Text = summary.Formula;
        GuideExecution.Text = summary.Execution;
        if (ReviewConfigurations.ItemsSource is not GuideConfiguration[] current || !current.SequenceEqual(summary.Configurations))
            ReviewConfigurations.ItemsSource = summary.Configurations;
        SkillsGuidance.Visibility = Visible(withComparison);
        SkillSelectionCount.Text = $"{selectedSkills.Length} de {availableSkills} skills seleccionadas";
        var visibleNames = string.Join(" · ", selectedSkills.Take(4));
        SkillSelectionNames.Text = selectedSkills.Length > 4 ? $"{visibleNames} y {selectedSkills.Length - 4} más" : visibleNames;
        SkillSelectionNames.Visibility = Visible(selectedSkills.Length > 0);
        if (selectedSkills.Length == 0 && BenchmarkSkillsPanel.Visibility == Visibility.Visible)
            editSkills = true;
        SetEditorVisibility(editSkills);
    }

    private void RefreshCustomSummary()
    {
        if (MultipleTasks || BenchmarkCustomPanel.Visibility != Visibility.Visible) return;
        var id = CustomTaskIdBox.Text.Trim();
        GuideTaskTitle.Text = id.Length == 0 ? "Tarea personalizada" : id;
        GuideTaskDetail.Text = CustomEvalModePicker.SelectedIndex == 0
            ? "Evaluación automática con tests ocultos" : "Evaluación visual";
    }

    private void FitCatalog(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
            QueuePlaceholder.Text = e.NewSize.Width < 475 ? "Buscar tarea" : "Buscar tarea o tecnología";
        if (!e.HeightChanged) return;
        // Reserve space for the source, search and selected task details. Let the outer
        // scroll take over at small heights or for custom tasks with extended forms.
        BenchmarkTaskPicker.MaxHeight = Math.Max(176, e.NewSize.Height - 272);
        QueueViewport.MaxHeight = Math.Max(176, e.NewSize.Height - 300);
    }

    private void ToggleSkillEditor(object sender, RoutedEventArgs e)
    {
        editSkills = SkillEditor.Visibility != Visibility.Visible;
        SetEditorVisibility(editSkills);
    }

    private void SetEditorVisibility(bool visible)
    {
        SkillEditor.Visibility = Visible(visible);
        EditSkills.Content = visible ? "Listo" : "Elegir skills";
    }
}

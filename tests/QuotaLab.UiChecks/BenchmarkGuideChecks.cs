using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchmarkGuideChecks
{
    internal static void Run()
    {
        var view = new BenchmarkRunTabView();
        void Click(string name) => ((Button)view.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void ExpectVisible(string name, bool visible)
        {
            if (view.FindName(name) is not FrameworkElement e || (e.Visibility == Visibility.Visible) != visible)
                throw new InvalidOperationException($"Visibilidad incorrecta de {name} al navegar por Nueva prueba.");
        }

        ExpectVisible("TaskStep", true);
        ExpectVisible("ModelsStep", false);
        ExpectVisible("ReviewStep", false);
        ExpectVisible("BenchmarkRunButton", false);
        view.BenchmarkCapture.Visibility = Visibility.Visible;
        if (!view.TaskStep.IsAncestorOf(view.BenchmarkCapture))
            throw new InvalidOperationException("La captura desde un chat debe quedar visible al elegir la tarea.");
        view.BenchmarkCapture.Visibility = Visibility.Collapsed;
        var task = new TaskTemplate("search", "Buscar clientes", "", "", NativeTask: "lookup");
        view.BenchmarkTaskPicker.ItemsSource = new[] { task };
        view.BenchmarkTaskPicker.SelectedItem = task;
        Click("GuideNext");
        ExpectVisible("ModelsStep", true);
        ExpectVisible("BenchmarkRunButton", false);
        Click("GuideNext");
        ExpectVisible("ReviewStep", true);
        ExpectVisible("BenchmarkRunButton", true);
        Click("ChangeTasks");
        ExpectVisible("TaskStep", true);
        if (!Equals(view.BenchmarkTaskPicker.SelectedItem, task))
            throw new InvalidOperationException("Editar la prueba perdió la tarea seleccionada.");
        Click("OpenTracking");
        ExpectVisible("TrackingPanel", true);
        ExpectVisible("BenchmarkLaunchFooter", false);
        Click("ReturnToGuide");
        ExpectVisible("TaskStep", true);

        var project = false;
        var cancelled = false;
        view.ProjectRequested += () => project = true;
        view.CancelRequested += () => cancelled = true;
        view.GuideSource.Project.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click("GuideBack");
        if (!project || !cancelled)
            throw new InvalidOperationException("Nueva prueba no permite volver a la bitácora o elegir el laboratorio.");

        view.PendingQueueBanner.Visibility = Visibility.Visible;
        view.ShowTracking();
        ExpectVisible("PendingQueueBanner", true);
        view.SetRunning(true);
        view.ShowStep(1);
        ExpectVisible("TrackingPanel", true);
        ExpectVisible("BenchmarkRunFooter", true);
        ExpectVisible("ReturnToGuide", false);
        view.SetRunning(false);
        ExpectVisible("TrackingPanel", true);
        ExpectVisible("ReturnToGuide", true);
        view.ShowStep(2);
        ExpectVisible("ReviewStep", true);

        CheckSummary(view, task);
        CheckSearch(view, task);
        CheckCompactLayout(view);
    }

    private static void CheckSummary(BenchmarkRunTabView view, TaskTemplate task)
    {
        var low = new VersusOption("l", ProviderKind.Codex, "gpt", "GPT", "Modelo", "low", "Bajo");
        var medium = low with { Key = "m", EffortRaw = "medium", EffortLabel = "Medio" };
        var summary = BenchmarkGuideSummary.Create([task, task with { Id = "second" }],
            [(low, BenchmarkSkillMode.Compare), (medium, BenchmarkSkillMode.Without)], 2, 3, false, 3600, 2);
        view.UpdateGuide(summary, ["uno", "dos"], 5, true);
        if (view.GuideTotal.Text != "18" || view.ReviewConfigurations.Items.Count != 3 ||
            summary.Configurations.Count(c => c.Letter == "A" && c.Condition == "Con skills") != 1 ||
            summary.Configurations.Count(c => c.Letter == "B" && c.Condition == "Sin skills") != 1)
            throw new InvalidOperationException("Una mezcla con A/B no reflejó sus condiciones, tareas y rondas.");
        var other = BenchmarkGuideSummary.Create([task], [(medium, BenchmarkSkillMode.Without)], 0, 1, false, 0, 2);
        view.UpdateGuide(other, [], 5, false);
        if (view.GuideTotal.Text != "1" || view.ReviewConfigurations.Items.Count != 1 ||
            !view.GuideExecution.Text.Contains("Sin límite") || view.GuideEfforts.Text != "Medio")
            throw new InvalidOperationException("Cambiar de configuración dejó datos de la prueba anterior.");
    }

    private static void CheckCompactLayout(BenchmarkRunTabView view)
    {
        view.ShowStep(1);
        var levels = new ListBox
        {
            Style = (Style)view.FindResource("InlineChoices"),
            ItemsSource = new[] { "Mínimo", "Bajo", "Medio", "Alto", "Muy alto", "Máximo" }
        };
        view.AddContenderRow(new Border(), new ComboBox(), new ComboBox(), levels, null, new Button(), true, true);
        foreach (var width in new[] { 620, 1240, 720 })
        {
            view.Measure(new Size(width, 680));
            view.Arrange(new Rect(0, 0, width, 680));
            view.UpdateLayout();
            var edge = levels.TranslatePoint(new Point(levels.ActualWidth, 0), view);
            if (levels.ActualWidth < 200 || edge.X > view.BenchmarkLaunchFooter.TranslatePoint(default, view).X)
                throw new InvalidOperationException($"El resumen tapó los esfuerzos a {width} px.");
        }
    }

    private static void CheckSearch(BenchmarkRunTabView view, TaskTemplate task)
    {
        view.ShowStep(0);
        view.BenchmarkTaskPicker.ItemsSource = new[] { task, task with { Id = "order", Label = "Pedido", RequiredRuntime = "python" } };
        view.BenchmarkTaskPicker.SelectedIndex = 0;
        view.QueueSearch.Text = "Python";
        view.Measure(new Size(940, 640));
        view.Arrange(new Rect(0, 0, 940, 640));
        view.UpdateLayout();
        var items = view.BenchmarkTaskPicker.ItemContainerGenerator;
        if (items.ContainerFromIndex(0) is not ListBoxItem { Visibility: Visibility.Collapsed } ||
            items.ContainerFromIndex(1) is not ListBoxItem { Visibility: Visibility.Visible } ||
            !Equals(view.BenchmarkTaskPicker.SelectedItem, task))
            throw new InvalidOperationException("La búsqueda por tecnología perdió la selección o mostró otra tarea.");
    }
}

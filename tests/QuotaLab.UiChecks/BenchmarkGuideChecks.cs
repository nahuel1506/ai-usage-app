using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchmarkGuideChecks
{
    internal static void Run()
    {
        var view = new BenchmarkRunTabView();
        var task = new TaskTemplate("lookup", "Buscar clientes", "", "12 pruebas ocultas de búsqueda.",
            NativeTask: "lookup", RequiredRuntime: "node", Category: "Datos");
        var option = new VersusOption("m", ProviderKind.Codex, "gpt", "GPT", "Modelo", "medium", "Medio");
        view.BenchmarkTaskPicker.ItemsSource = new[] { task };
        view.BenchmarkTaskPicker.SelectedItem = task;
        view.UpdateGuide(BenchmarkGuideSummary.Create([task], [(option, BenchmarkSkillMode.Without)], 1, false, 0, 2), [], 0, false);
        Layout(view, 940);
        if (!Shown(view, view.GuideTaskTitle) || view.GuideTaskTitle.Text != "Buscar clientes" ||
            !view.GuideTaskDetail.Text.Contains("Node.js") || !view.GuideTaskDetail.Text.Contains("12 pruebas ocultas") ||
            !Shown(view, view.VersusPickersGrid) || !Shown(view, view.ApplySkillsOffBtn) ||
            !Shown(view, view.BenchmarkRunButton) || !Equals(view.BenchmarkRunButton.Content, "Iniciar prueba"))
            throw new InvalidOperationException("La tarea, los modelos, las skills y el inicio deben estar juntos al abrir la preparación.");
        if (Shown(view, view.BenchmarkTaskPicker))
            throw new InvalidOperationException("El formulario volvió a mostrar el catálogo en lugar de la tarea elegida.");

        var launches = 0;
        var returns = 0;
        view.RunBenchmarkSuiteRequested += (_, _) => launches++;
        view.CancelRequested += () => returns++;
        view.BenchmarkRunButton.IsEnabled = true;
        Click(view, "BenchmarkRunButton");
        Click(view, "BackToLibrary");
        if (launches != 1 || returns != 1)
            throw new InvalidOperationException("Iniciar y volver a la biblioteca deben emitir una sola acción cada uno.");

        view.BenchmarkCapture.Visibility = Visibility.Visible;
        Layout(view, 940);
        if (!Shown(view, view.BenchmarkManualTaskPicker))
            throw new InvalidOperationException("La captura manual desde un chat debe quedar accesible al abrir la preparación.");
        view.BenchmarkCapture.Visibility = Visibility.Collapsed;

        view.PendingQueueBanner.Visibility = Visibility.Visible;
        Click(view, "OpenTracking");
        Layout(view, 940);
        if (!Shown(view, view.TrackingPanel) || !Shown(view, view.PendingQueueBanner) || Shown(view, view.BenchmarkRunButton))
            throw new InvalidOperationException("El seguimiento debe mostrar la cola pendiente y ocultar el formulario.");
        view.SetRunning(true);
        Click(view, "ReturnToPreparation");
        Layout(view, 940);
        if (!Shown(view, view.BenchmarkRunFooter) || Shown(view, view.BenchmarkRunButton))
            throw new InvalidOperationException("Una corrida activa dejó editar o iniciar otra prueba.");
        view.SetRunning(false);
        Click(view, "ReturnToPreparation");
        Layout(view, 940);
        if (!Shown(view, view.BenchmarkRunButton) || !Equals(view.BenchmarkTaskPicker.SelectedItem, task))
            throw new InvalidOperationException("Volver del seguimiento perdió la preparación de la prueba.");

        CheckSummary(view, task, option);
        CheckCompactLayout(view);
    }

    internal static void CheckModelEditing(BenchmarkRunTabView editor)
    {
        T Field<T>(string name) where T : Control
        {
            Layout(editor, 1040);
            return Program.Descendants<T>(editor.VersusPickersGrid).Single(field => AutomationProperties.GetName(field) == name);
        }

        Click(editor, "AddVersusContenderBtn");
        if (editor.GuideTotal.Text != "4" || Field<ListBox>("Esfuerzo de B").SelectedItem is not VersusOption { VariantId: "low-id" })
            throw new InvalidOperationException("Agregar modelo debe conservar A y ofrecer otra configuración disponible.");

        Click(editor, "ApplySkillsPerModelBtn");
        Field<ListBox>("Skills de B").SelectedIndex = (int)BenchmarkSkillMode.Compare;
        if (editor.GuideTotal.Text != "6" || Field<ListBox>("Skills de A").SelectedIndex != (int)BenchmarkSkillMode.Without ||
            editor.BenchmarkSkillsPanel.Visibility != Visibility.Visible || !editor.SkillSelectionNames.Text.Contains("verificar"))
            throw new InvalidOperationException("A/B en B debe duplicar solo B y mostrar la selección compartida de skills.");
        editor.BenchmarkSkillsPanel.IsExpanded = true;
        editor.BenchmarkSkillsList.ClearVisible.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (editor.BenchmarkRunButton.IsEnabled)
            throw new InvalidOperationException("Un modelo con skills debe tener al menos una skill marcada.");
        editor.BenchmarkSkillsList.SelectVisible.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Field<Button>("Quitar configuración A").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var effort = Field<ListBox>("Esfuerzo de A");
        if (editor.GuideTotal.Text != "4" || effort.SelectedItem is not VersusOption { VariantId: "low-id" } ||
            Field<ListBox>("Skills de A").SelectedIndex != (int)BenchmarkSkillMode.Compare)
            throw new InvalidOperationException("Quitar A debe conservar el esfuerzo y las skills de la configuración restante.");
        effort.SelectedItem = effort.Items.OfType<VersusOption>().Single(option => option.VariantId == "high-id");
        Click(editor, "ApplySkillsOffBtn");
        if (Field<ListBox>("Esfuerzo de A").SelectedItem is not VersusOption { VariantId: "high-id" } ||
            editor.GuideTotal.Text != "2" || editor.BenchmarkSkillsPanel.Visibility != Visibility.Collapsed || !editor.BenchmarkRunButton.IsEnabled)
            throw new InvalidOperationException("Cambiar el esfuerzo y quitar las skills debe actualizar el plan de corridas.");
    }

    private static void CheckSummary(BenchmarkRunTabView view, TaskTemplate task, VersusOption medium)
    {
        var low = medium with { Key = "l", EffortRaw = "low", EffortLabel = "Bajo" };
        var summary = BenchmarkGuideSummary.Create([task, task with { Id = "second", Label = "Pedidos" }],
            [(low, BenchmarkSkillMode.Compare), (medium, BenchmarkSkillMode.Without)], 3, false, 3600, 2);
        view.UpdateGuide(summary, ["uno", "dos"], 5, true);
        if (view.GuideTotal.Text != "18" || !view.GuideTaskDetail.Text.Contains("Pedidos") ||
            view.BenchmarkSelectionSummary.Text != "2 tareas × 3 configuraciones × 3 rondas" ||
            !view.SkillSelectionCount.Text.Contains("2 de 5") || !view.SkillSelectionNames.Text.Contains("dos"))
            throw new InvalidOperationException("El formulario debe resumir todas las tareas, condiciones A/B, skills y rondas del lote.");
        var docker = new TaskTemplate("repo", "Repositorio", "", "Checks Harbor", HarborTask: "repo", RequiredRuntime: "docker");
        view.UpdateGuide(BenchmarkGuideSummary.Create([docker], [(medium, BenchmarkSkillMode.Without)], 1, false, 0, 2),
            [], 5, false);
        if (view.GuideTotal.Text != "1" || view.GuideTaskTitle.Text != "Repositorio" ||
            !view.GuideTaskDetail.Text.Contains("Harbor") || !view.GuideExecution.Text.Contains("2 h Docker") ||
            view.SkillsGuidance.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Cambiar a Docker dejó datos de la tarea o de las skills anteriores.");
    }

    private static void CheckCompactLayout(BenchmarkRunTabView view)
    {
        var levels = new ListBox
        {
            Style = (Style)view.FindResource("InlineChoices"),
            ItemsSource = new[] { "Mínimo", "Bajo", "Medio", "Alto", "Muy alto", "Máximo" }
        };
        view.AddContenderRow(new Border(), new ComboBox(), new ComboBox(), levels, null, new Button(), true, true);
        foreach (var (width, height) in new[] { (620, 660), (1240, 740), (450, 320), (720, 610) })
        {
            Program.Layout(view, width, height);
            var edge = levels.TranslatePoint(new Point(levels.ActualWidth, 0), view);
            var button = view.BenchmarkRunButton.TranslatePoint(new Point(view.BenchmarkRunButton.ActualWidth, view.BenchmarkRunButton.ActualHeight), view);
            if (levels.ActualWidth < 200 || edge.X > width + 1 || button.X > width + 1 || button.Y > height + 1 ||
                view.BenchmarkRunButton.ActualWidth < 85)
                throw new InvalidOperationException($"Los esfuerzos o el botón de inicio quedaron cortados a {width} px.");
        }
    }

    private static void Click(BenchmarkRunTabView view, string name) =>
        ((Button)view.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static bool Shown(BenchmarkRunTabView view, FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible }) return false;
            if (node == view) return true;
        }
        return false;
    }

    private static void Layout(BenchmarkRunTabView view, double width) => Program.Layout(view, width, 660);
}

using System.Windows;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchControlsChecks
{
    internal static void Run()
    {
        var run = new BenchmarkRunTabView();
        if (run.FindName("TaskMode") is not ListBox { SelectedIndex: 0 } ||
            run.BenchmarkQueuePanel.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Pruebas debe iniciar con una única tarea visible.");
        CheckOptions(run, "BenchmarkTimeoutPreset", "3600", ["1500", "2700", "3600", "5400", "7200", "0", "custom"]);
        CheckOptions(run, "BenchmarkQuotaPausePct", "15", ["10", "15", "20", "25"]);

        CheckTaskMode();
        var view = new BenchmarkResultsTabView();
        if (view.FindName("BmModelsFilter") is not Expander { IsExpanded: false } models ||
            view.FindName("BmEffortsFilter") is not Expander { IsExpanded: false } efforts)
            throw new InvalidOperationException("Los filtros secundarios deben empezar plegados.");

        var excluded = new HashSet<string> { "B" };
        BenchmarkResultsTabView.FilterChoice[] choices = [new("A", 1), new("B", 2)];
        void Render(bool changed) => view.RenderFilterChoices(view.BmModelChoices, changed, choices, excluded,
            (name, enabled) => { if (enabled) excluded.Remove(name); else excluded.Add(name); });
        Render(true);
        models.IsExpanded = true;
        var second = (CheckBox)view.BmModelChoices.Children[1];
        if (second.IsChecked != false || efforts.IsExpanded)
            throw new InvalidOperationException("Abrir modelos alteró otro filtro o su selección.");
        second.IsChecked = true;
        second.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        models.IsExpanded = false;
        Render(false);
        models.IsExpanded = true;
        if (excluded.Count != 0 || !ReferenceEquals(second, view.BmModelChoices.Children[1]) || second.IsChecked != true)
            throw new InvalidOperationException("El filtro perdió la selección al plegarse.");
    }

    private static void CheckTaskMode()
    {
        var window = new MainWindow();
        try
        {
            var run = window.BenchmarksPanel.Open().RunTab;
            TaskTemplate[] tasks = [
                new("native", "Consulta", "", "", NativeTask: "query"),
                new("container", "Repositorio", "", "", HarborTask: "repo"),
                new("custom", "Propia", "", "", IsCustom: true)
            ];
            run.BenchmarkTaskPicker.ItemsSource = tasks;
            run.BenchmarkTaskPicker.SelectedIndex = 2;
            run.CustomTaskIdBox.Text = "busqueda-v2";
            run.CustomPromptBox.Text = "Encontrá los clientes de la lista.";
            run.CustomEvalModePicker.SelectedIndex = 1;
            if (run.BenchmarkCustomPanel.Visibility != Visibility.Visible || run.CustomEvalAutoPanel.Visibility != Visibility.Collapsed ||
                run.GuideTaskTitle.Text != "busqueda-v2" || run.GuideTaskDetail.Text != "Evaluación visual")
                throw new InvalidOperationException("La tarea personalizada debe reflejar el ID y su evaluación elegida.");
            window.SyncBenchmarkQueueList(tasks);
            run.TaskMode.SelectedIndex = 1;
            run.ShowPreparation();
            if (!run.BenchmarkQueuePanel.IsExpanded || window.SelectedExecutionTasks().Length != 0 || run.BenchmarkRunButton.IsEnabled ||
                run.BenchmarkQueuePanel.Visibility != Visibility.Visible || run.SingleTaskPanel.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Una lista vacía intentó ejecutar la tarea individual.");
            run.QueueNativeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            run.QueueSearch.Text = "Repositorio";
            if (run.BenchmarkQueueGroupsPanel.Items.Count != 1 || !run.BenchmarkQueueSummary.Text.Contains("fuera") ||
                !window.SelectedExecutionTasks().SequenceEqual([tasks[0]]))
                throw new InvalidOperationException("Buscar en la lista cambió las tareas elegidas.");
            run.TaskMode.SelectedIndex = 0;
            window.SyncBenchmarkQueueList([tasks[0] with { EmpiricalSummary = "Actualizado" }, tasks[1], tasks[2]]);
            if (run.SingleTaskPanel.Visibility != Visibility.Visible || !window.SelectedExecutionTasks().SequenceEqual([tasks[2]]) ||
                run.CustomPromptBox.Text != "Encontrá los clientes de la lista." || run.GuideTaskTitle.Text != "busqueda-v2")
                throw new InvalidOperationException("Una cola oculta tiene prioridad sobre la tarea individual.");
            run.TaskMode.SelectedIndex = 1;
            if (window.SelectedExecutionTasks() is not [{ Id: "native", EmpiricalSummary: "Actualizado" }])
                throw new InvalidOperationException("Cambiar de modo perdió la cola o dejó su catálogo desactualizado.");
            run.ClearQueueButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.SelectedExecutionTasks().Length != 0 || run.BenchmarkRunButton.IsEnabled)
                throw new InvalidOperationException("Desmarcar todas dejó una tarea activa.");
        }
        finally { window.Close(); }
    }

    private static void CheckOptions(BenchmarkRunTabView view, string name, string initial, string[] tags)
    {
        if (view.FindName(name) is not ComboBox box || box.SelectedValue as string != initial ||
            !box.Items.Cast<ComboBoxItem>().Select(item => (string)item.Tag).SequenceEqual(tags))
            throw new InvalidOperationException($"Cambió el valor inicial o las opciones de {name}.");
        foreach (var tag in tags)
        {
            box.SelectedValue = tag;
            if (box.SelectedItem is not ComboBoxItem item || (string)item.Tag != tag)
                throw new InvalidOperationException($"No se pudo recuperar {name} con el valor {tag}.");
        }
    }
}

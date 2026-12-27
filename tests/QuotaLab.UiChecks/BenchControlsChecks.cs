using System.Windows;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchControlsChecks
{
    internal static void Run()
    {
        var workspace = new BenchmarksView();
        var run = workspace.RunTab;
        if (!workspace.BmRunTab.IsSelected || workspace.FindName("EditorBackdrop") != null ||
            run.FindName("TaskMode") != null || run.BenchmarkQueuePanel.Visibility != Visibility.Visible ||
            run.FindName("SourceSwitch") == null || run.FindName("Configurations") == null)
            throw new InvalidOperationException("Benchmarks debe abrir directamente el selector de modelos y la biblioteca en la misma pantalla.");
        CheckOptions(run, "BenchmarkTimeoutPreset", "3600", ["300", "900", "1500", "2700", "3600", "5400", "7200", "0", "custom"]);
        CheckOptions(run, "BenchmarkQuotaPausePct", "15", ["5", "10", "15", "20", "25", "30", "40", "50"]);

        CheckLibraryAndCustomTask();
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

    private static void CheckLibraryAndCustomTask()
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
            window.SyncBenchmarkQueueList(tasks);
            var library = run.BenchmarkQueuePanel;
            library.SelectTasks(["custom"]);
            run.CustomTaskIdBox.Text = "busqueda-v2";
            run.CustomPromptBox.Text = "Encontrá los clientes de la lista.";
            run.CustomEvalModePicker.SelectedIndex = 1;
            if (run.BenchmarkCustomPanel.Visibility != Visibility.Visible || run.CustomEvalAutoPanel.Visibility != Visibility.Collapsed ||
                library.Visibility != Visibility.Collapsed || window.SelectedExecutionTasks() is not [{ IsCustom: true }])
                throw new InvalidOperationException("El modo personalizado debe reservar la preparación para su propia tarea.");
            run.BackToTasks.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.SelectedExecutionTasks().Length != 0 || run.BenchmarkRunButton.IsEnabled ||
                library.Visibility != Visibility.Visible || run.BenchmarkCustomPanel.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Una lista vacía intentó ejecutar la tarea personalizada.");
            library.SelectTasks(["native"]);
            library.Search.Text = "Repositorio";
            if (library.Groups.Items.Count != 1 || !library.Summary.Text.Contains("fuera") ||
                !window.SelectedExecutionTasks().SequenceEqual([tasks[0]]))
                throw new InvalidOperationException("Buscar en la biblioteca cambió las tareas elegidas.");
            library.CustomButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.SyncBenchmarkQueueList([tasks[0] with { EmpiricalSummary = "Actualizado" }, tasks[1], tasks[2]]);
            if (library.Visibility != Visibility.Collapsed || !window.SelectedExecutionTasks().SequenceEqual([tasks[2]]) ||
                run.CustomPromptBox.Text != "Encontrá los clientes de la lista." || run.CustomTaskIdBox.Text != "busqueda-v2")
                throw new InvalidOperationException("Cambiar de origen borró la consigna personalizada.");
            library.SetCustom(false);
            if (window.SelectedExecutionTasks() is not [{ Id: "native", EmpiricalSummary: "Actualizado" }])
                throw new InvalidOperationException("Cambiar de origen perdió la selección o dejó datos antiguos.");
            library.ClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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

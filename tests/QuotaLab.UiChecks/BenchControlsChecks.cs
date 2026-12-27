using System.Windows;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Core.Config;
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
        CheckOptions(run, "BenchmarkTimeoutPreset", "0", ["0", "300", "900", "1500", "2700", "3600", "5400", "7200", "custom"]);
        CheckOptions(run, "BenchmarkQuotaPausePct", "15", ["5", "10", "15", "20", "25", "30", "40", "50"]);

        CheckRestoredLimits();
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

    private static void CheckRestoredLimits()
    {
        var original = AppSettings.Load().Benchmarks.NativeTimeoutSeconds;
        var configured = AppConfig.Current.Benchmarks.NativeAgentTimeoutSeconds;
        try
        {
            foreach (var (saved, fallback, expected) in new (int?, int, string)[]
                     { (null, 0, "0"), (null, 3600, "3600"), (0, 3600, "0"), (900, 0, "900"), (4380, 0, "custom") })
            {
                AppSettings.Update(s => s.Benchmarks.NativeTimeoutSeconds = saved);
                AppConfig.Current.Benchmarks.NativeAgentTimeoutSeconds = fallback;
                var window = new MainWindow();
                try
                {
                    var run = window.BenchmarksPanel.Open().RunTab;
                    typeof(MainWindow).GetMethod("RestoreBenchmarkPreferences",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, []);
                    if (run.BenchmarkTimeoutPreset.SelectedValue as string != expected ||
                        expected == "custom" && (run.BenchmarkTimeoutCustomBox.Visibility != Visibility.Visible ||
                                                run.BenchmarkTimeoutInput.Text != "73"))
                        throw new InvalidOperationException($"La biblioteca perdió el tiempo guardado ({saved}) o configurado ({fallback}).");
                }
                finally { window.Close(); }
            }
        }
        finally
        {
            AppSettings.Update(s => s.Benchmarks.NativeTimeoutSeconds = original);
            AppConfig.Current.Benchmarks.NativeAgentTimeoutSeconds = configured;
        }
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
                new("custom", "Propia", "", "", IsCustom: true),
                new("hard", "Caso real", "", "", NativeTask: "hard51-01")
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
            run.BenchmarkTimeoutPreset.SelectedValue = "0";
            library.SelectTasks(["native", "hard", "container"]);
            if (!run.TimeoutNotice.Text.Contains("50 min") || !run.TimeoutNotice.Text.Contains("Harbor") ||
                run.NativeTimeLimit.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Una selección mixta debe mostrar ambos límites específicos y permitir el tiempo nativo.");
            library.SelectTasks(["hard"]);
            if (run.TimeoutNotice.Visibility != Visibility.Visible || !run.TimeoutNotice.Text.Contains("50 min"))
                throw new InvalidOperationException("HARD-51 debe informar el límite aplicable aunque se haya elegido sin límite.");
            run.BenchmarkTimeoutPreset.SelectedValue = "900";
            library.SelectTasks(["container"]);
            if (run.NativeTimeLimit.Visibility != Visibility.Collapsed || !run.TimeoutNotice.Text.Contains("Harbor"))
                throw new InvalidOperationException("Harbor debe indicar su tiempo independiente y ocultar el selector nativo.");
            library.SelectTasks(["native"]);
            if (run.NativeTimeLimit.Visibility != Visibility.Visible || run.BenchmarkTimeoutPreset.SelectedValue as string != "900" ||
                run.TimeoutNotice.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Cambiar de prueba perdió el límite nativo o dejó avisos de otra prueba.");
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

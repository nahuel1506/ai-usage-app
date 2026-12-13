using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Collection;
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
        view.UpdateGuide(BenchmarkGuideSummary.Create([task], [(option, BenchmarkSkillMode.Without)], 1, false, 0, 2), "En serie · Sin límite", false);
        Layout(view, 940);
        if (!Shown(view, view.GuideTaskTitle) || view.GuideTaskTitle.Text != "Buscar clientes" ||
            !view.GuideTaskDetail.Text.Contains("Node.js") || !view.GuideTaskDetail.Text.Contains("12 pruebas ocultas") ||
            !Shown(view, view.VersusPickersGrid) || !Shown(view, view.BenchmarkRoundsInput) || !Shown(view, view.SettingsToggle) ||
            !Shown(view, view.BenchmarkRunButton) || !Equals(view.BenchmarkRunButton.Content, "Iniciar prueba"))
            throw new InvalidOperationException("La tarea, los modelos, los ajustes y el inicio deben estar juntos al abrir la preparación.");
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
        CheckSkillVariants();
    }

    private static void CheckSkillVariants()
    {
        var a = new SkillOption("Revisar", "a/SKILL.md", "a", "Local", "Código");
        var b = new SkillOption("Probar", "b/SKILL.md", "b", "Local", "Código");
        var picker = new SkillPickerDialog("Nueva variante", [a, b], [], existingSets: [[], [a.FilePath]]);
        if (picker.ApplyButton.IsEnabled)
            throw new InvalidOperationException("No se debe repetir una corrida sin skills.");
        picker.SearchBox.Text = a.Name;
        picker.ToggleVisibleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (picker.ApplyButton.IsEnabled)
            throw new InvalidOperationException("Ya se está probando ese modelo con esa skill.");
        picker.SearchBox.Text = b.Name;
        picker.ToggleVisibleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!picker.ApplyButton.IsEnabled || picker.SelectedSkills.Length != 2)
            throw new InvalidOperationException("Se debe poder comparar un nuevo conjunto de skills.");
    }

    internal static void CheckModelEditing(BenchmarkRunTabView editor)
    {
        T Field<T>(string name) where T : Control
        {
            Layout(editor, 1040);
            return Program.Descendants<T>(editor.VersusPickersGrid).Single(field => AutomationProperties.GetName(field) == name);
        }

        if (Field<LabChoiceList>("Proveedor de A").SelectedItem == null)
            throw new InvalidOperationException("La fila debe indicar el proveedor activo antes de agregar otro modelo.");
        Click(editor, "AddVersusContenderBtn");
        if (editor.GuideTotal.Text != "4" || Field<ListBox>("Esfuerzo de B").SelectedItem is not VersusOption { VariantId: "low-id" })
            throw new InvalidOperationException("Agregar modelo debe conservar A y ofrecer otra configuración disponible.");

        // Sin skills, el checkbox A/B debe estar deshabilitado y el botón de catálogo visible por fila.
        var abB = Field<CheckBox>("Comparar A/B de B");
        if (abB.Visibility != Visibility.Collapsed || abB.IsEnabled || Field<Button>("Elegir skills de B").Visibility != Visibility.Visible)
            throw new InvalidOperationException("Cada fila debe exponer su selector individual de skills y deshabilitar A/B si no tiene skills.");

        // Asignar skill solo a B (simulando selección desde el modal) y activar A/B en B.
        var owner = Window.GetWindow(editor)!;
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var loadSkills = owner.GetType().GetMethod("LoadBenchmarkSkills", flags)!;
        loadSkills.Invoke(owner, null);
        var itemsField = owner.GetType().GetField("benchmarkSkillItems", flags)!;
        var slotsField = owner.GetType().GetField("versusSlots", flags)!;
        var renderVersus = owner.GetType().GetMethod("RenderVersus", flags)!;
        var available = (SkillCheckItem[])itemsField.GetValue(owner)!;
        var slots = (IList)slotsField.GetValue(owner)!;
        var slotB = slots[1]!;
        slotB.GetType().GetMethod("SetSkills")!.Invoke(slotB, [new[] { available[0].Skill.FilePath }, (bool?)true]);
        renderVersus.Invoke(owner, null);

        if (editor.GuideTotal.Text != "6" ||
            Field<CheckBox>("Comparar A/B de A").IsChecked == true ||
            Field<CheckBox>("Comparar A/B de B").IsChecked != true ||
            !Field<Button>("Elegir skills de B").Content!.ToString()!.Contains("(1)"))
            throw new InvalidOperationException("A/B en B debe duplicar solo B y mostrar sus skills individuales sin afectar a A.");

        // Quitar A conserva las skills y A/B de B (que pasa a ser A).
        Field<Button>("Quitar configuración A").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var effort = Field<ListBox>("Esfuerzo de A");
        if (editor.GuideTotal.Text != "4" || effort.SelectedItem is not VersusOption { VariantId: "low-id" } ||
            Field<CheckBox>("Comparar A/B de A").IsChecked != true)
            throw new InvalidOperationException("Quitar A debe conservar el esfuerzo y las skills de la configuración restante.");

        // Crear una variante conserva las skills y elige un esfuerzo libre.
        Field<Button>("Otra variante de A").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var effortB = Field<ListBox>("Esfuerzo de B");
        if (effortB.SelectedItem is not VersusOption { VariantId: "high-id" } ||
            !editor.BenchmarkRunButton.IsEnabled || editor.GuideTotal.Text != "8")
            throw new InvalidOperationException($"La variante debe usar un esfuerzo libre y conservar la comparación de skills. " +
                $"Variante={(effortB.SelectedItem as VersusOption)?.VariantId}, total={editor.GuideTotal.Text}, " +
                $"plan={editor.BenchmarkPlanText.Text}, dependencia={editor.BenchmarkDepsTitle.Text}");
        var diagnostics = (RuntimeDiagnostic[])owner.GetType().GetField("cachedRuntimeDiagnostics", flags)!.GetValue(owner)!;
        var python = Array.FindIndex(diagnostics, d => d.Id == "python");
        var ready = diagnostics[python];
        var refresh = owner.GetType().GetMethod("UpdateBenchmarkControls", flags)!;
        diagnostics[python] = ready with { Detected = false, ExecutablePath = null, SandboxReadyPath = null };
        refresh.Invoke(owner, null);
        if (editor.BenchmarkRunButton.IsEnabled || editor.BenchmarkDepsBanner.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Sin Python debe bloquearse la ejecución nativa.");
        diagnostics[python] = ready;
        refresh.Invoke(owner, null);
        if (!editor.BenchmarkRunButton.IsEnabled)
            throw new InvalidOperationException("Al recuperar Python debe habilitarse la ejecución.");
        effortB.SelectedItem = effortB.Items.OfType<VersusOption>().Single(option => option.VariantId == "low-id");
        if (editor.BenchmarkRunButton.IsEnabled)
            throw new InvalidOperationException("Dos configuraciones idénticas no deben habilitar el inicio.");
        Field<Button>($"Quitar skill {available[0].Skill.Name} de B").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (editor.BenchmarkRunButton.IsEnabled)
            throw new InvalidOperationException("La variante sin skills ya está incluida en la comparación de A.");

        var compare = Field<CheckBox>("Comparar A/B de A");
        compare.IsChecked = false;
        compare.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        if (!editor.BenchmarkRunButton.IsEnabled || editor.GuideTotal.Text != "4")
            throw new InvalidOperationException("Con y sin skills en filas diferentes deben ser válidas.");

        Field<Button>("Quitar configuración B").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        effort = Field<ListBox>("Esfuerzo de A");
        effort.SelectedItem = effort.Items.OfType<VersusOption>().Single(option => option.VariantId == "high-id");
        Field<Button>($"Quitar skill {available[0].Skill.Name} de A").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Field<ListBox>("Esfuerzo de A").SelectedItem is not VersusOption { VariantId: "high-id" } ||
            editor.GuideTotal.Text != "2" || !editor.BenchmarkRunButton.IsEnabled)
            throw new InvalidOperationException("Cambiar el esfuerzo y quitar las skills debe actualizar el plan de corridas.");
    }

    private static void CheckSummary(BenchmarkRunTabView view, TaskTemplate task, VersusOption medium)
    {
        var low = medium with { Key = "l", EffortRaw = "low", EffortLabel = "Bajo" };
        var summary = BenchmarkGuideSummary.Create([task, task with { Id = "second", Label = "Pedidos" }],
            [(low, BenchmarkSkillMode.Compare), (medium, BenchmarkSkillMode.Without)], 3, false, 3600, 2);
        view.UpdateGuide(summary, "3 rondas · En serie · 60 min", true);
        if (view.GuideTotal.Text != "18" || !view.GuideTaskDetail.Text.Contains("Pedidos") ||
            view.BenchmarkSelectionSummary.Text != "2 tareas × 3 configuraciones × 3 rondas" ||
            !view.GuideExecution.Text.Contains("60 min") || !Equals(view.SettingsToggle.Content, "Ajustes •"))
            throw new InvalidOperationException("El formulario debe resumir todas las tareas, condiciones A/B y ajustes del lote.");
        var docker = new TaskTemplate("repo", "Repositorio", "", "Checks Harbor", HarborTask: "repo", RequiredRuntime: "docker");
        view.UpdateGuide(BenchmarkGuideSummary.Create([docker], [(medium, BenchmarkSkillMode.Without)], 1, false, 0, 2),
            "En serie · 2 h Docker", false);
        if (view.GuideTotal.Text != "1" || view.GuideTaskTitle.Text != "Repositorio" ||
            !view.GuideTaskDetail.Text.Contains("Harbor") || !view.GuideExecution.Text.Contains("2 h Docker") ||
            !Equals(view.SettingsToggle.Content, "Ajustes"))
            throw new InvalidOperationException("Cambiar a Docker dejó datos de la tarea o de los ajustes anteriores.");
    }

    private static void CheckCompactLayout(BenchmarkRunTabView view)
    {
        var levels = new ListBox
        {
            Style = (Style)view.FindResource("InlineChoices"),
            ItemsSource = new[] { "Mínimo", "Bajo", "Medio", "Alto", "Muy alto", "Máximo" }
        };
        view.AddModelRow(
            new Border(),
            new LabChoiceList { Style = (Style)view.FindResource("InlineChoices"), ItemsSource = new[] { "Codex", "Claude" } },
            new ComboBox(),
            levels,
            new Button { Width = 28, Height = 28 },
            new Button { Width = 28, Height = 28 },
            new Button { Content = "Elegir skills…" },
            new WrapPanel(),
            null,
            new CheckBox { Content = "Comparar A/B (con y sin)" });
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

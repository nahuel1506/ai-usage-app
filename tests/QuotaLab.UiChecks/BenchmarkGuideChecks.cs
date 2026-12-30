using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchmarkGuideChecks
{
    internal static void Run()
    {
        var view = new BenchmarkRunTabView();
        var task = new TaskTemplate("lookup", "Buscar clientes", "", "12 pruebas ocultas de búsqueda.",
            NativeTask: "lookup", RequiredRuntime: "node", Category: "Datos");
        var option = new VersusOption("m", ProviderKind.Codex, "gpt", "GPT", "Modelo", "medium", "Medio");
        view.BenchmarkQueuePanel.SetCatalog([task], [task.Id], null);
        view.UpdateGuide(BenchmarkGuideSummary.Create([task], [(option, BenchmarkSkillMode.Without)], 1));
        Layout(view, 940);
        if (!Shown(view, view.BenchmarkQueuePanel) || view.FindName("SourceSwitch") != null ||
            !Shown(view, view.Configurations) || !Shown(view, view.ExecutionPicker.RoundsInput) || !Shown(view, view.ExecutionPicker.TimePreset) ||
            !Shown(view, view.BenchmarkRunButton) || !Equals(view.BenchmarkRunButton.Content, "Iniciar 1 ejecución") ||
            !view.LibraryPanel.IsAncestorOf(view.ExecutionPicker.RoundsInput) || !view.LibraryPanel.IsAncestorOf(view.ExecutionPicker.TimePreset) ||
            view.FindName("SettingsToggle") != null || view.BenchmarkSelectionSummary.Text != "1 modelo × 1 prueba")
            throw new InvalidOperationException("La preparación debe mostrar juntos modelos, pruebas y resumen del lote, sin otra navegación.");
        if (view.AdvancedConfigurations.TranslatePoint(new(), view.Configurations).Y - view.Configurations.ActualHeight > 24)
            throw new InvalidOperationException("Las variantes avanzadas deben estar junto a los modelos.");
        var launches = 0;
        view.RunBenchmarkSuiteRequested += (_, _) => launches++;
        view.BenchmarkRunButton.IsEnabled = true;
        Click(view, "BenchmarkRunButton");
        if (launches != 1)
            throw new InvalidOperationException("Iniciar debe emitir una sola acción.");

        view.BenchmarkCapture.Visibility = Visibility.Visible;
        Layout(view, 940);
        if (!Shown(view, view.BenchmarkManualTaskPicker))
            throw new InvalidOperationException("La captura manual desde un chat debe quedar accesible al abrir la preparación.");
        view.BenchmarkCapture.Visibility = Visibility.Collapsed;

        view.PendingQueueBanner.Visibility = Visibility.Visible;
        view.ShowTracking();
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
        if (!Shown(view, view.BenchmarkRunButton) || !view.BenchmarkQueuePanel.SelectedTasks().SequenceEqual([task]))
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
        var selector = editor.Configurations;
        var owner = Window.GetWindow(editor)!;
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var loadSkills = owner.GetType().GetMethod("AvailableBenchmarkSkills", flags)!;
        var catalog = (Dictionary<string, SkillOption>)loadSkills.Invoke(owner, null)!;
        var skill = catalog.Values.Single(s => s.Name == "verificar" && s.FilePath.Contains("skills-de-prueba"));
        CheckBox Level(string id)
        {
            Layout(editor, 1040);
            return Program.Descendants<CheckBox>(selector).Single(c => c.Tag is VersusOption option && option.VariantId == id);
        }
        if (Level("high-id").IsChecked != true || Level("low-id").IsChecked != false ||
            editor.AdvancedConfigurations.IsExpanded || !Shown(editor, Level("low-id")))
            throw new Exception("La selección común debe restaurar el esfuerzo del borrador sin desplegar variantes avanzadas.");
        Toggle(Level("low-id"));
        if (editor.BenchmarkRunButton.Content as string != "Iniciar 4 ejecuciones" || !editor.BenchmarkRunButton.IsEnabled)
            throw new Exception("Elegir dos esfuerzos en dos rondas debe preparar cuatro ejecuciones.");
        var layer = ActivityDialogLayer.For(editor);
        LabSelectionDialog OpenSkills()
        {
            Program.ClickAndLayout(layer, selector.SkillsButton);
            return layer.CurrentContent as LabSelectionDialog ?? throw new Exception("No se abrió la tabla de skills.");
        }
        void ChooseSkill(LabSelectionDialog dialog)
        {
            dialog.SearchBox.Text = skill.Name;
            dialog.UpdateLayout();
            Toggle(Program.Descendants<CheckBox>(dialog.Matrix)
                .Single(c => AutomationProperties.GetName(c).EndsWith(" · Todos")));
        }
        var cancelled = OpenSkills();
        ChooseSkill(cancelled);
        Program.ClickAndLayout(layer, cancelled.CancelButton);
        if (selector.Cards.Any(c => c.Active.Any(l => l.Compared)) || editor.BenchmarkRunButton.Content as string != "Iniciar 4 ejecuciones")
            throw new Exception("Cancelar las skills debe conservar las dos configuraciones.");
        var picked = OpenSkills();
        ChooseSkill(picked);
        Toggle(picked.CompareCheck);
        if (!picked.Status.Text.EndsWith("8 ejecuciones"))
            throw new Exception("El selector de skills debe anticipar el total de ejecuciones con todas las rondas.");
        Program.ClickAndLayout(layer, picked.ApplyButton);
        if (editor.BenchmarkRunButton.Content as string != "Iniciar 8 ejecuciones" || !editor.BenchmarkRunButton.IsEnabled)
            throw new Exception("La comparación común debe ejecutar cada esfuerzo con y sin las skills elegidas.");
        var picker = editor.ExecutionPicker;
        picker.Mode.SelectedItem = picker.ParallelOption;
        picker.Limit.SelectedValue = 3;
        if (picker.Parallelism != 3 || !picker.Notice.Text.Contains("Cuota compartida") || !editor.BenchmarkRunButton.IsEnabled)
            throw new Exception("Cada variante con y sin skills cuenta para el límite simultáneo por ronda.");
        var library = editor.BenchmarkQueuePanel;
        var previous = library.SelectedTasks().Select(t => t.Id).ToArray();
        foreach (var container in new[] { library.Catalog.First(t => t.UsesDocker), library.Catalog.First(t => t.IsHard51) })
        {
            if (!library.SelectTasks([container.Id]) || !picker.ParallelOption.IsEnabled || picker.Parallelism != 3 ||
                picker.Restriction.Visibility != Visibility.Visible || !picker.Restriction.Text.Contains("Docker") ||
                container.IsHard51 && !picker.Restriction.Text.Contains("4 GiB") || !editor.BenchmarkRunButton.IsEnabled)
                throw new Exception("Con Docker se debe poder elegir el paralelo con aviso de recursos por contenedor.");
        }
        if (!library.SelectTasks(previous) || picker.Restriction.Visibility == Visibility.Visible)
            throw new Exception("Cambiar de tarea debe actualizar el aviso de recursos del paralelo.");
        editor.ExecutionPicker.RoundsInput.Text = "3";
        if (editor.BenchmarkRunButton.Content as string != "Iniciar 12 ejecuciones" || editor.BenchmarkSelectionSummary.Text != "2 esfuerzos × 1 prueba × con y sin skills × 3 rondas")
            throw new Exception("El resumen debe seguir la edición de las rondas con y sin skills.");
        var rounds = editor.ExecutionPicker.RoundsInput;
        rounds.Text = "20";
        Click(editor, "RoundsIncBtn");
        if (rounds.Text != "21" || !editor.BenchmarkRunButton.IsEnabled || !Equals(editor.BenchmarkRunButton.Content, "Iniciar 84 ejecuciones"))
            throw new Exception("Sumar una ronda a veinte debe preparar 21 rondas con y sin skills.");
        rounds.Text = "123";
        rounds.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        Click(editor, "RoundsDecBtn");
        if (rounds.MaxLength is > 0 and < 10 || rounds.Text != "122" || !editor.BenchmarkSelectionSummary.Text.EndsWith("122 rondas"))
            throw new Exception("El campo y los botones de rondas deben admitir cantidades de tres o más cifras.");
        rounds.Text = "2147483647";
        Click(editor, "RoundsIncBtn");
        Layout(editor, 1040);
        if (rounds.ExtentWidth > rounds.ViewportWidth + 1)
            throw new Exception("La cantidad de rondas debe verse completa antes de iniciar una tanda.");
        if (rounds.Text != "2147483647" || editor.BenchmarkRunButton.IsEnabled || editor.BenchmarkPlanText.Text.Length == 0)
            throw new Exception("Una cola que no cabe en memoria debe bloquear el inicio sin desbordar al sumar una ronda.");
        var large = OpenSkills();
        if (!large.Status.Text.EndsWith("8589934588 ejecuciones"))
            throw new Exception("El total de ejecuciones del selector de skills debe calcularse sin desbordar.");
        Program.ClickAndLayout(layer, large.CancelButton);
        foreach (var invalid in new[] { "0", "-1", "1,5", new string('9', 1000) })
        {
            rounds.Text = invalid;
            rounds.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            if (editor.BenchmarkRunButton.IsEnabled || editor.BenchmarkSelectionSummary.Text.Contains("×"))
                throw new Exception("Un valor de rondas inválido no debe iniciar otra cantidad de ejecuciones.");
        }
        editor.ExecutionPicker.RoundsInput.Clear();
        if (editor.BenchmarkRunButton.IsEnabled || editor.BenchmarkSelectionSummary.Text.Contains("×"))
            throw new Exception("Un número de rondas inválido no debe dejar un cálculo anterior listo para iniciar.");
        editor.ExecutionPicker.RoundsInput.Text = "2";
        if (editor.BenchmarkRunButton.Content as string != "Iniciar 8 ejecuciones" || !editor.BenchmarkRunButton.IsEnabled)
            throw new Exception("Corregir las rondas debe actualizar la cantidad real de corridas.");
        Toggle(Level("low-id"));
        if (editor.BenchmarkRunButton.Content as string != "Iniciar 4 ejecuciones" || !selector.Cards.Single().Active.Single().Compared)
            throw new Exception("Desmarcar un esfuerzo no puede romper la comparación del restante.");
        if (!picker.ParallelOption.IsEnabled || picker.Pair.Visibility != Visibility.Visible ||
            !picker.Notice.Text.Contains("Cuota compartida"))
            throw new Exception("Dos corridas con y sin skills del mismo modelo admiten paralelo con aviso de cuota.");
        picker.Mode.SelectedItem = picker.SerialOption;
        var clear = OpenSkills();
        ChooseSkill(clear);
        Program.ClickAndLayout(layer, clear.ApplyButton);
        Toggle(Level("high-id"));
        if (editor.BenchmarkRunButton.IsEnabled || editor.BenchmarkRunButton.Content as string != "Iniciar prueba")
            throw new Exception("Una selección vacía debe bloquear el inicio y mostrar cero corridas.");
        Toggle(Level("high-id"));
        editor.AdvancedConfigurations.IsExpanded = true;
        T Field<T>(string name) where T : Control
        {
            Layout(editor, 1040);
            return Program.Descendants<T>(editor.VersusPickersGrid).Single(field => AutomationProperties.GetName(field) == name);
        }

        if (Field<LabChoiceList>("Proveedor de A").SelectedItem == null)
            throw new InvalidOperationException("La fila debe indicar el proveedor activo antes de agregar otro modelo.");
        Click(editor, "AddVersusContenderBtn");
        if (editor.BenchmarkRunButton.Content as string != "Iniciar 4 ejecuciones" || Field<ListBox>("Esfuerzo de B").SelectedItem is not VersusOption { VariantId: "low-id" })
            throw new InvalidOperationException("Agregar modelo debe conservar A y ofrecer otra configuración disponible.");

        // Sin skills, el checkbox A/B debe estar deshabilitado y el botón de catálogo visible por fila.
        var abB = Field<CheckBox>("Comparar A/B de B");
        if (abB.Visibility != Visibility.Collapsed || abB.IsEnabled || Field<Button>("Elegir skills de B").Visibility != Visibility.Visible)
            throw new InvalidOperationException("Cada fila debe exponer su selector individual de skills y deshabilitar A/B si no tiene skills.");

        // Asignar skill solo a B (simulando selección desde el modal) y activar A/B en B.
        if (!ReferenceEquals(catalog, loadSkills.Invoke(owner, null)))
            throw new InvalidOperationException("Redibujar el formulario no debe releer las skills.");
        var slotsField = owner.GetType().GetField("versusSlots", flags)!;
        var renderVersus = owner.GetType().GetMethod("RenderVersus", flags)!;
        var slots = (IList)slotsField.GetValue(owner)!;
        var slotB = slots[1]!;
        slotB.GetType().GetMethod("SetSkills")!.Invoke(slotB, [new[] { skill.FilePath }, (bool?)true]);
        renderVersus.Invoke(owner, null);

        if (editor.BenchmarkRunButton.Content as string != "Iniciar 6 ejecuciones" ||
            Field<CheckBox>("Comparar A/B de A").IsChecked == true ||
            Field<CheckBox>("Comparar A/B de B").IsChecked != true ||
            !Field<Button>("Elegir skills de B").Content!.ToString()!.Contains("(1)"))
            throw new InvalidOperationException("A/B en B debe duplicar solo B y mostrar sus skills individuales sin afectar a A.");

        // Quitar A conserva las skills y A/B de B (que pasa a ser A).
        Field<Button>("Quitar configuración A").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var effort = Field<ListBox>("Esfuerzo de A");
        if (editor.BenchmarkRunButton.Content as string != "Iniciar 4 ejecuciones" || effort.SelectedItem is not VersusOption { VariantId: "low-id" } ||
            Field<CheckBox>("Comparar A/B de A").IsChecked != true)
            throw new InvalidOperationException("Quitar A debe conservar el esfuerzo y las skills de la configuración restante.");

        // Crear una variante conserva las skills y elige un esfuerzo libre.
        Field<Button>("Otra variante de A").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var effortB = Field<ListBox>("Esfuerzo de B");
        if (effortB.SelectedItem is not VersusOption { VariantId: "high-id" } ||
            !editor.BenchmarkRunButton.IsEnabled || editor.BenchmarkRunButton.Content as string != "Iniciar 8 ejecuciones")
            throw new InvalidOperationException($"La variante debe usar un esfuerzo libre y conservar la comparación de skills. " +
                $"Variante={(effortB.SelectedItem as VersusOption)?.VariantId}, inicio={editor.BenchmarkRunButton.Content}, " +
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
        Field<Button>($"Quitar skill {skill.Name} de B").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (editor.BenchmarkRunButton.IsEnabled)
            throw new InvalidOperationException("La variante sin skills ya está incluida en la comparación de A.");

        var compare = Field<CheckBox>("Comparar A/B de A");
        compare.IsChecked = false;
        compare.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        if (!editor.BenchmarkRunButton.IsEnabled || editor.BenchmarkRunButton.Content as string != "Iniciar 4 ejecuciones")
            throw new InvalidOperationException("Con y sin skills en filas diferentes deben ser válidas.");

        Field<Button>("Quitar configuración B").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        effort = Field<ListBox>("Esfuerzo de A");
        effort.SelectedItem = effort.Items.OfType<VersusOption>().Single(option => option.VariantId == "high-id");
        Field<Button>($"Quitar skill {skill.Name} de A").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Field<ListBox>("Esfuerzo de A").SelectedItem is not VersusOption { VariantId: "high-id" } ||
            editor.BenchmarkRunButton.Content as string != "Iniciar 2 ejecuciones" || !editor.BenchmarkRunButton.IsEnabled)
            throw new InvalidOperationException("Cambiar el esfuerzo y quitar las skills debe actualizar el plan de corridas.");
    }

    private static void CheckSummary(BenchmarkRunTabView view, TaskTemplate task, VersusOption medium)
    {
        var low = medium with { Key = "l", EffortRaw = "low", EffortLabel = "Bajo" };
        var summary = BenchmarkGuideSummary.Create([task, task with { Id = "second", Label = "Pedidos" }],
            [(low, BenchmarkSkillMode.Compare), (medium, BenchmarkSkillMode.Without)], 3);
        view.UpdateGuide(summary);
        if (view.BenchmarkRunButton.Content as string != "Iniciar 18 ejecuciones" || view.BenchmarkSelectionSummary.Text != "3 configuraciones × 2 pruebas × 3 rondas" ||
            view.BenchmarkSelectionSummary.Visibility != Visibility.Visible)
            throw new InvalidOperationException("El formulario debe resumir todas las tareas, condiciones A/B y ajustes del lote.");
        var mixed = BenchmarkGuideSummary.Create([task, task], [(low, BenchmarkSkillMode.Compare), (medium, BenchmarkSkillMode.Without)], 3, includeProject: true);
        if (mixed.Total != 27 || !mixed.Formula.Contains("2 pruebas + 1 proyecto"))
            throw new InvalidOperationException("La ficha debe contar cada variante de skills una vez por prueba, proyecto y ronda.");
        var large = BenchmarkGuideSummary.Create([task, task], [(low, BenchmarkSkillMode.Compare), (medium, BenchmarkSkillMode.Without)], int.MaxValue);
        if (large.Total != 12_884_901_882L)
            throw new InvalidOperationException("El total de rondas, pruebas y variantes debe calcularse sin desbordar.");
        var schedule = VersusEngine.BuildSchedule([(low, BenchmarkSkillMode.Compare), (medium, BenchmarkSkillMode.Without)], 22).ToArray();
        if (schedule.Length != 66 || !schedule[^6..].Select(t => (t.Round, t.Slot, t.WithSkills)).SequenceEqual(
            [(21, 0, false), (21, 0, true), (21, 1, false), (22, 1, false), (22, 0, true), (22, 0, false)]))
            throw new InvalidOperationException("Después de 20 rondas se debe conservar la rotación y la alternancia con y sin skills.");
        var docker = new TaskTemplate("repo", "Repositorio", "", "Checks Harbor", HarborTask: "repo", RequiredRuntime: "docker");
        view.UpdateGuide(BenchmarkGuideSummary.Create([docker], [(medium, BenchmarkSkillMode.Without)], 1));
        if (view.BenchmarkRunButton.Content as string != "Iniciar 1 ejecución" || view.BenchmarkSelectionSummary.Text != "1 modelo × 1 prueba")
            throw new InvalidOperationException("Cambiar a Docker dejó datos de la tarea o de los ajustes anteriores.");
    }

    private static void CheckCompactLayout(BenchmarkRunTabView view)
    {
        view.AdvancedConfigurations.IsExpanded = true;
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

    internal static void Toggle(CheckBox control)
    {
        if (!control.IsEnabled) throw new Exception($"No se puede alternar {control.Content}.");
        control.IsChecked = control.IsChecked != true;
        control.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
    }

    private static void Click(BenchmarkRunTabView view, string name) =>
        ((Button)(view.FindName(name) ?? view.ExecutionPicker.FindName(name))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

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

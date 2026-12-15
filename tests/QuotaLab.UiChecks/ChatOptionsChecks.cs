using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Views.Activity;

internal static class ChatOptionsChecks
{
    internal static void Run()
    {
        var chat = new ActivitySingleChatView();
        var grid = chat.InteractionsGrid;
        chat.Measure(new Size(980, 900));
        chat.Arrange(new Rect(0, 0, 980, 900));
        chat.UpdateLayout();
        foreach (var old in new[] { "ColumnOptions", "ColumnsToggle", "FiltersToggle", "SumPrompts", "InteractionFilter", "MeasurementFilter" })
            if (chat.FindName(old) != null) throw new Exception($"Quedó el control de chat {old}.");
        if (grid.SelectionMode != DataGridSelectionMode.Single || grid.RowDetailsTemplate != null ||
            chat.PromptDateColumn.DisplayIndex != grid.Columns.Count - 1 || chat.PromptQuotaColumn.DisplayIndex != 0 ||
            chat.InspectedKey != null || chat.PromptCostColumn.Visibility != Visibility.Visible)
            throw new Exception("La tabla necesita un único detalle, con cuota a la izquierda, API y fecha al final.");

        foreach (var available in new[] { false, true })
        {
            chat.SetQuotaVisibility(available);
            if ((chat.PromptQuotaColumn.Visibility == Visibility.Visible) != available)
                throw new Exception("La tabla mostró una cuota que el plan no tiene.");
        }

        if (chat.PromptSearch.Visibility != Visibility.Collapsed) throw new Exception("La búsqueda debería abrirse a pedido.");
        chat.FindPrompt.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (chat.PromptSearch.Visibility != Visibility.Visible) throw new Exception("La lupa no abrió el buscador.");
        chat.SearchBox.Text = "algo";
        foreach (var width in new[] { 480, 580, 820, 960, 1520 })
        {
            chat.Measure(new Size(width, 900));
            chat.Arrange(new Rect(0, 0, width, 900));
            chat.UpdateLayout();
            var control = chat.SearchBox;
            if (control.ActualWidth <= 0 || control.TranslatePoint(default, chat).X + control.ActualWidth > width + 1)
                throw new Exception($"La búsqueda del chat se recorta a {width}px.");
            if (chat.SearchBox.Text != "algo")
                throw new Exception("Cambiar de tamaño reinició la búsqueda.");
        }
        CheckRowActivation(chat);
        CheckPageScroll(chat);
        CheckPromptRows();
        CheckSkills();
    }

    private static void CheckSkills()
    {
        var from = DateTimeOffset.Parse("2026-12-15T10:00:00Z");
        var turns = JsonSerializer.SerializeToElement(new[] {
            new { reference = "a", kind = "question", skills = new[] {
                new { name = "pruebas-primero", at = from, origin = "manual", evidence = "injected" },
                new { name = "revisar-codigo", at = from.AddHours(5), origin = "unknown", evidence = "read" } } },
            new { reference = "b", kind = "question", skills = new[] {
                new { name = "pruebas-primero", at = from.AddHours(1), origin = "agent", evidence = "read" } } },
        });
        var window = JsonSerializer.SerializeToElement(new { @short = new { turns } });
        var rows = ChatPromptRows.Build(turns.EnumerateArray(), null, false, window,
            new("w", "5 h", 300, from, from.AddHours(5)), null);
        if (!ChatPromptRows.Matches(rows[0], "PRUEBAS-PRIMERO") || ChatPromptRows.Matches(rows[0], "revisar-codigo"))
            throw new Exception("La búsqueda debe limitar las skills a la ventana elegida.");
        if (SkillUsage.Rank(rows) is not [{ Name: "pruebas-primero", Total: 2, Manual: 1, Agent: 1, Unknown: 0 }])
            throw new Exception("El recuento de skills mezcla orígenes o períodos.");
        var all = ChatPromptRows.Build(turns.EnumerateArray(), null, true, default, null, null);
        if (SkillUsage.Rank(all) is not [{ Total: 2 }, { Name: "revisar-codigo", Unknown: 1 }])
            throw new Exception("El historial perdió una skill sin origen.");
    }

    private static void CheckPromptRows()
    {
        var turns = JsonSerializer.SerializeToElement(new object[]
        {
            new { kind = "question", reference = "a", configuredModels = new[] { "Modelo", "Modelo" },
                messages = new[] { new { preview = "Segundo mensaje" } }, reasoningEfforts = new[] { "high" },
                quota = new[] { new { minutes = 10080, status = "observed", deltaPp = 0 } } },
            new { kind = "question", reference = "b", apiCost = new { usd = 1.25, totalRequests = 3, pricedRequests = 2,
                breakdown = new { inputUsd = 0.5, cacheReadUsd = 0.25, cacheWriteUsd = 0, outputUsd = 0.5 } }, quota = new[] { new { minutes = 10080, status = "shared", deltaPp = 4 } } },
            new { kind = "question", reference = "c", quota = new[] { new { minutes = 10080, status = "partial", deltaPp = 2 } } },
            new { kind = "question", reference = "d" },
            new { kind = "automatic", reference = "fondo" }
        });
        var rows = ChatPromptRows.Build(turns.EnumerateArray(), null, true, default, null, null);
        if (!rows.Select(r => r.Quota.Status).SequenceEqual(["Medida", "Compartida", "Parcial", "Sin lectura"]) ||
            rows[0].WeeklyQuota.Value != 0 || rows[1].WeeklyQuota.Value.HasValue || rows[2].WeeklyQuota.Value != 2)
            throw new Exception("Los prompts con distintos estados deben convivir sin sumar la actividad automática.");
        if (!rows[1].WeeklyQuota.Text.Contains("4 %") || !rows[1].WeeklyQuota.Text.Contains("cuenta", StringComparison.OrdinalIgnoreCase))
            throw new Exception("La baja compartida debe identificar la cuenta sin sumarse al prompt.");
        var week = JsonSerializer.SerializeToElement(new
        {
            turns = new[] { new { reference = "b", status = "shared", accountDeltaPp = 0 } }
        });
        var selected = ChatPromptRows.Build(turns.EnumerateArray(), null, true, week, new ChatBlockSelection("w", "Semana", 10080), null).Single();
        if (selected.Quota.Text != "Cuenta 0 %" || selected.Quota.Value.HasValue || selected.Quota.Complete)
            throw new Exception("El cero observado de la cuenta en la ventana elegida no se debe atribuir al prompt.");
        var shared = JsonSerializer.SerializeToElement(new
        {
            turns = new[] { new { reference = "b", status = "shared", accountDeltaPp = 3,
                estimate = new { pp = 1.25, method = "calibrated", validation = 4, training = 10, maePp = 0.2 } } }
        });
        var estimated = ChatPromptRows.Build(turns.EnumerateArray(), null, true, shared, new ChatBlockSelection("w", "Semana", 10080), null).Single();
        if (estimated.Quota.Status != "Estimada" || estimated.Quota.Text != "≈ 1,25 %" || estimated.Quota.Value.HasValue ||
            estimated.Quota.Complete || !estimated.Quota.Hint.Contains("0,2 pp") || !estimated.Quota.Hint.Contains("3 %"))
            throw new Exception("La estimación debe distinguir el consumo de cuenta, el error y la cuota medida.");
        var chat = new ActivitySingleChatView();
        var split = JsonSerializer.SerializeToElement(new
        {
            turns = new[] { new { reference = "b", usage = new { observedRequests = 1, tokensObserved = 17, tokenSamples = 1,
                apiCost = new { usd = 0.25, pricedRequests = 1, totalRequests = 1, breakdown = new { inputUsd = 0.25 } } } } }
        });
        var slice = ChatPromptRows.Build(turns.EnumerateArray(), null, true, split, new ChatBlockSelection("w", "Semana", 10080), null).Single();
        if (slice.TotalTokens != 17 || slice.CostUsd != 0.25 || slice.PartialCost || slice.Count != 1 ||
            new PromptInspection(slice, new(false, true), 0, 1, 1).Parts.Single().Amount != 0.25)
            throw new Exception("Un prompt que cruza un reinicio debe mostrar solo las llamadas del tramo seleccionado.");
        chat.ShowInspector(new(estimated, new QuotaAvailability(false, true), 0, 1, null));
        var inspector = chat.Inspector;
        if (inspector.Five.Visibility != Visibility.Collapsed || inspector.WeekAmount.Text != "≈ 1,25 %" ||
            inspector.Bar.Children.Count != 3 || inspector.Breakdown.Children.Count != 3 || !estimated.PartialCost ||
            estimated.ApiAmount != "1,25*" || inspector.Cost.Text != "US$1,25 · parcial" || inspector.Metrics.Children.Count != 2)
            throw new Exception("El detalle semanal perdió el desglose parcial o calculó una participación sin total.");
        foreach (var width in new[] { 560, 830, 1280 })
        {
            chat.Measure(new Size(width, 950));
            chat.Arrange(new Rect(0, 0, width, 950));
            chat.UpdateLayout();
            if (inspector.TranslatePoint(default, chat).X + inspector.ActualWidth > width + 1 ||
                Grid.GetRow(inspector) != (width < 805 ? 1 : 0))
                throw new Exception($"El inspector no se adapta a {width}px.");
        }
        chat.Inspector.Close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (chat.InspectedKey != null || inspector.Visibility != Visibility.Collapsed)
            throw new Exception("Cerrar el inspector no liberó el espacio.");
        if (rows[0].Model != "Modelo" || !ChatPromptRows.Matches(rows[0], "MODELO") ||
            !ChatPromptRows.Matches(rows[0], "alto") || !ChatPromptRows.Matches(rows[0], "segundo mensaje"))
            throw new Exception("La búsqueda perdió el modelo, el esfuerzo o el texto de los mensajes.");
    }

    internal static void ClickRow(DataGrid grid, int index)
    {
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(index);
        var cell = grid.Columns[1].GetCellContent(row);
        RaiseMouse(cell, Mouse.PreviewMouseDownEvent);
        RaiseMouse(cell, Mouse.PreviewMouseUpEvent);
    }

    private static void RaiseMouse(UIElement target, RoutedEvent signal) =>
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = signal });

    private static void CheckPageScroll(ActivitySingleChatView chat)
    {
        var page = new ScrollViewer { Content = chat, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        page.Measure(new Size(760, 175));
        page.Arrange(new Rect(0, 0, 760, 175));
        page.UpdateLayout();
        var row = (DataGridRow)chat.InteractionsGrid.ItemContainerGenerator.ContainerFromIndex(0);
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
        row.RaiseEvent(wheel);
        if (!wheel.Handled)
        {
            wheel.RoutedEvent = Mouse.MouseWheelEvent;
            row.RaiseEvent(wheel);
        }
        page.UpdateLayout();
        if (page.ScrollableHeight <= 0 || page.VerticalOffset <= 0)
            throw new Exception("La lista de prompts atrapó la rueda e impide llegar al desglose de modelos.");
    }

    private static void CheckRowActivation(ActivitySingleChatView chat)
    {
        var missing = new PromptQuotaCell(null, "Sin lectura", "Sin lectura", "");
        var row = new InteractionRow("p1", null, "11:00", "Hola", "", "gpt-demo", "Alto", 2, "1 k",
            1000, null, missing, missing, true, null, default);
        var grid = chat.InteractionsGrid;
        var opened = new List<string>();
        chat.PromptRequested += () => opened.Add(((InteractionRow)grid.SelectedItem).Key);
        grid.ItemsSource = new[] { row, row with { Key = "p2" } };
        grid.SelectedIndex = 1;
        chat.UpdateLayout();
        if (row.Metadata != "gpt-demo · Alto · 2 llamadas · 1 k tokens")
            throw new Exception("Se perdió el modelo, el esfuerzo o el uso de la fila.");
        var first = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
        var second = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(1);
        RaiseMouse(first, Mouse.PreviewMouseDownEvent);
        RaiseMouse(second, Mouse.PreviewMouseUpEvent);
        if (opened.Count != 0) throw new Exception("Seleccionar o arrastrar abrió un prompt.");
        ClickRow(grid, 0);
        if (!opened.SequenceEqual(["p1"]) || !ReferenceEquals(grid.SelectedItem, row))
            throw new Exception("El clic debe abrir una vez el prompt de la fila.");
        using var surface = new System.Windows.Interop.HwndSource(new("Prueba de teclado") { WindowStyle = 0 });
        grid.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, surface, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        if (!opened.SequenceEqual(["p1", "p1"])) throw new Exception("Enter no abrió el prompt seleccionado.");
    }
}

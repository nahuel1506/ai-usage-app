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
            chat.PromptDateColumn.DisplayIndex != 0 || chat.PromptMeasurementColumn.DisplayIndex >= chat.PromptQuotaColumn.DisplayIndex)
            throw new Exception("La tabla necesita un único detalle, con fecha y medición antes de las cuotas.");

        foreach (var available in new[] { false, true })
        {
            chat.SetQuotaVisibility(available);
            if ((chat.PromptQuotaColumn.Visibility == Visibility.Visible) != available ||
                (chat.PromptMeasurementColumn.Visibility == Visibility.Visible) != available)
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
    }

    private static void CheckPromptRows()
    {
        var turns = JsonSerializer.SerializeToElement(new object[]
        {
            new { kind = "question", reference = "a", configuredModels = new[] { "Modelo", "Modelo" },
                messages = new[] { new { preview = "Segundo mensaje" } }, reasoningEfforts = new[] { "high" },
                quota = new[] { new { minutes = 10080, status = "observed", deltaPp = 0 } } },
            new { kind = "question", reference = "b", quota = new[] { new { minutes = 10080, status = "shared", deltaPp = 4 } } },
            new { kind = "question", reference = "c", quota = new[] { new { minutes = 10080, status = "partial", deltaPp = 2 } } },
            new { kind = "question", reference = "d" },
            new { kind = "automatic", reference = "fondo" }
        });
        var rows = ChatPromptRows.Build(turns.EnumerateArray(), null, true, default, null, null);
        if (!rows.Select(r => r.Quota.Status).SequenceEqual(["Medida", "Compartida", "Parcial", "Sin lectura"]) ||
            rows[0].WeeklyQuota.Value != 0 || rows[1].WeeklyQuota.Value.HasValue || rows[2].WeeklyQuota.Value != 2)
            throw new Exception("Los prompts con distintos estados deben convivir sin sumar la actividad automática.");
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

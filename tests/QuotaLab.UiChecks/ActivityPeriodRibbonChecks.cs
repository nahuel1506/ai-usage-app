using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using QuotaLab.Presentation.Views.Activity;

internal static class ActivityPeriodRibbonChecks
{
    internal static void Run()
    {
        var ribbon = new ActivityPeriodRibbon();
        var date = new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
        var weeks = Enumerable.Range(0, 10).Select(i => new ActivityPeriod(
            $"w{i}", $"Semana {i}", date.AddDays(i * 7), date.AddDays((i + 1) * 7),
            i == 9, true, i == 8 ? null : i * 10, "")).ToArray();
        var selected = "w9";
        var start = -1;
        bool? weekly = null;
        void Show() => ribbon.Show(weeks, selected, true, true, key =>
        {
            selected = key;
            Show();
        }, value => weekly = value, start, true, value => start = value);
        void Resize(int width)
        {
            ribbon.Measure(new Size(width, 300));
            ribbon.Arrange(new Rect(0, 0, width, ribbon.DesiredSize.Height));
            ribbon.UpdateLayout();
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void CheckSelection(string key)
        {
            if (selected != key || ribbon.PeriodButtons.SingleOrDefault(Selector.GetIsSelected)?.Tag as string != key)
                throw new Exception("La selección del período y el informe quedaron desincronizados.");
        }

        Show();
        Resize(960);
        if (ribbon.Title.Text != "Todos los proyectos" || ribbon.ParentProject.Visibility != Visibility.Collapsed ||
            ribbon.Pager.Parent != ribbon.Rail || Grid.GetColumn(ribbon.Pager) != 1)
            throw new Exception("La cuenta debe usar el título general y reservar el borde derecho de la franja para las flechas.");
        if (ribbon.VisiblePeriods.Count != 6 || ribbon.VisiblePeriods.First().Key != "w9" ||
            !AutomationProperties.GetName(ribbon.PeriodButtons.ElementAt(1)).Contains("Sin medición"))
            throw new Exception("La tira debe empezar por el período vigente y diferenciar una lectura ausente de un cero.");
        Click(ribbon.PeriodButtons.ElementAt(2));
        CheckSelection("w7");
        if (!AutomationProperties.GetName(ribbon.PeriodButtons.First()).Contains("En curso") ||
            AutomationProperties.GetName(ribbon.PeriodButtons.ElementAt(2)).Contains("En curso"))
            throw new Exception("Al seleccionar otro período no debe moverse el indicador del período vigente.");

        Click(ribbon.RightPage);
        CheckSelection("w3");
        if (ribbon.VisiblePeriods.First().Key != "w9" || ribbon.VisiblePeriods.Last().Key != "w0" || ribbon.RightPage.IsEnabled)
            throw new Exception("La página final debe conservar el vigente y llegar al más antiguo.");
        Resize(650);
        CheckSelection("w3");
        if (ribbon.VisiblePeriods.Count != 4 || ribbon.VisiblePeriods.First().Key != "w9")
            throw new Exception("Al reducir el ancho deben seguir visibles el período consultado y el vigente.");
        Click(ribbon.LeftPage);
        CheckSelection("w8");
        using var keys = new System.Windows.Interop.HwndSource(new("Períodos de la cuenta") { WindowStyle = 0 });
        void Press(Key key) => ribbon.PeriodButtons.Single(Selector.GetIsSelected).RaiseEvent(
            new KeyEventArgs(Keyboard.PrimaryDevice, keys, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Press(Key.End);
        CheckSelection("w0");
        Press(Key.Left);
        CheckSelection("w1");
        Press(Key.Home);
        CheckSelection("w9");
        Press(Key.Right);
        CheckSelection("w8");
        Click(ribbon.Hours);
        if (weekly != false) throw new Exception("El selector de ventana no cambió a 5 h.");

        // The rolling history can drop the oldest week before the same position is redrawn.
        Click(ribbon.PeriodButtons.Last());
        CheckSelection("w6");
        var refreshed = weeks.Skip(1).Append(weeks[^1] with { Key = "w10" })
            .Select(w => w with { Current = w.Key == "w10" }).ToArray();
        ribbon.Show(refreshed, selected, true, true, _ => { }, _ => { }, start, false, _ => { });
        CheckSelection("w6");
        if (ribbon.VisiblePeriods.First().Key != "w10")
            throw new Exception("La actualización perdió el período vigente o la consulta histórica.");

        ribbon.Show(weeks[..3], "w2", true, false, _ => { }, _ => { }, -1, true, _ => { });
        if (ribbon.Scales.Visibility != Visibility.Collapsed || ribbon.Pager.Visibility != Visibility.Collapsed ||
            ribbon.SingleScale.Visibility != Visibility.Visible || ribbon.SingleScale.Text != "Solo semanal" ||
            ribbon.PeriodButtons.Any(button => AutomationProperties.GetName(button).Contains("En curso")))
            throw new Exception("No deben inventarse otra escala, una página adicional o un período vigente.");
        ribbon.Show([], null, false, true, _ => { }, _ => { }, -1, true, _ => { });
        if (ribbon.PeriodButtons.Any() || !Selector.GetIsSelected(ribbon.Hours) || ribbon.Scales.Visibility != Visibility.Visible)
            throw new Exception("Una escala sin datos debe limpiar las lecturas anteriores y dejar accesible la otra escala.");

        var block = new ActivityPeriod("5h", "Bloque", date, date.AddHours(5), true, false, null, "", Estimated: 1.25);
        ribbon.Show([block], block.Key, false, true, _ => { }, _ => { }, -1, true, _ => { }, "Proyecto");
        if (ribbon.Title.Text != "Proyecto" || ribbon.ParentProject.Visibility != Visibility.Visible ||
            ribbon.ParentLabel.Text != "Todos los proyectos")
            throw new Exception("El proyecto debe identificar el alcance y dar acceso directo a la cuenta.");
        Resize(764);
        var button = ribbon.PeriodButtons.Single();
        button.ApplyTemplate();
        var range = (TextBlock)button.Template.FindName("Range", button);
        if (range.Visibility != Visibility.Visible || range.Text != block.Interval ||
            block.Value.HasValue || block.DisplayValue != 1.25 || block.ValueLabel != "≈ 1,25 %" ||
            !AutomationProperties.GetName(button).Contains("En curso") || ribbon.SingleScale.Visibility != Visibility.Collapsed)
            throw new Exception("El bloque de 5 h debe mostrar su horario y distinguir la estimación de una lectura medida.");

        var mixed = weeks[^1] with { Value = 2, Estimated = 1.25 };
        ribbon.Show([mixed], mixed.Key, true, false, _ => { }, _ => { }, -1, true, _ => { }, "Proyecto", "Chat");
        Resize(764);
        if (ribbon.Title.Text != "Chat" || ribbon.ParentLabel.Text != "Proyecto" ||
            mixed.Value != 2 || mixed.ValueLabel != "≈ 3,25 %" || range.Visibility != Visibility.Collapsed ||
            ribbon.Scales.Visibility != Visibility.Collapsed || ribbon.SingleScale.Visibility != Visibility.Visible ||
            ribbon.SingleScale.Text != "Solo semanal")
            throw new Exception("Una semana mixta debe marcar el total como aproximado y conservar la parte medida.");
    }
}

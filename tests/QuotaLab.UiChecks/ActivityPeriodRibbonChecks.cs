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
        bool? weekly = null;
        void Show() => ribbon.Show(weeks, selected, true, true, key =>
        {
            selected = key;
            Show();
        }, value => weekly = value);
        void Resize(int width)
        {
            ribbon.Measure(new Size(width, 300));
            ribbon.Arrange(new Rect(0, 0, width, ribbon.DesiredSize.Height));
            ribbon.UpdateLayout();
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void CheckSelection(string key)
        {
            if (selected != key || ribbon.SelectedPeriod?.Key != key ||
                ribbon.PrepareHistory().SingleOrDefault(Selector.GetIsSelected)?.Tag as string != key)
                throw new Exception("La selección del período y el informe quedaron desincronizados.");
        }

        Show();
        Resize(960);
        if (ribbon.Title.TranslatePoint(new Point(), ribbon).X >= ribbon.Tools.TranslatePoint(new Point(), ribbon).X ||
            ribbon.TimelineToggle.Visibility != Visibility.Collapsed)
            throw new Exception("Los controles del período deben quedar a la derecha del título sin repetir Actividad por chat.");
        if (ribbon.Slots.Children.Count != 0)
            throw new Exception("El historial cerrado construyó un botón por cada período.");
        if (ribbon.Title.Text != "Todos los proyectos" || ribbon.ParentProject.Visibility != Visibility.Collapsed ||
            ribbon.PeriodPopup.IsOpen || ribbon.PeriodStatus.Text != "Esta semana" ||
            ribbon.PeriodDate.Text != weeks[^1].Interval || ribbon.ReturnCurrent.Visibility != Visibility.Collapsed)
            throw new Exception("Al entrar solo se debe ver la semana vigente.");
        if (ribbon.VisiblePeriods.Count != 10 || ribbon.VisiblePeriods.First().Key != "w9" ||
            !AutomationProperties.GetName(ribbon.PrepareHistory().ElementAt(1)).Contains("Sin medición"))
            throw new Exception("El historial debe ofrecer todas las semanas y distinguir una lectura ausente de un cero.");
        Click(ribbon.PrepareHistory().ElementAt(2));
        CheckSelection("w7");
        if (ribbon.PeriodStatus.Text != "Histórico" || ribbon.PeriodDate.Text != weeks[7].Interval ||
            ribbon.ReturnCurrent.Visibility != Visibility.Visible ||
            !AutomationProperties.GetName(ribbon.PrepareHistory().First()).Contains("En curso") ||
            AutomationProperties.GetName(ribbon.PrepareHistory().ElementAt(2)).Contains("En curso"))
            throw new Exception("La consulta histórica debe distinguirse del período en curso y ofrecer volver.");
        Resize(380);
        if (ribbon.Title.TranslatePoint(new Point(), ribbon).Y >= ribbon.Tools.TranslatePoint(new Point(), ribbon).Y ||
            ribbon.PeriodPicker.ActualWidth > 380)
            throw new Exception("En ventanas angostas el selector debe pasar debajo del título.");
        CheckSelection("w7");
        Click(ribbon.ReturnCurrent);
        CheckSelection("w9");
        if (ribbon.ReturnCurrent.Visibility != Visibility.Collapsed || ribbon.PeriodStatus.Text != "Esta semana")
            throw new Exception("Volver al actual debe recuperar la semana vigente.");

        using var keys = new System.Windows.Interop.HwndSource(new("Períodos de la cuenta", 680, 300) { WindowStyle = 0 });
        keys.RootVisual = ribbon;
        ribbon.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Click(ribbon.PeriodPicker);
        if (!ribbon.PeriodPopup.IsOpen || ribbon.PeriodPopup.StaysOpen)
            throw new Exception("El historial debe abrirse bajo demanda y cerrarse al pulsar afuera.");
        ribbon.PrepareHistory().First().RaiseEvent(new KeyEventArgs(TestKeyboard.Plain, keys, 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        if (ribbon.PeriodPopup.IsOpen) throw new Exception("Escape debe cerrar el historial sin cambiar el período.");
        CheckSelection("w9");
        ribbon.PeriodPicker.RaiseEvent(new KeyEventArgs(TestKeyboard.Plain, keys, 0, Key.Down)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        if (!ribbon.PeriodPopup.IsOpen) throw new Exception("Se debe poder abrir el historial con el teclado.");
        Click(ribbon.PrepareHistory().Last());
        CheckSelection("w0");
        if (ribbon.PeriodPopup.IsOpen) throw new Exception("Elegir el período debe cerrar el historial.");
        keys.RootVisual = null;
        Click(ribbon.Hours);
        if (weekly != false) throw new Exception("El selector de ventana no cambió a 5 h.");

        Click(ribbon.PrepareHistory().ElementAt(3));
        CheckSelection("w6");
        var refreshed = weeks.Skip(1).Append(weeks[^1] with { Key = "w10" })
            .Select(w => w with { Current = w.Key == "w10" }).ToArray();
        ribbon.Show(refreshed, selected, true, true, _ => { }, _ => { });
        CheckSelection("w6");
        if (ribbon.VisiblePeriods.First().Key != "w10")
            throw new Exception("La actualización perdió el período vigente o la consulta histórica.");

        ribbon.Show(weeks[..3], "w2", true, false, _ => { }, _ => { });
        if (ribbon.Scales.Visibility != Visibility.Collapsed || ribbon.ReturnCurrent.Visibility != Visibility.Collapsed ||
            ribbon.PeriodStatus.Text != "Histórico" ||
            ribbon.PrepareHistory().Any(button => AutomationProperties.GetName(button).Contains("En curso")))
            throw new Exception("No deben inventarse otra escala o un período vigente.");
        ribbon.Show([], null, false, true, _ => { }, _ => { });
        if (ribbon.PrepareHistory().Any() || ribbon.Rail.Visibility != Visibility.Collapsed ||
            !Selector.GetIsSelected(ribbon.Hours) || ribbon.Scales.Visibility != Visibility.Visible)
            throw new Exception("Una escala sin datos debe limpiar las lecturas anteriores y dejar accesible la otra escala.");

        var early = weeks[1] with { EarlyResetObservedAt = date, Value = 65 };
        ribbon.Show([early, weeks[^1]], early.Key, true, false, _ => { }, _ => { });
        var reset = $"Reinicio anticipado · {date.ToLocalTime():HH:mm}";
        if (ribbon.UsageTitle.Text != "Uso de la cuenta" || early.ResetLabel != reset ||
            !AutomationProperties.GetName(ribbon.PrepareHistory().Last()).Contains(reset) || weeks[^1].ResetLabel is not null)
            throw new Exception("Falta identificar el reinicio anticipado en el período que cerró.");
        var from = new DateTimeOffset(2026, 12, 28, 15, 49, 0, TimeSpan.Zero).ToLocalTime();
        var to = from.AddHours(4).AddMinutes(44);
        var window = System.Text.Json.JsonSerializer.SerializeToElement(new { earlyResetRange = new { from, to } });
        var uncertain = weeks[1] with { ResetRange = ActivityPeriod.FormatResetRange(window) };
        ribbon.Show([uncertain, weeks[^1]], uncertain.Key, true, false, _ => { }, _ => { });
        var interval = from.Date == to.Date ? $"Reinicio entre {from:HH:mm} y {to:HH:mm}"
            : $"Reinicio entre {from:dd/MM HH:mm} y {to:dd/MM HH:mm}";
        if (uncertain.ResetLabel != interval ||
            !AutomationProperties.GetName(ribbon.PrepareHistory().Last()).Contains(interval))
            throw new Exception("Un reinicio durante un hueco de lecturas debe mostrar el intervalo y no una hora exacta.");
        var block = new ActivityPeriod("5h", "Bloque", date, date.AddHours(5), true, false, null, "", Estimated: 1.25);
        ribbon.Show([block], block.Key, false, true, _ => { }, _ => { }, "Proyecto");
        if (ribbon.Title.Text != "Proyecto" || ribbon.UsageTitle.Text != "Uso del proyecto" || ribbon.ParentProject.Visibility != Visibility.Visible ||
            ribbon.ParentLabel.Text != "Todos los proyectos")
            throw new Exception("El proyecto debe identificar el alcance y dar acceso directo a la cuenta.");
        Resize(764);
        if (!ribbon.PeriodDate.Text.EndsWith(block.Interval) || ribbon.PeriodStatus.Text != "En curso" ||
            block.Value.HasValue || block.DisplayValue != 1.25 || block.ValueLabel != "≈ 1,25 %" ||
            !AutomationProperties.GetName(ribbon.PrepareHistory().Single()).Contains("En curso"))
            throw new Exception("El bloque de 5 h debe mostrar su horario y distinguir la estimación de una lectura medida.");

        var mixed = weeks[^1] with { Value = 2, Estimated = 1.25 };
        ribbon.Show([mixed], mixed.Key, true, false, _ => { }, _ => { }, "Proyecto", "Chat");
        Resize(764);
        if (ribbon.Title.Text != "Chat" || ribbon.UsageTitle.Text != "Uso del chat" || ribbon.ParentLabel.Text != "Proyecto" ||
            mixed.Value != 2 || mixed.ValueLabel != "≈ 3,25 %" || ribbon.Scales.Visibility != Visibility.Collapsed ||
            ActivityPeriod.FormatTotal(35, 45.49) != "≈ 80,49 %" || ActivityPeriod.FormatTotal(null, 0) != "—" ||
            ActivityPeriod.FormatTotal(0, 0) != "0 %")
            throw new Exception("Una semana mixta debe marcar el total como aproximado y conservar la parte medida.");
    }
}

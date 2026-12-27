using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;

internal static class ActivityChartsChecks
{
    internal static void Run()
    {
        Palette();
        Ring();
        Bars();
        Curve();
        Console.WriteLine("OK · Sectores de cuota, minigráficos y tramos acumulados de Chats");
    }

    private static void Palette()
    {
        var previous = (ThemeManager.ActiveThemeId, ThemeManager.IsDark);
        try
        {
            foreach (var theme in ThemeManager.Presets)
            foreach (var dark in new[] { false, true })
            {
                ThemeManager.Apply(theme.Id, dark);
                var colors = Enumerable.Range(0, 6).Select(i => ((SolidColorBrush)ActivityRing.ColorFor(i)).Color).ToArray();
                if (colors[0] != ((SolidColorBrush)Application.Current.FindResource("AccentPrimary")).Color ||
                    colors.GroupBy(c => (c.R / 16, c.G / 16, c.B / 16)).Any(group => group.Count() > 1))
                    throw new Exception($"Los sectores deben distinguirse y respetar el acento de {theme.Name}.");
            }
        }
        finally
        {
            ThemeManager.Apply(previous.ActiveThemeId, previous.IsDark);
        }
    }

    private static void Ring()
    {
        var ring = new ActivityRing();
        int? hovered = null;
        int opened = 0;
        ring.Hovered += index => hovered = index;
        ring.SetSegments([
            new(25, Brushes.Red, "Uno · 25 %", () => opened = 1),
            new(0, Brushes.Gray, "Sin uso"),
            new(15, Brushes.Blue, "Dos · ≈ 15 %", () => opened = 2)
        ]);
        var host = new Grid { Children = { ring } };
        host.AddHandler(Button.ClickEvent, new RoutedEventHandler((_, _) => opened = -1));
        Program.Layout(host, 180, 180);
        var image = Render(host);
        if (Pixel(image, 147, 33) != Colors.Red || Pixel(image, 147, 147) != Colors.Blue ||
            Pixel(image, 33, 147) != ((SolidColorBrush)ring.FindResource("TrackBg")).Color ||
            Pixel(image, 90, 90).A != 0 || VisualTreeHelper.HitTest(ring, new Point(90, 90)) != null)
            throw new Exception("El anillo debe conservar el 60 % restante en gris y dejar el centro libre.");

        var second = TargetAt(ring, 147, 147);
        second.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        if (hovered != 2 || second.ToolTip?.ToString() != "Dos · ≈ 15 %" || !second.Focusable)
            throw new Exception("Cada arco debe identificar su fila aun cuando una anterior sea cero.");
        second.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        second.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
        if (opened != 2 || hovered != null)
            throw new Exception("El clic del arco debe abrir solo su destino y el resaltado debe cesar al salir.");

        ring.HighlightedIndex = 2;
        image = Render(host);
        if (Pixel(image, 147, 33) == Colors.Red || Pixel(image, 147, 147) != Colors.Blue)
            throw new Exception("Resaltar una fila debe atenuar solamente los demás arcos.");
        second.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        ring.SetSegments([new(double.NaN, Brushes.Red, "Sin medición"), new(100, Brushes.Blue, "Completo")]);
        Program.Layout(host, 180, 180);
        if (hovered != null || ring.HighlightedIndex != null || Pixel(Render(host), 33, 33) != Colors.Blue ||
            VisualTreeHelper.HitTest(ring, new Point(90, 90)) != null)
            throw new Exception("Una medición completa debe cerrar el anillo sin conservar la selección previa.");

        var track = ((SolidColorBrush)ring.FindResource("TrackBg")).Color;
        ring.SetSegments([new(21.34, Brushes.Red, "Chat")], accountUsed: 51, showToolTips: false);
        Program.Layout(host, 180, 180);
        image = Render(host);
        if (Pixel(image, 147, 33) != Colors.Red || Pixel(image, 147, 147) == track ||
            Pixel(image, 33, 147) != track || Program.Descendants<Button>(ring).Single().ToolTip != null)
            throw new Exception("El uso ajeno al chat se pinta una sola vez, sin añadir un botón ni un globo al gráfico.");
        foreach (var usage in new double?[] { null, 18, 21.34 })
        {
            ring.SetSegments([new(21.34, Brushes.Red, "Chat")], accountUsed: usage);
            Program.Layout(host, 180, 180);
            if (Pixel(Render(host), 147, 147) != track)
                throw new Exception("Una cuenta ausente o sin resto no puede conservar el sector neutro de otra ventana.");
        }
    }

    private static void Bars()
    {
        var bars = new SparkBars([4, 0, null, 8], 16, Brushes.Blue);
        Program.Layout(bars, 80, 24);
        var image = Render(bars);
        if (Pixel(image, 10, 15).A != 0 || Pixel(image, 10, 20).A == 0 ||
            Pixel(image, 70, 15).A == 0 || Pixel(image, 70, 7).A != 0 ||
            Pixel(image, 30, 23).A == 0 || Pixel(image, 50, 23).A != 0 || bars.IsHitTestVisible)
            throw new Exception("Las barras deben respetar el máximo compartido, distinguir cero de ausencia y dejar pulsar la fila.");
    }

    private static void Curve()
    {
        var curve = new QuotaCurve();
        var selected = -1;
        string? readout = null;
        curve.ReadoutChanged += text => readout = text;
        curve.SetSeries([1.5, 0, 3, null, 2], ["DIC", "20", "21", "22", "23", "24"], 0, i => selected = i);
        Program.Layout(curve, 460, 134);
        var image = Render(curve);
        var plateau = Enumerable.Range(70, 36).Any(y =>
            Pixel(image, 175, y).A >= 160 && Pixel(image, 195, y).A >= 160);
        if (!plateau || Pixel(image, 365, 76).A != 0)
            throw new Exception("Un incremento cero mantiene la línea horizontal y un hueco interrumpe el trazado y el área.");
        var third = TargetAt(curve, 290, 60);
        var gap = TargetAt(curve, 365, 60);
        var last = TargetAt(curve, 436, 60);
        if (Program.Descendants<Button>(curve).Any(button => button.ToolTip != null) || readout != null)
            throw new Exception("La curva no debe abrir globos ni mostrar una lectura antes de explorarla.");
        if (!AutomationProperties.GetName(third).Contains("22 dic") || !AutomationProperties.GetName(third).Contains("≈ 4,5 %") ||
            !AutomationProperties.GetName(gap).Contains("Sin medición") || !AutomationProperties.GetName(last).Contains("parcial") ||
            !AutomationProperties.GetName(last).Contains("≈ 6,5 %"))
            throw new Exception("La curva debe acumular incrementos sin convertir una medición ausente en un cero.");
        third.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        Program.Layout(curve, 460, 134);
        var hovered = Render(curve);
        var accent = ((SolidColorBrush)curve.FindResource("AccentPrimary")).Color;
        var surface = ((SolidColorBrush)curve.FindResource("BgSurface")).Color;
        var point = Enumerable.Range(20, 45).Any(y =>
            Pixel(image, 290, y) == surface && Pixel(hovered, 290, y) == accent);
        if (readout != "22 dic · ≈ 4,5 %" || selected != -1 ||
            !point || Pixel(hovered, 290, 28) == Pixel(image, 290, 28) || Pixel(hovered, 265, 28) != Pixel(image, 265, 28))
            throw new Exception("Explorar un tramo debe señalarlo con un punto y una guía fina, sin franja ni selección.");
        third.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
        if (readout != null) throw new Exception("La lectura debe desaparecer al salir de la curva.");
        third.RaiseEvent(new KeyboardFocusChangedEventArgs(TestKeyboard.Plain, 0, null, third) { RoutedEvent = Keyboard.GotKeyboardFocusEvent });
        if (readout != "22 dic · ≈ 4,5 %" || selected != -1)
            throw new Exception("El foco de teclado debe ofrecer la misma lectura sin abrir el detalle.");
        gap.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        if (readout != "23 dic · Sin medición")
            throw new Exception("Un hueco debe identificarse sin inventar un porcentaje.");
        gap.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
        if (readout != "22 dic · ≈ 4,5 %") throw new Exception("Al salir debe recuperarse la lectura del foco activo.");
        using var input = new HwndSource(new("Tramos acumulados") { WindowStyle = 0 });
        third.RaiseEvent(new KeyEventArgs(TestKeyboard.Plain, input, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        if (selected != 2 || !third.Focusable)
            throw new Exception("El tramo debe abrir su propio detalle y ser accesible por teclado.");
        third.RaiseEvent(new KeyboardFocusChangedEventArgs(TestKeyboard.Plain, 0, third, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        if (readout != null) throw new Exception("La lectura debe desaparecer al perder el foco.");
        last.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        if (readout is null || !readout.Contains("parcial") || !readout.Contains("≈ 6,5 %"))
            throw new Exception("Después de un hueco debe advertirse que el acumulado es parcial.");

        curve.SetSeries([0, 2], ["10 h", "11 h"], null);
        Program.Layout(curve, 220, 96);
        if (readout != null) throw new Exception("Cambiar de período debe limpiar la lectura anterior.");
        var current = TargetAt(curve, 202, 38);
        current.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        if (readout != "11 h · 2 %" || current.Focusable || current.ToolTip != null)
            throw new Exception("La nueva serie debe reemplazar los valores, la precisión y la acción de la anterior.");

        curve.SetSeries([1, null], ["", "31 dic", "1 ene"], null);
        Program.Layout(curve, 220, 96);
        TargetAt(curve, 202, 38).RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        if (readout != "1 ene · Sin medición")
            throw new Exception("El cambio de mes debe conservar la fecha completa del tramo.");

        curve.SetSeries([21.34], ["HORA", "11:00"], 0, i => selected = i);
        Program.Layout(curve, 460, 134);
        var single = TargetAt(curve, 252, 60);
        image = Render(curve);
        if (Pixel(image, 180, 90).A != 0 || Pixel(image, 360, 90).A != 0 ||
            !Enumerable.Range(18, 40).Any(y => Pixel(image, 252, y).A > 200))
            throw new Exception("Una medición aislada debe mostrarse centrada y a escala, sin inventar una pendiente.");
        single.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        single.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (readout != "11:00 · ≈ 21,34 %" || selected != 0)
            throw new Exception("Una hora aislada debe poder leerse y abrirse desde su punto.");
        curve.SetSeries([], [], null);
        Program.Layout(curve, 220, 96);
        if (readout != null || Program.Descendants<Button>(curve).Any())
            throw new Exception("Un período vacío no debe conservar tramos interactivos.");
    }

    private static Button TargetAt(FrameworkElement root, int x, int y)
    {
        var hit = VisualTreeHelper.HitTest(root, new Point(x, y))?.VisualHit;
        while (hit is not null && hit is not Button) hit = VisualTreeHelper.GetParent(hit);
        return hit as Button ?? throw new Exception($"Falta la acción del gráfico en ({x}, {y}).");
    }

    private static RenderTargetBitmap Render(FrameworkElement element)
    {
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        return bitmap;
    }

    private static Color Pixel(RenderTargetBitmap bitmap, int x, int y)
    {
        var data = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), data, 4, 0);
        return Color.FromArgb(data[3], data[2], data[1], data[0]);
    }
}

using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;

internal static class ActivityMeasurementChecks
{
    private static T Named<T>(DependencyObject root, string name) where T : DependencyObject =>
        Program.Descendants<T>(root).Single(b => AutomationProperties.GetName(b) == name);

    private static void Check(FrameworkElement host, string scope, string complete, string partial, string estimated)
    {
        var strip = Program.Descendants<Border>(host).SingleOrDefault(b => AutomationProperties.GetName(b) == "Medición de cuota")
            ?? throw new Exception("Falta el desglose visible debajo del anillo.");
        if (!Program.Descendants<TextBlock>(strip).Any(t => t.Text == scope))
            throw new Exception("La medición no corresponde a " + scope);
        foreach (var (name, expected) in new[] { ("Completa", complete), ("Parcial", partial), ("Estimada", estimated) })
        {
            var text = Named<TextBlock>(strip, name);
            if (text.Text != expected)
                throw new Exception($"{scope} · {name} esperaba {expected} y recibió {text.Text}.");
        }
        if (Named<Button>(strip, "Tipos de medición").ToolTip == null)
            throw new Exception("Falta la ayuda sobre los tipos de medición.");
    }

    private static Button[] Arcs(FrameworkElement host) =>
        Program.Descendants<Button>(Program.Descendants<ActivityRing>(host).Single()).ToArray();

    private static void Hover(UIElement target, bool enter) => target.RaiseEvent(
        new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = enter ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });

    internal static void Run()
    {
        var week = JsonSerializer.Deserialize<JsonElement>("""
            {"windowId":"week","hasOfficialWeek":true,"usedPct":61,"exactPp":5,"partialPp":46,"unassignedPp":10,
             "estimatedPp":10,"weeklyProjects":[
              {"project":"Uno","projectReference":"p","dropWeek":42,"partialWeekPp":38,"estimatedWeekPp":7.64,
               "chats":[{"session":"a","title":"Monitor","dropWeek":16.5,"partialWeekPp":12.5,"estimatedWeekPp":4.64},
                        {"session":"b","title":"Lista","dropWeek":25.5,"partialWeekPp":25.5,"estimatedWeekPp":3}]},
              {"project":"Dos","projectReference":"q","dropWeek":9,"estimatedWeekPp":2.36,"partialWeekPp":8}]}
            """);
        var host = new StackPanel();
        string? opened = null;
        void Draw(string? project, JsonElement? report = null)
        {
            HierarchyRenderer.Render(host, new(), [report ?? week], new(), ProviderKind.Codex, false, true, true, project,
                key => opened = key, new WindowBenchmarkLookup([], null), key => opened = key);
            Program.Layout(host, 1024, 1100);
        }
        Draw(null);
        Check(host, "Toda la cuenta", "5 %", "46 %", "10 %");
        var arc = Arcs(host).First();
        Hover(arc, true);
        Check(host, "Uno", "4 %", "38 %", "7,64 %");
        if (arc.ToolTip != null || !Program.Descendants<TextBlock>(Named<Button>(host, "Ver mediciones de la cuenta"))
                .Any(t => t.Text == "≈ 49,64 %")) throw new Exception("El centro del anillo no sigue al proyecto.");
        Program.ClickAndLayout(host, arc);
        Hover(arc, false);
        Program.ClickAndLayout(host, Named<Button>(host, "Ordenar por mayor uso"));
        Check(host, "Uno", "4 %", "38 %", "7,64 %");
        if (opened != null) throw new Exception("Fijar un sector navegó a otro nivel.");
        Program.ClickAndLayout(host, Named<Button>(host, "Ver total"));
        Check(host, "Toda la cuenta", "5 %", "46 %", "10 %");
        var incomplete = JsonSerializer.Deserialize<JsonElement>("""
            {"windowId":"gap","hasOfficialWeek":true,"usedPct":60,"unassignedPp":51,"estimatedPp":5,
             "weeklyProjects":[{"project":"Uno","projectReference":"p","dropWeek":9,"partialWeekPp":2,"estimatedWeekPp":5,
             "chats":[{"session":"a","title":"Monitor","dropWeek":7,"partialWeekPp":2,"estimatedWeekPp":4}]}]}
            """);
        Draw(null, incomplete);
        Check(host, "Toda la cuenta", "7 %", "2 %", "5 %");
        if (Named<TextBlock>(host, "Sin asignar").Text != "46 %")
            throw new Exception("La cuenta debe descontar las estimaciones del consumo sin asignar.");
        Draw("p", incomplete);
        Check(host, "Todo el proyecto", "5 %", "2 %", "4 %");
        if (Named<TextBlock>(host, "Sin asignar").Text != "3 %")
            throw new Exception("Un subtotal faltante se contó dos veces en el proyecto.");
        Draw(null, JsonSerializer.Deserialize<JsonElement>("""
            {"windowId":"cap","hasOfficialWeek":true,"usedPct":5,"exactPp":5,"unassignedPp":0,
             "weeklyProjects":[{"project":"A","dropWeek":4},{"project":"B","dropWeek":3}]}
            """));
        Check(host, "El reparto supera el total registrado.", "—", "—", "—");
        if (Arcs(host).Length != 0 || !Program.Descendants<TextBlock>(Named<Button>(host, "Ver mediciones de la cuenta"))
            .Any(t => t.Text == "5 %")) throw new Exception("Se reescalaron los proyectos al tope de la cuenta.");
        Draw("p");
        Check(host, "Todo el proyecto", "4 %", "38 %", "7,64 %");
        var chat = Arcs(host).Single(b => AutomationProperties.GetName(b).Contains("Monitor"));
        Hover(chat, true);
        Check(host, "Monitor", "4 %", "12,5 %", "4,64 %");
        Hover(chat, false);
        Check(host, "Todo el proyecto", "4 %", "38 %", "7,64 %");
        Program.ClickAndLayout(host, Named<Button>(host, "Abrir chat Monitor"));
        if (opened != "a") throw new Exception("La fila debe seguir abriendo el chat.");

        var view = new ActivitySingleChatView();
        var start = DateTimeOffset.Parse("2026-12-27T10:00:00Z");
        var period = new ActivityPeriod("c", "5 h", start, start.AddHours(5), false, false, 16.5, "", Estimated: 4.64, Account: 61);
        InteractionRow Row(string text, int hour, PromptQuotaCell quota) => new(text, start.AddHours(hour), "", text,
            "", "modelo", "Alto", 1, null, null, quota, new(71, ActivityReading.Complete, ""), false, null, default);
        var last = Row("Última tarea", 3, new(null, ActivityReading.Shared, "", AccountDelta: 50,
            Estimate: new(4.64, false, 0, 0, null)));
        var earlier = Row("Tarea parcial", 2, new(12.5, ActivityReading.Partial, ""));
        var first = Row("Primera tarea", 1, new(4, ActivityReading.Complete, ""));
        var series = ChatQuotaSeries.Create(period, [first, last, earlier]);
        view.ShowSummary(period, new PromptPreview(last), true, series);
        Program.Layout(view, 900, 950);
        Check(view, "Todo el chat", "4 %", "12,5 %", "4,64 %");
        if (Arcs(view).Length != 3) throw new Exception("Los prompts medidos requieren sectores independientes.");
        Hover(view.LastPromptButton, true);
        Check(view, last.Label, "—", "—", "4,64 %");
        Hover(view.LastPromptButton, false);
        var prompt = Arcs(view).Single(b => AutomationProperties.GetName(b).Contains(earlier.Label));
        Program.ClickAndLayout(view, prompt);
        Check(view, earlier.Label, "—", "12,5 %", "—");
        if (view.ChatTotalAmount.Text != "12,5 %") throw new Exception("El anillo mezcló cuotas de 5 h y semanal.");
        view.SetChart(series, null);
        view.InteractionsGrid.ItemsSource = new[] { earlier, first };
        Program.Layout(view, 800, 800);
        var row = (DataGridRow)view.InteractionsGrid.ItemContainerGenerator.ContainerFromIndex(1);
        Hover(row, true);
        Check(view, earlier.Label, "—", "12,5 %", "—");
        Hover(row, false);
        Program.Layout(view, 420, 890);
        Program.ClickAndLayout(view, prompt);
        Check(view, "Todo el chat", "4 %", "12,5 %", "4,64 %");
        Hover(row, true);
        Check(view, first.Label, "4 %", "—", "—");
        Hover(row, false);
        Check(view, "Todo el chat", "4 %", "12,5 %", "4,64 %");
        Program.ClickAndLayout(view, prompt);
        view.ShowSummary(period, null, true, series);
        Check(view, earlier.Label, "—", "12,5 %", "—");
        if (Arcs(view).Length != 3 || !Arcs(view).Contains(prompt))
            throw new Exception("Filtrar la lista no debe cambiar el período ni volver a construir el anillo.");
        view.ShowSummary(null, null, false);
        view.ShowSummary(period, new PromptPreview(last), true, series);
        Check(view, "Todo el chat", "4 %", "12,5 %", "4,64 %");
        ThemeManager.Apply(true);
        host = new StackPanel();
        Draw("p");
        Program.ClickAndLayout(host, Arcs(host)[1]);
        Check(host, "Monitor", "4 %", "12,5 %", "4,64 %");
        using (var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Medición")
            { Width = 900, Height = 700, WindowStyle = unchecked((int)0x80000000) }))
        {
            source.RootVisual = host;
            Program.Layout(host, 900, 700);
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            Arcs(host)[1].RaiseEvent(escape);
            if (!escape.Handled) throw new Exception("Esc debe quitar el desglose fijado.");
            Check(host, "Todo el proyecto", "4 %", "38 %", "7,64 %");
            source.RootVisual = null;
        }
        ThemeManager.Apply(false);
        host = new StackPanel();
        Draw("p");
        var guide = Program.ReadDetail(Named<Button>(host, "Tipos de medición"));
        if (!guide.Contains("Completa") || !guide.Contains("Parcial") || !guide.Contains("Estimada") ||
            guide.Contains("Sin asignar") || guide.Contains("Benchmarks"))
            throw new Exception("La ayuda debe explicar las categorías en pantalla.");
        Console.WriteLine("OK · Medición y selección de sectores en los tres niveles de Chats");
    }
}

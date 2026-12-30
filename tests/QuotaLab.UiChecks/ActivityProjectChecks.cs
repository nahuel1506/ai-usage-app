using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Activity;

internal static class ActivityProjectChecks
{
    internal static void Run()
    {
        var week = JsonSerializer.Deserialize<JsonElement>("""
            {"windowId":"weekly","hasOfficialWeek":true,"usedPct":42,"active":true,
             "weeklyProjects":[
               {"project":"Demo","projectReference":"p","dropWeek":9,"estimatedWeekPp":1.5,"chats":[
                {"session":"one","title":"Contratos","dropWeek":7,"estimatedWeekPp":1.5,"items":[
                 {"tokens":1700,"tokenSamples":1,"steps":2,"apiCost":{"usd":2.5},"at":"2026-12-08T12:00:00Z","preview":"Antes","model":"Modelo uno","statusWeek":"observed","dropWeek":6},
                 {"at":"2026-12-08T14:00:00Z","preview":"Último cambio","model":"Modelo uno","statusWeek":"partial","dropWeek":1},
                 {"at":"2026-12-08T13:00:00Z","preview":"Intermedio","model":"Modelo uno","statusWeek":"shared"}]},
                {"session":"two","title":"Pagos","dropWeek":2,"items":[
                 {"tokens":500,"apiCost":{"usd":1.1},"at":"2026-12-08T15:00:00Z","preview":"Revisar","model":"Modelo dos","statusWeek":"observed","dropWeek":2}]},
                {"session":"three","title":"Panel","dropWeek":0,"items":[{"statusWeek":"observed","dropWeek":0}]},
                {"session":"four","title":"Diseño","dropWeek":null,"items":[{"statusWeek":"shared"}]}]},
               {"project":"Demo","projectReference":"q","dropWeek":11,"chats":[
                {"session":"other","title":"Ajeno","dropWeek":11,"items":[{"model":"Ajeno","dropWeek":11,"statusWeek":"observed"}]}]}],
             "blocks5h":[{"windowId":"b","usedPct":17,"projects":[{"projectReference":"p","project":"Demo","drop5h":5,
               "chats":[{"session":"two","title":"Pagos","drop5h":5,"items":[
                {"preview":"Este bloque","status5h":"observed","drop5h":5,"statusWeek":"observed","dropWeek":1,"model":"Modelo corto"}]}]}]}]}
            """);
        var host = new StackPanel();
        var state = new HierarchySelectionState();
        string? opened = null;
        void Draw(JsonElement data, bool weekly = true, int width = 810)
        {
            HierarchyRenderer.Render(host, new(), [data], state, ProviderKind.Codex, false, true,
                weekly, "p", id => opened = id, new WindowBenchmarkLookup([], null), _ => { });
            host.Measure(new Size(width, 1500));
            host.Arrange(new Rect(0, 0, width, 1500));
            host.UpdateLayout();
        }
        bool Has(string label, DependencyObject? where = null) => Children<TextBlock>(where ?? host).Any(t => t.Text == label);
        Button[] Rows(string name) => Children<Button>(host).Where(b =>
            AutomationProperties.GetName(b).StartsWith(name, StringComparison.Ordinal)).ToArray();
        void Click(string name) => Program.ClickAndLayout(host, Rows(name).Single());

        foreach (var width in new[] { 440, 720, 1380 })
        {
            Draw(week, width: width);
            var first = Rows("Abrir chat ").First();
            var contract = Rows("Abrir chat Contratos").Single();
            var hint = AutomationProperties.GetHelpText(contract);
            var quotaTotal = Rows("Ver mediciones del proyecto").Single();
            if (!Has("Contratos", first) || !Has("Pagos", Rows("Ver chat reciente").Single()) || Rows("Ver mediciones de la cuenta").Length != 0 ||
                !Has("≈ 10,5 %", quotaTotal) || Has("9 %", quotaTotal) || Has("1,5 %", quotaTotal) ||
                !Has("58 % disponible") || quotaTotal.ToolTip != null ||
                !AutomationProperties.GetHelpText(quotaTotal).Contains("31,5 %") || !AutomationProperties.GetHelpText(quotaTotal).Contains("58 %") ||
                !Has("6 prompts  ·  4 chats") || !Has("US$3,60 · parcial") || !Has("Modelos y esfuerzo") || Has("Ajeno") ||
                !hint.Contains("Último cambio") || !hint.Contains("1 de 3") || !hint.Contains("2,50*") ||
                !Has("≈ 8,5 %", contract) || Has("≈ 1,5 %", contract) || Has("Antes", first) ||
                !Has("0 %", Rows("Abrir chat Panel").Single()) || !Has("Compartida", Rows("Abrir chat Diseño").Single()))
                throw new Exception($"El reparto por chat mezcló proyectos, lecturas o el último prompt a {width} px.");
        }
        if (!Has("US$3,60 · parcial")) throw new Exception("Falta el subtotal de API del proyecto.");
        Click("Ordenar por costo API");
        if (!Has("Contratos", Rows("Abrir chat ").First())) throw new Exception("No se ordenaron los chats por costo.");
        Click("Ordenar por mayor uso");
        if (!Has("Contratos", Rows("Abrir chat ").First())) throw new Exception("No se ordenaron los chats por cuota.");
        Click("Ordenar por actividad más reciente");
        if (!Has("Pagos", Rows("Abrir chat ").First())) throw new Exception("No se ordenaron los chats por su última actividad.");
        Click("Abrir chat Contratos");
        if (opened != "one") throw new Exception("La fila no abrió el chat correspondiente.");
        var explanation = Program.ReadDetail(Rows("Ver mediciones del proyecto").Single());
        if (!explanation.Contains("8 %") || !explanation.Contains("1 %") || !explanation.Contains("≈ 1,5 %") ||
            explanation.Contains("≈ 10,5 %") || explanation.Contains("58 %"))
            throw new Exception("La aclaración del proyecto debe separar sus mediciones sin duplicar la cabecera.");
        // ReadDetail detaches the tree from its HwndSource. Use a fresh host for the next render.
        host = new StackPanel();
        Draw(week, false);
        var shortTotal = Rows("Ver mediciones del proyecto").Single();
        if (!Has("5 %", shortTotal) || !AutomationProperties.GetHelpText(shortTotal).Contains("12 %") || Has("12 %", Rows("Abrir chat Pagos").Single()) ||
            !Has("Modelo corto") || !Has("Modelos y esfuerzo") || Has("Modelo uno") || Has("Último cambio"))
            throw new Exception("El reparto de 5 h contiene datos de la semana o de otro proyecto.");

        Draw(JsonSerializer.Deserialize<JsonElement>("""{"windowId":"empty","hasOfficialWeek":true,"usedPct":25,"weeklyProjects":[]}"""));
        if (!Has("Sin actividad en esta ventana") || Has("Modelos y esfuerzo") || Rows("Abrir chat ").Length > 0)
            throw new Exception("Un período sin actividad dejó el consumo del proyecto anterior.");
        Draw(JsonSerializer.Deserialize<JsonElement>("""
            {"windowId":"unmeasured","hasOfficialWeek":true,"usedPct":25,"weeklyProjects":[
            {"projectReference":"p","chats":[{"session":"f","title":"Sin medición","items":[{"statusWeek":"shared"}]}]}]}
            """));
        if (Has("0 %") || !Has("Sin medición") || !Has("Compartida") || Has("US$0,00"))
            throw new Exception("Se presentó como cero un chat sin medición o se inventó el resto de la cuenta.");
        var many = JsonSerializer.SerializeToElement(new
        {
            windowId = "paged", hasOfficialWeek = true, usedPct = 36,
            weeklyProjects = new[] { new
            {
                projectReference = "p", dropWeek = 21, chats = Enumerable.Range(1, 6).Select(n => new
                {
                    session = $"chat-{n}", title = $"Hilo {n}", dropWeek = n,
                    items = new[] { new { preview = $"Mensaje {n}", statusWeek = "observed", dropWeek = n } }
                })
            }}
        });
        state.Directory.Order = DirectoryOrder.Quota;
        Draw(many);
        if (Rows("Abrir chat ").Length != 5 || Has("Hilo 1") || !Has("6 prompts  ·  6 chats"))
            throw new Exception("La primera página no muestra los cinco chats de mayor consumo.");
        Click("Siguiente página de chats");
        if (Rows("Abrir chat ").Length != 1 || !Has("Hilo 1") || !Has("6 prompts  ·  6 chats"))
            throw new Exception("Paginar cambió el total de chats del proyecto.");
        Click("Abrir chat Hilo 1");
        if (opened != "chat-1") throw new Exception("La segunda página abrió otro chat.");
        state.Directory.Entries.Reset();
        Draw(many);
        if (Rows("Abrir chat ").Length != 5 || Has("Hilo 1"))
            throw new Exception("Volver a la primera página debe actualizar los chats sin cambiar de informe.");

        Draw(JsonSerializer.Deserialize<JsonElement>("""
            {"windowId":"bad","hasOfficialWeek":true,"usedPct":15,"weeklyProjects":[
            {"projectReference":"p","dropWeek":18,"chats":[{"session":"one","title":"Hilo","dropWeek":18,"items":[{"dropWeek":18,"statusWeek":"observed"}]}]}]}
            """));
        if (Has("Resto de la cuenta") || !Has("La medición del proyecto supera la de la cuenta."))
            throw new Exception("Un total de proyecto incompatible creó un saldo negativo.");
        Console.WriteLine("OK · Reparto por chat, último prompt y cuotas de proyecto");
    }

    private static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var item in Children<T>(child)) yield return item;
        }
    }
}

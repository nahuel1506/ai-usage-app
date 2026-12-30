using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Views.Activity;

internal static class ActivityRecentChecks
{
    internal static void Run()
    {
        var week = JsonSerializer.Deserialize<JsonElement>("""
            {"windowId":"sem","startsAt":"2026-12-20T00:00Z","endsAt":"2026-12-27T00:00Z",
             "through":"2026-12-26T19:01Z","blocks5h":[{"through":"2026-12-26T19:01Z"}],
             "hasOfficialWeek":true,"pool":"codex","usedPct":64,"weeklyProjects":[
               {"project":"Alquiler","projectReference":"r","dropWeek":26,"estimatedWeekPp":1.4,"chats":[
                 {"session":"c1","title":"Cobros","dropWeek":20,"items":[
                   {"at":"2026-12-24T15:00Z","reference":"x","preview":"Exportar","dropWeek":20,"statusWeek":"observed"}]},
                 {"session":"c2","title":"Importar contratos","dropWeek":6,"estimatedWeekPp":1.4,"items":[
                   {"at":"2026-12-23T13:00Z","reference":"y","preview":"Listado","dropWeek":6,"statusWeek":"observed"},
                   {"at":"2026-12-26T19:00Z","reference":"z","preview":"Evitá duplicados","model":"gpt-6.2-sol",
                     "effort":"medium","durationMs":120000,"tokens":40,"apiCost":{"usd":0.68},"steps":1,
                     "dropWeek":91,"statusWeek":"shared","estimatedWeekPp":1.4,"drop5h":4,"status5h":"observed"}]}]},
               {"project":"Otros","projectReference":"s","dropWeek":30,"chats":[
                 {"session":"c3","title":"Otros cambios","dropWeek":30,"items":[
                  {"at":"2026-12-25T13:12Z","reference":"v","preview":"Corregí los índices","dropWeek":30,"statusWeek":"observed"}]}]}]}
            """);
        var host = new StackPanel();
        var state = new HierarchySelectionState();
        string? chat = null;
        ActivityPromptSelection? prompt = null;
        var timeline = false;
        void Draw(string? project = null, Action<string>? openChat = null)
        {
            HierarchyRenderer.Render(host, new(), [week], state, ProviderKind.Codex, false, true, true, project,
                openChat ?? (s => chat = s), new WindowBenchmarkLookup([], null), _ => { },
                modelHistory: JsonSerializer.SerializeToElement(new { account = Array.Empty<object>() }),
                accountUsage: JsonSerializer.SerializeToElement(new { dailyBuckets = Array.Empty<object>() }),
                onOpenPrompt: p => prompt = p, onOpenTimeline: () => timeline = true);
            Program.Layout(host, 1054, 1200);
        }
        Button Named(string name) => Program.Descendants<Button>(host).Single(b => AutomationProperties.GetName(b) == name);
        void Click(string name) => Program.ClickAndLayout(host, Named(name));
        bool Has(string text) => Program.Descendants<TextBlock>(host).Any(t => t.Text == text);
        string First() => Program.Descendants<Button>(host).Select(AutomationProperties.GetName).First(n => n.StartsWith("Abrir proyecto "));
        Draw();
        var ring = Program.Descendants<ActivityRing>(host).Single();
        var projectLink = Named("Abrir proyecto Alquiler");
        Draw();
        if (ring != Program.Descendants<ActivityRing>(host).Single() || Named("Abrir proyecto Alquiler") != projectLink)
            throw new Exception("Un informe sin cambios debe conservar la vista y los enlaces del directorio.");
        if (Named("Modelos y esfuerzo").ToolTip != null || Named("Ir al chat Importar contratos").ToolTip != null ||
            Named("Ir al chat Importar contratos").HorizontalAlignment != HorizontalAlignment.Left)
            throw new Exception("Los enlaces de lectura deben respetar la extensión del texto y evitar avisos que repiten el título.");
        if (!Has("Cuota semanal") || !Has("Toda la cuenta") || !Has("64 %") || !Has("Reparto por proyecto") ||
            !Has("Importar contratos") || !Has("≈ 7,4 %") || !Has("Evitá duplicados") ||
            !Has("≈ 1,4 %") || Has("91 %") || !Has("Incluido en el total") ||
            First() != "Abrir proyecto Otros" || Program.Descendants<SparkBars>(host).Count() != 2)
            throw new Exception("La vista rápida debe separar cuenta, proyecto, chat y último prompt compartido.");
        Click("Ver chat reciente");
        Click("Ver prompt destacado");
        if (chat != "c2" || prompt?.Current.Key != "z" || prompt.Current.Session != chat ||
            prompt.Current.ToRow(weekly: true).Quota.Attributed != 1.4 || prompt.Current.ToRow(weekly: false).Quota.Attributed != 4)
            throw new Exception("El acceso directo al prompt perdió su origen o confundió el porcentaje de 5 h y la semana.");
        Click("Prompt anterior");
        if (!Has("Otros cambios") || !Has("Corregí los índices") || !Has("Total del chat") || Has("Incluido en el total"))
            throw new Exception("El salto recorre prompts incluso si cambia de chat. Un solo prompt no repite el total.");
        Click("Ordenar por mayor uso");
        if (!Has("Corregí los índices") || First() != "Abrir proyecto Alquiler" ||
            ring != Program.Descendants<ActivityRing>(host).Single() || Named("Abrir proyecto Alquiler") != projectLink)
            throw new Exception("Ordenar no debe reconstruir el gráfico ni cambiar el prompt en pantalla.");
        Click("Ordenar por último prompt");
        Click("Ver último prompt de Alquiler");
        if (prompt?.Current.Key != "z") throw new Exception("El enlace de una fila debe abrir el prompt más reciente del proyecto.");
        var latest = prompt.Current;
        prompt = null;
        week = JsonSerializer.Deserialize<JsonElement>(week.GetRawText().Replace("19:01Z", "19:02Z"));
        Draw();
        if (!Has("Corregí los índices") || ring != Program.Descendants<ActivityRing>(host).Single())
            throw new Exception("Una actualización movió el cursor del historial o reconstruyó la vista.");
        Click("Volver al último prompt del período");
        Click("Ver prompt destacado");
        if (!ReferenceEquals(latest, prompt?.Current))
            throw new Exception("Reordenar o refrescar el mismo informe no debe volver a leer cada prompt.");
        Click("Ir al chat Importar contratos");
        Click("Actividad por chat");
        if (chat != "c2" || !timeline || !Has("Evitá duplicados") || Named("Prompt siguiente").IsEnabled)
            throw new Exception("Se perdió el acceso al chat, a su actividad o a la última consulta.");
        state.ChangeWindow(false);
        Draw("r");
        Click("Prompt anterior");
        Click("Ver prompt destacado");
        if (!Has("Reparto por chat") || !Has("≈ 27,4 %") || prompt?.Current.Key != "x" || prompt.Current.Session != "c1")
            throw new Exception("La navegación reciente debe respetar el proyecto activo.");
        week = JsonSerializer.Deserialize<JsonElement>(week.GetRawText().Replace("Exportar", "Exportar todo"));
        Draw("r");
        Click("Ver prompt destacado");
        if (prompt?.Current.Preview != "Exportar todo" || !Has("Exportar todo"))
            throw new Exception("El nuevo informe debe reemplazar los prompts aunque la cuenta, el período y el proyecto conserven su ID.");
        state.Directory.BrowsedPrompt = null;
        Draw("r");
        if (!Has("Evitá duplicados")) throw new Exception("Restaurar la selección con el mismo informe dejó un prompt anterior.");
        string? destination = null;
        Draw("r", id => destination = id);
        Click("Abrir chat Cobros");
        if (destination != "c1") throw new Exception("El directorio debe respetar los cambios de navegación con un mismo informe.");
        var mounted = host.Children[0];
        week = JsonSerializer.Deserialize<JsonElement>(week.GetRawText().Replace("26T19:02Z", "27T00:00Z"));
        Draw("r");
        if (ReferenceEquals(mounted, host.Children[0]))
            throw new Exception("Cruzar el corte diario debe renovar las barras aunque no se registren prompts nuevos.");
        Console.WriteLine("OK · Vista rápida, reparto, acceso a prompts y navegación reciente");
    }
}

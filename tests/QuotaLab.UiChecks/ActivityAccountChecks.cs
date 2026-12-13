using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Activity;

// A whole account period can have very different coverage from the rolling 30-day analysis.
internal static class ActivityAccountChecks
{
    internal static void Run()
    {
        var week = JsonSerializer.Deserialize<JsonElement>("""
            {"windowId":"w","active":true,"usedPct":52,"hasOfficialWeek":true,
             "weeklyProjects":[{"project":"Rentora","projectReference":"p","dropWeek":6,"estimatedWeekPp":1.25,"chats":[
               {"session":"one","title":"Uno","dropWeek":6,"estimatedWeekPp":1.25,"items":[
                 {"model":"Gemini 4 Neon","effort":"high","statusWeek":"observed","dropWeek":0,"durationMs":60000,"tokens":1250,"apiCost":{"usd":1.5,"pricedRequests":2,"totalRequests":3}},
                 {"model":"Gemini 4 Neon","effort":"high","statusWeek":"observed","dropWeek":2,"durationMs":120000},
                 {"model":"Gemini 4 Neon","effort":"high","statusWeek":"partial","dropWeek":4},
                 {"model":"Gemini 4 Neon","effort":"high","statusWeek":"shared","dropWeek":null,"estimatedWeekPp":1.25}]},
               {"session":"two","title":"Dos","items":[
                 {"model":"Gemini 4 Neon","effort":"low","statusWeek":"shared","durationMs":0}]}]}],
             "blocks5h":[{"windowId":"b","usedPct":41,"projects":[{"project":"Otro","drop5h":7,"chats":[
               {"session":"short","title":"Ventana","items":[
                 {"model":"gpt-6.2-sol","effort":"medium","drop5h":7,"status5h":"observed","dropWeek":1,"durationMs":10088000},
                 {"model":"gpt-6.2-astra","effort":"high"},{"model":"Claude Sonnet","effort":"high"},
                 {"model":"Orchestrator Gemini","effort":"high"},{"model":"Modelo local","effort":"low"}]}]}]}]}
            """);
        var host = new StackPanel();
        var state = new HierarchySelectionState();
        void Draw(JsonElement source, bool weekly, int width = 940)
        {
            HierarchyRenderer.Render(host, new(), [source], state, ProviderKind.Codex, false, true, () => Draw(source, weekly, width), weekly,
                null, _ => {}, new WindowBenchmarkLookup([], null), onOpenProject: _ => {});
            host.Measure(new Size(width, 1400));
            host.Arrange(new Rect(0, 0, width, 1400));
            host.UpdateLayout();
        }
        bool Has(string value) => Descendants<TextBlock>(host).Any(t => t.Text == value ||
            string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)) == value);
        Button Row(string prefix) => Descendants<Button>(host).Single(b =>
            AutomationProperties.GetName(b).StartsWith(prefix, StringComparison.Ordinal));
        static bool Cell(Button row, string value) => Descendants<TextBlock>(row).Any(t => t.Text == value);
        static void CheckMark(Button row, string? resource)
        {
            var marks = Descendants<Image>(row).ToArray();
            if (resource is null ? marks.Length != 0 :
                marks.Length != 1 || marks[0].Source is null || marks[0].Source != row.TryFindResource(resource))
                throw new Exception($"Marca de modelo incorrecta en {AutomationProperties.GetName(row)}.");
        }

        foreach (var width in new[] { 460, 745, 1340 })
        {
            Draw(week, true, width);
            var budget = Row("Ver mediciones de la cuenta");
            if (!Cell(budget, "Cuota usada") || !Cell(budget, "52 %") ||
                Descendants<System.Windows.Shapes.Path>(budget).Count(p => p.Data is StreamGeometry) != 4 ||
                !Cell(budget, "6 %") || !Cell(budget, "Disponible") || !Cell(budget, "48 %") ||
                !Cell(budget, "44,75 %") || !Cell(budget, "1,25 %") || !Cell(budget, "Sin atribuir") ||
                !Has("1 proyecto") || !Has("US$1,50 · parcial") || !Has("Modelos y esfuerzo") ||
                !AutomationProperties.GetHelpText(Row("Abrir proyecto Rentora")).Contains("2 chats"))
                throw new Exception("Bitácora debe mostrar el reparto y el alcance completo de la semana seleccionada.");
            var high = Row("Gemini 4 Neon · Alto");
            var low = Row("Gemini 4 Neon · Bajo");
            if (!Cell(high, "≈ 1,25 %") || !Cell(Row("Abrir proyecto Rentora"), "≈ 1,25 %"))
                throw new Exception("Falta el desglose estimado en modelos o proyectos.");
            CheckMark(high, "GeminiModelMark");
            CheckMark(low, "GeminiModelMark");
            if (!Cell(high, "6 %") || !Cell(high, "$1,50*") ||
                !AutomationProperties.GetName(high).Contains("2 de 4 con medición completa") ||
                !AutomationProperties.GetName(high).Contains("Mediana por prompt · 1 %") ||
                !AutomationProperties.GetName(high).Contains("1 min 30 s") ||
                !AutomationProperties.GetName(low).Contains("0 de 1") || !Cell(low, "—") ||
                !AutomationProperties.GetName(low).Contains("0 s"))
                throw new Exception("Se mezclaron esfuerzos, lecturas incompletas o duraciones ausentes en la Bitácora.");
        }
        Draw(week, false);
        var shortRow = Row("gpt-6.2-sol · Medio");
        if (!AutomationProperties.GetName(shortRow).Contains("2 h 48 min 8 s"))
            throw new Exception("La duración media debe conservar las unidades al pasar de una hora.");
        CheckMark(shortRow, "OpenAiModelMark");
        CheckMark(Row("gpt-6.2-astra · Alto"), "OpenAiModelMark");
        CheckMark(Row("Claude Sonnet · Alto"), "ClaudeModelMark");
        CheckMark(Row("Orchestrator Gemini · Alto"), null);
        CheckMark(Row("Modelo local · Bajo"), null);
        if (!Cell(shortRow, "7 %") || !AutomationProperties.GetName(shortRow).Contains("1 de 1") || !Has("59 %") || Has("Rentora") || Has("Gemini 4 Neon"))
            throw new Exception("El cambio a 5 h dejó proyectos o métricas de otra ventana.");
        Draw(JsonSerializer.Deserialize<JsonElement>("""{"hasOfficialWeek":false,"usedPct":0,"directProjects":[]}"""), true);
        if (Has("0 %") || Has("100 % disponible") || Has("Modelos y esfuerzo") || !Has("Sin lectura de la cuenta"))
            throw new Exception("Un período sin lectura oficial aparenta tener consumo medido.");

        var many = JsonSerializer.SerializeToElement(new
        {
            windowId = "many", hasOfficialWeek = true, usedPct = 30,
            weeklyProjects = Enumerable.Range(1, 7).Select(n => new
            {
                project = $"Carpeta {n}", projectReference = $"r{n}", dropWeek = n,
                chats = new[] { new { session = $"s{n}", items = new[] { new { statusWeek = "observed", dropWeek = n } } } }
            })
        });
        Draw(many, true);
        if (!Has("7 proyectos") || !Has("Carpeta 7") || Has("Carpeta 1") ||
            !Row("Ver mediciones de la cuenta").Focusable || !Cell(Row("Ver mediciones de la cuenta"), "28 %"))
            throw new Exception("El anillo debe incluir todas las páginas y poder abrirse con teclado.");
        Row("Siguiente página de proyectos").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Has("Carpeta 7") || !Has("Carpeta 1") || !Cell(Row("Ver mediciones de la cuenta"), "28 %") ||
            !Cell(Row("Ver mediciones de la cuenta"), "2 %") || !Cell(Row("Ver mediciones de la cuenta"), "70 %"))
            throw new Exception("Al paginar cambió el total de la cuenta.");

        foreach (var used in new[] { 0, 100 })
        {
            Draw(JsonSerializer.SerializeToElement(new { hasOfficialWeek = true, usedPct = used }), true);
            var ring = Row("Ver mediciones de la cuenta");
            if (!Cell(ring, $"{used} %") || !Descendants<System.Windows.Shapes.Path>(ring).Any(p => p.Data is EllipseGeometry))
                throw new Exception("El anillo debe cerrar el círculo en ambos extremos de la cuota.");
        }
        CheckModelHistory();
        Console.WriteLine("OK · Bitácora de la cuenta, mediciones aisladas, duraciones y cambios de escala");
    }

    private static void CheckModelHistory()
    {
        var report = JsonSerializer.Deserialize<JsonElement>("""
            {"account":[{"pool":"gemini","model":"Gemini","effort":"high","prompts":6,
             "fiveHours":{"median":3,"measured":2},"weekly":{"median":7,"measured":3}},
             {"pool":"claude_gpt","model":"Gemini","effort":"high","prompts":12,
             "fiveHours":{"median":80,"measured":8},"weekly":{"median":98,"measured":9}}],
             "projects":{"p":[{"pool":"gemini","model":"Gemini","effort":"high","prompts":4,
             "fiveHours":{"median":0,"measured":1},"weekly":{"median":null,"measured":0}}]}}
            """);
        var model = new AccountModelUsage("Gemini", "high", 1, null, 0, new(4, 1, 0));
        if (ModelQuotaHistory.ForScope(report, "gemini", null, false, model) != new ModelQuotaHistory(3, 2, 6) ||
            ModelQuotaHistory.ForScope(report, "gemini", null, true, model) != new ModelQuotaHistory(7, 3, 6) ||
            ModelQuotaHistory.ForScope(report, "gemini", "p", false, model) != new ModelQuotaHistory(0, 1, 4) ||
            ModelQuotaHistory.ForScope(report, "gemini", "p", true, model) != new ModelQuotaHistory(null, 0, 4) ||
            ModelQuotaHistory.ForScope(report, "claude_gpt", "p", false, model) is not null ||
            ModelQuotaHistory.ForScope(report, "gemini", "q", false, model) is not null ||
            ModelQuotaHistory.ForScope(report, null, null, true, model) is not null)
            throw new Exception("La referencia de la cuenta o proyecto cambió de ámbito, escala o confundió cero y sin lectura.");

        var chat = JsonSerializer.Deserialize<JsonElement>("""
            {"through":"2026-12-09T00:00:00Z","turns":[
              {"kind":"question","sentAt":"2026-11-09T00:00:00Z","configuredModels":["Gemini","Alias"],"reasoningEfforts":["high"],"quotaPools":["gemini"],
               "quota":[{"pool":"gemini","minutes":300,"status":"observed","deltaPp":30}]},
              {"kind":"question","sentAt":"2026-11-10T00:00:00Z","configuredModels":["Gemini","Alias"],"reasoningEfforts":["high"],"quotaPools":["gemini"],
               "quota":[{"pool":"gemini","minutes":300,"status":"observed","deltaPp":0},
                        {"pool":"gemini","minutes":10080,"status":"observed","deltaPp":8}]},
              {"kind":"question","sentAt":"2026-12-09T00:00:00Z","configuredModels":["Gemini","Alias"],"reasoningEfforts":["high"],"quotaPools":["gemini"],
               "quota":[{"pool":"gemini","minutes":300,"status":"partial","deltaPp":5},
                        {"pool":"gemini","minutes":10080,"status":"observed","deltaPp":30,"otherTurns":1}]},
              {"kind":"question","sentAt":"2026-12-09T00:00:01Z","configuredModels":["Gemini","Alias"],"reasoningEfforts":["high"],"quotaPools":["gemini"]},
              {"kind":"question","sentAt":"2026-11-10T00:00:00Z","configuredModels":["Gemini","Alias"],"reasoningEfforts":["high"],"quotaPools":["claude_gpt"],
               "quota":[{"pool":"claude_gpt","minutes":300,"status":"observed","deltaPp":80}]}
            ]}
            """);
        var through = chat.Date("through");
        var turns = chat.Rows("turns");
        var key = ("Gemini, Alias", "Alto");
        if (ModelQuotaHistory.ForChat(turns, "gemini", false, through).GetValueOrDefault(key) != new ModelQuotaHistory(0, 1, 2) ||
            ModelQuotaHistory.ForChat(turns, "gemini", true, through).GetValueOrDefault(key) != new ModelQuotaHistory(8, 1, 2) ||
            ModelQuotaHistory.ForChat(turns, null, false, through).Count != 0 ||
            ModelQuotaHistory.ForChat(turns, "gemini", false, null).Count != 0)
            throw new Exception("La referencia del chat perdió las etiquetas visibles, el grupo exacto o el corte de 30 días.");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var next in Descendants<T>(child)) yield return next;
        }
    }
}

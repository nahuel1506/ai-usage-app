using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;

internal static class ActivitySummaryChecks
{
    internal static void Run()
    {
        var project = JsonSerializer.Deserialize<JsonElement>("""
            {"project":"Contenido","chats":[{"session":"a","items":[
              {"model":"gpt-demo","effort":"high","statusWeek":"observed","dropWeek":6,"durationMs":5000,
               "tokens":1200,"apiCost":{"usd":10,"breakdown":{"inputUsd":2,"cacheReadUsd":3,"outputUsd":5}},
               "skills":[{"name":"leer","origin":"manual","at":"2026-12-20T12:00:00Z"},
                         {"name":"LEER","origin":"agent","at":"2026-12-20T12:00:01Z"}]},
              {"model":"gpt-demo","effort":"high","statusWeek":"shared","dropWeek":25,"estimatedWeekPp":1.25,
               "tokens":300,"apiCost":{"usd":2,"breakdown":{"inputUsd":0.5,"cacheWriteUsd":1.5}},
               "skills":[{"name":"leer","origin":"agent","at":"2026-12-20T12:00:00Z"},
                         {"name":"otra","origin":"unknown","at":"2026-12-20T12:00:01Z"}]},
              {"model":"gpt-demo","effort":"low","statusWeek":"observed","dropWeek":2},
              {"model":"Gemini","statusWeek":"partial","dropWeek":1},
              {"model":"Modelo local","statusWeek":"shared","dropWeek":65}
            ]}]}
            """);
        foreach (var isProject in new[] { false, true })
        {
            var source = isProject ? project.Rows("chats").Single() : project;
            var entry = ActivityDirectoryEntry.From(source, isProject, true);
            var skills = SkillHistory.Directory([entry], isProject ? "Contenido" : null, new("wk", "Esta semana", 10080));
            var state = new ActivityDirectoryState();
            var historyReads = 0;
            ModelQuotaHistory? History(AccountModelUsage model)
            {
                historyReads++;
                return model.Model == "gpt-demo" && model.Effort == "high" ? new(3.75, 4, 8) : null;
            }
            FrameworkElement Draw(ActivityDirectoryEntry current) =>
                HierarchyRenderer.DirectorySummaries([current], true, state, History, skills, state.SetSkill);
            var root = Draw(entry);
            foreach (var width in new[] { 1080, 420, 1080 })
            {
                CheckLayout(root, width, horizontal: width > 1000);
                Expect(root, "5 prompts · cuota semanal", "gpt-demo", "Alto", "≈ 7,25 %", "Manual", "Agente",
                    "En 2 de 5 prompts", "US$12,00 · parcial", "1,5 k tokens", "Entrada sin caché", "US$2,50",
                    "Lectura de caché", "US$3,00", "Escritura de caché", "US$1,50", "Salida", "US$5,00");
            }
            if (historyReads != 0 || Texts(root).Contains("Modelo local"))
                throw new Exception("El resumen debe limitarse a los modelos principales y consultar el historial a pedido.");
            var model = Link(root, "gpt-demo · Alto");
            if (!Program.Descendants<System.Windows.Shapes.Path>(model).Any(p =>
                    p.Data == model.FindResource("IconEffortGeo") && p.Stroke == model.FindResource("AccentPurple")))
                throw new Exception("La fila de modelo debe conservar el icono de esfuerzo junto a su etiqueta.");
            var mark = Program.Descendants<Image>(model).Single();
            if (mark.Source != model.FindResource("OpenAiModelMark"))
                throw new Exception("Se perdió la marca del modelo.");
            if (!isProject) CheckMarkColor(mark);
            var detail = Program.ReadDialog(model);
            if (!detail.Contains("Últimos 30 días · Semanal") || !detail.Contains("3,75 %") || historyReads != 1)
                throw new Exception("El detalle debe mantener el historial del modelo y esfuerzo seleccionados.");
            var expandedModels = Program.ReadDialog(Link(root, "Modelos y esfuerzo"));
            if (!expandedModels.Contains("Modelo local") || !expandedModels.Contains("5 s") ||
                !Program.ReadDialog(Link(root, "Skills usadas")).Contains(isProject ? "Chats" : "Proyectos") ||
                !Program.ReadDialog(Link(root, "Tokens y API")).Contains("1.500"))
                throw new Exception("No se puede abrir el desglose completo de modelos, skills o tokens.");
            var skill = Link(root, "Ver ficha de leer");
            if (Texts(skill).Count(t => t == "1") != 2 || !AutomationProperties.GetHelpText(Link(root, "Ver ficha de otra")).Contains("Sin definir 1"))
                throw new Exception("Los orígenes manual, agente y sin definir se deben distinguir sin duplicar prompts.");
            CheckSkillCard(root, skill, state, "leer", 2);
            if (state.SelectedSkill != "leer") throw new Exception("La fila no activó el filtro de la skill.");
            var filtered = Draw(entry.ForSkill(state.SelectedSkill) ?? throw new Exception("Falta la selección de prompts de leer."));
            CheckLayout(filtered, 980, horizontal: true);
            Expect(filtered, "2 prompts · cuota semanal", "En 2 de 5 prompts", "US$12,00");
            if (Texts(filtered).Contains("Gemini")) throw new Exception("Los modelos del directorio ignoraron el filtro.");
            Link(filtered, "Ver ficha de leer");
        }
        CheckChat();
        var calendar = HierarchyRenderer.CalendarSummaries(
            [new("a", "Contenido", project.Rows("chats").Single().Rows("items").Take(2).ToArray(), [])],
            false, new(), SkillHistory.Calendar([], null, [], []), _ => { });
        CheckLayout(calendar, 1050, horizontal: true);
        Expect(calendar, "1 prompt · últimos 30 días", "US$12,00", "1,5 k tokens");
        var calendarModel = Link(calendar, "gpt-demo · Alto");
        Expect(calendarModel, "1 prompt");
        if (!Program.ReadDialog(calendarModel).Contains("US$12,00"))
            throw new Exception("El modelo debe sumar las llamadas de ambos grupos aunque compartan un solo prompt.");
        if (Texts(calendar).Any(t => t.Contains('%')))
            throw new Exception("La actividad de calendario no debe atribuir cuota ni duplicar prompts entre grupos.");
        Console.WriteLine("OK · Resúmenes simultáneos de modelos, skills y equivalente API");
    }

    private static void CheckMarkColor(Image mark)
    {
        var initial = (ThemeManager.ActiveThemeId, ThemeManager.IsDark);
        var source = mark.Source;
        try
        {
            foreach (var preset in ThemeManager.Presets)
            foreach (var dark in new[] { true, false })
            {
                ThemeManager.Apply(preset.Id, dark);
                if (mark.Source != source || mark.Source != mark.FindResource("OpenAiModelMark") ||
                    source is not DrawingImage { Drawing: GeometryDrawing { Brush: SolidColorBrush ink } } ||
                    ink.Color != Ui.ThemeSolid("OpenAiBrandBrush").Color)
                    throw new Exception("La marca de OpenAI debe conservarse y cambiar de contraste con la paleta.");
            }
        }
        finally { ThemeManager.Apply(initial.ActiveThemeId, initial.IsDark); }
    }

    private static void CheckChat()
    {
        var turns = JsonSerializer.Deserialize<JsonElement>("""
            [{"kind":"question","reference":"p","configuredModels":["Claude Sonnet"],"tokensObserved":99999,
              "apiCost":{"usd":800,"breakdown":{"inputUsd":800}},
              "skills":[{"name":"ver","origin":"manual","at":"2026-12-25T08:20:00Z"}]}]
            """);
        var window = JsonSerializer.Deserialize<JsonElement>("""
            {"short":{"turns":[{"reference":"p","status":"observed","deltaPp":0,
              "usage":{"observedRequests":2,"tokenSamples":1,"tokensObserved":321,
                "apiCost":{"usd":1.25,"totalRequests":2,"pricedRequests":1,"breakdown":{"outputUsd":1.25}}}}]}}
            """);
        var rows = ChatPromptRows.Build(turns.EnumerateArray(), null, false, window, new("short", "5 h", 300), null);
        var state = new ActivityDirectoryState();
        static SkillHistory ForChat(params QuotaLab.Core.Models.InteractionRow[] items) =>
            SkillHistory.Chat(items, new("a", "Mi chat", null, false, "p", false), null);
        var root = HierarchyRenderer.ChatSummaries(rows, false, state, _ => null, ForChat(rows), state.SetSkill, false);
        CheckLayout(root, 310, horizontal: false);
        Expect(root, "1 prompt · cuota de 5 h", "Claude Sonnet", "0 %", "En 1 de 1 prompt", "ver",
            "US$1,25 · parcial", "321 tokens", "Salida", "US$1,25");
        if (Texts(root).Contains("Entrada sin caché") || !Texts(root).Any(t => t.Contains("parcial", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("US$")))
            throw new Exception("El chat debe conservar el tramo de tokens parcial y descartar el precio del turno completo.");
        CheckSkillCard(root, Link(root, "Ver ficha de ver"), state, "ver", 1);
        if (state.SelectedSkill != "ver") throw new Exception("El filtro debe funcionar también en el lateral del chat.");

        var noUsage = rows[0] with { CostUsd = null, TotalTokens = null, Skills = [] };
        var empty = HierarchyRenderer.ChatSummaries([noUsage], false, new(), _ => null, ForChat(noUsage), _ => { }, false);
        CheckLayout(empty, 340, horizontal: false);
        if (Texts(empty).Any(t => t.StartsWith("US$") || t is "Salida" or "ver" or "0 tokens"))
            throw new Exception("El resumen inventó un importe o un total de tokens sin datos.");
        var missingTariff = rows[0] with
        {
            CostUsd = null, PartialCost = false,
            ApiCost = JsonSerializer.Deserialize<JsonElement>("""{"missingReasons":["unpriced-model"]}""")
        };
        var unpriced = HierarchyRenderer.ChatSummaries([missingTariff], false, new(), _ => null, ForChat(missingTariff), _ => { }, false);
        CheckLayout(unpriced, 310, horizontal: false);
        if (!Program.ReadDialog(Link(unpriced, "Tokens y API")).Any(t => t.Contains("tarifa del modelo")))
            throw new Exception("El desglose debe conservar la razón conocida de un precio ausente.");

        var priced = rows[0] with
        {
            CostUsd = 0.002, TotalTokens = 0, PartialTokens = false, PartialCost = false,
            ApiCost = JsonSerializer.Deserialize<JsonElement>("""{"usd":0.002,"breakdown":{"outputUsd":0.002}}""")
        };
        var legacy = priced with
        {
            Key = "older", CostUsd = 0.001,
            ApiCost = JsonSerializer.Deserialize<JsonElement>("""{"usd":0.001}""")
        };
        var mixed = HierarchyRenderer.ChatSummaries([priced, legacy], false, new(), _ => null, ForChat(priced, legacy), _ => { }, false, hasQuota: false);
        CheckLayout(mixed, 320, horizontal: false);
        Expect(mixed, "US$0,0030", "0 tokens", "US$0,0020", "Desglose parcial de precios.");
        if (Texts(mixed).Any(t => t.Contains('%')))
            throw new Exception("Sin cuota, las llamadas tarifadas y sus componentes deben quedar independientes de las lecturas.");
    }

    private static void CheckSkillCard(FrameworkElement root, Button skill, ActivityDirectoryState state, string name, int count)
    {
        var layer = new ActivityDialogLayer { Children = { root } };
        Program.Layout(layer, 880, 620);
        Border Card() => Program.Descendants<Border>(layer).Single(b => b.Name == "ActivityDialogCard");
        void Click(string prefix) => Program.ClickAndLayout(layer, Link(Card(), prefix));
        Program.ClickAndLayout(layer, skill);
        Expect(Card(), name, "Actividad", "SKILL.md", count == 1 ? "1 prompt" : "2 prompts", "1 manual");
        if (state.SelectedSkill != null || !layer.IsOpen)
            throw new Exception("Leer la ficha cambió el filtro antes de seleccionar Ver en Chats.");
        Click("SKILL.md");
        Expect(Card(), name, "Versión instalada");
        if (Program.Descendants<Border>(layer).Count(b => b.Name == "ActivityDialogBackdrop") != 1)
            throw new Exception("El documento de la skill abrió otra ventana.");
        Click("Actividad");
        Click("Volver a Skills usadas");
        Expect(Card(), "Skills usadas", name);
        Click("Ver ficha de " + name);
        Click("Ver en Chats");
        if (layer.IsOpen) throw new Exception("Ver en Chats debe cerrar la ficha y la lista a la vez.");
        layer.Children.Clear();
    }

    private static void CheckLayout(FrameworkElement root, int width, bool horizontal)
    {
        Program.Layout(root, width, 1150);
        Expect(root, "Comparar esfuerzos", "Probar una skill");
        foreach (var label in new[] { "Comparar esfuerzos", "Probar una skill" })
        {
            var action = Link(root, label);
            if (!action.Focusable || action.ActualWidth <= 0 ||
                action.TranslatePoint(default, root).X + action.ActualWidth > width + 1)
                throw new Exception($"Falta el acceso directo a {label} a {width} px.");
        }
        var labels = new[] { "Modelos y esfuerzo", "Skills usadas", "Tokens y API" };
        var headers = labels.Select(label => Link(root, label)).ToArray();
        var positions = headers.Select(b => b.TranslatePoint(default, root)).ToArray();
        if (headers.Any(b => !b.Focusable || b.ActualWidth <= 0 || b.TranslatePoint(default, root).X + b.ActualWidth > width + 1) ||
            labels.Any(label => Texts(root).Count(t => t == label) != 1) ||
            (horizontal ? positions.Any(p => Math.Abs(p.Y - positions[0].Y) > 1) || positions[2].X <= positions[1].X
                        : positions[1].Y <= positions[0].Y || positions[2].Y <= positions[1].Y))
            throw new Exception($"Los tres encabezados deben estar visibles y sin solaparse a {width} px.");
    }

    private static Button Link(DependencyObject root, string prefix) => Program.Descendants<Button>(root)
        .Single(b => AutomationProperties.GetName(b).StartsWith(prefix, StringComparison.Ordinal));

    private static IEnumerable<string> Texts(DependencyObject root) => Program.Descendants<TextBlock>(root)
        .Where(t => t.Visibility == Visibility.Visible).Select(t => t.Text);

    private static void Expect(DependencyObject root, params string[] expected)
    {
        var missing = expected.Except(Texts(root)).ToArray();
        if (missing.Length > 0) throw new Exception($"Faltan valores en la vista rápida. {string.Join(" | ", missing)}");
    }
}

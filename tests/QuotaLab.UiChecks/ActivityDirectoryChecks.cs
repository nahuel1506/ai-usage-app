using System.Text.Json;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Activity;

internal static class ActivityDirectoryChecks
{
    private static void CheckDelayedQuota()
    {
        var calendar = JsonSerializer.SerializeToElement(new { windowId = "calendar", hasOfficialWeek = false, active = false });
        var first = JsonSerializer.SerializeToElement(new { windowId = "first", hasOfficialWeek = true, active = true });
        var next = JsonSerializer.SerializeToElement(new { windowId = "next", hasOfficialWeek = true, active = true });
        var selection = new HierarchySelectionState();
        var expired = JsonSerializer.SerializeToElement(new { windowId = "expired", hasOfficialWeek = true, active = false });
        HierarchyRenderer.ResolveSelection([expired], true, selection);
        HierarchyRenderer.ResolveSelection([expired, calendar], true, selection);
        if (selection.WeekKey != "calendar")
            throw new Exception("El primer informe de Desktop dejó visible una semana vencida de la terminal.");
        HierarchyRenderer.ResolveSelection([calendar], true, selection);
        HierarchyRenderer.ResolveSelection([calendar, first], true, selection);
        if (selection.WeekKey != "first")
            throw new Exception("La vista automática quedó en una semana sin lectura al llegar la cuota de Claude.");
        selection.WeekKey = "calendar";
        selection.ChangeWindow(false);
        HierarchyRenderer.ResolveSelection([calendar, next], true, selection);
        if (selection.WeekKey != "calendar")
            throw new Exception("Una cuota nueva cambió la semana elegida explícitamente.");
    }

    internal static void Run()
    {
        CheckDelayedQuota();
        CheckSkillTotals();
        CheckUsageCoverage();
        CheckCollapsedProjects();
        var start = new DateTimeOffset(2026, 2, 1, 21, 0, 0, TimeSpan.Zero);
        var projects = Enumerable.Range(1, 6).Select(i =>
        {
            double? shortDrop = i == 6 ? null : i == 5 ? 0 : 6 - i;
            var item = new
            {
                reference = $"turn-{i}", preview = $"Mensaje {i}", at = start.AddMinutes(i * 20),
                drop5h = shortDrop, status5h = i == 6 ? "shared" : i == 2 ? "partial" : "observed",
                dropWeek = i, statusWeek = "observed"
            };
            return new
            {
                project = $"Proyecto {i}", projectReference = $"id-{i}", drop5h = shortDrop, dropWeek = i,
                chats = new[] { new { session = $"chat-{i}", title = $"Hilo {i}",
                    drop5h = shortDrop, dropWeek = i, items = new[] { item } } }
            };
        }).ToArray();
        var block = new { windowId = "b", startsAt = start, endsAt = start.AddHours(5), pool = "codex", projects };
        var week = JsonSerializer.SerializeToElement(new
        {
            windowId = "w", startsAt = start, endsAt = start.AddDays(7), pool = "codex",
            hasOfficialWeek = true, weeklyProjects = projects, blocks5h = new[] { block }
        });
        var older = JsonSerializer.SerializeToElement(new
        {
            windowId = "prior", startsAt = start.AddDays(-7), endsAt = start, pool = "codex",
            hasOfficialWeek = true, weeklyProjects = projects
        });
        var host = new StackPanel();
        var state = new HierarchySelectionState();
        string? project = null, chat = null;
        var weekly = false;
        var width = 770d;
        void Draw()
        {
            HierarchyRenderer.Render(host, new(), [older, week], state, ProviderKind.Codex, false, true, weekly, project,
                id => chat = id,
                new WindowBenchmarkLookup([], null),
                onOpenProject: key => { project = key; state.ChangeWindow(false); Draw(); });
            host.Measure(new Size(width, 1400));
            host.Arrange(new Rect(0, 0, width, 1400));
            host.UpdateLayout();
        }
        Button[] Find(string prefix) => Children<Button>(host)
            .Where(b => AutomationProperties.GetName(b).StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        void Click(string prefix) => Program.ClickAndLayout(host, Find(prefix).Single());
        bool Contains(DependencyObject root, string label) => Children<TextBlock>(root).Any(t => t.Text == label);

        foreach (var size in new[] { 390, 770, 1370 })
        {
            width = size;
            Draw();
            if (Find("Abrir proyecto ").Length != 5 || Find("Abrir prompt ").Length != 0 ||
                Find("Chats").Length + Find("Prompts").Length + Find("Volver al directorio").Length != 0 ||
                Contains(host, "Prompts de mayor consumo") ||
                !Contains(Find("Abrir proyecto ").First(), "Proyecto 1") ||
                !Contains(Find("Ver chat reciente").Single(), "Hilo 6") ||
                !Contains(Find("Abrir proyecto Proyecto 5").Single(), "0 %"))
                throw new Exception($"El directorio debe priorizar solo los proyectos y conservar el orden y la paginación a {size}px.");
        }
        var summary = Find("Ver mediciones de la cuenta").Single();
        Click("Ordenar por mayor uso");
        if (!Contains(Find("Abrir proyecto ").First(), "Proyecto 5"))
            throw new Exception("Cambiar el sentido del orden debe conservar el cero y dejar al final lo no medido.");
        Click("Ordenar por mayor uso");
        Click("Siguiente página de proyectos");
        if (summary != Find("Ver mediciones de la cuenta").Single())
            throw new Exception("Ordenar o paginar reconstruyó el total y el historial de períodos.");
        if (!Contains(Find("Abrir proyecto ").Single(), "Compartida"))
            throw new Exception("La lectura compartida se mostró como cero.");
        Click("Ordenar por actividad más reciente");
        if (!Contains(Find("Abrir proyecto ").First(), "Proyecto 6"))
            throw new Exception("Ordenar por actividad no volvió al inicio con el proyecto más reciente.");
        Click("Abrir proyecto Proyecto 2");
        Click("Abrir chat Hilo 2");
        if (project != "id-2" || chat != "chat-2" || Find("Abrir prompt ").Length != 0 || Find("Comparar chats").Length != 0 || !Contains(Find("Abrir chat Hilo 2").Single(), "4 %") || Find("Abrir proyecto ").Length != 0)
            throw new Exception("Se perdió la referencia del proyecto, el chat o la página inicial al entrar.");

        project = null;
        weekly = true;
        state.ChangeWindow(false);
        Draw();
        if (Contains(Find("Abrir proyecto Proyecto 2").Single(), "4 %"))
            throw new Exception("La semana mezcló ventanas de 5 h en el directorio.");
        if (Find("Comparar chats").Length != 0 || Find("Comparar períodos").Length != 0 ||
            Find("Abrir proyecto ").Length != 5 || Children<CheckBox>(host).Any())
            throw new Exception("El directorio debe abrir los proyectos sin modos de comparación.");
        Console.WriteLine("OK · Directorio único, orden y páginas");
    }

    private static void CheckSkillTotals()
    {
        var time = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        object Skill(string name, string origin) => new { name, origin, at = time };
        var one = new
        {
            session = "1", title = "Primero", items = new object[] {
                new { reference = "x", at = time, model = "M", status5h = "observed", drop5h = 0, statusWeek = "partial", dropWeek = 2,
                    apiCost = new { usd = 1.2 }, tokens = 10, skills = new[] { Skill("tests", "manual"), Skill("TESTS", "manual"), Skill("revisión", "agent") } },
                new { reference = "y", at = time.AddMinutes(1), model = "N", status5h = "shared", drop5h = 99, estimated5hPp = 1.5,
                    statusWeek = "unavailable", tokens = 20, skills = new[] { Skill("tests", "agent") } },
                new { reference = "z", at = time.AddMinutes(3), model = "Otro", status5h = "observed", drop5h = 4, apiCost = new { usd = 9 } }
            }
        };
        var two = new { session = "2", items = new[] { new { reference = "z2", at = time.AddMinutes(2), skills = new[] { Skill("revisión", "unknown") } } } };
        var project = JsonSerializer.SerializeToElement(new { projectReference = "p", chats = new object[] { one, two }, prompts = 4, drop5h = 4 });
        var second = JsonSerializer.SerializeToElement(new { projectReference = "p2", chats = new[] { two } });
        var entries = new[] { project, second }.Select(p => ActivityDirectoryEntry.From(p, false, false)).ToArray();
        if (entries[0] is not { WithSkills: 3, SkillCount: 2 } ||
            SkillUsage.RankDirectory(entries) is not [{ Name: "revisión", Reach: 2, Agent: 1, Unknown: 2 }, { Name: "tests", Reach: 1, Manual: 1, Agent: 1 }])
            throw new Exception("La cobertura de skills debe contar prompts y proyectos distintos.");
        var chats = project.Rows("chats").Select(c => ActivityDirectoryEntry.From(c, true, true)).ToArray();
        if (SkillUsage.RankDirectory(chats).Single(s => s.Name == "revisión").Reach != 2)
            throw new Exception("El alcance en un proyecto debe contar chats distintos.");
        var filtered = entries[0].ForSkill("TESTS");
        if (filtered is not { Prompts: 2, Chats: 1, Measured: 0, Estimated: 1.5,
            Usage: { Cost: 1.2, PartialCost: true, Tokens: 30 }, SkillOrigin: "Por vos · Agente", Models: ["M", "N"] } ||
            filtered.Last != time.AddMinutes(1))
            throw new Exception("El filtro debe conservar ceros y estimaciones, excluyendo costos y actividad ajenos.");
        if (ActivityDirectoryEntry.From(project, false, true).ForSkill("tests") is not { Measured: 2, Estimated: 0, Reading: ActivityReading.Partial })
            throw new Exception("La cuota semanal filtrada se mezcló con la de 5 h.");
        var reviews = entries[0].ForSkill("revisión");
        if (reviews is not { Prompts: 2, Chats: 2 } ||
            entries[1].ForSkill("tests") is not null || entries[0].Prompts != 4)
            throw new Exception("Cada filtro debe partir del período completo y respetar los chats sin coincidencias.");
        if (reviews.ChatFor(reviews.Latest!) is not { Id: "2", Prompts: 1, Measured: null, SkillOrigin: "Sin definir" } ||
            reviews.ChatFor(reviews.Moments[0]) is not { Id: "1", Prompts: 1, Measured: 0, SkillOrigin: "Agente" } ||
            entries[0].ChatFor(entries[0].Latest!) is not { Id: "1", Prompts: 3 })
            throw new Exception("El chat reciente debe mostrar cada subtotal filtrado y recuperar sus prompts al quitar el filtro.");
    }

    private static void CheckUsageCoverage()
    {
        var chat = JsonSerializer.Deserialize<JsonElement>("""
            {"session":"s","prompts":5,"items":[
              {"reference":"a","model":"A","apiCost":{"usd":0},"steps":1,"tokens":0,"tokenSamples":1},
              {"reference":"b","model":"B","apiCost":{"usd":2,"pricedRequests":1,"totalRequests":2},
                "steps":2,"tokens":80,"tokenSamples":1},
              {"reference":"c","model":"C","tokens":600,"tokenSamples":0},
              {"reference":"d","model":"D","tokens":5,"apiCost":{"usd":3}}
            ]}
            """);
        var entry = ActivityDirectoryEntry.From(chat, true, true);
        if (entry is not { Prompts: 5, Usage: { Cost: 5, PartialCost: true, Tokens: 85, PartialTokens: true } })
            throw new Exception("Los totales deben mantener las ausencias sin descartar ceros ni registros anteriores.");
        var rows = entry.Moments.Select(m => m.ToRow(weekly: true)).ToArray();
        if (rows[0] is not { CostUsd: 0, PartialCost: false, TotalTokens: 0, TokensShort: "0", PartialTokens: false } ||
            rows[1] is not { CostUsd: 2, PartialCost: true, TotalTokens: 80, PartialTokens: true } ||
            rows[2] is not { CostUsd: null, TotalTokens: null, TokensShort: "—" } ||
            rows[3] is not { CostUsd: 3, TotalTokens: 5, PartialTokens: false })
            throw new Exception("La cobertura de precios y tokens debe conservarse en el detalle de cada prompt.");
    }

    private static void CheckCollapsedProjects()
    {
        var rows = new ObservableCollection<ExplorerRow>();
        var time = DateTimeOffset.UnixEpoch;
        ProjectOption[] projects = [new("p", "Proyecto"), new("q", "Anterior", "Anterior", true)];
        SessionOption[] sessions = [new("a", "Otro", time, false, "p", false),
            new("b", "Objetivo", time.AddHours(2), false, "p", false),
            new("c", "Objetivo", time.AddHours(3), false, "q", false)];
        void Render(string query) => ActivityScopeTreeRenderer.Render(rows, projects, sessions,
            "p", "a", [], query, ["s/a"], "s/");
        Render("");
        if (!rows.Select(r => r.Reference).SequenceEqual(["*", "p", ActivityScopeTreeRenderer.HistoryKey]) ||
            rows[1] is not { Active: true, Hint: "Proyecto · 2 chats" })
            throw new Exception("Una carpeta cerrada debe conservar su contador y el proyecto activo.");
        Render("objetivo");
        if (!rows.Where(r => r.IsChat).Select(r => r.Reference).SequenceEqual(["b", "c"]))
            throw new Exception("Buscar un chat debe abrir también las carpetas anteriores que coincidan.");
        Render("proyecto");
        if (!rows.Where(r => r.IsChat).Select(r => r.Reference).SequenceEqual(["a", "b"]) || !rows[2].Pinned)
            throw new Exception("Buscar un proyecto debe revelar todos sus chats con los fijados primero.");
    }

    private static IEnumerable<T> Children<T>(DependencyObject node) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T match) yield return match;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }
}

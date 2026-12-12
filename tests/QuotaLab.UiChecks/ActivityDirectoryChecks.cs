using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Activity;

internal static class ActivityDirectoryChecks
{
    internal static void Run()
    {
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
            HierarchyRenderer.Render(host, new(), [older, week], state, ProviderKind.Codex, false, true, Draw, weekly, project,
                id => chat = id,
                new WindowBenchmarkLookup([], null),
                onOpenProject: key => { project = key; state.ChangeWindow(false); Draw(); });
            host.Measure(new Size(width, 1400));
            host.Arrange(new Rect(0, 0, width, 1400));
            host.UpdateLayout();
        }
        Button[] Find(string prefix) => Children<Button>(host)
            .Where(b => AutomationProperties.GetName(b).StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        void Click(string prefix) => Find(prefix).Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Contains(DependencyObject root, string label) => Children<TextBlock>(root).Any(t => t.Text == label);

        foreach (var size in new[] { 390, 770, 1370 })
        {
            width = size;
            Draw();
            if (Find("Abrir proyecto ").Length != 5 || Find("Abrir prompt ").Length != 0 ||
                Find("Chats").Length + Find("Prompts").Length + Find("Volver al directorio").Length != 0 ||
                Contains(host, "Prompts de mayor consumo") ||
                !Contains(Find("Abrir proyecto ").First(), "Proyecto 6") ||
                !Contains(Find("Abrir proyecto ").First(), "Compartida") ||
                !Contains(Find("Abrir proyecto Proyecto 5").Single(), "0 %"))
                throw new Exception($"El directorio debe priorizar solo los proyectos y conservar el orden y la paginación a {size}px.");
        }
        Click("Ordenar por mayor uso");
        Click("Siguiente página de proyectos");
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

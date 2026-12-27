using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Overview;

internal static class RecentChatChecks
{
    internal static void Run()
    {
        var window = new MainWindow();
        try
        {
            var state = window.Current;
            var now = DateTimeOffset.UtcNow;
            var reset = now.AddDays(2);
            state.Detected = state.LatestSucceeded = true;
            state.AccountScope = "demo";
            state.LatestSample = new(now, JsonSerializer.SerializeToElement(new
            {
                accountScope = "demo", quota = new { windows = new[] {
                    new { pool = "codex", minutes = 10080, usedPercent = 38, resetsAt = reset },
                    new { pool = "codex", minutes = 300, usedPercent = 62, resetsAt = now.AddHours(2) } } }
            }), false, state.Kind);
            state.AvailableProjects = [new("*", "Todos"), new("p", "Demo", "Demo")];
            state.AvailableSessions = [new("a", "Más reciente", now.AddMinutes(-2), false, "p", false),
                new("b", "Anterior", now.AddMinutes(-4), false, "p", false)];
            var chats = new object[] {
                new { session = "b", title = "Anterior", dropWeek = 0, items = new[] {
                    new { reference = "b1", at = now.AddMinutes(-4), statusWeek = "observed", dropWeek = 0 } } },
                new { session = "c", title = "Antiguo", dropWeek = 10, items = new[] {
                    new { reference = "c1", at = now.AddHours(-2), statusWeek = "observed", dropWeek = 10 } } },
                new { session = "a", title = "Más reciente", dropWeek = 2.48, estimatedWeekPp = 1.62, items = new object[] {
                    new { reference = "a1", at = now.AddMinutes(-9), statusWeek = "observed", dropWeek = 2.48 },
                    new { reference = "a2", at = now.AddMinutes(-2), statusWeek = "shared", estimatedWeekPp = 1.62, drop5h = 29 } } },
            };
            var projects = new[] { new { project = "Demo", projectReference = "p", chats } };
            var week = new
            {
                pool = "codex", minutes = 10080, windowId = "wk", startsAt = reset.AddDays(-7), endsAt = reset,
                resetsAt = reset, hasOfficialWeek = true, active = true, usedPct = 38, weeklyProjects = projects
            };
            state.CurrentAnalytics = JsonSerializer.SerializeToElement(new {
                periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy = new[] { week } } }
            });
            void Show(int width = 1240)
            {
                ShellChecks.Navigate(window, "OverviewNav");
                Program.Layout(window.WindowChromeBorder, width, 824);
            }
            Show();
            if (window.OverviewPanel.FindName("RecentChatsHost") is not ContentControl host)
                throw new Exception("Falta la sección de chats recientes en Resumen.");
            List<string> Texts() => Program.Descendants<TextBlock>(host).Select(t => t.Text).ToList();
            var labels = Texts();
            if (!labels.Contains("Chats recientes de Codex") || !labels.Contains("Chat · semana") ||
                !labels.Contains("Más reciente") || labels.IndexOf("Más reciente") >= labels.IndexOf("Anterior") ||
                labels.Contains("Antiguo") || !labels.Contains("≈ 1,62 %") || !labels.Contains("≈ 4,1 %") ||
                !labels.Contains("0 %") || labels.Contains("29 %"))
                throw new Exception("Resumen debe comparar el último prompt y el chat en la misma semana y ordenar por actividad.");
            Show(840);
            foreach (var item in Program.Descendants<TextBlock>(host).Where(t => t.Text.Contains('%') || t.Text == "Último prompt"))
            {
                var bounds = new Rect(item.TranslatePoint(default, host), item.RenderSize);
                if (bounds.Left < 0 || bounds.Right > host.ActualWidth + 1 || bounds.Width < 20)
                    throw new Exception("El ancho mínimo de Resumen debe conservar ambas columnas de cuota.");
            }
            var open = Program.Descendants<Button>(host).Single(b => AutomationProperties.GetName(b).StartsWith("Abrir chat Más reciente"));
            if (!Program.Descendants<System.Windows.Shapes.Path>(open).Any(p => p.Data != null && p.ActualWidth > 0))
                throw new Exception("La fila del chat debe mostrar la flecha para abrirlo.");
            state.AccountScope = "otra";
            Program.ClickAndLayout(window.WindowChromeBorder, open);
            if (window.ActivityPanel.Visibility == Visibility.Visible)
                throw new Exception("Un chat anterior no puede abrirse después de cambiar de cuenta.");
            state.AccountScope = "demo";
            state.SelectedProject = "viejo";
            state.SelectedChatFilter = "b";
            Program.ClickAndLayout(window.WindowChromeBorder, open);
            if (window.ActivityPanel.Visibility != Visibility.Visible || state.SelectedChatFilter != "a" ||
                state.SelectedProject != "p" || state.SelectedChatBlock?.Key != "wk")
                throw new Exception("Abrir un chat reciente debe respetar el proyecto y la semana de la fila.");
            Show();
            var all = Program.Descendants<Button>(host).Single(b => AutomationProperties.GetName(b).StartsWith("Ver todos"));
            Program.ClickAndLayout(window.WindowChromeBorder, all);
            if (window.ActivityPanel.Visibility != Visibility.Visible || state.SelectedProject != "*" || state.SelectedChatFilter != "*")
                throw new Exception("Ver todos debe quitar el filtro del chat anterior.");

            var empty = week with { weeklyProjects = [], usedPct = 0 };
            var past = week with { windowId = "anterior", active = false, endsAt = week.startsAt, resetsAt = week.startsAt,
                startsAt = week.startsAt.AddDays(-7) };
            state.CurrentAnalytics = JsonSerializer.SerializeToElement(new {
                periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy = new[] { past, empty } } }
            });
            Show();
            if (Texts().Contains("Más reciente") || Texts().Contains("Anterior") || Texts().Any(t => t.Contains('%')) ||
                !Texts().Contains("Todavía no hay chats en este período."))
                throw new Exception("Una semana recién reiniciada no debe arrastrar chats ni consumos del período anterior.");

            state.CurrentAnalytics = default;
            state.LatestSample = null;
            Show();
            if (!Texts().Contains("Más reciente") || Texts().Any(t => t.Contains('%')))
                throw new Exception("El historial local sin cuota debe conservar los chats sin porcentajes de otro período.");
            state.AvailableSessions = [];
            Show();
            if (Texts().Contains("Más reciente") || !Texts().Any(t => t.Contains("Todavía no hay chats")))
                throw new Exception("La cuenta sin actividad necesita un estado vacío propio.");
        }
        finally { window.Close(); }
        CheckFiveHoursAndPools();
        Console.WriteLine("OK · Chats recientes, cuotas por período, historial local y navegación");
    }

    private static void CheckFiveHoursAndPools()
    {
        var now = DateTimeOffset.UtcNow;
        var reset = now.AddHours(1);
        var kind = ProviderKind.Antigravity;
        var state = new ProviderState(kind) { AccountScope = "demo", Detected = true, LatestSucceeded = true };
        state.LatestSample = new(now, JsonSerializer.SerializeToElement(new
        {
            accountScope = "demo", quota = new { windows = new[] {
                new { pool = "gemini", minutes = 300, usedPercent = 24, resetsAt = reset },
                new { pool = "claude_gpt", minutes = 300, usedPercent = 68, resetsAt = reset } } }
        }), false, kind);
        object Group(string pool, string name, bool active = true)
        {
            var chats = new object[] {
                new { session = "one", title = name, drop5h = .37, estimated5hPp = .5, items = new object[] {
                    new { at = now.AddMinutes(-3), status5h = "shared", estimated5hPp = .5 },
                    new { at = now.AddMinutes(-2), status5h = "partial", drop5h = .37, dropWeek = 9 } } },
                new { session = "two", title = "Sin medir", items = new[] {
                    new { at = now.AddMinutes(-4), status5h = "shared", drop5h = 13 } } },
            };
            var block = new { pool, minutes = 300, windowId = name, resetsAt = reset, startsAt = reset.AddHours(-5),
                endsAt = reset, active, projects = new[] { new { project = "Demo", chats } } };
            return new { pool, hasOfficialWeek = false, blocks5h = new[] { block } };
        }
        state.CurrentAnalytics = JsonSerializer.SerializeToElement(new {
            periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy = new[] {
                Group("gemini", "Solo Gemini"), Group("claude_gpt", "Otra época", false), Group("claude_gpt", "Solo Claude")
            } } }
        });
        var selected = RecentChats.For(state, "claude_gpt", now);
        if (selected.Minutes != 300 || selected.Rows.Length != 2 || selected.Rows[0].Title != "Solo Claude" ||
            selected.Rows[0].Prompt.Text != "0,37 %" || selected.Rows[0].Prompt.Caption != "Parcial" ||
            selected.Rows[0].Total.Text != "≈ 0,87 %" || selected.Rows[0].Total.Caption != "Parcial" ||
            selected.Rows[1].Prompt.Text != "Compartida" || selected.Rows[1].Total.Text.Contains('%'))
            throw new Exception("La ventana de 5 h debe distinguir parciales y mediciones compartidas sin migrar importes de otra cuota.");
        if (RecentChats.For(state, "gemini", now).Rows.FirstOrDefault()?.Title != "Solo Gemini" ||
            RecentChats.For(state, "gemini", reset).Rows.Any(r => r.Total.Text.Contains('%')))
            throw new Exception("La selección de grupo o un reinicio dejaron porcentajes de otro período.");
    }
}

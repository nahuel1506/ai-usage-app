using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Overview;
using QuotaLab.Presentation.Views.Settings;

internal static class QuotaDiagnosticChecks
{
    internal static void Run()
    {
        var now = DateTimeOffset.UtcNow;
        var window = new MainWindow();
        try
        {
            var state = window.Current;
            state.Detected = state.LatestSucceeded = true;
            state.AccountScope = "demo";
            var start = now.AddHours(-3);
            var end = start.AddDays(7);
            var reset = now.AddHours(2);
            QuotaSample Sample(DateTimeOffset at, double used) => new(at, JsonSerializer.SerializeToElement(new
            {
                accountScope = "demo", quota = new { plan = "pro", windows = new[] {
                    new { pool = "codex", minutes = 10080, usedPercent = used, resetsAt = end },
                    new { pool = "codex", minutes = 300, usedPercent = 18d, resetsAt = reset } } }
            }), false, state.Kind);
            state.LatestSample = Sample(now, 60);
            state.Balances.Record(BalanceFrame.From(Sample(now.AddMinutes(-60), 22)));
            state.Balances.Record(BalanceFrame.From(Sample(now.AddMinutes(-18), 31)));
            for (var i = 1; i < 6; i++)
                state.Balances.Record(BalanceFrame.From(Sample(now.AddMinutes(-18 + 3 * i), 31 + i * 5)));
            var prior = new { pool = "codex", plan = "pro", minutes = 10080, hasOfficialWeek = true,
                startsAt = start.AddDays(-2), endsAt = start, earlyResetObservedAt = start, usedPct = 88 };
            var week = new
            {
                pool = "codex", plan = "pro", minutes = 10080, active = true, hasOfficialWeek = true,
                startsAt = start, endsAt = end, resetsAt = end, usedPct = 60, exactPp = 40, partialPp = 2,
                unassignedPp = 18, estimatedPp = 9, unassignedReasons = new { simultaneousTurns = 2 },
                weeklyProjects = new[] { new { project = "Demo", dropWeek = 42, estimatedWeekPp = 9 } },
                blocks5h = new[] { new { pool = "codex", plan = "pro", minutes = 300, active = true, startsAt = start,
                    endsAt = reset, resetsAt = reset, usedPct = 18, exactPp = 18, unassignedPp = 0,
                    projects = new[] { new { project = "Demo", drop5h = 18 } } } }
            };
            state.CurrentAnalytics = Report(prior, week);
            ShellChecks.Navigate(window, "SettingsNav");
            var settings = (SettingsView)window.SettingsOverlay.Child;
            settings.AgentsTab.IsSelected = true;
            var view = settings.AgentInfo;
            Program.Layout(settings, 840, 730);
            var log = Program.Descendants<Expander>(view).SingleOrDefault(e => e.Name == "QuotaLog")
                ?? throw new Exception("Falta el diagnóstico de cuota en Configuración → Agentes.");
            if (log.IsExpanded) throw new Exception("El registro debe abrirse a pedido.");
            log.IsExpanded = true;
            string[] Labels() => Program.Descendants<TextBlock>(log).Select(t => t.Text).ToArray();
            foreach (var width in new[] { 1240, 840 })
            {
                Program.Layout(settings, width, 730);
                var labels = Labels();
                if (new[] { "60 %", "42 %", "≈ 9 %", "9 %", "40 %", "Reinicio anticipado", "Pausa entre lecturas" }
                    .Except(labels).Any() || labels.Contains("88 %"))
                    throw new Exception("El diagnóstico debe conservar el total oficial y descontar estimaciones solo una vez.");
                foreach (var item in Program.Descendants<TextBlock>(log).Where(t => t.Text.EndsWith('%') && t.ActualWidth > 0))
                    if (item.TranslatePoint(default, log).X + item.ActualWidth > log.ActualWidth + 1)
                        throw new Exception("El desglose debe caber en el ancho de Configuración.");
            }
            var pause = Program.Descendants<Expander>(log).Single(e => Program.Descendants<TextBlock>(e).Any(t => t.Text == "Pausa entre lecturas"));
            pause.IsExpanded = true;
            Program.Layout(settings, 840, 730);
            if (!Labels().Any(t => t.Contains("78 %") && t.Contains("69 %")))
                throw new Exception("El intervalo debe explicar los saldos registrados a ambos lados de la pausa.");
            var five = Program.Descendants<Button>(log).Single(b => b.Name == "FiveHours");
            Program.ClickAndLayout(settings, five);
            if (!Labels().Contains("18 %") || !Labels().Contains("82 %") || Labels().Contains("≈ 9 %") ||
                Labels().Contains("Reinicio anticipado"))
                throw new Exception("Cambiar a 5 horas debe conservar solo el reparto y los eventos de ese límite.");
            view.Sources.SelectedIndex = 2;
            Program.Layout(settings, 840, 730);
            if (log.Visibility == Visibility.Visible || Labels().Contains("18 %"))
                throw new Exception("Un agente sin detectar no debe conservar datos de otro.");
            state.LatestSample = new(now, JsonSerializer.SerializeToElement(new
            {
                accountScope = "demo", quota = new { windows = new[] {
                    new { pool = "otra-familia", minutes = 10080, usedPercent = 60, resetsAt = end } } }
            }), false, state.Kind);
            if (QuotaDiagnostic.For(state, "codex", 10080, now, []) is not { Used: 60, Parts: null })
                throw new Exception("Un saldo de Codex de otro grupo sigue visible sin heredar el reparto de la cuota principal.");
        }
        finally { window.Close(); }
        CheckOverviewShortcut(now);
        CheckOtherProviders(now);
        Console.WriteLine("OK · Diagnóstico de cuota por agente, grupo y período");
    }

    private static void CheckOverviewShortcut(DateTimeOffset now)
    {
        var window = new MainWindow();
        try
        {
            var states = (Dictionary<ProviderKind, ProviderState>)typeof(MainWindow)
                .GetField("providers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var agy = states[ProviderKind.Antigravity];
            agy.Detected = agy.LatestSucceeded = true;
            states[ProviderKind.ClaudeCode].Detected = true;
            agy.AccountScope = "demo";
            agy.LatestSample = new(now, JsonSerializer.SerializeToElement(new
            {
                accountScope = "demo", quota = new { windows = new[] {
                    new { pool = "gemini", minutes = 300, usedPercent = 18, resetsAt = now.AddHours(2) },
                    new { pool = "claude_gpt", minutes = 300, usedPercent = 27, resetsAt = now.AddHours(2) } } }
            }), false, agy.Kind);
            ShellChecks.Navigate(window, "OverviewNav");
            var overview = window.OverviewPanel;
            Program.Layout(window.WindowChromeBorder, 840, 720);
            var link = Program.Descendants<Button>(overview).SingleOrDefault(b => Equals(b.Content, "Diagnóstico de cuota"))
                ?? throw new Exception("Resumen debe permitir consultar el diagnóstico sin buscarlo en Configuración.");
            foreach (var (pool, expected) in new[] { ("claude_gpt", "27 %"), ("gemini", "18 %"), ("claude", "Sin lectura vigente") })
            {
                var row = overview.AccountRows.Items.OfType<ListBoxItem>().Single(item => (item.Content as BalanceRow)?.Pool == pool);
                overview.AccountRows.SelectedItem = row;
                Program.Layout(window.WindowChromeBorder, 840, 720);
                if (!link.IsEnabled || link.ActualWidth < 100 || link.Visibility != Visibility.Visible)
                    throw new Exception("El diagnóstico de una cuenta detectada debe estar disponible incluso sin lecturas.");
                Program.ClickAndLayout(window.WindowChromeBorder, link);
                var settings = (SettingsView)window.SettingsOverlay.Child;
                var log = settings.AgentInfo.QuotaLog;
                if (!settings.AgentsTab.IsSelected || settings.AgentInfo.Selected?.Provider != ((BalanceRow)row.Content).Provider ||
                    !log.IsExpanded || !Program.Descendants<TextBlock>(log).Any(t => t.Text == expected))
                    throw new Exception($"El diagnóstico debe abrirse directamente sobre el grupo {pool} de la fila seleccionada.");
                Program.ClickAndLayout(window.WindowChromeBorder, settings.CloseDialogButton);
                if (overview.AccountRows.SelectedItem != row) throw new Exception("Cerrar el diagnóstico cambió la cuenta de Resumen.");
            }
        }
        finally { window.Close(); }
    }

    private static void CheckOtherProviders(DateTimeOffset now)
    {
        var reset = now.AddHours(2);
        var agy = new ProviderState(ProviderKind.Antigravity) { Detected = true, AccountScope = "demo", LatestSucceeded = true };
        agy.LatestSample = new(now, JsonSerializer.SerializeToElement(new
        {
            accountScope = "demo", quota = new { windows = new[] {
                new { pool = "gemini", minutes = 300, usedPercent = 18, resetsAt = reset },
                new { pool = "claude_gpt", minutes = 300, usedPercent = 27, resetsAt = reset } } }
        }), false, agy.Kind);
        object Window(string pool, int used, int direct, double estimated) => new
        {
            pool, hasOfficialWeek = false, blocks5h = new[] { new
            {
                pool, active = true, minutes = 300, startsAt = reset.AddHours(-5), endsAt = reset,
                resetsAt = reset, usedPct = used, exactPp = direct, estimatedPp = estimated,
                projects = new[] { new { drop5h = direct, estimated5hPp = estimated } }
            } }
        };
        agy.CurrentAnalytics = Report(Window("gemini", 18, 12, 6), Window("claude_gpt", 27, 7, 3));
        QuotaDiagnostic Read(string group) => QuotaDiagnostic.For(agy, group, 300, now, []);
        if (Read("gemini").Parts is not { Complete: 12, Estimated: 6, Unassigned: 0 } ||
            Read("claude_gpt").Parts is not { Complete: 7, Estimated: 3, Unassigned: 17 })
            throw new Exception("Los grupos de Antigravity deben tener repartos independientes en ventanas coincidentes.");
        agy.CurrentAnalytics = Report(Window("gemini", 18, 12, 7));
        if (Read("gemini") is not { Used: 18, Parts: null })
            throw new Exception("No hay que ajustar una estimación excesiva para que parezca que coincide con la cuenta.");
        agy.CurrentAnalytics = Report(new { pool = "gemini", blocks5h = new[] { new {
            pool = "gemini", active = true, minutes = 300, startsAt = reset.AddHours(-5), endsAt = reset,
            resetsAt = reset, usedPct = 18 } } });
        if (Read("gemini").Parts != null)
            throw new Exception("Si falta el reparto completo, el saldo no demuestra una medición de cero por prompt.");
        agy.CurrentAnalytics = Report(Window("gemini", 18, 12, 6));
        agy.QuotaRevision++;
        if (Read("gemini") is not { Used: 18, Parts: null } || QuotaDiagnostic.For(agy, "gemini", 300, reset, []).Used != null)
            throw new Exception("Ni el reparto pendiente ni un saldo vencido se deben presentar como vigentes.");
        agy.AccountScope = "otra";
        if (Read("gemini").Used != null) throw new Exception("No corresponde mostrar datos de otra cuenta.");

        var claude = new ProviderState(ProviderKind.ClaudeCode) { Detected = true, AccountScope = "demo", LatestSucceeded = true };
        claude.LatestSample = new(now.AddMinutes(-20), JsonSerializer.SerializeToElement(new
        {
            accountScope = "demo", quota = new { source = "claude-desktop", validUntil = reset,
                windows = new[] { new { pool = "claude", minutes = 10080, usedPercent = 26 } } }
        }), false, claude.Kind);
        var projects = new[] { new { chats = new[] { new { items = new[] {
            new { reference = "old", at = now.AddMinutes(-25) },
            new { reference = "new", at = now.AddMinutes(-10) }
        } } } } };
        claude.CurrentAnalytics = Report(new { pool = "claude", hasOfficialWeek = false, active = true, usedPct = 62,
            directProjects = projects, blocks5h = new[] { new { projects } } });
        var report = QuotaDiagnostic.For(claude, "claude", 10080, now, []);
        if (report.Used != 26 || report.Parts != null || !report.Status.Contains("Último informe") ||
            QuotaDiagnostic.For(claude, "claude", 10080, reset, []).Used != null)
            throw new Exception("El informe de Claude Desktop debe indicar su fecha sin inventar una ventana oficial.");
        if (report.Events is not [{ Value: "1 prompt" }])
            throw new Exception("Los prompts posteriores al informe se deben contar una vez, aunque aparezcan en dos límites.");
        claude.LatestSample = claude.LatestSample with { At = now };
        if (QuotaDiagnostic.For(claude, "claude", 10080, now, []).Events is { Length: > 0 })
            throw new Exception("La nueva lectura debe limpiar el aviso de prompts pendientes.");
    }

    private static JsonElement Report(params object[] windows) => JsonSerializer.SerializeToElement(new
    {
        periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy = windows } }
    });
}

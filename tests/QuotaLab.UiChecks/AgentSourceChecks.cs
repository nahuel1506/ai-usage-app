using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Settings;

internal static class AgentSourceChecks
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
            state.LatestSample = new(now, JsonSerializer.SerializeToElement(new
            {
                accountScope = "demo", quota = new { windows = new[] {
                    new { pool = "codex", minutes = 10080, usedPercent = 0, resetsAt = now.AddDays(3) } } }
            }), false, state.Kind);
            state.CurrentAnalytics = JsonSerializer.Deserialize<JsonElement>("""
                {"periods":{"30d":{"observedSessions":4,
                  "apiCost":{"pricedRequests":984,"totalRequests":1000,"missingReasons":["unpriced-model"]},
                  "byModelEffort":[{"model":"gpt-ejemplo","tokens":22,"usd":null},{"model":"gpt-ejemplo","tokens":10,"usd":null}]}}}
                """);
            var row = AgentSourceRow.For(state, now);
            if (row.Quota.Label != "Disponible" || row.Chats.Label != "Al día" || row.Pricing.Label != "98,4 %" ||
                !row.Title.Contains("16 llamadas") || row.MissingModels != "gpt-ejemplo")
                throw new Exception("Agentes debe distinguir las lecturas de cuota, chats y llamadas sin equivalente de API.");
            var stale = AgentSourceRow.For(state, now.AddHours(1));
            if (stale.Quota.Label == "Disponible" || stale.Chats.Label != "Al día")
                throw new Exception("Una cuota anterior no invalida la lectura de chats.");

            ShellChecks.Navigate(window, "SettingsNav");
            var settings = (SettingsView)window.SettingsOverlay.Child;
            settings.AgentsTab.IsSelected = true;
            var view = settings.AgentInfo;
            foreach (var width in new[] { 1240, 840 })
            {
                Program.Layout(settings, width, 730);
                if (view.Sources.Items.Count != 3 || view.Sources.SelectedItem is not AgentSourceRow { Provider: ProviderKind.Codex } ||
                    view.Diagnostics.Child is null || view.RefreshPricing.Visibility != Visibility.Visible ||
                    !Program.Descendants<TextBlock>(view).Any(t => t.Text.Contains("16 llamadas")))
                    throw new Exception("Agentes debe mostrar las tres fuentes y un único detalle contextual.");
                var amounts = Program.Descendants<TextBlock>(view.Sources).Where(t => t.Text == "98,4 %").ToArray();
                if (amounts.Length != 1 || amounts[0].ActualWidth < 34)
                    throw new Exception("La cobertura de precios debe caber también con la ventana angosta.");
            }
            view.Sources.SelectedIndex = 2;
            Program.Layout(settings, 840, 730);
            if (view.Sources.SelectedItem is not AgentSourceRow { Provider: ProviderKind.ClaudeCode } ||
                Program.Descendants<TextBlock>(view).Any(t => t.Text.Contains("16 llamadas")) ||
                !Program.Descendants<Button>(view.Diagnostics).Any())
                throw new Exception("Cambiar de agente debe cambiar también sus diagnósticos y acciones.");
            state.CurrentAnalytics = JsonSerializer.Deserialize<JsonElement>("""
                {"periods":{"30d":{"observedSessions":1,"apiCost":{"pricedRequests":0,"totalRequests":1,"missingReasons":["missing-usage"]}}}}
                """);
            var noUsage = AgentSourceRow.For(state, now);
            if (noUsage.Pricing.Label != "0 %" || !noUsage.Message.Contains("tokens") || noUsage.MissingModels.Length > 0 ||
                noUsage.Title.Contains("sin precio"))
                throw new Exception("La falta de tokens debe diferenciarse de la falta de precio.");
            state.CurrentAnalytics = JsonSerializer.Deserialize<JsonElement>("""
                {"periods":{"30d":{"observedSessions":1,"apiCost":{"pricedRequests":1,"totalRequests":1}}}}
                """);
            var one = AgentSourceRow.For(state, now);
            if (one.Pricing.Label != "100 %" || !one.Message.Contains("1 llamada") || one.Message.Contains("las 1 llamada"))
                throw new Exception("La cobertura completa de una llamada debe describirse en singular.");
            state.CurrentAnalytics = JsonSerializer.Deserialize<JsonElement>("""{"periods":{"30d":{}}}""");
            if (AgentSourceRow.For(state, now).Chats.Complete == true)
                throw new Exception("Un informe sin recuento de sesiones no permite afirmar que el historial esté al día.");
            state.CurrentAnalytics = default;
            state.AccountScope = "otra";
            var empty = AgentSourceRow.For(state, now);
            if (empty.Pricing.Label != "—" || empty.LastRead != "—" || empty.Quota.Label == "Disponible")
                throw new Exception("Sin actividad no corresponde indicar cobertura cero ni conservar la cuota de otra cuenta.");
        }
        finally { window.Close(); }
        Console.WriteLine("OK · Agentes, estado de las fuentes, selección y cobertura de precios");
    }
}

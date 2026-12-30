using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Views.Activity;

internal static class UnusualPromptChecks
{
    internal static void Run()
    {
        var modal = new PromptDetailModalView();
        modal.SetExpanded(false);
        var panel = modal.PromptConsumption;
        var item = JsonSerializer.SerializeToElement(new
        {
            reference = "one", statusWeek = "observed", dropWeek = 3.6,
            status5h = "observed", drop5h = 1.5, steps = 84, durationMs = 1680000, tokens = 5840000,
        });
        var prompt = new ActivityMoment(item, default, 0, true).ToRow(true);
        var turn = JsonSerializer.SerializeToElement(new
        {
            reference = "one", kind = "question", observedRequests = 84, activity = new[] { new { kind = "main" } },
            quota = new object[]
            {
                new { minutes = 10080, status = "observed", deltaPp = 3.6,
                    comparison = new { samples = 24, medianPp = .9, p90Pp = 1.4, unusual = true,
                        activity = new { agents = 1, calls = 23, tokens = 1480000, durationMs = 480000, apiUsd = 3.5 } } },
                new { minutes = 300, status = "observed", deltaPp = 1.5, comparison = new { samples = 4 } }
            }
        });
        modal.ShowSummary(new(prompt, new(true, true), null));
        modal.ModeChanged += () =>
        {
            if (modal.Expanded) panel.Controller.Render(turn, prompt, "codex", "account");
        };
        Program.Layout(modal, 360, 550);
        var compare = Program.Descendants<Button>(modal.Summary).SingleOrDefault(b => Equals(b.Content, "Comparar consumo"))
            ?? throw new Exception("El resumen necesita un acceso a la comparación de consumo.");
        if (!compare.IsEnabled || compare.Visibility != Visibility.Visible || compare.ActualWidth < 90)
            throw new Exception("El acceso al historial de consumo debe estar disponible en el resumen compacto.");
        Program.ClickAndLayout(modal, compare);
        if (!modal.Expanded || !panel.Activity.IsExpanded || panel.Visibility != Visibility.Visible)
            throw new Exception("Comparar consumo debe mostrar el desglose en el mismo detalle ampliado del prompt.");
        foreach (var width in new[] { 360, 960 })
        {
            Program.Layout(modal, width, 740);
            if (panel.Visibility != Visibility.Visible || panel.Verdict.Text != "Consumo inusual" ||
                !panel.Reason.Text.Contains("4 veces") || !panel.Reason.Text.Contains("24") ||
                panel.PromptAmount.Text != "3,6 %" || panel.MedianAmount.Text != "0,9 %" ||
                panel.MedianBar.Value * 4 != panel.PromptBar.Value || panel.MedianBar.ActualWidth < 20)
                throw new Exception("Datos técnicos debe comparar el prompt con su propia referencia semanal.");
        }
        Program.ClickAndLayout(modal, panel.How);
        panel.Activity.IsExpanded = true;
        Program.Layout(modal, 360, 740);
        if (panel.Rule.Visibility != Visibility.Visible || !panel.Rule.Text.Contains("1,4 %") ||
            !Program.Descendants<TextBlock>(panel.Activity).Any(t => t.Text == "23"))
            throw new Exception("La explicación y las medianas deben poder consultarse en el mismo detalle.");
        Program.ClickAndLayout(modal, modal.ToggleDetails);
        if (modal.Expanded || (modal.Summary.DataContext as PromptInspection)?.Key != prompt.Key)
            throw new Exception("Ver resumen debe regresar al mismo prompt.");
        Program.ClickAndLayout(modal, modal.ToggleDetails);

        panel.Controller.Unavailable("Reanudá el monitor para cargar el turno completo.");
        if (panel.Visibility != Visibility.Visible || !panel.Reason.Text.Contains("Reanudá") ||
            panel.Verdict.Text == "Consumo inusual" || panel.Bars.Visibility == Visibility.Visible ||
            panel.Activity.Visibility == Visibility.Visible || panel.Rule.Visibility == Visibility.Visible)
            throw new Exception("El monitor pausado debe explicar por qué no se puede comparar sin dejar datos anteriores.");
        panel.Controller.Render(turn, prompt, "codex", "account");
        if (panel.Activity.Visibility != Visibility.Visible || !panel.Activity.IsExpanded || panel.Bars.Visibility != Visibility.Visible)
            throw new Exception("La actividad solicitada debe verse cuando llega el detalle completo.");

        modal.ResetDetail();
        panel.Controller.Render(turn, prompt with { Weekly = false }, "codex", "account");
        if (panel.Verdict.Text != "Pocas mediciones" || !panel.Reason.Text.Contains("4 de las 12") ||
            panel.Bars.Visibility == Visibility.Visible || panel.Activity.IsExpanded || panel.Rule.Visibility == Visibility.Visible)
            throw new Exception("La ventana de cinco horas no puede reutilizar el análisis semanal.");

        var shared = prompt with { WeeklyQuota = new(null, QuotaLab.Core.Models.ActivityReading.Shared, "",
            Estimate: new(1.8, false, 0, 0, null)) };
        panel.Controller.Render(turn, shared, "codex", "account");
        if (panel.Verdict.Text != "Estimación compartida" || panel.Bars.Visibility == Visibility.Visible)
            throw new Exception("Una cuota estimada no puede producir un aviso.");
        panel.Controller.Render(turn, prompt with { WeeklyQuota = prompt.WeeklyQuota with { Value = 1.2 } }, "codex", "account");
        if (panel.Verdict.Text == "Consumo inusual")
            throw new Exception("Una parte del turno no puede compararse con el turno entero.");
        panel.Controller.Render(turn, prompt, "codex", null);
        if (panel.Verdict.Text == "Consumo inusual")
            throw new Exception("El análisis necesita una cuenta identificada.");
        panel.Controller.Render(default, prompt, "codex", "account");
        if (panel.Visibility != Visibility.Collapsed)
            throw new Exception("No debe quedar visible el análisis anterior mientras llega otro detalle.");
    }
}

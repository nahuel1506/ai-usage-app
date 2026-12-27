using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Shell;

internal static class MiniViewChecks
{
    internal static void Run()
    {
        var now = DateTimeOffset.UtcNow;
        var reset = now.AddDays(3);
        var week = new { minutes = 10080, pool = "codex", usedPercent = 62, resetsAt = reset };
        var block = new { minutes = 300, pool = "codex", usedPercent = 36, resetsAt = now.AddMinutes(2) };
        var state = new ProviderState(ProviderKind.Codex)
        {
            Detected = true, LatestSucceeded = true, AccountScope = "demo",
            AvailableSessions = [new("a", "Nombre privado", now.AddMinutes(-3), false, "p", false)]
        };
        QuotaSample Sample(params object[] windows) => new(now,
            JsonSerializer.SerializeToElement(new { accountScope = "demo", quota = new { windows } }), false, state.Kind);
        var projects = new[] { new { project = "Proyecto privado", chats = new[] { new { session = "a", title = "Nombre privado",
            items = new[] { new { reference = "p2", at = now.AddMinutes(-3), durationMs = 120000, preview = "Contenido privado",
                statusWeek = "shared", estimatedWeekPp = 1.2, status5h = "observed", drop5h = 4 } } } } } };
        state.CurrentAnalytics = JsonSerializer.SerializeToElement(new {
            periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy = new[] {
                new { pool = "codex", minutes = 10080, windowId = "w", startsAt = now.AddDays(-4), endsAt = reset,
                    resetsAt = reset, hasOfficialWeek = true, active = true, weeklyProjects = projects,
                    blocks5h = new[] { new { pool = "codex", minutes = 300, windowId = "b",
                        startsAt = block.resetsAt.AddHours(-5), endsAt = block.resetsAt,
                        resetsAt = block.resetsAt, active = true, projects } } }
            } } }
        });
        state.LatestSample = Sample(week);
        var view = new MiniViewWindow();
        try
        {
            MiniViewData Render(DateTimeOffset at)
            {
                var data = MiniViewData.For(state, null, "Codex", at);
                view.Render(data, allowPrompt: true, multipleAccounts: true);
                Program.Layout(view.Root, view.Width, view.Height);
                if (Program.Descendants<TextBlock>(view.Root).Any(t => t.Text.Contains("privado")))
                    throw new Exception("La minivista debe ocultar el texto y los nombres privados.");
                return data;
            }
            var single = Render(now);
            if (single.Short is not null || single.Week?.Text != "38 %" || single.Prompt?.PromptKey != "p2" ||
                single.Prompt.Prompt.Text != "≈ 1,2 %" || single.Prompt.DurationMs != 120000 ||
                !view.LastPrompt.IsEnabled || view.WeekMeter.ActualWidth < 290)
                throw new Exception("Solo semanal debe ocupar todo el ancho y vincular la estimación de ese prompt.");

            state.LatestSample = Sample(week, block);
            var both = Render(now);
            if (both.Short?.Text != "64 %" || both.Week?.Text != "38 %" || view.WeekMeter.ActualWidth > 175 ||
                !both.Fresh || both.NextChange != block.resetsAt && both.NextChange != state.NextBalanceExpiry(null, now))
                throw new Exception("La minivista debe usar el saldo disponible y programar el vencimiento real.");
            MiniViewData? opened = null;
            view.PromptRequested += data => opened = data;
            Program.ClickAndLayout(view.Root, view.LastPrompt);
            if (opened is not { Minutes: 300, Prompt: { Session: "a", PromptKey: "p2", Prompt.Text: "4 %" } })
                throw new Exception("El acceso al último prompt debe conservar la ventana y la referencia de la lectura mostrada.");
            state.QuotaRevision++;
            var pending = Render(now);
            if (pending.Prompt is not null || view.LastPrompt.IsEnabled || !pending.PromptInfo.StartsWith("Actualizando"))
                throw new Exception("La minivista debe distinguir un informe en proceso de una cuenta sin actividad.");
            state.AnalyticsRevision = state.QuotaRevision;
            Render(now);
            Program.ClickAndLayout(view.Root, view.PinButton);
            if (!view.Topmost) throw new Exception("Fijar debe activar Siempre visible.");
            Program.ClickAndLayout(view.Root, view.CompactButton);
            if (view.Height > 80 || view.LastPrompt.IsVisible || view.CompactStrip.Visibility != Visibility.Visible)
                throw new Exception("La minivista compacta debe conservar sólo los saldos.");
            Program.ClickAndLayout(view.Root, view.ExpandButton);
            if (view.Height < 300 || view.LastPrompt.Visibility != Visibility.Visible)
                throw new Exception("Expandir debe restaurar el último prompt.");
            var stale = Render(now.AddHours(3));
            if (stale.Fresh || stale.Short?.Measured == true || stale.Week?.Text != "38 %" ||
                stale.Minutes != 10080 || stale.Prompt?.Prompt.Text != "≈ 1,2 %")
                throw new Exception("No se puede presentar una lectura anterior como saldo vigente después de reiniciar.");
            state.AccountScope = "otra";
            var other = Render(now);
            if (other.Prompt is not null || other.Week?.Measured == true || view.LastPrompt.IsEnabled ||
                !other.PromptInfo.Contains("lectura"))
                throw new Exception("La minivista no debe mezclar cuentas.");
            CheckResize(view, both);
        }
        finally { view.Close(); }

        // Change the file length so reopening has to read the saved sizes from disk.
        File.AppendAllText(AppSettings.FilePath, " ");
        var reopened = new MiniViewWindow();
        try
        {
            if (reopened.Width != 462 || reopened.Height != 358)
                throw new Exception("Cerrar compactada no debe reemplazar las dimensiones de la vista completa.");
            Program.ClickAndLayout(reopened.Root, reopened.CompactButton);
            if (reopened.Width != 316 || reopened.Height != 70)
                throw new Exception("La minivista compacta debe recordar sus propias dimensiones.");
        }
        finally { reopened.Close(); }
    }

    private static void CheckResize(MiniViewWindow view, MiniViewData both)
    {
        if (view.ResizeMode is not (ResizeMode.CanResize or ResizeMode.CanResizeWithGrip) ||
            WindowChrome.GetWindowChrome(view)?.ResizeBorderThickness is not { Left: > 0, Right: > 0, Top: > 0, Bottom: > 0 })
            throw new Exception("La minivista debe permitir redimensionar desde los cuatro bordes.");
        if (view.MinWidth is <= 0 or >= 386 || view.MinHeight is <= 0 or >= 334)
            throw new Exception("Se debe poder achicar la minivista sin perder los controles.");

        view.Width = view.MinWidth;
        view.Height = view.MinHeight;
        view.Render(both with {
            Label = "Claude / GPT", Reading = "Lectura anterior · 25/12 23:59", CompactReading = "Lectura anterior",
            Short = both.Short! with { Text = "99,99 %" }, Week = both.Week! with { Text = "98,72 %" }
        }, true, true);
        Program.Layout(view.Root, view.Width, view.Height);
        if (view.WeekMeter.ActualWidth < 88 || view.ShortMeter.ActualWidth < 88 ||
            view.LastPrompt.ActualWidth > view.Width || view.LastPrompt.ActualHeight < 40)
            throw new Exception("Al achicar deben seguir visibles ambas cuotas y el último prompt.");

        view.Width = 462;
        view.Height = 358;
        Program.Layout(view.Root, view.Width, view.Height);
        Program.ClickAndLayout(view.Root, view.CompactButton);
        if (view.MinHeight > 70) throw new Exception("El mínimo de la vista completa no debe bloquear la compacta.");
        view.Width = view.MinWidth;
        view.Height = view.MinHeight;
        Program.Layout(view.Root, view.Width, view.Height);
        foreach (var meter in new[] { view.CompactShort, view.CompactWeek })
        {
            var amount = Program.Descendants<TextBlock>(meter).Single(t => t.Text.EndsWith('%'));
            var bounds = amount.TransformToAncestor(meter).TransformBounds(new Rect(amount.RenderSize));
            if (bounds.Width <= 0 || bounds.Left < -1 || bounds.Right > meter.ActualWidth + 1 ||
                bounds.Top < -1 || bounds.Bottom > meter.ActualHeight + 1)
                throw new Exception("El porcentaje compacto debe caber completo incluso con dos decimales.");
        }
        view.Width = 316;
        view.Height = 70;
        Program.Layout(view.Root, view.Width, view.Height);
        Program.ClickAndLayout(view.Root, view.ExpandButton);
        if (view.Width != 462 || view.Height != 358 || !view.Topmost)
            throw new Exception("Expandir debe recuperar el tamaño anterior sin perder la fijación.");
        Program.ClickAndLayout(view.Root, view.CompactButton);
        if (view.Width != 316 || view.Height != 70)
            throw new Exception("Compactar debe restablecer el tamaño elegido para ese modo.");
    }
}

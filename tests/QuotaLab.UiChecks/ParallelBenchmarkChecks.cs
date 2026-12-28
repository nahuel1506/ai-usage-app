using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class ParallelBenchmarkChecks
{
    internal static void Run()
    {
        Task.Run(Scheduling).GetAwaiter().GetResult();
        SharedAccount();
        IndependentWindows();
        InvalidGroups();
        BackgroundChat();
        LiveProgress();
        Console.WriteLine("OK · Ejecuciones simultáneas, cuota de cuenta y reparto opcional por equivalente API");
    }

    private static async Task Scheduling()
    {
        foreach (var limit in new[] { 1, 2, 0 })
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int active = 0, completed = 0;
            var work = BenchmarkParallelism.RunRoundAsync<int>([1, 2, 3], limit, async _ =>
            {
                Interlocked.Increment(ref active);
                await release.Task;
                Interlocked.Decrement(ref active);
                Interlocked.Increment(ref completed);
            }, default);
            var started = active;
            release.SetResult();
            await work;
            if (started != (limit == 0 ? 3 : limit) || completed != 3)
                throw new InvalidOperationException("La ronda no respetó los lugares disponibles.");
        }

        using var stop = new CancellationTokenSource();
        int attempts = 0;
        try
        {
            await BenchmarkParallelism.RunRoundAsync<int>([1, 2, 3], 2, _ =>
            {
                attempts++;
                stop.Cancel();
                return Task.CompletedTask;
            }, stop.Token);
            throw new InvalidOperationException("Se ignoró la cancelación de la ronda.");
        }
        catch (OperationCanceledException) when (attempts == 1) { }
    }

    private static readonly DateTimeOffset Start = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static QuotaSample Sample(int second, double used, string scope = "demo") =>
        new(Start.AddSeconds(second), JsonSerializer.SerializeToElement(new { accountScope = scope,
            quota = new { plan = "Max", windows = new[] {
                new { minutes = 10080, usedPercent = used, pool = "claude", resetsAt = Start.AddDays(3) }
            } }
        }), false, ProviderKind.ClaudeCode);

    private static readonly BenchmarkRunHooks Hooks = new((_, _) => { }, _ => { }, () => { },
        (_, _) => { }, (_, _, _, _) => false, _ => throw new NotSupportedException());

    private static void SharedAccount()
    {
        var session = new ParallelQuotaSession();
        ParallelQuotaSession.Participant Join(int second) =>
            session.Enter(ProviderKind.ClaudeCode, "claude", Sample(second, 20));
        using var a = Join(0);
        using var b = Join(1);
        var first = b.Finish(Sample(3, 22), Hooks);
        var last = a.Finish(Sample(6, 26), Hooks);
        if (first.Week.Shared is not { Total: null } firstGroup ||
            last.Week.Shared is not { Total: 6, Count: 2 } lastGroup || firstGroup.GroupId != lastGroup.GroupId ||
            first.Week.ObservedDrop != null || last.Week.ObservedDrop != null || last.Short.Status != "unavailable")
            throw new InvalidOperationException("Se duplicó la cuota compartida o se inventó una ventana de 5 horas.");
        using var single = Join(10);
        if (single.Finish(Sample(12, 22), Hooks).Week.ObservedDrop != 2)
            throw new InvalidOperationException("Una corrida sin superposición perdió su lectura individual.");

        var stored = JsonSerializer.Deserialize<BenchmarkReading>(JsonSerializer.Serialize(last.Week))!;
        if (BenchmarkQuotaSplit.AccountTotal([first.Week, stored]).ObservedDrop != 6 ||
            BenchmarkQuotaSplit.AccountTotal([stored]).ObservedDrop != null ||
            BenchmarkQuotaSplit.AccountTotal([stored, stored]).ObservedDrop != null)
            throw new InvalidOperationException("El informe de cuenta aceptó un grupo incompleto o sumó el mismo consumo dos veces.");
        BenchmarkQuotaSplit Split(BenchmarkApiCost? bPrice) => new([
            new("a", null, stored, new(1, 2)), new("b", null, first.Week, bPrice)
        ]);
        var split = Split(new(3, 4));
        if (!split.CanEstimate || split.Get("a", true) != 1.5 || split.Get("b", true) != 4.5 ||
            split.Get("b", false) != null || Split(null).CanEstimate || Split(new(0, 0)).CanEstimate)
            throw new InvalidOperationException("El reparto requiere todos los importes API y debe conservar la cuota observada.");
        var run = new BenchmarkRun("task", true, new(Start, Start.AddMinutes(1), "ClaudeCode", "Max", "claude",
            "opus", "high", 60000, 2, first.Short, stored), null, RunId: "test-parallel");
        if (BenchmarkStore.AnonymizeForSharing(run).Attempt.Week.Shared != null)
            throw new InvalidOperationException("Se exportó la cuota de otras ejecuciones de la misma cuenta.");
        Report(run, first.Week);
        ProjectReport(stored, first.Week);
    }

    private static void Report(BenchmarkRun run, BenchmarkReading first)
    {
        var a = run with { Trial = new(0, 1, 1, false), RunId = "a" };
        var b = run with { Trial = new(1, 1, 1, false), RunId = "b", Attempt = run.Attempt with { Week = first, Model = "sonnet" } };
        var report = new BenchmarkBatchReport();
        report.Show([a, b], new Dictionary<string, BenchmarkApiCost>());
        bool Shows(FrameworkElement parent, string text)
        {
            Program.Layout(report, 920, 620);
            return Program.Descendants<TextBlock>(parent).Any(t => t.Text.Contains(text, StringComparison.Ordinal));
        }
        if (!Shows(report.AccountTotals, "6 %") || report.QuotaNotice.Toggle.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Sin precios se debe ver solo la cuota conjunta.");
        report.RenderPrices(new Dictionary<string, BenchmarkApiCost> { ["a"] = new(1, 1), ["b"] = new(3, 3) });
        if (report.QuotaNotice.Toggle.Visibility != Visibility.Visible || Shows(report.Models, "≈"))
            throw new InvalidOperationException("El reparto debe ser opcional al llegar los precios.");
        report.QuotaNotice.Toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!Shows(report.Models, "≈ 1,5 %") || !Shows(report.Models, "≈ 4,5 %") ||
            report.Runs.Any(r => r.Attempt.Week.ObservedDrop != null))
            throw new InvalidOperationException("El reparto no se distinguió de una lectura real.");
        report.QuotaNotice.Toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Shows(report.Models, "≈")) throw new InvalidOperationException("No se ocultaron las estimaciones.");
        report.Clear();
        if (report.QuotaNotice.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Quedó la cuenta de la tanda anterior.");
    }

    private static void InvalidGroups()
    {
        foreach (var condition in new[] { "scope", "cancel", "external", "missing", "reset" })
        {
            var session = new ParallelQuotaSession();
            using var a = session.Enter(ProviderKind.ClaudeCode, "claude", Sample(0, 20));
            var other = condition == "missing" ? null : Sample(1, 20, condition == "scope" ? "other" : "demo");
            using var b = session.Enter(ProviderKind.ClaudeCode, "claude", other);
            if (condition == "cancel") b.Dispose();
            else b.Finish(Sample(2, condition == "reset" ? 1 : 22), Hooks);
            var result = a.Finish(Sample(3, 25), Hooks with { HasConcurrentActivity = (_, _, _, _) => condition == "external" });
            if (result.Week.ObservedDrop != null || result.Week.Shared?.Total != null)
                throw new InvalidOperationException("Se atribuyó una ventana inválida a los modelos · " + condition);
        }
    }

    private static void IndependentWindows()
    {
        QuotaSample Both(int second, double shortUsed, double weekUsed) =>
            new(Start.AddSeconds(second), JsonSerializer.SerializeToElement(new { accountScope = "demo",
                quota = new { plan = "Max", windows = new[] {
                    new { minutes = 300, usedPercent = shortUsed, pool = "claude", resetsAt = Start.AddHours(3) },
                    new { minutes = 10080, usedPercent = weekUsed, pool = "claude", resetsAt = Start.AddDays(3) }
                } }
            }), false, ProviderKind.ClaudeCode);

        var session = new ParallelQuotaSession();
        using var a = session.Enter(ProviderKind.ClaudeCode, "claude", Both(0, 20, 1));
        using var b = session.Enter(ProviderKind.ClaudeCode, "claude", Both(1, 20, 1));
        var first = a.Finish(Both(3, 25, 3), Hooks, Start, Start.AddSeconds(2));
        using var c = session.Enter(ProviderKind.ClaudeCode, "claude", Both(4, 21, 4));
        var second = b.Finish(Both(5, 25, 5), Hooks);
        var last = c.Finish(Both(7, 30, 8), Hooks, Start.AddSeconds(4), Start.AddSeconds(6));
        if (last.Short.Shared?.Total != null || last.Week.Shared is not { Count: 3, Total: 7 } group ||
            first.Week.Shared?.GroupId != group.GroupId || second.Week.Shared?.GroupId != group.GroupId)
            throw new InvalidOperationException("Una caída en 5 h no debe invalidar la semana ni separar ejecuciones unidas por una tercera.");

        using var d = session.Enter(ProviderKind.ClaudeCode, "claude", Both(10, 32, 8));
        using var e = session.Enter(ProviderKind.ClaudeCode, "claude", Both(11, 32, 8));
        var previous = d.Finish(Both(12, 32, 9), Hooks);
        var end = e.Finish(Both(13, 36, 10), Hooks);
        if (end.Short.Shared?.Total != 4 || end.Week.Shared?.Total != 2 ||
            BenchmarkQuotaSplit.AccountTotal([first.Week, second.Week, last.Week, previous.Week, end.Week]).ObservedDrop != 9)
            throw new InvalidOperationException("No se midieron y sumaron los intervalos independientes de cada ventana.");

        using var f = session.Enter(ProviderKind.ClaudeCode, "claude", Sample(0, 10));
        using var g = session.Enter(ProviderKind.ClaudeCode, "claude", Sample(0, 10));
        var send = Start.AddMinutes(30);
        f.Finish(Sample(1810, 15), Hooks, send, send.AddSeconds(9));
        if (g.Finish(Sample(1810, 15), Hooks, send, send.AddSeconds(9)).Week.Shared?.Total != null)
            throw new InvalidOperationException("Se repartió actividad de media hora antes de comenzar la ronda.");
    }

    private static void LiveProgress()
    {
        var view = new LabView();
        var spec = new LabSpec { Candidates = [new("Claude", "opus", "high"), new("Claude", "sonnet", "high")],
            Rounds = 2, Parallelism = 2 };
        var tracker = new LabRunTracker(view, spec);
        tracker.Track(new("Preparando", "A", "Copia A"));
        tracker.Track(new("Preparando", "B", "Copia B"));
        tracker.Track(new("En curso", "A", "Copia A"));
        if (view.Busy.Maximum != 4 || !view.RunSummary.Text.Contains("2 en curso"))
            throw new InvalidOperationException("Se contaron mensajes en vez de ejecuciones activas.");
        tracker.Track(new("Terminó", "B", "Copia B", Finished: true));
        if (view.Busy.Value != 1 || !view.RunSummary.Text.Contains("1 en curso"))
            throw new InvalidOperationException("El avance debe respetar el orden real de finalización.");
    }

    private static void ProjectReport(BenchmarkReading a, BenchmarkReading b)
    {
        var view = new LabResultsView();
        var controller = new LabResultsController(view);
        var results = new LabResult[]
        {
            new() { Slot = "A", WeekReading = a, Candidate = new("Claude", "opus", "high") },
            new() { Slot = "B", WeekReading = b, Candidate = new("Claude", "sonnet", "medium") },
        };
        void Show(bool blind)
        {
            controller.ShowExperiment(new LabService(null!), new()
            {
                Spec = new() { Source = "Proyecto", Blind = blind, Prompt = "Compará", Parallelism = 2 },
                Results = results, Status = "Finalizado"
            }, _ => { }, () => { });
            Program.Layout(view, 980, 700);
        }
        string Read(object item) => (string)item.GetType().GetProperty("Week")!.GetValue(item)!;
        Show(false);
        if (view.QuotaNotice.Visibility != Visibility.Visible || view.ShortHeader.Visibility != Visibility.Collapsed ||
            Read(view.ProviderTotals.Items[0]) != "6 %" ||
            Read(view.Proposals.Items[0]) != "Compartida")
            throw new InvalidOperationException("El resultado del proyecto debe distinguir la cuenta de cada copia.");
        view.QuotaNotice.Update([new("A", null, a, new(1, 1)), new("B", null, b, new(2, 2))]);
        view.QuotaNotice.Toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Read(view.Proposals.Items[0]) != "≈ 2 %" || Read(view.Proposals.Items[1]) != "≈ 4 %")
            throw new InvalidOperationException("El reparto debe seguir a cada copia.");
        Show(true);
        if (view.QuotaNotice.Visibility != Visibility.Collapsed || view.ProviderTotals.Items.Count != 0 ||
            Read(view.Proposals.Items[0]) != "")
            throw new InvalidOperationException("La cuota compartida puede revelar el modelo antes de votar.");
    }

    private static void BackgroundChat()
    {
        var projects = new[] { new { chats = new[] { new { items = new[] { new { at = Start, durationMs = 3000 } } } } } };
        foreach (var week in new object[] { new { pool = "gemini", directProjects = projects },
            new { pool = "gemini", blocks5h = new[] { new { projects } } } })
        {
            var analytics = JsonSerializer.SerializeToElement(new { periods = new Dictionary<string, object>
                { ["30d"] = new { quotaHierarchy = new[] { week } } } });
            bool Overlap(string pool, int from) =>
                BenchmarkQuota.HasLocalActivity(default, analytics, pool, Start.AddSeconds(from), Start.AddMinutes(1));
            if (!Overlap("gemini", 2) || Overlap("gemini", 3) || Overlap("claude_gpt", 2))
                throw new InvalidOperationException("La estimación debe excluir actividad de otros chats solo dentro del mismo grupo.");
        }
    }
}

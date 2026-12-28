using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class LabConversationChecks
{
    internal static void Run()
    {
        CheckRounds();
        Task.Run(CheckParallelismAsync).GetAwaiter().GetResult();
        var spec = new LabSpec { Source = "Proyecto", Prompt = "Corregí los totales", CommonRules = ["Usá .NET"], Blind = false };
        var first = new LabMessage("assistant", "Compilando", DateTimeOffset.Now);
        var second = new LabMessage("warning", "Permiso denegado", DateTimeOffset.Now);
        var live = new LabConversationView();
        live.Begin(spec.Message, spec.Blind);
        var a = LabConversationEntry.From(first);
        var b = LabConversationEntry.From(second);
        live.Append("A", "Copia A", a);
        live.Append("B", "Copia B", b);
        Program.Layout(live, 660, 430);
        if (live.Copies.SelectedIndex != 1 || live.Messages.Items.Count != 1 || !live.Messages.Items.Contains(b))
            throw new Exception("La vista en vivo debe seguir la copia actual sin mezclar mensajes.");
        live.Copies.SelectedIndex = 0;
        live.Append("B", "Copia B", a);
        if (live.Messages.Items.Count != 1 || !live.Messages.Items.Contains(a))
            throw new Exception("Consultar una copia anterior no debe interrumpirse al recibir otro mensaje.");
        live.Append("A", "Copia A", b);
        live.Append("C", "Copia C", a);
        live.Append("B", "Copia B", b);
        if (live.Copies.Items.Count != 3 || live.Copies.SelectedIndex != 0 ||
            !live.Messages.Items.Cast<LabConversationEntry>().SequenceEqual([a, b]))
            throw new Exception("Los mensajes intercalados deben conservar la selección y una conversación por copia.");
        live.Copies.SelectedIndex = 1;
        if (!live.Messages.Items.Cast<LabConversationEntry>().SequenceEqual([b, a, b]))
            throw new Exception("Se mezclaron o se perdieron mensajes de la copia B.");
        live.Begin(spec.Message, true);
        live.Append("A", "Copia A", a);
        if (live.Messages.Items.Count != 0 || live.Copies.Items.Count != 0)
            throw new Exception("Una comparación a ciegas no puede revelar mensajes ni nombres.");

        var view = new LabResultsView();
        var controller = new LabResultsController(view);
        var layer = new ActivityDialogLayer();
        layer.Children.Add(view);
        var copy = new LabResult { Slot = "A", Candidate = new("Claude", "sonnet", "medium"), Conversation = [first, second] };
        void Show(LabSpec settings, LabResult result)
        {
            var stored = JsonSerializer.Serialize(new LabExperiment { Spec = settings, Results = [result], Status = "Finalizado" }, LabWorker.Json);
            controller.ShowExperiment(new LabService(null!), JsonSerializer.Deserialize<LabExperiment>(stored, LabWorker.Json)!,
                _ => { }, () => { });
            Program.Layout(layer, 940, 670);
        }
        Button Conversation() => Program.Descendants<Button>(view.Proposals).Single(b => b.Name == "ShowConversation");
        Show(spec, copy);
        if (Conversation().Visibility != Visibility.Visible ||
            !Program.Descendants<Button>(view.Proposals).Any(b => b.Name == "OpenCopyFolder" && b.Visibility == Visibility.Visible))
            throw new Exception("La copia necesita acceso a su carpeta y a la conversación.");
        Conversation().RaiseEvent(new(Button.ClickEvent));
        Program.Layout(layer, 940, 670);
        if (layer.CurrentContent is not LabConversationView dialog || dialog.Messages.Items.Count != 2 ||
            !dialog.Instructions.Text.Contains(spec.Prompt) || !dialog.Instructions.Text.Contains("Usá .NET"))
            throw new Exception("Faltan mensajes o reglas en la conversación guardada.");
        layer.Close();
        var detail = Program.Descendants<Button>(view.Proposals).Single(b => b.Name == "TryCopy");
        detail.RaiseEvent(new(Button.ClickEvent));
        Program.Layout(layer, 940, 670);
        if (!Program.Descendants<Button>(layer.CurrentContent!).Any(b => b.Name == "TerminalButton" && b.Visibility == Visibility.Visible))
            throw new Exception("El detalle debe permitir abrir una terminal en la copia.");
        var folder = @"C:\Pruebas de A & B\A";
        var command = LabExternalWindows.CopyTerminal(folder);
        if (command.WorkingDirectory != folder || command.Arguments != "/d" || command.ArgumentList.Count != 0 ||
            !command.FileName.Equals(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), StringComparison.OrdinalIgnoreCase))
            throw new Exception("La terminal debe abrir en la copia sin interpolar rutas ni ejecutar comandos.");
        layer.Close();
        Show(spec with { Blind = true }, copy);
        if (Conversation().Visibility != Visibility.Collapsed)
            throw new Exception("La conversación se revela recién después del voto.");
        Show(spec, JsonSerializer.Deserialize<LabResult>("""{"slot":"A"}""", LabWorker.Json)!);
        if (Conversation().Visibility != Visibility.Collapsed)
            throw new Exception("Las entregas anteriores no tienen registro de conversación.");
        Console.WriteLine("OK · Conversaciones en vivo, copias independientes, voto a ciegas e historial de Mi proyecto");
    }

    private static void CheckRounds()
    {
        var legacy = JsonSerializer.Deserialize<LabExperiment>(
            """{"spec":{"candidates":[{"provider":"Claude","model":"uno","effort":""}]},"results":[{"slot":"A"}]}""", LabWorker.Json)!;
        if (legacy.Spec.Rounds != 1 || legacy.Spec.Parallelism != 1 || legacy.Results.Single().Round != 1 ||
            LabService.PlanAttempts(legacy.Spec).Single().Label.Contains("Ronda") || BenchmarkSlot.RoundLabel("A", 1, 1) != "A")
            throw new Exception("Las pruebas anteriores deben conservar su única ronda.");

        var spec = legacy.Spec with { Rounds = 14, Blind = false, Candidates = [legacy.Spec.Candidates[0], new("Claude", "dos", "")] };
        var plan = LabService.PlanAttempts(spec).ToArray();
        if (plan.Length != 28 || spec.AttemptCount != 28 || spec.Candidates.Length != 2 ||
            !plan.Select(p => p.Slot).SequenceEqual([.."ABCDEFGHIJKLMNOPQRSTUVWXYZ".Select(c => c.ToString()), "27", "28"]) ||
            !plan.Select(p => BenchmarkSlot.Number(p.Slot)).SequenceEqual(Enumerable.Range(1, 28)) ||
            BenchmarkSlot.RoundLabel(plan[26].Slot, plan[26].Round, spec.Rounds) != "27 · Ronda 14/14" ||
            plan.Where((p, i) => p.Index != i % 2 || p.Round != i / 2 + 1 || !p.Label.Contains($"Ronda {i / 2 + 1} de 14")).Any())
            throw new Exception("Cada ronda debe repetir las configuraciones con copias y progreso propios.");
        var blind = LabService.PlanAttempts(spec with { Blind = true }).ToArray();
        if (!blind.Select(p => p.Slot).SequenceEqual(plan.Select(p => p.Slot)) ||
            blind.Chunk(2).Any(pair => !pair.Select(p => p.Index).Order().SequenceEqual([0, 1])) ||
            blind.Any(p => p.Label.Contains("uno") || p.Label.Contains("dos")))
            throw new Exception("Una ronda a ciegas debe incluir todos los candidatos sin identificar los modelos.");

        var maximum = legacy.Spec with { Rounds = int.MaxValue };
        if (LabService.PlanAttempts(maximum).Take(2).Last() is not { Slot: "B", Round: 2, Index: 0 })
            throw new Exception("El plan debe generar cada copia a medida que se ejecuta.");
        foreach (var invalid in new[] { spec with { Candidates = [] }, spec with { Rounds = 0 }, spec with { Parallelism = -1 },
                     spec with { Rounds = -1 }, spec with { Rounds = int.MaxValue } })
        {
            try { _ = LabService.PlanAttempts(invalid).FirstOrDefault(); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("El laboratorio aceptó un total de copias inválido.");
        }
        var shared = new BenchmarkSharedQuota("grupo", 2, 3.5);
        var saved = JsonSerializer.Serialize(new LabExperiment
        {
            Spec = spec with { Parallelism = 0 },
            Results = [new() { Slot = "27", Round = 14, Candidate = spec.Candidates[0],
                WeekReading = new("shared", null, null, null, null) { Shared = shared } }]
        }, LabWorker.Json);
        var restored = JsonSerializer.Deserialize<LabExperiment>(saved, LabWorker.Json)!;
        if (restored.Spec is not { Rounds: 14, Candidates.Length: 2, Parallelism: 0 } || restored.Results is not [{ Round: 14, Slot: "27" }])
            throw new Exception("El historial debe recuperar la ronda de cada copia y la selección original.");
        if (restored.Results[0].WeekReading?.Shared != shared)
            throw new Exception("El historial debe conservar el grupo, la cantidad y el consumo compartido.");
    }

    private static async Task CheckParallelismAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var candidate = new LabCandidate("Claude", "uno", "");
        foreach (var (limit, width) in new[] { (1, 1), (2, 2), (0, 3), (int.MaxValue, 3) })
        {
            var spec = new LabSpec { Rounds = 2, Parallelism = limit, Candidates = [candidate, candidate, candidate] };
            var started = Enumerable.Range(0, 6).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var freeSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var run = LabService.RunAttemptsAsync(spec, async attempt =>
            {
                var index = BenchmarkSlot.Number(attempt.Slot) - 1;
                if (attempt.Round == 2 && !release.Task.IsCompleted)
                    throw new Exception("La segunda ronda empezó antes de terminar la primera.");
                started[index].SetResult();
                if (index == 1) await freeSecond.Task.WaitAsync(timeout.Token);
                else await release.Task.WaitAsync(timeout.Token);
            }, timeout.Token);
            await started[width - 1].Task.WaitAsync(timeout.Token);
            if (started[width].Task.IsCompleted) throw new Exception("Se superó el límite de copias activas.");
            freeSecond.SetResult();
            if (limit == 2) await started[2].Task.WaitAsync(timeout.Token);
            release.SetResult();
            await run.WaitAsync(timeout.Token);
            if (started.Any(s => !s.Task.IsCompleted)) throw new Exception("Se omitieron copias al ejecutar las rondas.");
        }
    }
}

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
}

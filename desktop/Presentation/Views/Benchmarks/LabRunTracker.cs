using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class LabRunTracker
{
    private readonly LabView view;
    private readonly HashSet<string> activeCopies = [];
    private readonly string executionMode;

    internal LabRunTracker(LabView view, LabSpec spec)
    {
        this.view = view;
        view.RunningName.Text = spec.Name;
        view.Conversation.Begin(spec.Message, spec.Blind);
        view.Busy.Maximum = spec.AttemptCount;
        view.Busy.Value = 0;
        view.Busy.IsIndeterminate = true;
        executionMode = BenchmarkExecutionPicker.Summary(spec.Parallelism, spec.Candidates.Length);
        if (spec.Candidates.Length > 1 && spec.Parallelism != 1) executionMode = "En paralelo · " + executionMode;
        Track(new("Preparando las copias del proyecto…"));
    }

    internal void Track(LabRunUpdate update)
    {
        if (update.Slot.Length != 0)
        {
            if (update.Finished)
            {
                if (activeCopies.Remove(update.Slot)) view.Busy.Value++;
            }
            else activeCopies.Add(update.Slot);
            view.Busy.IsIndeterminate = view.Busy.Value == 0;
            var entry = update.Message is { } message ? LabConversationEntry.From(message) : null;
            view.Conversation.Append(update.Slot, update.Caption, entry);
        }
        view.RunSummary.Text = $"{executionMode}   ·   {view.Busy.Value} de {view.Busy.Maximum} terminadas   ·   {activeCopies.Count} en curso";
        view.Phase.Text = update.Status;
    }
}

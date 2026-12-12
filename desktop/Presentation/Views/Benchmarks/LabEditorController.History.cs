using System.IO;
using System.Windows;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

// The journal deliberately receives no candidates, file changes, metrics or logs.
internal sealed record LabJournalItem(string Id, string Project, string Name, DateTimeOffset Created,
    string Status, int Proposals, bool AwaitingReview, bool Blind, string? Category = null)
{
    internal static LabJournalItem From(LabExperiment e)
    {
        var project = Path.GetFileName(Path.TrimEndingDirectorySeparator(e.Spec.Source));
        var pending = e.Status != "En curso" && e.Review is null &&
            e.Results.Any(r => r.Slot != "Original" && string.IsNullOrWhiteSpace(r.Error));
        return new(e.Id, project, e.Spec.Name, e.Created, e.Status, e.Spec.Candidates.Length, pending, e.Spec.Blind, e.Spec.Category);
    }
}

internal sealed partial class LabEditorController
{
    private LabJournalItem? runningItem;
    private IReadOnlyList<LabJournalItem>? journal;
    internal event Action? JournalChanged;
    internal event Action<LabSpec>? EditRequested;
    internal event Action<string>? Completed;

    // A truncated export can still be valid JSON with null objects.
    private static bool IsReadable(LabExperiment e) =>
        e.Spec is { Source: not null, Name: not null, Candidates: not null, Criteria: not null }
        && e.Results != null && e.Results.All(r => r is { Slot: not null, Checks: not null, Files: not null }
            && r.Files.All(file => file is { Path: not null, Status: not null, Patch: not null }))
        && e.Review is not { Scores: null };

    internal IReadOnlyList<LabJournalItem> Journal()
    {
        if (journal is not null) return journal;
        try
        {
            var items = service.History().Where(IsReadable).Select(LabJournalItem.From).ToList();
            if (runningItem != null && !items.Any(e => e.Status == "En curso")) items.Insert(0, runningItem);
            return journal = items;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return runningItem == null ? [] : [runningItem];
        }
    }

    private void InvalidateJournal()
    {
        journal = null;
        JournalChanged?.Invoke();
    }

    internal bool OpenExperiment(string id)
    {
        if (results.CurrentId == id) return true;
        var item = service.FindExperiment(id);
        if (item is null || !IsReadable(item) || item.Status == "En curso") return false;
        results.ShowExperiment(service, item, spec => EditRequested?.Invoke(spec), InvalidateJournal);
        return true;
    }

    internal void BeginEditor()
    {
        if (IsRunning) return;
        view.EditorScroll.ScrollToTop();
        ShowEditor();
    }

    private void ShowEditor()
    {
        results.StopPreviews();
        view.Editor.Visibility = Visibility.Visible;
        ShowMessage();
    }

    private static string ProjectName(string source) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
}

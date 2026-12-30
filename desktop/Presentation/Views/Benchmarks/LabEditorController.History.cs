using System.IO;
using System.Windows;
using QuotaLab.Modules.Benchmarks.Domain;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

// Blind and unfinished comparisons must not reveal models in search results.
internal sealed record LabJournalItem(string Id, string Project, string Name, DateTimeOffset Created,
    string Status, long Proposals, bool AwaitingReview, bool Blind, string? Category = null, int Rounds = 1)
{
    internal IReadOnlyList<LabCandidate> Candidates { get; init; } = [];
    private int? Recorded { get; init; }

    internal string CountSummary(string singular) => CountSummary(singular, Proposals, Rounds, Recorded);

    internal static string CountSummary(string singular, long total, int rounds, int? recorded)
    {
        if (rounds <= 1) return CountLabel(recorded ?? total, singular);
        var progress = recorded < total ? $"{Number(recorded)} de " : "";
        return $"{progress}{CountLabel(total, singular)} · {CountLabel(rounds, "ronda")}";
    }

    internal static LabJournalItem From(LabExperiment e)
    {
        var project = Path.GetFileName(Path.TrimEndingDirectorySeparator(e.Spec.Source));
        var pending = e.Status != "En curso" && e.Review is null &&
            e.Results.Any(r => r.Slot != "Original" && string.IsNullOrWhiteSpace(r.Error));
        return new(e.Id, project, e.Spec.Name, e.Created, e.Status, e.Spec.AttemptCount, pending,
            e.Spec.Blind, e.Spec.Category, e.Spec.Rounds)
        {
            Recorded = e.Spec.Rounds > 1 && e.Status is "Cancelado" or "Interrumpido"
                ? e.Results.Count(r => r.Slot != "Original") : null,
            Candidates = e.Status == "En curso" || pending && e.Spec.Blind ? [] :
                e.Spec.Candidates.Select(c => c with { Skills = c.Skills?.Select(SkillLabel).ToArray() }).ToArray()
        };
    }

    internal static string SkillLabel(string path) =>
        string.Equals(Path.GetFileName(path), "SKILL.md", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(Path.GetDirectoryName(path)) ?? "skill"
            : Path.GetFileNameWithoutExtension(path);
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
        && e.Spec.Candidates.All(c => c != null && c.Skills?.All(path => path != null) != false)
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

    internal bool OpenExperiment(string id, Func<LabResultsView> getView)
    {
        if (results?.CurrentId == id) return true;
        var item = service.FindExperiment(id);
        if (item is null || !IsReadable(item) || item.Status == "En curso") return false;
        if (results is null)
        {
            var output = getView();
            results = new LabResultsController(output);
            results.ReviewSaved += InvalidateJournal;
            output.IsVisibleChanged += (_, _) => { if (!output.IsVisible) results.StopPreviews(); };
        }
        results.ShowExperiment(service, item, spec => EditRequested?.Invoke(spec), InvalidateJournal);
        return true;
    }

    internal void BeginEditor(BenchmarkChoice[]? choices = null)
    {
        if (IsRunning) return;
        view.EditorScroll.ScrollToTop();
        ShowEditor();
        if (choices is not null) UseLibraryChoices(choices);
    }

    private void ShowEditor()
    {
        results?.StopPreviews();
        view.Editor.Visibility = Visibility.Visible;
        ShowMessage();
    }

    private static string ProjectName(string source) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
}

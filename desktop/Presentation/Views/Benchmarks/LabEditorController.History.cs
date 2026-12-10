using System.IO;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using static QuotaLab.Core.Formatting.Formatters;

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
    private sealed record ProjectChoice(string? Source, string Label);
    private LabJournalItem? runningItem;
    private IReadOnlyList<LabJournalItem>? journal;
    private LabExperiment[] statisticsData = [];
    private bool fillingStatistics;
    internal event Action? JournalChanged;
    internal event Action<LabSpec>? EditRequested;
    internal event Action<string>? Completed;
    internal LabHistoryView? Statistics { get; set; }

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
        if (Statistics?.IsVisible == true) RefreshStatistics();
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

    internal void RefreshStatistics()
    {
        if (Statistics is not { } view) return;
        fillingStatistics = true;
        try
        {
            statisticsData = service.History().Where(IsReadable).ToArray();
            var source = (view.FilterProject.SelectedItem as ProjectChoice)?.Source;
            var category = view.FilterCategory.SelectedItem as string;
            var projects = statisticsData.Select(e => e.Spec.Source).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(ProjectName).ToArray();
            var names = projects.GroupBy(ProjectName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            var choices = projects.Select(path => new ProjectChoice(path,
                    names[ProjectName(path)] > 1 ? path : ProjectName(path)))
                .Prepend(new ProjectChoice(null, "Todos los proyectos")).ToArray();
            view.FilterProject.ItemsSource = choices;
            view.FilterProject.SelectedItem = choices.FirstOrDefault(p => p.Source == source) ?? choices[0];
            view.FilterCategory.ItemsSource = Categories.Prepend("Todos los tipos").ToArray();
            view.FilterCategory.SelectedIndex = Math.Max(0, Array.IndexOf(Categories, category) + 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            statisticsData = [];
        }
        finally { fillingStatistics = false; }
        RenderStatistics();
    }

    internal void FilterStatistics(object sender, SelectionChangedEventArgs e) => RenderStatistics();

    private static string Method(LabSpec spec) => (spec.ReviewOnly ? "Informe" : "Cambios") +
        spec.Mode switch
        {
            "native" => " · Copias locales",
            "session" => " · Sesión",
            _ => " · Controlado"
        };

    private void RenderStatistics()
    {
        if (Statistics is not { } view || fillingStatistics) return;
        var source = (view.FilterProject.SelectedItem as ProjectChoice)?.Source;
        var category = view.FilterCategory.SelectedItem as string;
        var rows = statisticsData.Where(e => source is null || source.Equals(e.Spec.Source, StringComparison.OrdinalIgnoreCase))
            .Where(e => view.FilterCategory.SelectedIndex <= 0 || e.Spec.Category == category).ToArray();
        var reviewed = rows.Where(e => e.Review != null).ToList();
        view.HistorySummary.Text = reviewed.Count == 0 ? "Todavía no hay evaluaciones para esta selección."
            : $"{reviewed.Count} de {rows.Length} experimentos evaluados";

        // Keep unreviewed comparisons completely outside aggregates, including counts by model.
        var entries = reviewed.SelectMany(e =>
            e.Results.Where(r => r.Candidate != null && r.Slot != "Original")
                .Select(r => new { Experiment = e, Result = r, Candidate = r.Candidate! }));
        var stats = entries.GroupBy(row => new
        {
            Source = row.Experiment.Spec.Source.ToUpperInvariant(), row.Experiment.Spec.Category,
            row.Experiment.Spec.Mode, row.Experiment.Spec.ReviewOnly,
            row.Candidate.Provider, row.Candidate.Model, row.Candidate.Effort,
            HasSkills = row.Candidate.Skills is { Length: > 0 }, row.Result.SkillsHash
        }).Select(group =>
        {
            var mean = group.Average(r => WeightedMark(r.Experiment, r.Result.Slot));
            var duration = group.Where(x => x.Result.DurationMs > 0 && string.IsNullOrEmpty(x.Result.Error))
                .Average(x => (double?)x.Result.DurationMs);
            return new
            {
                Project = ProjectName(group.First().Experiment.Spec.Source),
                group.Key.Category,
                Method = Method(group.First().Experiment.Spec),
                Model = $"{group.Key.Provider} · {group.Key.Model}",
                Effort = EffortLabel(group.Key.Effort),
                Skills = group.Key.HasSkills ? $"{group.First().Candidate.Skills!.Length} activas" : "Sin skills",
                SkillsHint = string.Join(", ", (group.First().Candidate.Skills ?? [])
                    .Select(file => Path.GetFileName(Path.GetDirectoryName(file)))) +
                    (group.Key.SkillsHash.Length >= 6 ? $"  ·  Versión {group.Key.SkillsHash[..6]}" : ""),
                Runs = group.Count(),
                Wins = group.Count(r => r.Experiment.Review!.Vote == r.Result.Slot),
                Average = mean?.ToString("0.##") ?? "—",
                Duration = duration.HasValue ? FormatDuration((long)duration.Value) : "—",
            };
        }).OrderBy(x => x.Project).ThenBy(x => x.Category).ThenByDescending(x => x.Runs).ToList();
        view.ModelStats.ItemsSource = stats;
        view.Statistics.Visibility = stats.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static double? WeightedMark(LabExperiment experiment, string slot)
    {
        var criteria = experiment.Spec.Criteria;
        var scores = experiment.Review?.Scores.GetValueOrDefault(slot);
        if (scores == null || scores.Length != criteria.Length || scores.Any(s => s is < 0 or > 10 || !double.IsFinite(s)))
            return null;
        var weight = criteria.Sum(c => c.Weight);
        return weight > 0 ? scores.Zip(criteria, (score, c) => score * c.Weight).Sum() / weight : null;
    }

}

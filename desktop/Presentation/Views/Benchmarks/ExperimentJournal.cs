using System.Windows;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record JournalRequest(BenchmarkRun Run)
{
    internal bool Matches(JournalEntry entry) => entry.Runs.Any(r => r.SameEntry(Run));
}

internal sealed record JournalEntry(
    string Id, string Name, string Summary, DateTimeOffset Created, string Metadata,
    BenchmarkRun[] Runs, string IconKey, string Color, string? LabId = null, bool LabRunning = false, string? Category = null)
{
    public Geometry? Icon => Application.Current.TryFindResource(IconKey) as Geometry;
    public Brush Ink => Ui.Theme(Color);
    internal LabJournalItem? ProjectInfo { get; init; }
    internal IReadOnlyList<LabCandidate> Candidates => ProjectInfo?.Candidates ?? [];
    internal bool Matches(string query)
    {
        bool Contains(string? value) => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
        return Contains(Name) || Contains(Metadata) || Contains(Category) || Runs.Any(r => Contains(r.Task) || Contains(r.Attempt.Model) || Contains(r.Attempt.Provider));
    }
}

internal sealed record JournalAttempt(BenchmarkRun Run, int Index, QuotaAvailability Windows)
{
    private BenchmarkCandidate Attempt => Run.Attempt;
    public string Letter => Run.Trial is { Slot: >= 0 } trial && trial.Slot < VersusEngine.SlotLetters.Length
        ? VersusEngine.SlotLetters[trial.Slot] : Index < 26 ? ((char)('A' + Index)).ToString() : (Index + 1).ToString();
    public string Model => string.IsNullOrWhiteSpace(Attempt.Effort) ? Attempt.Model : $"{Attempt.Model} · {EffortLabel(Attempt.Effort)}";
    public string Condition => (Run.Origin == BenchmarkRun.Capture ? "Captura" : Attempt.HasSkills ? "Con skills" : "Sin skills")
        + (Run.Trial is { Rounds: > 1 } trial ? $" · Ronda {trial.Round}/{trial.Rounds}" : "");
    public string Description => $"{Attempt.Provider} · {Model}\n{(Attempt.HasSkills ? Attempt.NormalizedSkills : Condition)}";
    public string Verdict => Ui.FormatVerdict(Run).Text;
    private BenchmarkEvaluation? Scored => Run.Evaluation is { Completed: >= 0, Total: > 0 } e && e.Completed <= e.Total ? e : null;
    public string Score => Run.IsOptimization ? Ui.QualityScore(Run) : Scored is { } e ? $"{e.Completed}/{e.Total}" : Verdict;
    public string Rate => Scored is not { } e ? "" : Run.IsOptimization
        ? $"{e.Completed}/{e.Total} válidos" : Percent(100.0 * e.Completed!.Value / e.Total!.Value);
    public string Weekly => Ui.FormatReading(Attempt.Measurement(true));
    public string Short => Ui.FormatReading(Attempt.Measurement(false));
    public Visibility FiveVisible => Windows.HasFiveHours ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WeekVisible => Windows.HasWeekly ? Visibility.Visible : Visibility.Collapsed;
    public string Duration => Run.RunStatus == BenchmarkRun.Running ? "En curso" : FormatDuration(Attempt.DurationMs);
}

internal static class ExperimentJournal
{
    internal static JournalEntry[] History(BenchmarkRun[] local, IEnumerable<LabJournalItem> projects)
    {
        var tasks = BenchmarkCatalog.Tasks.DistinctBy(t => t.Id).ToDictionary(t => t.Id);
        var history = new List<JournalEntry>();
        foreach (var race in VersusEngine.CollectRaces(local))
        {
            foreach (var group in race.Runs.GroupBy(r => r.Task))
                Add($"batch:{race.BatchId}:{group.Key}", group.ToArray());
        }
        foreach (var row in local.Where(r => string.IsNullOrWhiteSpace(r.BatchId)
            && !string.Equals(r.Attempt.Scope, "Versus", StringComparison.OrdinalIgnoreCase)))
            Add("single:" + (row.RunId ?? $"{row.Task}:{row.AccountKey}:{row.Attempt.Provider}:{row.Attempt.Pool}:{row.Attempt.Sent.UtcTicks}"), [row]);
        history.AddRange(projects.Select(Project));
        return history.OrderByDescending(e => e.Created).ToArray();

        void Add(string key, BenchmarkRun[] runs)
        {
            var first = runs[0];
            var date = first.Attempt.Sent;
            var task = tasks.GetValueOrDefault(first.Task);
            var name = task?.QueueLabel ?? task?.Label ?? VersusEngine.ShortTaskName(first.Task);
            var capture = first.Origin == BenchmarkRun.Capture;
            var summary = capture ? "Captura" : runs.Length == 1 ? "1 corrida" : $"{runs.Length} corridas";
            var running = runs.Any(r => r.RunStatus == BenchmarkRun.Running);
            var interrupted = runs.Any(r => r.RunStatus == BenchmarkRun.Interrupted);
            var origin = capture ? $"Captura de {first.Attempt.Scope?.ToLowerInvariant() ?? "chat"}"
                : task == null ? first.Task : task.Category;
            var provider = string.Join(", ", runs.Select(r => r.Attempt.Provider).Distinct());
            var metadata = $"{origin} · {provider} · {date.ToLocalTime():dd/MM/yyyy HH:mm}";
            var (icon, ink) = running ? ("IconPulseGeo", "AccentPrimary")
                : interrupted ? ("IconPauseGeo", "AccentAmber")
                : first.IsOptimization && runs.All(r => r.Evaluation?.ValidQuality != null) ? ("IconBarChartGeo", "AccentPrimary")
                : runs.All(r => r.Passed == true) ? ("IconCheckGeo", "AccentSuccess")
                : runs.Any(r => r.Passed == false) ? ("IconFailureGeo", "AccentAmber")
                : ("IconTaskGeo", "TextMuted");
            if (running) summary = "En curso";
            else if (interrupted) summary = "Interrumpido";
            else if (!capture && runs.All(r => r.Evaluation != null && r.TaskVersion == first.TaskVersion))
            {
                var scores = runs.Select(BenchmarkLeaderboardEngine.RunScorePct).ToArray();
                if (scores.All(v => v.HasValue))
                {
                    var low = scores.Min()!.Value.ToString("0.##", Locale);
                    var high = scores.Max()!.Value.ToString("0.##", Locale);
                    summary += low == high ? $" · {high} pts" : $" · {low}–{high} pts";
                }
            }
            history.Add(new(key, name, $"{When(date)} · {summary}", date, metadata, runs, icon, ink));
        }
    }

    internal static JournalEntry Project(LabJournalItem item)
    {
        var state = item.AwaitingReview ? item.Blind ? "Revisión a ciegas" : "Por revisar" : item.Status;
        var proposals = item.Proposals == 1 ? "1 propuesta" : $"{item.Proposals} propuestas";
        var name = string.IsNullOrWhiteSpace(item.Name) || item.Name == item.Project ? item.Project
            : item.Name.StartsWith(item.Project + " · ", StringComparison.OrdinalIgnoreCase) ? item.Name : $"{item.Project} · {item.Name}";
        return new($"lab:{item.Id}", name, item.AwaitingReview || item.Status == "En curso" ? $"{state} · {proposals}" : $"{When(item.Created)} · Proyecto",
            item.Created, $"{state} · {proposals} · {item.Created.ToLocalTime():dd/MM/yyyy HH:mm}", [], "IconLabGeo", "AccentSecondary", item.Id, item.Status == "En curso", item.Category)
            { ProjectInfo = item };
    }

    private static string When(DateTimeOffset instant)
    {
        var time = instant.ToLocalTime();
        return (DateTime.Today - time.Date).Days switch
        {
            0 => $"Hoy, {time:HH:mm}",
            1 => $"Ayer, {time:HH:mm}",
            _ => $"{time:dd/MM/yy HH:mm}",
        };
    }
}

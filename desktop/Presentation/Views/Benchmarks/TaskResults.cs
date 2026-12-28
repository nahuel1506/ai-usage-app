using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;

namespace QuotaLab.Presentation.Views.Benchmarks;

// The right-hand label explains the relationship between this attempt and the selected board.
// A project links to the copy review, never to a synthetic score.
internal static class TaskResults
{
    internal static string Reason(BenchmarkRun run, bool current, bool required) => run switch
    {
        { Origin: BenchmarkRun.Capture } => "Captura",
        { Origin: BenchmarkRun.Imported } => "Importada",
        { RunStatus: BenchmarkRun.Running } => "En curso",
        { RunStatus: BenchmarkRun.Interrupted } => "Interrumpida",
        { RunStatus: "Cancelado" } => "Cancelada",
        { Protocol.AuditClean: false } => "Sin verificar",
        { RunStatus: not (null or "" or "Tiempo agotado") } => "Error de ejecución",
        _ when !BenchmarkLeaderboardEngine.RunScorePct(run).HasValue => "Sin evaluar",
        { TaskVersion: null } => "Sin versión",
        _ when !current => "Otra cuenta o plan",
        _ when !required => "Fuera del general",
        _ => "Anterior"
    };

    internal static Button Attempt(BenchmarkRun run, string title, string icon, string reason, bool general, bool selected,
        bool compact, Action open)
    {
        var a = run.Attempt;
        var usage = (a.Short.Status == "unavailable" ? "" : $"5 h {Ui.FormatReading(a.Measurement(false))} · ")
            + $"Semanal {Ui.FormatReading(a.Measurement(true))}";
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(selected ? Text(title, strong: true) : Model(a));
        var notes = new List<string>();
        if (!selected && general) notes.Add(title);
        if (!selected && a.HasSkills) notes.Add(SkillSummary(run));
        if (run.Trial is { Rounds: > 1 } trial) notes.Add($"Ronda {trial.Round}/{trial.Rounds}");
        if (selected || !general) notes.Add(usage);
        if (run.IsOptimization && run.Evaluation is { Completed: int valid, Total: > 0 } quality)
            notes.Add($"{valid}/{quality.Total} válidos");
        var note = Text(string.Join(" · ", notes), 12, "TextMuted");
        note.Margin = new Thickness(!selected && Ui.KnownModelMark(ModelName(a)) != null ? 22 : 0, 3, 0, 0);
        label.Children.Add(note);
        var score = Score(run);
        var row = Line(run.Attempt.Sent, selected ? icon : null, label, score, reason, compact, run, open);
        AutomationProperties.SetName(row,
            $"{LocalTime(a.Sent)} · {title} · {ModelLabel(ModelName(a), a.Effort)} · {a.NormalizedSkills} · {score} · {usage} · {reason}");
        return row;
    }

    internal static Button Project(JournalEntry entry, bool own, bool compact, Action open)
    {
        var project = entry.ProjectInfo;
        var title = string.IsNullOrWhiteSpace(project?.Project) ? entry.Name : project.Project;
        var status = project switch
        {
            { AwaitingReview: true } => "Revisar copias",
            null or { Status: "Finalizado" } => "Ver copias",
            _ => project.Status
        };
        var prompt = entry.Name.StartsWith(title + " · ", StringComparison.OrdinalIgnoreCase) ? entry.Name[(title.Length + 3)..] : "";
        var summary = project?.CountSummary("copia") ?? entry.Summary;
        if (project != null && prompt.Length > 0)
            summary = project.Rounds > 1 ? $"{summary} · {prompt}" : $"{prompt} · {summary}";
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(Text(title, strong: true));
        if (summary.Length > 0)
        {
            var caption = Text(summary, 12, "TextMuted");
            caption.TextWrapping = TextWrapping.NoWrap;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            caption.Margin = new Thickness(0, 3, 0, 0);
            label.Children.Add(caption);
        }
        if (own && entry.Candidates.Count > 0)
        {
            var configurations = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var variant in entry.Candidates.Take(2))
                configurations.Children.Add(new ModelMetadata { Model = variant.Model, Effort = variant.Effort, Margin = new Thickness(0, 0, 12, 0) });
            if (entry.Candidates.Count > 2) configurations.Children.Add(Text($"+{entry.Candidates.Count - 2}", 12, "TextMuted"));
            label.Children.Add(configurations);
        }
        var row = Line(entry.Created, "IconFolderGeo", label, status, "Proyecto", compact, entry, open);
        AutomationProperties.SetName(row, $"{entry.Name} · {entry.Metadata}");
        return row;
    }

    private static Button Line(DateTimeOffset date, string? icon, StackPanel label, string result, string status,
        bool compact, object tag, Action open)
    {
        var local = date.ToLocalTime();
        var day = (DateTime.Today - local.Date).Days switch
        {
            0 => "Hoy", 1 => "Ayer", _ => local.ToString(local.Year == DateTime.Today.Year ? "d MMM" : "dd/MM/yy", Locale)
        };
        var line = new DockPanel();
        line.Children.Add(new StackPanel
        {
            Width = compact ? 65 : 76, VerticalAlignment = VerticalAlignment.Center,
            Children = { Text(day, 12, "TextMuted"), Text(local.ToString("HH:mm", Locale), 12, "TextMuted") }
        });
        var arrow = Ui.Icon("IconChevronRightGeo", "TextMuted", 13, new Thickness(8, 0, 0, 0));
        DockPanel.SetDock(arrow, Dock.Right);
        line.Children.Add(arrow);
        var scores = new StackPanel
        {
            Orientation = compact ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var score = Text(result, 13, tag is JournalEntry ? "AccentPrimary" : "TextPrimary", true);
        score.Width = compact ? 108 : 124;
        score.TextAlignment = TextAlignment.Right;
        scores.Children.Add(score);
        var meaning = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal
        };
        if (status == "En el ranking")
            meaning.Children.Add(Ui.Icon("IconCheckGeo", "AccentSuccess", 13, new Thickness(0, 0, 5, 0)));
        meaning.Children.Add(Text(status, 12, status switch
        {
            "En el ranking" => "AccentSuccess", "Proyecto" when result == "Revisar copias" => "AccentAmber",
            _ => "TextMuted"
        }));
        scores.Children.Add(new Border { Child = meaning, Width = compact ? 108 : 132 });
        DockPanel.SetDock(scores, Dock.Right);
        line.Children.Add(scores);
        if (icon != null && !compact) line.Children.Add(Ui.Icon(icon, "TextMuted", 15, new Thickness(0, 0, 8, 0)));
        label.Margin = new Thickness(0, 0, 8, 0);
        line.Children.Add(label);
        return RowButton(line, tag, open);
    }
}

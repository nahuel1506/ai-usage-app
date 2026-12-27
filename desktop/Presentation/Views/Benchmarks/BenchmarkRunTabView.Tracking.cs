using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;

namespace QuotaLab.Presentation.Views.Benchmarks;

// Conservamos el orden de ejecución incluso si varias cuentas avanzan en paralelo.
internal sealed class LiveTrialTracker(int index, PersistedQueueItem item, string taskName)
{
    internal int Index { get; } = index;
    internal string TaskId => item.TaskId;
    internal string Provider => item.Provider;
    internal int Slot => item.Slot;
    internal bool ComparesSkills => item.SlotComparesSkills;
    internal string TaskName { get; } = taskName;
    internal string Letter => VersusEngine.SlotLetters[Math.Clamp(item.Slot, 0, VersusEngine.SlotLetters.Length - 1)];
    internal string Model => item.Model;
    internal string Effort => item.EffortLabel;
    internal int Round => item.Round;
    internal bool WithSkills => item.WithSkills;
    internal string State { get; set; } = "pending";
    internal string ScoreText { get; set; } = "";
    internal volatile bool PausedByUser;
    internal string? PauseFlagPath { get; set; }
    internal bool SupportsMidRunPause { get; set; }

    internal static LiveTrialTracker[] Create(IEnumerable<PersistedQueueItem> items, TaskTemplate[] tasks, string? customId)
    {
        var names = tasks.ToDictionary(t => t.Id,
            t => t.IsCustom && customId != null ? customId : GuideTask.Describe(t).Name, StringComparer.OrdinalIgnoreCase);
        return items.Select((entry, i) => new LiveTrialTracker(i, entry, names.GetValueOrDefault(entry.TaskId) ?? entry.TaskId)).ToArray();
    }
}

public partial class BenchmarkRunTabView
{
    private readonly PaginatorState trackingPage = new(4);
    private LiveTrialTracker[] trackedRuns = [];
    private Action<LiveTrialTracker>? switchPause;
    private int activePage = -1;
    private int rounds;
    private bool paused;

    internal void BeginTracking(LiveTrialTracker[] plan, int roundCount, bool manual, Action<LiveTrialTracker> pause)
    {
        trackedRuns = plan;
        switchPause = pause;
        rounds = roundCount;
        activePage = -1;
        trackingPage.Reset();
        var selections = plan.DistinctBy(r => r.Slot).Select(r => (r.Provider, r.Model, r.Effort)).ToArray();
        var tests = plan.DistinctBy(r => r.TaskId).Count();
        TrackingTitle.Text = selections.Length == 1
            ? plan.DistinctBy(t => t.WithSkills).Count() == 2 ? "Comparando con y sin skills" : "Probando un modelo"
            : $"Comparando {BenchmarkGuideSummary.Participants(selections)}";
        TrackingCaption.Text = (tests == 1 ? "1 prueba" : $"{tests} pruebas") +
            (manual ? " · Evaluación manual" : " · Evaluación automática");
    }

    internal void EndTracking()
    {
        trackedRuns = [];
        switchPause = null;
        TrackingTitle.Text = "Seguimiento";
        TrackingCaption.Text = "";
        BenchmarkLiveTrialsPanel.Children.Clear();
        TrackingPages.Children.Clear();
        CurrentModels.Children.Clear();
    }

    internal void RenderTracking(LiveTrialTracker[] current, bool allPaused)
    {
        paused = allPaused;
        CurrentModels.Children.Clear();
        foreach (var tracker in current.Where(t => t.State is "running" or "paused"))
        {
            var context = ModelMetadata.Heading(null, tracker.Model, tracker.Effort, 13, tracker.TaskName);
            context.Margin = new Thickness(0, 0, 0, 6);
            CurrentModels.Children.Add(context);
        }
        var focus = current.FirstOrDefault(t => t.State is "running" or "paused") ?? current.FirstOrDefault(t => t.State == "pending");
        if (focus != null && activePage != focus.Index / trackingPage.PageSize)
            trackingPage.Page = activePage = focus.Index / trackingPage.PageSize;
        DrawTimeline();
    }

    // Sólo se materializa una página, incluso si se eligió toda la biblioteca.
    private void DrawTimeline()
    {
        BenchmarkLiveTrialsPanel.Children.Clear();
        foreach (var item in Page(TrackingPages, trackingPage, trackedRuns, "corridas", DrawTimeline))
            BenchmarkLiveTrialsPanel.Children.Add(TrialRow(item));
    }

    private Border TrialRow(LiveTrialTracker t)
    {
        var waiting = t.State is "running" or "pending" or "paused";
        var isPaused = waiting && (t.State == "paused" || paused || t.PausedByUser);
        var (icon, state, color) = (isPaused ? "paused" : t.State) switch
        {
            "passed" => ("IconCheckGeo", "Aprobada", "AccentSuccess"),
            "failed" => ("IconFailureGeo", "Fallida", "AccentDanger"),
            "timeout" => ("IconTimerGeo", "Tiempo agotado", "AccentAmber"),
            "paused" => ("IconPauseGeo", "En pausa", "AccentAmber"),
            "running" => ("IconTimerGeo", "En curso", "AccentPrimary"),
            "pending" => ("IconClockGeo", "En espera", "TextMuted"),
            _ => ("IconTaskGeo", "Sin evaluar", "TextMuted"),
        };

        var line = new DockPanel();
        var status = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(status, Dock.Right);
        line.Children.Add(status);
        status.Children.Add(Ui.Icon(icon, color, 13, new Thickness(10, 0, 6, 0), 1.7));
        status.Children.Add(Text(t.ScoreText.Length == 0 ? state : $"{state} · {t.ScoreText}", 12, color));
        if (waiting && (t.State != "running" || t.SupportsMidRunPause) && !paused)
        {
            var action = Link(Ui.Icon(isPaused ? "IconPlayGeo" : "IconPauseGeo", "TextMuted", 13, default, 1.7),
                () => switchPause?.Invoke(t));
            action.Tag = t;
            action.Margin = new Thickness(9, 0, 0, 0);
            action.Padding = new Thickness(7);
            AutomationProperties.SetName(action, $"{(isPaused ? "Reanudar" : "Pausar")} corrida {t.Index + 1} · {t.Model}");
            status.Children.Add(action);
        }

        var title = new StackPanel();
        title.Children.Add(ModelMetadata.Heading(null, t.Model, t.Effort, 13));
        var notes = t.TaskName + (rounds > 1 ? $" · Ronda {t.Round}/{rounds}" : "") + (t.WithSkills ? " · Con skills" : t.ComparesSkills ? " · Sin skills" : "");
        var description = Text(notes, 12, "TextMuted");
        description.Margin = new Thickness(0, 3, 0, 0);
        title.Children.Add(description);
        line.Children.Add(title);
        var border = new Border { Child = line, Padding = new Thickness(0, 10, 0, 10), BorderThickness = new Thickness(0, 0, 0, 1) };
        border.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        return border;
    }
}

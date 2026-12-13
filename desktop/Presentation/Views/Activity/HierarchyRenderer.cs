using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed class HierarchySelectionState
{
    public ChatBlockSelection? HistoryOrigin { get; set; }
    public string? WeekKey { get; set; }
    public string? BlockKey { get; set; }
    public int ViewportStart { get; set; } = -1;
    public bool FollowSelection { get; set; } = true;
    public bool FollowCurrent { get; set; } = true;
    public ActivityDirectoryState Directory { get; } = new();

    public void MoveViewport(int start)
    {
        ViewportStart = start;
        FollowSelection = false;
    }

    public void ChangeWindow(bool current)
    {
        FollowCurrent = current;
        FollowSelection = true;
        Directory.Reset();
    }

    public void ResetAll()
    {
        HistoryOrigin = null;
        WeekKey = null;
        BlockKey = null;
        ViewportStart = -1;
        ChangeWindow(true);
    }
}

internal static partial class HierarchyRenderer
{
    internal static bool IsCurrent(JsonElement window) => QuotaHierarchyService.IsCurrent(window);

    internal static JsonElement[] WeekProjects(JsonElement week, string? filter) =>
        QuotaHierarchyService.WeekProjects(week, filter);

    // A short window can intersect two weeks. Keep its observations together.
    internal static JsonElement[] OrderedWindows(JsonElement[] weeks, bool weekly) =>
        QuotaHierarchyService.ChronoOrder(weekly ? weeks : weeks.SelectMany(w => w.Rows("blocks5h"))
            .DistinctBy(w => WindowKey(w, 300))).ToArray();

    internal static JsonElement[] WindowProjects(JsonElement window, bool weekly, string? projectFilter) =>
        weekly ? WeekProjects(window, projectFilter) : QuotaHierarchyService.ProjectRows(window, "projects", projectFilter);

    internal static double? MeasuredUsage(JsonElement[] projects, bool weekly)
    {
        var field = weekly ? "dropWeek" : "drop5h";
        double? total = null;
        foreach (var project in projects)
            if (project.Number(field) is { } value) total = (total ?? 0) + value;
        return total;
    }

    internal static int ResolveSelection(JsonElement[] windows, bool weekly, HierarchySelectionState selection)
    {
        if (windows.Length == 0) return -1;
        var minutes = weekly ? 10080 : 300;
        var key = weekly ? selection.WeekKey : selection.BlockKey;
        var selected = Array.FindIndex(windows, w => WindowKey(w, minutes) == key);
        var latest = weekly ? Array.FindLastIndex(windows, w => w.Get("hasOfficialWeek").ValueKind == JsonValueKind.True) : windows.Length - 1;
        if (latest < 0) latest = windows.Length - 1;
        if (selected < 0 || (selection.FollowCurrent && selected != latest && IsCurrent(windows[latest])))
        {
            selected = latest;
            selection.ChangeWindow(IsCurrent(windows[selected]));
        }
        var window = windows[selected];
        if (weekly)
        {
            selection.WeekKey = WindowKey(window, minutes);
            selection.BlockKey = null;
        }
        else selection.BlockKey = WindowKey(window, minutes);
        return selected;
    }

    internal static ChatBlockSelection WindowSelection(JsonElement window, int minutes)
    {
        var start = window.Date("startsAt");
        var end = window.Date("endsAt");
        return new(WindowKey(window, minutes),
            minutes == 300 ? QuotaHierarchyService.Format5hRange(start, end)
                           : QuotaHierarchyService.FormatShortWeekRange(start, end), minutes, start, end,
            minutes == 10080 && window.Get("hasOfficialWeek").ValueKind == JsonValueKind.False, window.Text("pool"),
            IsCurrent(window));
    }

    internal static JsonElement[] Render(
        StackPanel container, TextBlock emptyLabel, JsonElement[] weeks,
        HierarchySelectionState selection, ProviderKind provider, bool showPool, bool hasWeekly, Action onSelectionChanged,
        bool weekly, string? projectFilter, Action<string> onOpenChat,
        WindowBenchmarkLookup benchmarkRuns, Action<string> onOpenProject, Action? onOpenBenchmarks = null,
        JsonElement modelHistory = default, JsonElement accountUsage = default, ActivityPeriodRibbon? ribbon = null)
    {
        container.Children.Clear();
        var windows = OrderedWindows(weeks, weekly);
        if (windows.Length == 0) ribbon?.SetSummary(null, null);
        emptyLabel.Visibility = windows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (windows.Length == 0)
        {
            emptyLabel.Text = !weekly && weeks.Length > 0
                ? "No hay ventanas de 5 h para este período." + (hasWeekly ? " Probá con Semanal." : "")
                : projectFilter is null ? "Todavía no hay ventanas registradas en este período."
                : "Este proyecto no tiene ventanas registradas en el período.";
            selection.ResetAll();
            return windows;
        }

        var minutes = weekly ? 10080 : 300;
        var selected = ResolveSelection(windows, weekly, selection);
        var window = windows[selected];
        var projects = WindowProjects(window, weekly, projectFilter);
        var rows = projectFilter is null ? projects : projects.SelectMany(p => p.Rows("chats")).ToArray();
        var entries = rows.Select(r => ActivityDirectoryEntry.From(r, projectFilter is not null, weekly)).ToArray();
        var body = new StackPanel();
        container.Children.Add(body);
        var official = !weekly || window.Get("hasOfficialWeek").ValueKind == JsonValueKind.True;
        var benchSummary = official
            ? benchmarkRuns.Match(
                provider, window.Text("pool"),
                window.Date("startsAt"), window.Date("endsAt"), window.Date("resetsAt"), weekly, window.Text("plan"))
            : WindowBenchmarkSummary.Empty;

        void ReturnToCurrent()
        {
            selection.ResetAll();
            onSelectionChanged();
        }
        RenderDistribution(body, window, weekly, showPool, hasWeekly, projectFilter, entries, benchSummary,
            selection.Directory, onSelectionChanged, projectFilter is null ? onOpenProject : onOpenChat,
            onOpenBenchmarks, modelHistory, accountUsage, windows.Any(IsCurrent) && !IsCurrent(window) ? ReturnToCurrent : null, ribbon);
        return windows;
    }

    private static StackPanel QuotaBreakdown(JsonElement window, ActivityAllocationData allocation, WindowBenchmarkSummary benchmarks)
    {
        var details = new StackPanel();
        void Add(string label, double value, string hint)
        {
            if (value <= 0) return;
            var line = new DockPanel { MinHeight = 30, ToolTip = hint };
            var number = AccountText(Percent(value), bold: true);
            DockPanel.SetDock(number, Dock.Right);
            line.Children.Add(number);
            line.Children.Add(AccountText(label, muted: true));
            details.Children.Add(WindowLine(line));
        }
        Add("Medición completa", window.Number("exactPp") ?? 0, "Lecturas completas sin actividad simultánea detectada.");
        Add("Medición parcial", window.Number("partialPp") ?? 0, "Solo se pudo medir un tramo del prompt.");
        Add("Estimada", allocation.EstimatedAccount, "Reparto aproximado entre prompts simultáneos.");
        Add("Benchmarks", allocation.Benchmarks, CountLabel(benchmarks.Runs.Length, "corrida"));
        Add("Sin atribuir", allocation.RemainingAfterEstimates, "Consumo que no se pudo asociar a un proyecto ni a una prueba.");
        var evidence = QuotaEvidence.Describe(window, allocation.RemainingAfterEstimates, allocation.Benchmarks);
        if (evidence is not null)
        {
            var note = Meta(evidence);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 6, 0, 0);
            details.Children.Add(note);
        }
        return details;
    }

    private static void RenderWindowBenchmarks(
        StackPanel body,
        WindowBenchmarkSummary summary,
        Action? onOpenBenchmarks)
    {
        var surfaceBg = Brushes.Transparent;
        var hoverBg = Ui.Theme("BgHover");
        var borderSubtle = Ui.Theme("BorderSubtle");
        var secondaryBrush = Ui.Theme("AccentSecondary");
        var primaryBrush = Ui.Theme("TextPrimary");
        var mutedBrush = Ui.Theme("TextMuted");

        var header = new DockPanel
        {
            Margin = new Thickness(2, 13, 2, 7),
            ToolTip = "Corridas de QuotaLab dentro de esta ventana. No afectan los promedios de tus chats.",
        };
        if (onOpenBenchmarks is not null)
        {
            var openAll = new TextBlock
            {
                Text = summary.Runs.Length > 8 ? $"Ver los {summary.Runs.Length} ↗" : "Ver resultados ↗",
                Foreground = secondaryBrush, FontSize = 12, FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
            };
            openAll.MouseLeftButtonUp += (_, _) => onOpenBenchmarks();
            DockPanel.SetDock(openAll, Dock.Right);
            header.Children.Add(openAll);
        }
        var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        headerLeft.Children.Add(Ui.Icon("IconNavBenchmarksGeo", secondaryBrush, size: 13.5, margin: new Thickness(0, 0, 7, 0)));
        headerLeft.Children.Add(new TextBlock
        {
            Text = $"Benchmarks ({summary.Runs.Length})",
            Foreground = primaryBrush, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children.Add(headerLeft);
        body.Children.Add(header);

        var shown = summary.Runs.Take(8).ToArray();
        var gridHost = new UniformGrid { Columns = shown.Length > 1 ? 2 : 1 };

        for (var i = 0; i < shown.Length; i++)
        {
            var entry = shown[i];
            var run = entry.Run;
            var att = run.Attempt;

            var row = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            var activeDrop = entry.DropPp;

            if (activeDrop.HasValue)
                right.Children.Add(Ui.BuildDropIndicator(activeDrop.Value, fontSize: 12));
            else if (entry.IsRunning)
                right.Children.Add(Ui.BuildBadge("En curso", "BgSurfaceMint", "AccentSecondary"));
            else if (entry.Status == "shared")
                right.Children.Add(new TextBlock
                {
                    Text = "Compartida",
                    Foreground = Ui.Theme("MeasurementSharedFg"), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                });
            else
                right.Children.Add(new TextBlock
                {
                    Text = "—",
                    Foreground = mutedBrush, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Sin lectura aislada para este benchmark",
                });

            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);

            var (verdictText, verdictBrush) = Ui.FormatVerdict(run);
            var subParts = new List<string> { att.Model };
            if (!string.IsNullOrWhiteSpace(att.Effort) && att.Effort != "—") subParts.Add(EffortLabel(att.Effort));

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock
            {
                Text = VersusEngine.ShortTaskName(run.Task),
                Foreground = primaryBrush, FontSize = 13, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            metaRow.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", subParts),
                Foreground = mutedBrush, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            if (!entry.IsRunning)
            {
                metaRow.Children.Add(new TextBlock
                {
                    Text = " · ", Foreground = mutedBrush, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                });
                metaRow.Children.Add(new TextBlock
                {
                    Text = verdictText, Foreground = verdictBrush, FontSize = 12, FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            left.Children.Add(metaRow);
            row.Children.Add(left);

            var cell = new Border
            {
                Background = surfaceBg,
                BorderBrush = borderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(6, 8, 6, 8),
                Margin = new Thickness(i % 2 == 1 && shown.Length > 1 ? 5 : 0, 0, i % 2 == 0 && shown.Length > 1 ? 5 : 0, 7),
                Child = row,
                ToolTip = $"Benchmark: {run.Task}\n{LocalTime(att.Sent)} · {att.Model} ({EffortLabel(att.Effort)}) · {att.NormalizedSkills}\nClic para abrir Benchmarks.",
            };
            if (onOpenBenchmarks is not null)
            {
                cell.Cursor = Cursors.Hand;
                cell.MouseEnter += (_, _) =>
                {
                    cell.Background = hoverBg;
                    cell.BorderBrush = secondaryBrush;
                };
                cell.MouseLeave += (_, _) =>
                {
                    cell.Background = surfaceBg;
                    cell.BorderBrush = borderSubtle;
                };
                cell.MouseLeftButtonUp += (_, _) => onOpenBenchmarks();
            }
            gridHost.Children.Add(cell);
        }

        if (shown.Length > 4)
        {
            body.Children.Add(new ScrollViewer
            {
                MaxHeight = 178,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = gridHost,
            });
        }
        else
        {
            body.Children.Add(gridHost);
        }
    }

    internal static string WindowKey(JsonElement window, int minutes) =>
        QuotaHierarchyService.WindowKey(window, minutes);
}

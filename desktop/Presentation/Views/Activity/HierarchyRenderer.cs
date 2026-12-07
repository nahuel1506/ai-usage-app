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

/// <summary>
/// Tracks selected quota window and pagination inside the Timeline Windows Inspector across live refreshes.
/// </summary>
internal sealed class HierarchySelectionState
{
    public string? WeekKey { get; set; }
    public string? BlockKey { get; set; }
    public int ViewportStart { get; set; } = -1;
    public bool FollowSelection { get; set; } = true;
    public PaginatorState PromptPager { get; } = new(15);

    public void ResetAll()
    {
        WeekKey = null;
        BlockKey = null;
        ViewportStart = -1;
        FollowSelection = true;
        PromptPager.Reset();
    }
}

internal static class HierarchyRenderer
{
    private static JsonElement[] ProjectRows(JsonElement window, string field, string? filter) =>
        QuotaHierarchyService.ProjectRows(window, field, filter);

    internal static IOrderedEnumerable<JsonElement> ChronoOrder(IEnumerable<JsonElement> windows) =>
        QuotaHierarchyService.ChronoOrder(windows);

    internal static bool IsCurrent(JsonElement window) => QuotaHierarchyService.IsCurrent(window);

    internal static JsonElement[] VisibleWeeks(IEnumerable<JsonElement> weeks, string? filter, bool weekly) =>
        QuotaHierarchyService.VisibleWeeks(weeks, filter, weekly);

    internal static JsonElement[] VisibleBlocks(JsonElement week, string? filter) =>
        QuotaHierarchyService.VisibleBlocks(week, filter);

    internal static JsonElement[] WeekProjects(JsonElement week, string? filter) =>
        QuotaHierarchyService.WeekProjects(week, filter);

    internal static void Render(
        StackPanel container, TextBlock emptyLabel, JsonElement[] weeks,
        HierarchySelectionState selection, ProviderKind provider, bool showPool, Action onSelectionChanged,
        bool weekly, string? projectFilter, Action<string> onOpenChat,
        Action<string?, string?, string?, JsonElement, string?> onOpenPrompt,
        Action<string?, bool>? onHoverChat = null,
        IReadOnlyList<BenchmarkRun>? benchmarkRuns = null, Action? onOpenBenchmarks = null)
    {
        container.Children.Clear();
        emptyLabel.Text = projectFilter is null ? "Todavía no hay ventanas registradas en este período."
            : $"No hay ventanas registradas para «{projectFilter}» en este período.";
        emptyLabel.Visibility = weeks.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (weeks.Length == 0)
        {
            selection.WeekKey = null;
            selection.BlockKey = null;
            return;
        }

        var chronoWeeks = ChronoOrder(weeks).ToArray();
        var runs = benchmarkRuns ?? [];

        if (!weekly)
        {
            var seenBlocks = new HashSet<string>(StringComparer.Ordinal);
            var allBlocks = new List<JsonElement>();
            foreach (var w in weeks)
            {
                foreach (var b in VisibleBlocks(w, projectFilter))
                {
                    if (seenBlocks.Add(WindowKey(b, 300)))
                        allBlocks.Add(b);
                }
            }

            if (allBlocks.Count > 0)
            {
                var chronoBlocks = ChronoOrder(allBlocks).ToArray();
                var activeIndex = Array.FindIndex(chronoBlocks, block => WindowKey(block, 300) == selection.BlockKey);
                if (activeIndex < 0)
                {
                    activeIndex = chronoBlocks.Length - 1;
                    SelectBlock(selection, chronoBlocks[activeIndex]);
                }

                var activeBlock = chronoBlocks[activeIndex];
                container.Children.Add(WindowDetail(activeBlock, ProjectRows(activeBlock, "projects", projectFilter),
                    provider, runs, weekly: false, showPool, projectFilter, selection, onSelectionChanged,
                    onOpenChat, onOpenPrompt, onHoverChat, onOpenBenchmarks,
                    navItems: chronoBlocks, navIndex: activeIndex, onNavigate: idx => { SelectBlock(selection, chronoBlocks[idx]); onSelectionChanged(); }));
                return;
            }
        }

        selection.BlockKey = null;
        var weekIndex = Array.FindIndex(chronoWeeks, w => WindowKey(w, 10080) == selection.WeekKey);
        if (weekIndex < 0)
        {
            weekIndex = chronoWeeks.Length - 1;
            SelectWeek(selection, chronoWeeks[weekIndex]);
        }

        var selectedWeek = chronoWeeks[weekIndex];
        var weekProjects = WeekProjects(selectedWeek, projectFilter);
        if (weekProjects.Length == 0 && !weekly)
            weekProjects = ProjectRows(selectedWeek, "directProjects", projectFilter);
        container.Children.Add(WindowDetail(selectedWeek, weekProjects, provider, runs, weekly: true, showPool, projectFilter, selection, onSelectionChanged,
            onOpenChat, onOpenPrompt, onHoverChat, onOpenBenchmarks,
            navItems: chronoWeeks, navIndex: weekIndex, onNavigate: idx => { SelectWeek(selection, chronoWeeks[idx]); onSelectionChanged(); }));
    }

    private static void SelectWeek(HierarchySelectionState selection, JsonElement week)
    {
        selection.WeekKey = WindowKey(week, 10080);
        selection.BlockKey = null;
        selection.FollowSelection = true;
        selection.PromptPager.Reset();
    }

    private static void SelectBlock(HierarchySelectionState selection, JsonElement block)
    {
        selection.BlockKey = WindowKey(block, 300);
        selection.FollowSelection = true;
        selection.PromptPager.Reset();
    }

    internal static Border CurrentBadge()
    {
        var badge = Ui.BuildBadge("ACTUAL");
        badge.Margin = new Thickness(6, 0, 0, 0);
        return badge;
    }

    private static Border WindowDetail(JsonElement window, JsonElement[] projects, ProviderKind provider,
        IReadOnlyList<BenchmarkRun> benchmarkRuns, bool weekly, bool showPool, string? projectFilter,
        HierarchySelectionState selection, Action redraw, Action<string> onOpenChat,
        Action<string?, string?, string?, JsonElement, string?> onOpenPrompt,
        Action<string?, bool>? onHoverChat, Action? onOpenBenchmarks,
        JsonElement[]? navItems = null, int navIndex = 0, Action<int>? onNavigate = null)
    {
        var body = new StackPanel();
        var used = window.Number("usedPct");
        var dates = weekly ? FormatShortWeekRange(window.Date("startsAt"), window.Date("endsAt"))
            : Format5hRange(window.Date("startsAt"), window.Date("endsAt"));
        var promptTotal = projectFilter is null
            ? window.Count("prompts") ?? projects.Sum(p => p.Count("prompts") ?? 0)
            : projects.Sum(p => p.Count("prompts") ?? 0);

        var benchSummary = projectFilter is null
            ? BenchmarkWindowMatcher.MatchForWindow(
                benchmarkRuns, provider, window.Text("pool"),
                window.Date("startsAt"), window.Date("endsAt"), window.Date("resetsAt"), weekly)
            : WindowBenchmarkSummary.Empty;

        var projMeasured = projectFilter is not null
            ? projects.Select(p => p.Number(weekly ? "dropWeek" : "drop5h")).OfType<double>().ToArray()
            : [];
        var headerPct = projectFilter is not null
            ? (projMeasured.Length > 0 ? (double?)projMeasured.Sum() : null)
            : used;

        // Clean single-source header
        var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var rightCol = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (headerPct.HasValue)
        {
            rightCol.Children.Add(new TextBlock
            {
                Text = projectFilter is not null ? Ui.FormatDropText(headerPct) : Percent(headerPct),
                Foreground = Ui.Theme("AccentPrimary"),
                FontSize = 18, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = projectFilter is not null
                    ? $"Consumo medido de «{projectFilter}» en esta ventana."
                    : IsCurrent(window)
                        ? "Lectura más reciente de la cuenta en esta ventana."
                        : "Mayor uso observado en la cuenta antes del reinicio de la ventana.",
            });
        }
        if (navItems is { Length: > 1 } && onNavigate is not null)
            rightCol.Children.Add(Ui.BuildWindowStepper(navIndex, navItems.Length, onNavigate));
        DockPanel.SetDock(rightCol, Dock.Right);
        topBar.Children.Add(rightCol);

        var poolTag = showPool && window.Text("pool") is { } wp ? $"{Ui.PoolLabel(wp)} · " : "";
        var leftTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftTitle.Children.Add(Ui.Icon(weekly ? "IconCalendarGeo" : "IconClockGeo",
            Ui.Theme("AccentPrimary"), size: 14, margin: new Thickness(0, 0, 7, 0)));
        leftTitle.Children.Add(new TextBlock
        {
            Text = poolTag + dates,
            Foreground = Ui.Theme("TextPrimary"), FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        });
        if (IsCurrent(window)) leftTitle.Children.Add(CurrentBadge());

        var metaBits = new List<string>();
        if (promptTotal > 0) metaBits.Add($"{Number(promptTotal)} {(promptTotal == 1 ? "prompt" : "prompts")}");
        if (benchSummary.Runs.Length > 0)
        {
            var bmLabel = benchSummary.RunningCount > 0 && benchSummary.Runs.Length == benchSummary.RunningCount
                ? $"{benchSummary.RunningCount} {(benchSummary.RunningCount == 1 ? "benchmark en curso" : "benchmarks en curso")}"
                : $"{benchSummary.Runs.Length} {(benchSummary.Runs.Length == 1 ? "benchmark" : "benchmarks")}";
            metaBits.Add(bmLabel);
        }
        if (metaBits.Count > 0)
        {
            leftTitle.Children.Add(new TextBlock
            {
                Text = "· " + string.Join(" · ", metaBits),
                Foreground = Ui.Theme("TextMuted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0),
            });
        }
        topBar.Children.Add(leftTitle);
        body.Children.Add(topBar);

        if ((used is > 0 || benchSummary.Runs.Length > 0) && projectFilter is null)
        {
            var breakdown = QuotaBreakdown(window,
                "Consumo de la cuenta en esta ventana que no se pudo aislar a un solo prompt ni a un benchmark (prompts simultáneos u otro dispositivo).",
                scopedToSubset: false,
                benchmarks: benchSummary);
            breakdown.Margin = new Thickness(0, 0, 0, 11);
            body.Children.Add(breakdown);
        }

        // Focused window prompts list (chat name shown subtly per row when multiple chats or general scope)
        RenderWindowPrompts(body, projects, window.Text("pool"), weekly, projectFilter, selection, redraw,
            onOpenChat, onOpenPrompt, onHoverChat, hasBenchmarks: benchSummary.Runs.Length > 0);

        // QuotaLab benchmarks AFTER user prompts
        if (benchSummary.Runs.Length > 0)
            RenderWindowBenchmarks(body, benchSummary, weekly, onOpenBenchmarks);

        return new Border
        {
            Background = Ui.Theme("BgSurfaceAlt"), BorderBrush = Ui.Theme("BorderSubtle"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(15, 12, 15, 13), Child = body,
        };
    }

    internal static StackPanel QuotaBreakdown(
        JsonElement window,
        string remainderHint,
        bool scopedToSubset = false,
        WindowBenchmarkSummary? benchmarks = null)
    {
        var exact = window.Number("exactPp") ?? 0;
        var partial = window.Number("partialPp") ?? 0;
        var rawRest = window.Number("unassignedPp") ?? 0;
        var hasBenchmarks = !scopedToSubset && benchmarks is { Runs.Length: > 0 };
        var benchmarkPp = hasBenchmarks ? Math.Min(rawRest, benchmarks!.AttributedDropPp) : 0;
        var rest = Math.Max(0, rawRest - benchmarkPp);

        const string exactHint = "Bajas de chats medidas con lecturas completas y sin actividad local simultánea detectada.";
        const string partialHint = "Bajas de chats medidas en un tramo del turno con lecturas comparables.";
        var muted = Ui.Theme("TextMuted");
        var unassigned = Ui.Theme("QuotaUnassigned");

        var segments = new List<(string Label, double Value, string DisplaySuffix, Brush Color, double Opacity, string Hint, bool Outline, bool ForceLegend)>
        {
            ("Exactos", exact, Percent(exact), Ui.Theme("AccentPrimary"), 1.0, exactHint, false, false),
            ("Parciales", partial, Percent(partial), Ui.Theme("AccentAmber"), 1.0, partialHint, false, false),
        };
        if (hasBenchmarks)
        {
            var bmSuffix = benchmarkPp > 0
                ? Percent(benchmarkPp)
                : benchmarks!.RunningCount > 0 ? $"{benchmarks.RunningCount} en curso" : "sin aislar";
            var bmHint = $"Consumo atribuido a {benchmarks!.Runs.Length} {(benchmarks.Runs.Length == 1 ? "corrida" : "corridas")} de QuotaLab en esta ventana (excluido de promedios de chats).";
            segments.Add(("Benchmarks", benchmarkPp, bmSuffix, Ui.Theme("AccentSecondary"), 1.0, bmHint, false, benchmarks.RunningCount > 0 || benchmarkPp > 0));
        }
        segments.Add((
            scopedToSubset ? "Resto de la cuenta" : "Otros",
            rest,
            Percent(rest),
            unassigned,
            scopedToSubset ? 0.58 : 0.72,
            remainderHint,
            true,
            false));

        var host = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        var barHost = new Border { Height = 7, Background = Ui.Theme("TrackBg"), CornerRadius = new CornerRadius(3.5), ClipToBounds = true };
        var bar = new Grid();
        var legend = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        foreach (var segment in segments)
        {
            if (segment.Value > 0)
            {
                var span = new Border { Background = segment.Color, Opacity = segment.Opacity, ToolTip = segment.Hint };
                Grid.SetColumn(span, bar.ColumnDefinitions.Count);
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(segment.Value, GridUnitType.Star) });
                bar.Children.Add(span);
            }
            if (segment.Value <= 0 && !segment.ForceLegend) continue;

            var key = new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0), ToolTip = segment.Hint,
            };
            key.Children.Add(new Border
            {
                Width = 8, Height = 8, Background = segment.Color, Opacity = segment.Opacity,
                BorderBrush = segment.Outline ? segment.Color : Brushes.Transparent,
                BorderThickness = new Thickness(segment.Outline ? 1 : 0),
                CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0),
            });
            key.Children.Add(new TextBlock
            {
                Text = $"{segment.Label} {segment.DisplaySuffix}", Foreground = muted, FontSize = 11.8,
            });
            legend.Children.Add(key);
        }
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 100 - exact - partial - benchmarkPp - rest), GridUnitType.Star) });
        barHost.Child = bar;
        host.Children.Add(barHost);
        if (legend.Children.Count > 0) host.Children.Add(legend);
        return host;
    }

    private static void RenderWindowPrompts(
        StackPanel body, JsonElement[] projects, string? windowPool, bool weekly, string? projectFilter,
        HierarchySelectionState selection, Action redraw, Action<string> onOpenChat,
        Action<string?, string?, string?, JsonElement, string?> onOpenPrompt,
        Action<string?, bool>? onHoverChat, bool hasBenchmarks)
    {
        var metric = weekly ? "dropWeek" : "drop5h";
        var prompts = projects
            .SelectMany(p => p.Rows("chats").SelectMany(c => c.Rows("items").Select(item => (
                Project: p.Text("project") ?? "Sin proyecto", Chat: c, Item: item))))
            .OrderByDescending(row => row.Item.Number(metric) ?? -1)
            .ThenByDescending(row => row.Item.Date("at"))
            .ToArray();

        if (prompts.Length == 0)
        {
            if (!hasBenchmarks)
            {
                body.Children.Add(new TextBlock
                {
                    Text = "Sin prompts registrados en esta ventana.",
                    Foreground = Ui.Theme("TextMuted"), FontSize = 12,
                });
            }
            return;
        }

        var distinctChats = prompts.Select(p => p.Chat.Text("session") ?? p.Chat.Text("title") ?? "").Distinct(StringComparer.Ordinal).Count();
        var showChatTag = projectFilter is null || distinctChats > 1;

        var (page, _) = selection.PromptPager.Slice(prompts);
        var surfaceBg = Ui.Theme("BgSurface");
        var surfaceTint = Ui.Theme("BgSurfaceTint");
        var hoverBg = Ui.Theme("BgHover");
        var borderSubtle = Ui.Theme("BorderSubtle");
        var accentBrush = Ui.Theme("AccentPrimary");
        var primaryBrush = Ui.Theme("TextPrimary");
        var mutedBrush = Ui.Theme("TextMuted");

        var listStack = new StackPanel();
        for (var i = 0; i < page.Length; i++)
        {
            var (projName, chat, item) = page[i];
            var preview = CleanPromptPreview(item.Text("preview"));
            var dropInfo = FormatPromptDrop(item, weekly);
            var chatTitle = chat.Text("title") ?? "Chat local";
            var session = chat.Text("session");
            var turnRef = item.Text("reference");
            var model = item.Text("model");
            var at = item.Date("at");

            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Col 0: Model icon + prompt preview
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (Ui.ModelFamilyBadge(model, 13.5, new Thickness(0, 0, 8, 0)) is { } modelIcon)
                titleRow.Children.Add(modelIcon);
            else
                titleRow.Children.Add(Ui.Icon("IconPromptGeo", mutedBrush, size: 13, margin: new Thickness(0, 0, 8, 0)));
            titleRow.Children.Add(new TextBlock
            {
                Text = preview, Foreground = primaryBrush, FontSize = 12.8, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            Grid.SetColumn(titleRow, 0);
            rowGrid.Children.Add(titleRow);

            // Col 1: Subtle clickable chat tag (hidden when project filter already narrows to 1 chat)
            if (showChatTag)
            {
                var chatTagText = new TextBlock
                {
                    Text = chatTitle, Foreground = mutedBrush, FontSize = 11.4,
                    MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                };
                var chatTagRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                chatTagRow.Children.Add(Ui.Icon("IconChatGeo", mutedBrush, size: 11, margin: new Thickness(0, 0, 5, 0)));
                chatTagRow.Children.Add(chatTagText);
                var chatPill = new Border
                {
                    Background = Brushes.Transparent, CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(12, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = chatTagRow,
                    ToolTip = session is not null ? $"Chat: {chatTitle} ({projName})\nClic para abrir este chat" : $"Chat: {chatTitle}",
                };
                if (session is not null)
                {
                    chatPill.Cursor = Cursors.Hand;
                    chatPill.MouseEnter += (_, _) =>
                    {
                        chatPill.Background = surfaceTint;
                        chatTagText.Foreground = accentBrush;
                    };
                    chatPill.MouseLeave += (_, _) =>
                    {
                        chatPill.Background = Brushes.Transparent;
                        chatTagText.Foreground = mutedBrush;
                    };
                    chatPill.MouseLeftButtonUp += (_, e) => { e.Handled = true; onOpenChat(session); };
                }
                Grid.SetColumn(chatPill, 1);
                rowGrid.Children.Add(chatPill);
            }

            // Col 2: Timestamp
            if (at.HasValue)
            {
                var timeLabel = new TextBlock
                {
                    Text = LocalTime(at.Value), Foreground = mutedBrush, FontSize = 11.5,
                    Margin = new Thickness(4, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(timeLabel, 2);
                rowGrid.Children.Add(timeLabel);
            }

            // Col 3: Concise quota drop
            var dropPanel = BuildCompactPromptDrop(item, weekly);
            dropPanel.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(dropPanel, 3);
            rowGrid.Children.Add(dropPanel);

            var accentBar = new Border
            {
                Width = 3, Background = Brushes.Transparent, CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(0, 1, 8, 1), VerticalAlignment = VerticalAlignment.Stretch,
            };
            var rowDock = new DockPanel();
            DockPanel.SetDock(accentBar, Dock.Left);
            rowDock.Children.Add(accentBar);
            rowDock.Children.Add(rowGrid);

            var tipBits = new List<string> { preview, $"Chat: {chatTitle} · {projName}" };
            if (!string.IsNullOrWhiteSpace(model)) tipBits.Add(model);
            tipBits.Add(dropInfo);
            tipBits.Add("Clic para ver el prompt completo y sus detalles.");

            var rowBorder = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = i < page.Length - 1 ? borderSubtle : Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, i < page.Length - 1 ? 1 : 0),
                Padding = new Thickness(5, 8.5, 12, 8.5),
                Child = rowDock,
                Cursor = Cursors.Hand,
                ToolTip = string.Join("\n", tipBits),
            };
            rowBorder.MouseEnter += (_, _) =>
            {
                rowBorder.Background = hoverBg;
                accentBar.Background = accentBrush;
                onHoverChat?.Invoke(session, true);
            };
            rowBorder.MouseLeave += (_, _) =>
            {
                rowBorder.Background = Brushes.Transparent;
                accentBar.Background = Brushes.Transparent;
                onHoverChat?.Invoke(session, false);
            };
            rowBorder.MouseLeftButtonUp += (_, _) => onOpenPrompt(turnRef, session, chatTitle, item, windowPool);
            listStack.Children.Add(rowBorder);
        }

        var promptListFrame = new Border
        {
            Background = surfaceBg, BorderBrush = borderSubtle, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9), ClipToBounds = true,
            Child = page.Length > 8
                ? new ScrollViewer
                {
                    MaxHeight = 360,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = listStack,
                }
                : listStack,
        };
        body.Children.Add(promptListFrame);

        if (prompts.Length > Paginator.TableSizes[0])
        {
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 7, 0, 0) };
            Paginator.RenderBar(footer, footer, null, prompts.Length, selection.PromptPager, Paginator.TableSizes, redraw);
            body.Children.Add(footer);
        }
    }

    private static void RenderWindowBenchmarks(
        StackPanel body,
        WindowBenchmarkSummary summary,
        bool weekly,
        Action? onOpenBenchmarks)
    {
        var surfaceBg = Ui.Theme("BgSurface");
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
                Foreground = secondaryBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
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
            Foreground = primaryBrush, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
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
            var activeDrop = weekly
                ? (att.Week is { Status: "observed" or "partial", Drop: { } dw } ? (double?)dw : null)
                : (att.Short is { Status: "observed" or "partial", Drop: { } d5 } ? (double?)d5 : null);

            if (activeDrop.HasValue)
                right.Children.Add(Ui.BuildDropIndicator(activeDrop.Value, fontSize: 12));
            else if (entry.IsRunning)
                right.Children.Add(Ui.BuildBadge("EN CURSO", "BgSurfaceMint", "AccentSecondary"));
            else if (entry.Status == "shared")
                right.Children.Add(new TextBlock
                {
                    Text = "Compartida",
                    Foreground = Ui.Theme("MeasurementSharedFg"), FontSize = 11.2, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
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
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (Ui.ModelFamilyBadge(att.Model, 12.5, new Thickness(0, 0, 6, 0)) is { } bmIcon)
                titleRow.Children.Add(bmIcon);
            titleRow.Children.Add(new TextBlock
            {
                Text = VersusEngine.ShortTaskName(run.Task),
                Foreground = primaryBrush, FontSize = 12.3, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            left.Children.Add(titleRow);
            var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            metaRow.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", subParts),
                Foreground = mutedBrush, FontSize = 11.2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            if (!entry.IsRunning)
            {
                metaRow.Children.Add(new TextBlock
                {
                    Text = " · ", Foreground = mutedBrush, FontSize = 11.2, VerticalAlignment = VerticalAlignment.Center,
                });
                metaRow.Children.Add(new TextBlock
                {
                    Text = verdictText, Foreground = verdictBrush, FontSize = 11.2, FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            left.Children.Add(metaRow);
            row.Children.Add(left);

            var cell = new Border
            {
                Background = surfaceBg,
                BorderBrush = borderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(11, 8, 11, 8),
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

    internal static string FormatShortWeekRange(DateTimeOffset? start, DateTimeOffset? end) =>
        QuotaHierarchyService.FormatShortWeekRange(start, end);

    internal static string Format5hRange(DateTimeOffset? start, DateTimeOffset? end) =>
        QuotaHierarchyService.Format5hRange(start, end);

    private static StackPanel BuildCompactPromptDrop(JsonElement item, bool weekly)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var muted = Ui.Theme("TextMuted");

        var drop = weekly ? item.Number("dropWeek") : item.Number("drop5h");
        if (drop.HasValue)
        {
            panel.Children.Add(Ui.BuildDropIndicator(drop.Value, fontSize: 12.4));
            return panel;
        }

        if (weekly)
        {
            var weeks = item.Rows("weekDrops").Select(p => p.Number("deltaPp")).OfType<double>().ToArray();
            if (weeks.Length > 1)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = string.Join(" / ", weeks.Select(w => Ui.FormatDropText(w))),
                    Foreground = muted, FontSize = 11.8, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center,
                });
                return panel;
            }
        }

        var status = item.Text(weekly ? "statusWeek" : "status5h");
        if (status == "shared")
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Compartida",
                Foreground = Ui.Theme("MeasurementSharedFg"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            });
            return panel;
        }

        panel.Children.Add(new TextBlock
        {
            Text = "—", Foreground = muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Sin lectura comparable en esta ventana",
        });
        return panel;
    }

    private static string FormatPromptDrop(JsonElement item, bool weekly)
    {
        var parts = new List<string>();
        if (!weekly && item.Number("drop5h") is { } d5) parts.Add($"{Ui.FormatDropText(d5)} (5 h)");
        if (item.Number("dropWeek") is { } dw) parts.Add($"{Ui.FormatDropText(dw)} sem.");
        var weeks = item.Rows("weekDrops").Select(p => p.Number("deltaPp")).OfType<double>().ToArray();
        if (weeks.Length > 1) parts.Add($"{string.Join(" / ", weeks.Select(w => Ui.FormatDropText(w)))} sem.");
        var status = item.Text(weekly ? "statusWeek" : "status5h");
        if (status == "shared") parts.Add("Compartida");
        if (status == "partial") parts.Add("Parcial");
        return parts.Count > 0 ? string.Join(" · ", parts) : "Sin lectura";
    }
}

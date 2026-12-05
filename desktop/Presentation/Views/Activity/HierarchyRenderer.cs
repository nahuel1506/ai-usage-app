using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AIUsage.Core.Json;
using AIUsage.Core.Models;
using AIUsage.Modules.Analytics;
using AIUsage.Presentation.Shared;
using static AIUsage.Core.Formatting.Formatters;

namespace AIUsage.Presentation.Views.Activity;

/// <summary>
/// Tracks user selection and coherent pagination inside the Timeline Windows Explorer across live refreshes.
/// </summary>
internal sealed class HierarchySelectionState
{
    public string? WeekKey { get; set; }
    public string? BlockKey { get; set; }
    public string? ChatFilterKey { get; set; } // null = all chats in selected window
    public PaginatorState PromptPager { get; } = new(15);

    public void ResetAll()
    {
        WeekKey = null;
        BlockKey = null;
        ChatFilterKey = null;
        PromptPager.Reset();
    }
}

internal static class HierarchyRenderer
{
    private static JsonElement[] ProjectRows(JsonElement window, string field, string? filter) =>
        QuotaHierarchyService.ProjectRows(window, field, filter);

    internal static IOrderedEnumerable<JsonElement> RecentFirst(IEnumerable<JsonElement> windows) =>
        QuotaHierarchyService.RecentFirst(windows);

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
        HierarchySelectionState selection, bool showPool, Action onSelectionChanged,
        bool weekly, string? projectFilter, Action<string> onOpenChat)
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

        // Chronological order (oldest left -> ACTUAL right) matching the timeline bar chart 1-to-1.
        // No redundant "Semana:" pill strip below the chart: granularity is chosen in the card header
        // and the exact window is picked directly on the timeline chart (or via ‹ / › arrows).
        var chronoWeeks = ChronoOrder(weeks).ToArray();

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
                    weekly: false, showPool, projectFilter, selection, onSelectionChanged, onOpenChat,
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
        container.Children.Add(WindowDetail(selectedWeek, weekProjects, weekly: true, showPool, projectFilter, selection, onSelectionChanged, onOpenChat,
            navItems: chronoWeeks, navIndex: weekIndex, onNavigate: idx => { SelectWeek(selection, chronoWeeks[idx]); onSelectionChanged(); }));
    }

    private static void SelectWeek(HierarchySelectionState selection, JsonElement week)
    {
        selection.WeekKey = WindowKey(week, 10080);
        selection.BlockKey = null;
        selection.ChatFilterKey = null;
        selection.PromptPager.Reset();
    }

    private static void SelectBlock(HierarchySelectionState selection, JsonElement block)
    {
        selection.BlockKey = WindowKey(block, 300);
        selection.ChatFilterKey = null;
        selection.PromptPager.Reset();
    }

    private static Button FilterChipButton(object content, bool selected) => new()
    {
        Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Background = Ui.Theme(selected ? "BgSurfaceTint" : "BgSurfaceAlt"),
        BorderBrush = Ui.Theme(selected ? "AccentPrimary" : "BorderSubtle"),
        Padding = new Thickness(10, 6, 10, 6),
    };

    internal static Border CurrentBadge() => new()
    {
        Background = Ui.Theme("BgSelected"), BorderBrush = Ui.Theme("AccentPrimary"),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
        Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(6, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = "ACTUAL", Foreground = Ui.Theme("TextSelected"), FontSize = 11, FontWeight = FontWeights.SemiBold,
        },
    };

    private static Border WindowDetail(JsonElement window, JsonElement[] projects, bool weekly, bool showPool, string? projectFilter,
        HierarchySelectionState selection, Action redraw, Action<string> onOpenChat,
        JsonElement[]? navItems = null, int navIndex = 0, Action<int>? onNavigate = null)
    {
        var body = new StackPanel();
        var used = window.Number("usedPct");
        var dates = weekly ? FormatShortWeekRange(window.Date("startsAt"), window.Date("endsAt"))
            : Format5hRange(window.Date("startsAt"), window.Date("endsAt"));
        var promptTotal = projectFilter is null
            ? window.Count("prompts") ?? projects.Sum(p => p.Count("prompts") ?? 0)
            : projects.Sum(p => p.Count("prompts") ?? 0);

        var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var rightCol = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (used.HasValue)
        {
            rightCol.Children.Add(new TextBlock
            {
                Text = Percent(used),
                Foreground = UsageColor(used, window.Text("pool"), weekly),
                FontSize = 19, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
                ToolTip = IsCurrent(window) ? "Lectura más reciente de la cuenta en esta ventana."
                    : "Mayor uso observado en la cuenta antes del reinicio de la ventana.",
            });
            rightCol.Children.Add(new TextBlock
            {
                Text = " usado en la cuenta",
                Foreground = Ui.Theme("TextMuted"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 2, 0, 0),
            });
        }
        if (navItems is { Length: > 1 } && onNavigate is not null)
            rightCol.Children.Add(Ui.BuildWindowStepper(navIndex, navItems.Length, onNavigate));
        DockPanel.SetDock(rightCol, Dock.Right);
        topBar.Children.Add(rightCol);

        var poolTag = showPool && window.Text("pool") is { } wp ? $"{Ui.PoolLabel(wp)} · " : "";
        var leftTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftTitle.Children.Add(Ui.Icon(weekly ? "IconCalendarGeo" : "IconClockGeo",
            Ui.Theme(weekly ? "AccentSecondary" : "AccentPrimary"), size: 14, margin: new Thickness(0, 0, 7, 0)));
        leftTitle.Children.Add(new TextBlock
        {
            Text = (weekly ? "Semana · " : "Ventana de 5 h · ") + poolTag + dates,
            Foreground = Ui.Theme("TextPrimary"), FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        });
        if (IsCurrent(window)) leftTitle.Children.Add(CurrentBadge());
        leftTitle.Children.Add(new TextBlock
        {
            Text = promptTotal == 0 ? "· sin prompts registrados" : $"· {Number(promptTotal)} {(promptTotal == 1 ? "prompt" : "prompts")}",
            Foreground = Ui.Theme("TextMuted"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
        });
        topBar.Children.Add(leftTitle);
        body.Children.Add(topBar);

        if (used.HasValue)
        {
            body.Children.Add(QuotaBreakdown(window,
                "El resto del uso queda fuera de los prompts con baja medida. Puede incluir actividad simultánea, otros dispositivos o tramos sin lecturas."));
            if (used > 0 && (window.Number("attributedDropPp") ?? 0) == 0)
                body.Children.Add(new TextBlock
                {
                    Text = "El uso de esta ventana quedó sin repartir entre los prompts registrados.",
                    Foreground = Ui.Theme("TextMuted"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 5, 0, 0),
                });
        }
        else
        {
            body.Children.Add(new TextBlock
            {
                Text = "Sin lectura de cuota para estas fechas",
                Foreground = Ui.Theme("TextMuted"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0),
            });
        }
        if (projectFilter is not null)
        {
            var key = weekly ? "dropWeek" : "drop5h";
            var parts = projects.Select(p => p.Number(key)).OfType<double>().ToArray();
            body.Children.Add(new TextBlock
            {
                Text = parts.Length > 0 ? $"Baja medida de «{projectFilter}» · {Percent(parts.Sum())}"
                    : $"«{projectFilter}» · sin baja medida",
                Foreground = Ui.Theme("TextMuted"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0),
            });
        }
        body.Children.Add(new Border { Height = 1, Background = Ui.Theme("BorderSubtle"), Margin = new Thickness(0, 10, 0, 9) });
        RenderProjectsAndPrompts(body, projects, weekly, selection, redraw, onOpenChat);
        return new Border
        {
            Background = Ui.Theme("BgSurfaceAlt"), BorderBrush = Ui.Theme("BorderTint"), BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(11), Padding = new Thickness(14, 11, 14, 12), Child = body,
        };
    }

    internal static StackPanel QuotaBreakdown(JsonElement window, string remainderHint, bool scopedToSubset = false)
    {
        var exact = window.Number("exactPp") ?? 0;
        var partial = window.Number("partialPp") ?? 0;
        var rest = window.Number("unassignedPp") ?? 0;
        const string exactHint = "Bajas medidas con lecturas completas y sin actividad local simultánea detectada.";
        const string partialHint = "Bajas medidas en un tramo del turno con lecturas comparables.";
        var muted = Ui.Theme("TextMuted");
        var border = Ui.Theme("BorderSubtle");
        var segments = new[]
        {
            (Label: "Exactos medidos", Value: exact, Color: Ui.Theme("AccentPrimary"), Opacity: 1.0, Hint: exactHint, Outline: false),
            (Label: "Parciales", Value: partial, Color: Ui.Theme("AccentAmber"), Opacity: 1.0, Hint: partialHint, Outline: false),
            (Label: scopedToSubset ? "Resto de la cuenta" : "Sin aislar / otros", Value: rest, Color: muted, Opacity: 0.36, Hint: remainderHint, Outline: true),
        };
        var host = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
        var bar = new Grid { Height = 7, Background = Ui.Theme("TrackBg") };
        var legend = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var segment in segments)
        {
            if (segment.Value > 0)
            {
                var span = new Border { Background = segment.Color, Opacity = segment.Opacity, ToolTip = segment.Hint };
                Grid.SetColumn(span, bar.ColumnDefinitions.Count);
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(segment.Value, GridUnitType.Star) });
                bar.Children.Add(span);
            }
            var key = new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0), ToolTip = segment.Hint,
            };
            key.Children.Add(new Border
            {
                Width = 8, Height = 8, Background = segment.Color, Opacity = segment.Opacity,
                BorderBrush = segment.Outline ? border : Brushes.Transparent,
                BorderThickness = new Thickness(segment.Outline ? 1 : 0),
                CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0),
            });
            key.Children.Add(new TextBlock
            {
                Text = $"{segment.Label} {Percent(segment.Value)}", Foreground = muted, FontSize = 11.5,
            });
            legend.Children.Add(key);
        }
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 100 - exact - partial - rest), GridUnitType.Star) });
        host.Children.Add(bar);
        host.Children.Add(legend);
        return host;
    }

    private static void RenderProjectsAndPrompts(StackPanel body, JsonElement[] projects, bool weekly,
        HierarchySelectionState selection, Action redraw, Action<string> onOpenChat)
    {
        var metric = weekly ? "dropWeek" : "drop5h";
        var slices = projects.SelectMany(p => p.Rows("chats").Select(c => (
            Project: p.Text("project") ?? "Sin proyecto", Chat: c,
            Key: c.Text("session") ?? $"{p.Text("project")}|{c.Text("title")}")))
            .OrderByDescending(s => s.Chat.Number(metric) ?? -1).ToArray();
        if (slices.Length == 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "Sin prompts registrados en esta ventana.", Foreground = Ui.Theme("TextMuted"), FontSize = 11.5,
            });
            return;
        }

        if (!slices.Any(s => s.Key == selection.ChatFilterKey))
            selection.ChatFilterKey = null;

        var chats = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        if (slices.Length > 1)
        {
            var all = FilterChipButton($"Todos ({slices.Length} chats)", selection.ChatFilterKey is null);
            all.FontSize = 11.5;
            all.Margin = new Thickness(0, 0, 6, 5);
            all.Click += (_, _) =>
            {
                selection.ChatFilterKey = null;
                selection.PromptPager.Reset();
                redraw();
            };
            chats.Children.Add(all);
        }
        foreach (var slice in slices)
        {
            var session = slice.Chat.Text("session");
            var amount = slice.Chat.Number(metric);
            var content = new StackPanel { MaxWidth = 335 };
            content.Children.Add(new TextBlock
            {
                Text = slice.Chat.Text("title") ?? "Chat local", Foreground = Ui.Theme("TextPrimary"),
                FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            content.Children.Add(new TextBlock
            {
                Text = amount is > 0 ? $"Bajó {Percent(amount)}" : amount == 0 ? "0 % observado" : "Sin baja medida",
                Foreground = amount is > 0 ? Ui.Theme("AccentPrimary") : Ui.Theme("TextMuted"),
                FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0),
            });
            var meta = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            if (session is not null)
            {
                var open = new TextBlock
                {
                    Text = "Abrir chat →", Foreground = Ui.Theme("AccentPrimary"), FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand,
                };
                open.MouseLeftButtonUp += (_, e) => { e.Handled = true; onOpenChat(session); };
                DockPanel.SetDock(open, Dock.Right);
                meta.Children.Add(open);
            }
            var count = slice.Chat.Count("prompts");
            meta.Children.Add(new TextBlock
            {
                Text = $"{slice.Project} · {Number(count)} {(count == 1 ? "prompt" : "prompts")}",
                Foreground = Ui.Theme("TextMuted"), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            content.Children.Add(meta);
            var chip = new Border
            {
                Background = Ui.Theme("BgSurface"), BorderBrush = Ui.Theme(slice.Key == selection.ChatFilterKey ? "AccentPrimary" : "BorderSubtle"),
                BorderThickness = new Thickness(1), Child = content, Padding = new Thickness(10, 6, 10, 6),
                CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 6, 5),
                Cursor = slices.Length > 1 ? Cursors.Hand : Cursors.Arrow,
            };
            if (slices.Length > 1)
                chip.MouseLeftButtonUp += (_, _) =>
                {
                    selection.ChatFilterKey = selection.ChatFilterKey == slice.Key ? null : slice.Key;
                    selection.PromptPager.Reset();
                    redraw();
                };
            chats.Children.Add(chip);
        }
        body.Children.Add(chats);

        var visible = slices.Where(s => selection.ChatFilterKey is null || selection.ChatFilterKey == s.Key).ToArray();
        var prompts = visible.SelectMany(s => s.Chat.Rows("items").Select(item => (s.Chat, Item: item)))
            .OrderByDescending(row => row.Item.Number(metric) ?? -1)
            .ThenByDescending(row => row.Item.Date("at")).ToArray();
        var (page, _) = selection.PromptPager.Slice(prompts);
        foreach (var (chat, item) in page)
        {
            var preview = CleanPromptPreview(item.Text("preview"));
            var drop = item.Number(metric);
            var dropInfo = FormatPromptDrop(item, weekly);
            var top = new DockPanel();
            var amount = new TextBlock
            {
                Text = dropInfo, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                Foreground = drop.HasValue ? Ui.Theme("AccentPrimary") : Ui.Theme("TextMuted"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
            };
            DockPanel.SetDock(amount, Dock.Right);
            top.Children.Add(amount);
            top.Children.Add(new TextBlock
            {
                Text = preview, Foreground = Ui.Theme("TextPrimary"), FontSize = 12, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            var steps = item.Count("steps") ?? 0;
            var tokens = item.Count("tokens") ?? 0;
            var meta = new List<string>
            {
                item.Date("at") is { } at ? LocalTime(at) : "—",
                item.Text("model") ?? "Modelo sin identificar",
            };
            if (item.Text("effort") is { } effort && effort != "unspecified") meta.Add(EffortLabel(effort));
            meta.Add($"{Number(steps)} {(steps == 1 ? "paso" : "pasos")}");
            if (tokens > 0) meta.Add($"{ShortNumber(tokens)} tokens");
            if (visible.Length > 1) meta.Add(chat.Text("title") ?? "Chat local");
            var content = new StackPanel();
            content.Children.Add(top);
            content.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", meta), Foreground = Ui.Theme("TextMuted"), FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var card = new Border
            {
                Background = Ui.Theme("BgSurface"), BorderBrush = Ui.Theme("BorderSubtle"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 6, 9, 6),
                Margin = new Thickness(0, 0, 0, 4), Child = content,
                ToolTip = $"{preview}\n{dropInfo}",
            };
            if (chat.Text("session") is { } session)
            {
                card.Cursor = Cursors.Hand;
                card.MouseLeftButtonUp += (_, _) => onOpenChat(session);
            }
            body.Children.Add(card);
        }

        if (prompts.Length > Paginator.TableSizes[0])
        {
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Paginator.RenderBar(footer, footer, null, prompts.Length, selection.PromptPager, Paginator.TableSizes, redraw);
            body.Children.Add(footer);
        }
    }

    internal static string WindowKey(JsonElement window, int minutes) =>
        QuotaHierarchyService.WindowKey(window, minutes);

    private static Brush UsageColor(double? used, string? pool, bool weekly) =>
        Ui.PctBrush(used, Ui.Theme(pool == "claude_gpt" ? "AccentPurple" : weekly ? "AccentSecondary" : "AccentPrimary"),
            Ui.Theme("AccentAmber"), Ui.Theme("AccentDanger"));

    internal static string FormatShortWeekRange(DateTimeOffset? start, DateTimeOffset? end) =>
        QuotaHierarchyService.FormatShortWeekRange(start, end);

    internal static string Format5hRange(DateTimeOffset? start, DateTimeOffset? end) =>
        QuotaHierarchyService.Format5hRange(start, end);

    private static string FormatPromptDrop(JsonElement item, bool weekly)
    {
        static string Drop(double value) => (value > 0 ? "-" : "") + Percent(value);
        var parts = new List<string>();
        if (!weekly && item.Number("drop5h") is { } d5) parts.Add($"{Drop(d5)} (5 h)");
        if (item.Number("dropWeek") is { } dw) parts.Add($"{Drop(dw)} sem.");
        var weeks = item.Rows("weekDrops").Select(p => p.Number("deltaPp")).OfType<double>().ToArray();
        if (weeks.Length > 1) parts.Add($"{string.Join(" / ", weeks.Select(Drop))} sem.");
        var status = item.Text(weekly ? "statusWeek" : "status5h");
        if (status == "shared") parts.Add(weekly || parts.Count == 0 ? "Compartida" : "5 h compartida");
        if (status == "partial") parts.Add("Parcial");
        return parts.Count > 0 ? string.Join(" · ", parts) : "Sin lectura";
    }
}

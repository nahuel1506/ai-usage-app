using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static AIUsage.Formatters;

namespace AIUsage;

/// <summary>
/// Tracks user selection and coherent pagination inside the Timeline Windows Explorer across live refreshes.
/// </summary>
internal sealed class HierarchySelectionState
{
    public string? WeekKey { get; set; }
    public string? BlockKey { get; set; }
    public string? ChatFilterKey { get; set; } // null = all chats in selected window
    public PaginatorState WeekPager { get; } = new(6);
    public PaginatorState BlockPager { get; } = new(8);
    public PaginatorState PromptPager { get; } = new(15);

    public void ResetAll()
    {
        WeekKey = null;
        BlockKey = null;
        ChatFilterKey = null;
        WeekPager.Reset();
        BlockPager.Reset();
        PromptPager.Reset();
    }
}

internal static class HierarchyRenderer
{
    private static Brush Theme(string key) => (Brush)Application.Current.Resources[key];

    private static bool ProjectMatches(JsonElement project, string? filter) =>
        filter is null || string.Equals(project.Text("project") ?? "Sin proyecto", filter, StringComparison.OrdinalIgnoreCase);

    private static JsonElement[] ProjectRows(JsonElement window, string field, string? filter) =>
        window.Rows(field).Where(p => ProjectMatches(p, filter)).ToArray();

    internal static IOrderedEnumerable<JsonElement> RecentFirst(IEnumerable<JsonElement> windows) =>
        windows.OrderByDescending(IsCurrent).ThenByDescending(w => w.Date("startsAt"))
            .ThenBy(w => w.Text("pool"), StringComparer.Ordinal);

    internal static bool IsCurrent(JsonElement window) => window.Get("active").ValueKind == JsonValueKind.True;

    internal static JsonElement[] VisibleWeeks(IEnumerable<JsonElement> weeks, string? filter, bool weekly) =>
        RecentFirst(weeks.Where(w => filter is null || (weekly
            ? WeekProjects(w, filter).Length > 0
            : VisibleBlocks(w, filter).Length > 0 || WeekProjects(w, filter).Length > 0)))
            .OrderByDescending(w => !weekly && VisibleBlocks(w, filter).Any(IsCurrent)).ToArray();

    internal static JsonElement[] VisibleBlocks(JsonElement week, string? filter) =>
        RecentFirst(week.Rows("blocks5h").Where(b => filter is null || ProjectRows(b, "projects", filter).Length > 0)).ToArray();

    internal static JsonElement[] WeekProjects(JsonElement week, string? filter) =>
        ProjectRows(week, week.Get("hasOfficialWeek").ValueKind == JsonValueKind.True ? "weeklyProjects" : "directProjects", filter);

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

        selection.WeekPager.PageSize = showPool ? 2 : 3;
        var weekIndex = Array.FindIndex(weeks, w => WindowKey(w, 10080) == selection.WeekKey);
        if (weekIndex < 0)
        {
            weekIndex = 0;
            SelectWeek(selection, weeks[0]);
            selection.WeekPager.Reset();
        }

        var week = weeks[weekIndex];
        var blocks = weekly ? [] : VisibleBlocks(week, projectFilter);
        var routes = new DockPanel { Margin = new Thickness(0, 1, 0, 12) };
        routes.Children.Add(new TextBlock
        {
            Text = "Semanas", Foreground = Theme("TextMuted"), FontSize = 11.5, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0),
        });
        var (pageWeeks, totalPages, _, _) = selection.WeekPager.Slice(weeks);
        if (totalPages > 1)
        {
            var pages = Paginator.BuildCompact(selection.WeekPager.Page, totalPages, page =>
            {
                selection.WeekPager.Page = page;
                SelectWeek(selection, weeks[page * selection.WeekPager.PageSize]);
                onSelectionChanged();
            });
            DockPanel.SetDock(pages, Dock.Right);
            routes.Children.Add(pages);
        }
        var pills = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var item in pageWeeks)
        {
            var pool = item.Text("pool");
            var used = item.Number("usedPct");
            var active = IsCurrent(item);
            var key = WindowKey(item, 10080);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock
            {
                Text = (showPool ? $"{PoolLabel(pool)} · " : "") + FormatShortWeekRange(item.Date("startsAt"), item.Date("endsAt")),
                Foreground = Theme("TextPrimary"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center,
            });
            if (used.HasValue)
                content.Children.Add(new TextBlock
                {
                    Text = Percent(used), Foreground = UsageColor(used, pool, true),
                    FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            if (active) content.Children.Add(CurrentBadge());

            var pill = PeriodButton(content, key == selection.WeekKey, active);
            pill.Margin = new Thickness(0, 0, 6, 0);
            pill.Padding = new Thickness(8, 5, 8, 5);
            pill.ToolTip = used.HasValue ? $"{Percent(used)} usado en la cuenta" : "Fechas de actividad · sin lectura semanal.";
            pill.Click += (_, _) =>
            {
                if (key == selection.WeekKey) return;
                SelectWeek(selection, item);
                onSelectionChanged();
            };
            pills.Children.Add(pill);
        }
        routes.Children.Add(pills);
        container.Children.Add(routes);

        if (blocks.Length == 0)
        {
            selection.BlockKey = null;
            var projects = WeekProjects(week, projectFilter);
            if (projects.Length == 0 && !weekly)
                projects = ProjectRows(week, "directProjects", projectFilter);
            container.Children.Add(WindowDetail(week, projects, weekly: true, projectFilter, selection, onSelectionChanged, onOpenChat));
            return;
        }

        var activeIndex = Array.FindIndex(blocks, block => WindowKey(block, 300) == selection.BlockKey);
        if (activeIndex < 0)
        {
            activeIndex = 0;
            SelectBlock(selection, blocks[0]);
            selection.BlockPager.Reset();
        }
        var (pageBlocks, _, _, _) = selection.BlockPager.Slice(blocks);
        var left = new StackPanel();
        left.Children.Add(new TextBlock
        {
            Text = "Ventanas de 5 h", Foreground = Theme("TextPrimary"), FontSize = 12,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(1, 0, 0, 6),
        });
        var historyHeading = false;
        foreach (var block in pageBlocks)
        {
            var current = IsCurrent(block);
            if (!current && !historyHeading)
            {
                historyHeading = true;
                left.Children.Add(new TextBlock
                {
                    Text = "Historial", FontSize = 11.5, Foreground = Theme("TextMuted"),
                    Margin = new Thickness(1, 1, 0, 4),
                });
            }
            var used = block.Number("usedPct");
            var content = new StackPanel();
            var top = new DockPanel();
            var percentage = new TextBlock
            {
                Text = Percent(used), FontWeight = FontWeights.Bold, FontSize = 13,
                Foreground = UsageColor(used, block.Text("pool"), false),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
            };
            DockPanel.SetDock(percentage, Dock.Right);
            top.Children.Add(percentage);
            top.Children.Add(new TextBlock
            {
                Text = Format5hRange(block.Date("startsAt"), block.Date("endsAt")),
                Foreground = Theme("TextPrimary"), FontSize = 12, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            content.Children.Add(top);
            var meta = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
            var promptCount = projectFilter is null ? block.Count("prompts") ?? 0
                : ProjectRows(block, "projects", projectFilter).Sum(p => p.Count("prompts") ?? 0);
            meta.Children.Add(new TextBlock
            {
                Text = promptCount == 0 ? "Sin prompts registrados" : $"{Number(promptCount)} {(promptCount == 1 ? "prompt" : "prompts")}",
                Foreground = Theme("TextMuted"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            });
            if (current) meta.Children.Add(CurrentBadge());
            content.Children.Add(meta);

            var key = WindowKey(block, 300);
            var button = PeriodButton(content, key == selection.BlockKey, current);
            button.Margin = new Thickness(0, 0, 0, 5);
            button.ToolTip = $"{Percent(used)} usado en la cuenta";
            button.Click += (_, _) =>
            {
                if (selection.BlockKey == key) return;
                SelectBlock(selection, block);
                onSelectionChanged();
            };
            left.Children.Add(button);
        }
        if (blocks.Length > Paginator.BlockListSizes[0])
        {
            var pager = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            Paginator.RenderBar(pager, pager, null, blocks.Length, selection.BlockPager, Paginator.BlockListSizes, () =>
            {
                SelectBlock(selection, blocks[selection.BlockPager.Page * selection.BlockPager.PageSize]);
                onSelectionChanged();
            });
            left.Children.Add(pager);
        }

        var activeBlock = blocks[activeIndex];
        var detail = WindowDetail(activeBlock, ProjectRows(activeBlock, "projects", projectFilter),
            weekly: false, projectFilter, selection, onSelectionChanged, onOpenChat);
        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.32, GridUnitType.Star), MinWidth = 210 });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.68, GridUnitType.Star) });
        split.Children.Add(left);
        Grid.SetColumn(detail, 2);
        split.Children.Add(detail);
        container.Children.Add(split);
    }

    private static void SelectWeek(HierarchySelectionState selection, JsonElement week)
    {
        selection.WeekKey = WindowKey(week, 10080);
        selection.BlockKey = null;
        selection.ChatFilterKey = null;
        selection.BlockPager.Reset();
        selection.PromptPager.Reset();
    }

    private static void SelectBlock(HierarchySelectionState selection, JsonElement block)
    {
        selection.BlockKey = WindowKey(block, 300);
        selection.ChatFilterKey = null;
        selection.PromptPager.Reset();
    }

    private static Button PeriodButton(object content, bool selected, bool active) => new()
    {
        Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Background = Theme(selected || active ? "BgSurfaceTint" : "BgSurfaceAlt"),
        BorderBrush = Theme(selected ? "AccentPrimary" : active ? "BorderTint" : "BorderSubtle"),
        Padding = new Thickness(10, 6, 10, 6),
    };

    internal static Border CurrentBadge() => new()
    {
        Background = Theme("BgSelected"), BorderBrush = Theme("AccentPrimary"),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
        Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(6, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = "ACTUAL", Foreground = Theme("TextSelected"), FontSize = 11, FontWeight = FontWeights.SemiBold,
        },
    };

    private static Border WindowDetail(JsonElement window, JsonElement[] projects, bool weekly, string? projectFilter,
        HierarchySelectionState selection, Action redraw, Action<string> onOpenChat)
    {
        var body = new StackPanel();
        var used = window.Number("usedPct");
        var dates = weekly ? FormatShortWeekRange(window.Date("startsAt"), window.Date("endsAt"))
            : Format5hRange(window.Date("startsAt"), window.Date("endsAt"));
        var title = new TextBlock
        {
            Text = (weekly ? "Semana · " : "Ventana de 5 h · ") + dates,
            Foreground = Theme("TextPrimary"), FontSize = 14, FontWeight = FontWeights.SemiBold,
        };
        body.Children.Add(title);
        body.Children.Add(new TextBlock
        {
            Text = used.HasValue ? $"{Percent(used)} usado en la cuenta" : "Sin lectura de cuota para estas fechas",
            Foreground = used.HasValue ? UsageColor(used, window.Text("pool"), weekly) : Theme("TextMuted"),
            FontSize = used.HasValue ? 20 : 12, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 1),
            ToolTip = IsCurrent(window) ? "Lectura más reciente de la cuenta en esta ventana."
                : "Mayor uso observado en la cuenta antes del reinicio de la ventana.",
        });
        if (used.HasValue)
        {
            body.Children.Add(QuotaBreakdown(window,
                "El resto del uso queda fuera de los prompts con baja medida. Puede incluir actividad simultánea, otros dispositivos o tramos sin lecturas."));
            if (used > 0 && (window.Number("attributedDropPp") ?? 0) == 0)
                body.Children.Add(new TextBlock
                {
                    Text = "El uso de esta ventana quedó sin repartir entre los prompts registrados.",
                    Foreground = Theme("TextMuted"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 5, 0, 0),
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
                Foreground = Theme("TextMuted"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0),
            });
        }
        body.Children.Add(new Border { Height = 1, Background = Theme("BorderSubtle"), Margin = new Thickness(0, 10, 0, 9) });
        RenderProjectsAndPrompts(body, projects, weekly, selection, redraw, onOpenChat);
        return new Border
        {
            Background = Theme("BgSurfaceAlt"), BorderBrush = Theme("BorderSubtle"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11), Padding = new Thickness(13, 10, 13, 11), Child = body,
        };
    }

    internal static StackPanel QuotaBreakdown(JsonElement window, string remainderHint)
    {
        var exact = window.Number("exactPp") ?? 0;
        var partial = window.Number("partialPp") ?? 0;
        var rest = window.Number("unassignedPp") ?? 0;
        const string exactHint = "Bajas medidas con lecturas completas y sin actividad local simultánea detectada.";
        const string partialHint = "Bajas medidas en un tramo del turno con lecturas comparables.";
        var segments = new[]
        {
            (Label: "Exactos medidos", Value: exact, Color: Theme("AccentPrimary"), Hint: exactHint),
            (Label: "Parciales", Value: partial, Color: Theme("AccentAmber"), Hint: partialHint),
            (Label: "Sin aislar / otros", Value: rest, Color: Theme("TextMuted"), Hint: remainderHint),
        };
        var host = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
        var bar = new Grid { Height = 7, Background = Theme("TrackBg") };
        var legend = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var segment in segments)
        {
            if (segment.Value > 0)
            {
                var span = new Border { Background = segment.Color, ToolTip = segment.Hint };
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
                Width = 7, Height = 7, Background = segment.Color, CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0),
            });
            key.Children.Add(new TextBlock
            {
                Text = $"{segment.Label} {Percent(segment.Value)}", Foreground = Theme("TextMuted"), FontSize = 11.5,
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
                Text = "Sin prompts registrados en esta ventana.", Foreground = Theme("TextMuted"), FontSize = 11.5,
            });
            return;
        }

        if (!slices.Any(s => s.Key == selection.ChatFilterKey))
            selection.ChatFilterKey = null;

        var chats = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        if (slices.Length > 1)
        {
            var all = PeriodButton($"Todos ({slices.Length} chats)", selection.ChatFilterKey is null, false);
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
                Text = slice.Chat.Text("title") ?? "Chat local", Foreground = Theme("TextPrimary"),
                FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            content.Children.Add(new TextBlock
            {
                Text = amount is > 0 ? $"Bajó {Percent(amount)}" : amount == 0 ? "0 % observado" : "Sin baja medida",
                Foreground = amount is > 0 ? Theme("AccentPrimary") : Theme("TextMuted"),
                FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0),
            });
            var meta = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            if (session is not null)
            {
                var open = new TextBlock
                {
                    Text = "Abrir chat →", Foreground = Theme("AccentPrimary"), FontSize = 11.5,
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
                Foreground = Theme("TextMuted"), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            content.Children.Add(meta);
            var chip = new Border
            {
                Background = Theme("BgSurface"), BorderBrush = Theme(slice.Key == selection.ChatFilterKey ? "AccentPrimary" : "BorderSubtle"),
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
        var (page, _, _, _) = selection.PromptPager.Slice(prompts);
        foreach (var (chat, item) in page)
        {
            var preview = CleanPromptPreview(item.Text("preview"));
            var drop = item.Number(metric);
            var dropInfo = FormatPromptDrop(item, weekly);
            var top = new DockPanel();
            var amount = new TextBlock
            {
                Text = dropInfo, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                Foreground = drop.HasValue ? Theme("AccentPrimary") : Theme("TextMuted"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
            };
            DockPanel.SetDock(amount, Dock.Right);
            top.Children.Add(amount);
            top.Children.Add(new TextBlock
            {
                Text = preview, Foreground = Theme("TextPrimary"), FontSize = 12, FontWeight = FontWeights.SemiBold,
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
                Text = string.Join(" · ", meta), Foreground = Theme("TextMuted"), FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var card = new Border
            {
                Background = Theme("BgSurface"), BorderBrush = Theme("BorderSubtle"), BorderThickness = new Thickness(1),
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
        window.Text("windowId") ?? $"{minutes}:{window.Text("pool")}:{window.Text("resetsAt") ?? window.Text("endsAt")}";

    private static Brush UsageColor(double? used, string? pool, bool weekly) =>
        PctBrush(used, Theme(pool == "claude_gpt" ? "AccentPurple" : weekly ? "AccentSecondary" : "AccentPrimary"),
            Theme("AccentAmber"), Theme("AccentDanger"));

    private static string PoolLabel(string? pool) => pool switch
    {
        "gemini" => "Gemini",
        "claude_gpt" => "Claude/GPT",
        "codex" => "Codex",
        _ => "Sin grupo",
    };

    internal static Brush PctBrush(double? pct, Brush normal, Brush warn, Brush danger) => pct switch
    {
        >= 90 => danger,
        >= 70 => warn,
        _ => normal,
    };

    internal static string FormatShortWeekRange(DateTimeOffset? start, DateTimeOffset? end)
    {
        if (!start.HasValue || !end.HasValue) return "Semana";
        var s = start.Value.ToLocalTime();
        var e = end.Value.ToLocalTime();
        return $"{s:dd/MM} → {e:dd/MM}";
    }

    internal static string Format5hRange(DateTimeOffset? start, DateTimeOffset? end)
    {
        if (!start.HasValue || !end.HasValue) return "Ventana";
        var s = start.Value.ToLocalTime();
        var e = end.Value.ToLocalTime();
        return s.Date == e.Date ? $"{s:dd/MM HH:mm} → {e:HH:mm}" : $"{s:dd/MM HH:mm} → {e:dd/MM HH:mm}";
    }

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

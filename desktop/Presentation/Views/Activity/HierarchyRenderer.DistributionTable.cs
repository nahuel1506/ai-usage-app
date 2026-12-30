using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shapes;
using QuotaLab.Presentation.Charts;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    internal static Button ClearDirectorySkill(string skill, Action clear)
    {
        var content = new DockPanel();
        var close = Ui.Icon("IconWinCloseGeo", "AccentPrimary", 10, new Thickness(6, 0, 0, 0));
        DockPanel.SetDock(close, Dock.Right);
        content.Children.Add(close);
        content.Children.Add(Ui.Icon("IconBoltGeo", "AccentPrimary", 13, new Thickness(0, 0, 6, 0)));
        content.Children.Add(new TextBlock { Text = skill, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis });
        var button = ActivityLink(content, "Quitar filtro de skill", _ => clear());
        button.Style = Ui.FindStyle("SubtleAccentButton");
        button.ToolTip = $"Quitar filtro de skill · {skill}";
        button.Margin = new Thickness(9, 0, 0, 0);
        button.Padding = new Thickness(7, 3, 7, 3);
        return button;
    }

    private static FrameworkElement RenderDirectory(ActivityFeed feed, bool hasWeekly, string? scope,
        Action? timeline, Action clearSkill, Action rememberPosition)
    {
        var body = new StackPanel();
        var state = feed.State;
        var entity = feed.Chats ? "chat" : "proyecto";
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        if (timeline is not null)
        {
            var action = new Button
            {
                Content = "Actividad por chat", Style = Ui.FindStyle("MutedReadingLink"),
                ContentTemplate = (DataTemplate)Application.Current.FindResource("ActionCaption"),
                FontSize = 13, Padding = new Thickness(5, 2, 4, 2), VerticalAlignment = VerticalAlignment.Center
            };
            action.SetResourceReference(Ui.HeaderIconProperty, "IconPulseGeo");
            AutomationProperties.SetName(action, "Actividad por chat");
            action.Click += (_, _) => timeline();
            DockPanel.SetDock(action, Dock.Right);
            head.Children.Add(action);
        }
        head.Children.Add(Ui.Icon(feed.Chats ? "IconChatGeo" : "IconFolderGeo", "TextMuted", 17,
            new Thickness(0, 0, 9, 0)));
        var heading = AccountText("Reparto por " + entity, bold: true);
        heading.FontSize = 16.5;
        heading.ToolTip = $"{CountLabel(feed.Rows.Length, entity)} · {CountLabel(feed.Rows.Sum(r => r.Entry.Prompts), "prompt")}";
        head.Children.Add(heading);
        body.Children.Add(head);
        if (scope is not null) body.Children.Add(Meta(scope));
        if (state.SelectedSkill is { } skill)
        {
            var filters = new WrapPanel { Margin = new Thickness(0, 3, 0, 3) };
            filters.Children.Add(Meta(CountLabel(feed.Rows.Sum(r => r.Entry.Prompts), "prompt") + " con la skill"));
            filters.Children.Add(ClearDirectorySkill(skill, clearSkill));
            body.Children.Add(filters);
        }
        if (feed.Rows.Length == 0)
        {
            var empty = AccountText("Sin actividad en esta ventana", muted: true);
            empty.Margin = new Thickness(0, 22, 0, 22);
            body.Children.Add(empty);
            return body;
        }

        var table = new StackPanel();
        var linked = new Dictionary<int, Action<bool>>();
        feed.Measurement.Changed += active =>
        {
            foreach (var (index, highlight) in linked) highlight(active == index);
        };
        body.Children.Add(table);
        var bars = feed.Rows.Any(r => r.Bars.Length > 0);
        var hasCost = feed.Rows.Any(r => r.Entry.Usage.Cost.HasValue);
        if (!hasCost && state.Order == DirectoryOrder.Api) state.Order = DirectoryOrder.Quota;
        // Reordering doesn't change the item's scale, colors, links or measurements.
        // Reuse up to two pages in this feed only, never across filters or reports.
        var rows = new Dictionary<int, (Border Row, Action<bool> Highlight)>();
        (int Layout, int Price, int Height, DateTime Day, TimeZoneInfo Zone)? previous = null;
        int layout = -1;
        void Draw()
        {
            linked.Clear();
            table.Children.Clear();
            var (page, _) = state.Entries.Slice(feed.Ordered().ToArray());
            rememberPosition();
            var sizes = new DirectoryWidths(layout, bars, hasCost && (layout >= 4 || state.Order == DirectoryOrder.Api && layout >= 2));
            var header = sizes.Grid(31);
            void Sort(int column, DirectoryOrder order, string label, string hint)
            {
                var active = state.Order == order;
                var caption = LinkText(label + (active ? state.Ascending ? " ↑" : " ↓" : ""), size: 12.5);
                if (active) caption.Foreground = Ui.Theme("AccentPrimary");
                var button = ActivityLink(caption, hint, _ =>
                {
                    state.Ascending = state.Order == order && !state.Ascending;
                    state.Order = order;
                    state.Entries.Reset();
                    Draw();
                }, muted: true);
                button.Padding = new Thickness(2, 2, 2, 2);
                SetCell(header, button, column, true);
            }
            var label = feed.Chats ? "Chat" : "Proyecto";
            if (layout >= 2) label += feed.Chats ? " y último prompt" : " y último chat";
            var first = AccountText(label, muted: true);
            first.FontSize = 12.5;
            SetCell(header, first, 0);
            if (sizes.Bars > 0)
            {
                var scale = AccountText(feed.Weekly ? "Por día" : "Por hora", muted: true);
                scale.ToolTip = "Cuota por tramo, con la misma escala para todas las filas. Los huecos indican que faltan mediciones.";
                SetCell(header, scale, 1);
            }
            if (sizes.Price > 0) Sort(2, DirectoryOrder.Api, "API · USD", "Ordenar por costo API");
            Sort(3, DirectoryOrder.Quota, layout <= 1 ? "Total" : "Cuota total", "Ordenar por mayor uso");
            Sort(4, DirectoryOrder.LatestPrompt, layout <= 1 ? "Último" : "Último prompt", "Ordenar por último prompt");
            Sort(5, DirectoryOrder.Recent, "Fecha", "Ordenar por actividad más reciente");
            table.Children.Add(header);
            var height = page.Length >= 4 ? 51 : page.Length == 3 ? 62 : 72;
            var appearance = (layout, sizes.Price, height, DateTime.Today, TimeZoneInfo.Local);
            if (previous != appearance || rows.Count + page.Count(item => !rows.ContainsKey(item.Index)) > state.Entries.PageSize * 2)
                rows.Clear();
            previous = appearance;
            foreach (var item in page)
            {
                if (!rows.TryGetValue(item.Index, out var cached))
                {
                    var row = WindowLine(DirectoryLine(feed, item, sizes, height, hasWeekly, out var highlight));
                    row.MouseEnter += (_, _) => feed.Measurement.Preview(item.Index);
                    row.MouseLeave += (_, _) => feed.Measurement.Preview(null);
                    row.IsKeyboardFocusWithinChanged += (_, _) => feed.Measurement.Preview(row.IsKeyboardFocusWithin ? item.Index : null);
                    rows[item.Index] = cached = (row, highlight);
                }
                linked[item.Index] = cached.Highlight;
                cached.Highlight(feed.Measurement.Active == item.Index);
                table.Children.Add(cached.Row);
            }
            if (feed.Rows.Length <= state.Entries.PageSize) return;
            var pager = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
            AddPageButtons(pager, entity + "s", state.Entries, feed.Rows.Length, Draw);
            table.Children.Add(pager);
        }
        void Resize(double width)
        {
            var next = width < 440 ? 0 : width < 550 ? 1 : width < 655 ? 2 : width < 940 ? 3 : 4;
            if (layout == next) return;
            layout = next;
            Draw();
        }
        table.SizeChanged += (_, e) => { if (e.WidthChanged) Resize(e.NewSize.Width); };
        Resize(body.ActualWidth);
        return body;
    }

    // All cells, including the secondary links and the column headers, use these same boundaries.
    private readonly struct DirectoryWidths(int layout, bool bars, bool price)
    {
        public int Bars => bars && layout >= 3 ? 101 : 0;
        public int Price => price ? 110 : 0;
        public int Quota => layout < 2 ? 82 : 104;
        public int Prompt => layout < 2 ? 84 : 122;
        public int Date => layout == 0 ? 53 : 82;

        public Grid Grid(int height, int from = 0, int to = 5)
        {
            var grid = new Grid { MinHeight = height, ClipToBounds = true };
            int[] widths = [-1, Bars, Price, Quota, Prompt, Date];
            for (int i = from; i <= to; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = widths[i] < 0
                    ? new GridLength(1, GridUnitType.Star) : new GridLength(widths[i]) });
            return grid;
        }
    }

    private static Grid DirectoryLine(ActivityFeed feed, DistributionRow item, DirectoryWidths widths, int height,
        bool hasWeekly, out Action<bool> highlight)
    {
        var entry = item.Entry;
        var last = entry.Latest;
        var line = widths.Grid(height);
        var primary = widths.Grid(height, 0, 3);
        var title = new DockPanel { Margin = new Thickness(1, 0, 7, last is not null ? 21 : 0) };
        var marker = new Ellipse { Width = 15, Height = 15, Stroke = item.Color, StrokeThickness = 1.3 };
        var dot = new Grid { Margin = new Thickness(-2, 0, 7, 0) };
        dot.Children.Add(marker);
        dot.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = item.Color });
        title.Children.Add(dot);
        var identity = new Grid();
        identity.ColumnDefinitions.Add(new ColumnDefinition());
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        identity.HorizontalAlignment = HorizontalAlignment.Left;
        var linkedTitle = LinkText(entry.Title, bold: true, size: 14.5);
        SetCell(identity, linkedTitle, 0);
        var count = feed.Chats ? CountLabel(entry.Prompts, "prompt") : CountLabel(entry.Chats, "chat");
        var suffix = AccountText("  ·  " + count, muted: true);
        SetCell(identity, suffix, 1);
        title.SizeChanged += (_, e) => suffix.Visibility = e.NewSize.Width >= 185 ? Visibility.Visible : Visibility.Collapsed;
        title.Children.Add(identity);
        SetCell(primary, title, 0);
        if (widths.Bars > 0)
            SetCell(primary, new SparkBars(item.Bars, feed.Maximum, item.Color) { Width = 95, Height = 24, HorizontalAlignment = HorizontalAlignment.Left }, 1);
        var price = Money(entry.Usage.Cost) + (entry.Usage.PartialCost ? "*" : "");
        if (widths.Price > 0) SetCell(primary, AccountText(price.TrimStart('$')), 2, true);
        var total = QuotaLabel(entry.Measured, entry.Estimated, TotalCaption(entry));
        var original = total.Foreground;
        highlight = selected =>
        {
            marker.Opacity = selected ? 1 : 0;
            total.Foreground = selected ? item.Color : original;
            if (selected) linkedTitle.Foreground = item.Color;
            else linkedTitle.ClearValue(TextBlock.ForegroundProperty);
        };
        total.Margin = new Thickness(0, 0, 2, 0);
        SetCell(primary, total, 3, true);
        var entity = feed.Chats ? "chat" : "proyecto";
        var open = ActivityLink(primary, $"Abrir {entity} {entry.Title}", _ => { if (entry.Id is { } id) feed.Open(id); });
        var tokens = entry.Usage.Tokens is { } n ? ShortNumber(n) + (entry.Usage.PartialTokens ? "*" : "") : "—";
        var hint = DirectoryHint(entry, feed.Chats, feed.State.SelectedSkill is null && !feed.Weekly && hasWeekly, price, tokens)
            + Environment.NewLine + (feed.State.SelectedSkill is { } skill ? $"{skill} · {entry.SkillOrigin}" : CountLabel(entry.SkillCount, "skill"));
        SetAction(open, entry.Id is not null && (!feed.Chats || entry.Id.Length > 0), hint);
        Grid.SetColumnSpan(open, 4);
        SetCell(line, open, 0);
        if (last is null)
        {
            SetCell(line, AccountText("—", muted: true), 4, true);
            SetCell(line, AccountText("—", muted: true), 5, true);
            return line;
        }

        var subtitle = feed.Chats ? last.Preview : last.Title;
        var subText = LinkText(subtitle, size: 12.5);
        var sub = ActivityLink(subText, feed.Chats ? "Ver mensaje de " + entry.Title : "Ir al chat " + last.Title,
            _ => { if (feed.Chats) feed.Inspect(last); else feed.OpenChat(last.Session); }, muted: true);
        SetAction(sub, feed.Chats ? feed.CanInspect(last) : last.Session.Length > 0, subtitle);
        sub.HorizontalAlignment = HorizontalAlignment.Left;
        sub.Margin = new Thickness(20, 20, 8, 0);
        sub.Height = 20;
        SetCell(line, sub, 0);

        var prompt = widths.Grid(height, 4, 5);
        var cell = last.Quota.Cell(last.Item, feed.Weekly);
        var same = entry.IsOnlyPrompt(cell.Attributed);
        var quantity = AccountText(same ? "Igual al total" : cell.ListAmount, bold: !same, muted: same || cell.Attributed is null);
        if (!same && cell.Attributed.HasValue)
        {
            quantity.Foreground = Ui.Theme("AccentPrimary");
            quantity.FontSize = 15;
        }
        quantity.Margin = new Thickness(0, 0, 2, 0);
        SetCell(prompt, quantity, 0, true);
        var date = new StackPanel { Margin = new Thickness(0, 0, 2, 0) };
        var stamp = last.At!.Value.ToLocalTime();
        var time = LinkText(stamp.ToString("HH:mm", Locale));
        var day = AccountText(PromptPreview.ShortDay(last.At), muted: true);
        day.TextAlignment = time.TextAlignment = TextAlignment.Right;
        date.Children.Add(time);
        date.Children.Add(day);
        SetCell(prompt, date, 1, true);
        var latest = ActivityLink(prompt, "Ver último prompt de " + entry.Title, _ => feed.Inspect(last));
        SetAction(latest, feed.CanInspect(last), $"{last.Preview}\n{PromptPreview.ShortStamp(last.At)} · {cell.ListAmount}\n{cell.Hint}");
        Grid.SetColumnSpan(latest, 2);
        SetCell(line, latest, 4);
        return line;
    }

    private static string TotalCaption(ActivityDirectoryEntry entry) =>
        entry.Total.HasValue ? ActivityPeriod.FormatTotal(entry.Measured, entry.Estimated)
            : entry.Reading == ActivityReading.Shared ? "Compartida" : "Sin atribuir";

    private static string DirectoryHint(ActivityDirectoryEntry row, bool chat, bool showWeek, string price, string tokens)
    {
        var lines = new List<string> { row.Title };
        if (row.Last is { } last) lines.Add($"Última actividad · {LocalTime(last)}");
        if (chat && row.Preview is { } preview) lines.Add(preview);
        if (!chat) lines.Add($"{CountLabel(row.Chats, "chat")}" + (row.LatestChat is { } title ? $" · {title}" : ""));
        if (row.Models.Length > 0) lines.Add("Modelos · " + ShortList(row.Models));
        lines.Add($"{Number(row.Complete)} de {Number(row.Prompts)} prompts con medición completa");
        if (row.Measured is { } measured)
            lines.Add($"Medida · {Percent(measured)}" + (row.Reading == ActivityReading.Partial ? " · parcial" : ""));
        if (row.Estimated > 0) lines.Add($"Estimada · {QuotaEstimate.Format(row.Estimated)}");
        lines.Add($"Tokens · {tokens}    API · {price}");
        if (showWeek)
        {
            var parts = row.Source.Rows("weekDrops").ToArray();
            if (parts.Length > 1) lines.Add(WeekSegmentsHint(parts));
            else if (row.Source.Number("dropWeek") is { } week) lines.Add($"Cuota semanal en este tramo · {Percent(week)}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static TextBlock QuotaLabel(double? measured, double estimated, string missing = "—")
    {
        if (!measured.HasValue && estimated <= 0) return AccountText(missing, muted: true);
        var text = AccountText(ActivityPeriod.FormatTotal(measured, estimated), bold: true);
        text.FontSize = 16;
        return text;
    }
}

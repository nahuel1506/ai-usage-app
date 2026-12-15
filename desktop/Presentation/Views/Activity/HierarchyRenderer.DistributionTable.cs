using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static string TotalPrice(ActivityDirectoryEntry[] entries)
    {
        if (!entries.Any(e => e.Cost.HasValue)) return "—";
        return "US" + Money(entries.Sum(e => e.Cost)) +
            (entries.Any(e => e.Cost is null || e.PartialCost) ? " · parcial" : "");
    }

    private static FrameworkElement AccountTotals(ActivityDirectoryEntry[] entries)
    {
        var grid = new Grid { Margin = new Thickness(9, 0, 9, 0) };
        void Metric(string label, string value, HorizontalAlignment align)
        {
            var column = grid.ColumnDefinitions.Count;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(column == 2 ? 1.5 : 1, GridUnitType.Star) });
            var panel = new StackPanel { HorizontalAlignment = align, ToolTip = $"{label} · {value}" };
            panel.Children.Add(AccountText(label, muted: true));
            var number = AccountText(value, bold: true);
            number.FontSize = 19;
            panel.Children.Add(new Viewbox { StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left, Child = number, Margin = new Thickness(0, 3, 0, 0) });
            Grid.SetColumn(panel, column);
            grid.Children.Add(panel);
        }
        var tokens = entries.Any(e => e.Tokens.HasValue) ? ShortNumber(entries.Sum(e => e.Tokens)) : "—";
        if (tokens != "—" && entries.Any(e => e.PartialTokens || e.Tokens is null)) tokens += "*";
        Metric("Prompts", Number(entries.Sum(e => e.Prompts)), HorizontalAlignment.Left);
        Metric("Tokens", tokens, HorizontalAlignment.Center);
        Metric("Equivalente API", TotalPrice(entries), HorizontalAlignment.Right);
        return grid;
    }

    internal static Button ClearDirectorySkill(string skill, Action clear)
    {
        var content = new DockPanel();
        var close = Ui.Icon("IconWinCloseGeo", Ui.Theme("AccentPrimary"), 10, new Thickness(6, 0, 0, 0));
        DockPanel.SetDock(close, Dock.Right);
        content.Children.Add(close);
        content.Children.Add(Ui.Icon("IconBoltGeo", Ui.Theme("AccentPrimary"), 13, new Thickness(0, 0, 6, 0)));
        content.Children.Add(new TextBlock { Text = skill, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis });
        var button = AccountLink(content, "Quitar filtro de skill", clear);
        button.Style = Ui.FindStyle("SubtleAccentButton");
        button.ToolTip = $"Quitar filtro de skill · {skill}";
        button.Margin = new Thickness(9, 0, 0, 0);
        button.Padding = new Thickness(7, 3, 7, 3);
        return button;
    }

    private static FrameworkElement DirectorySkillCell(ActivityDirectoryEntry entry, bool filtered)
    {
        if (filtered)
        {
            var origin = AccountText(entry.SkillOrigin, muted: true);
            origin.TextWrapping = TextWrapping.Wrap;
            origin.TextAlignment = TextAlignment.Right;
            return origin;
        }
        if (entry.SkillCount == 0) return AccountText("—", muted: true);
        var count = new StackPanel { Orientation = Orientation.Horizontal };
        count.Children.Add(Ui.Icon("IconBoltGeo", Ui.Theme("TextMuted"), 13, new Thickness(0, 0, 4, 0)));
        count.Children.Add(AccountText(Number(entry.SkillCount), muted: true));
        return count;
    }

    private static void RenderDirectory(StackPanel body, ActivityDirectoryEntry[] entries, bool chats,
        bool weekly, bool hasWeekly, ActivityDirectoryState state, Action redraw, Action<string> open, string? scope, bool summary,
        string? selectedSkill = null, Action? clearSkill = null)
    {
        var entity = chats ? "chat" : "proyecto";
        var filtered = selectedSkill is not null;
        var ordered = state.Order switch
        {
            DirectoryOrder.Quota => entries.OrderByDescending(e => e.Total).ThenByDescending(e => e.Last),
            DirectoryOrder.Api => entries.OrderByDescending(e => e.Cost).ThenByDescending(e => e.Last),
            _ => entries.OrderByDescending(e => e.Last).ThenByDescending(e => e.Total)
        };
        var (page, _) = state.Entries.Slice(ordered.ThenBy(e => e.Title, TextOrder).ToArray());
        var maximum = entries.Max(e => e.Total) ?? 0;

        var head = new DockPanel { Margin = new Thickness(6, 8, 6, 12) };
        var price = new StackPanel { Orientation = Orientation.Horizontal, ToolTip = filtered
            ? "Costo estimado de los prompts coincidentes a precios de API. Incluye todo el prompt."
            : "Costo estimado de todos los prompts de la ventana a precios de API." };
        price.Children.Add(Ui.Icon("IconDollarGeo", Ui.Theme("TextMuted"), 16, new Thickness(0, 0, 5, 0)));
        var api = AccountText("Equivalente API", muted: true);
        api.Margin = new Thickness(0, 0, 7, 0);
        price.Children.Add(api);
        price.Children.Add(AccountText(TotalPrice(entries), bold: true));
        DockPanel.SetDock(price, Dock.Right);
        if (!summary || filtered) head.Children.Add(price);
        var titles = new WrapPanel();
        var title = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Ui.Icon(chats ? "IconChatGeo" : "IconFolderGeo", Ui.Theme("TextMuted"), 16, new Thickness(0, 0, 7, 0)));
        var heading = AccountText(CountLabel(entries.Length, entity) + (scope is null ? "" : " · " + scope), bold: true);
        heading.FontSize = 15;
        heading.ToolTip = heading.Text;
        title.Children.Add(heading);
        titles.Children.Add(title);
        if (selectedSkill is not null && clearSkill is not null)
            titles.Children.Add(ClearDirectorySkill(selectedSkill, clearSkill));
        head.Children.Add(titles);
        body.Children.Add(head);
        if (filtered)
        {
            var explanation = Meta("Cuota y API de los prompts coincidentes");
            explanation.Margin = new Thickness(6, 0, 6, 4);
            body.Children.Add(explanation);
        }

        var table = new StackPanel();
        body.Children.Add(table);
        var layout = -1;
        void Draw(double width)
        {
            var next = width < 510 ? 0 : width < 720 ? 1 : width < 845 ? 2 : 3;
            if (layout == next) return;
            layout = next;
            table.Children.Clear();
            api.Text = layout == 0 ? "API" : "Equivalente API";
            Grid Line(int height)
            {
                var line = new Grid { MinHeight = height, Margin = new Thickness(6, 0, 6, 0) };
                foreach (var pixels in new[] { layout >= 2 ? 128 : 104, -1, layout < 2 ? 0 : 82,
                            layout < 2 ? 0 : filtered ? 115 : 74, layout < 3 ? 0 : 94,
                            layout < 1 ? 0 : 94, layout >= 2 ? 88 : 72, 22 })
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = pixels < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(pixels) });
                return line;
            }
            var header = Line(32);
            void Sort(int column, DirectoryOrder order, string label, string hint)
            {
                var caption = AccountText(label + (state.Order == order ? " ↓" : ""), muted: true);
                if (state.Order == order) caption.Foreground = Ui.Theme("AccentPrimary");
                var link = AccountLink(caption, hint, () =>
                {
                    if (state.Order == order) return;
                    state.Order = order;
                    state.Entries.Reset();
                    redraw();
                });
                link.ToolTip = hint;
                link.HorizontalAlignment = column == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                SetCell(header, link, column);
            }
            Sort(0, DirectoryOrder.Quota, weekly ? "Semanal" : "Cuota 5 h", "Ordenar por mayor uso");
            SetCell(header, AccountText(chats ? "Chat" : "Proyecto", muted: true), 1);
            if (layout >= 2)
            {
                SetCell(header, AccountText("Prompts", muted: true), 2, true);
                var skillColumn = AccountText(filtered ? "Origen" : "Skills", muted: true);
                skillColumn.ToolTip = filtered ? "Origen de la skill en los prompts coincidentes." : "Cantidad de skills distintas con carga registrada.";
                SetCell(header, skillColumn, 3, true);
            }
            if (layout >= 3) SetCell(header, AccountText("Tokens", muted: true), 4, true);
            if (layout > 0) Sort(5, DirectoryOrder.Api, "API · USD", "Ordenar por costo API");
            Sort(6, DirectoryOrder.Recent, "Último", "Ordenar por actividad más reciente");
            table.Children.Add(WindowLine(header));
            foreach (var entry in page)
            {
                var line = Line(56);
                var measured = entry.Measured;
                var label = QuotaLabel(measured, entry.Estimated, entry.Reading == ActivityReading.Shared ? "Compartida" : "Sin atribuir");
                var quota = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                quota.Children.Add(label);
                if (entry.Total.HasValue)
                {
                    var bar = QuotaMeter(measured ?? 0, entry.Estimated, maximum);
                    bar.Height = 4;
                    bar.Margin = new Thickness(0, 5, 0, 0);
                    quota.Children.Add(bar);
                }
                SetCell(line, quota, 0);
                var name = new StackPanel();
                name.Children.Add(AccountText(entry.Title, bold: true));
                var description = chats ? string.Join(" / ", entry.Models)
                    : CountLabel(entry.Chats, "chat") + (entry.LatestChat is null ? "" : " · " + entry.LatestChat.ReplaceLineEndings(" "));
                var skillText = filtered ? entry.SkillOrigin : CountLabel(entry.SkillCount, "skill");
                var priceText = Money(entry.Cost) + (entry.PartialCost ? "*" : "");
                if (layout < 2)
                {
                    var sub = CountLabel(entry.Prompts, "prompt") + " · " + skillText + (layout == 0 ? " · " + priceText : "");
                    var details = AccountText(sub, muted: true);
                    details.TextWrapping = TextWrapping.Wrap;
                    details.Margin = new Thickness(0, 2, 0, 0);
                    name.Children.Add(details);
                }
                if (layout > 0 && description.Length > 0)
                    name.Children.Add(AccountText(description, muted: true));
                SetCell(line, name, 1);
                var tokens = entry.Tokens is { } n ? ShortNumber(n) + (entry.PartialTokens ? "*" : "") : "—";
                if (layout >= 2)
                {
                    SetCell(line, AccountText(Number(entry.Prompts)), 2, true);
                    SetCell(line, DirectorySkillCell(entry, filtered), 3, true);
                }
                if (layout >= 3) SetCell(line, AccountText(tokens), 4, true);
                if (layout > 0) SetCell(line, AccountText(priceText.TrimStart('$')), 5, true);
                var date = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
                var last = entry.Last?.ToLocalTime();
                date.Children.Add(AccountText(last?.ToString("HH:mm", Locale) ?? "—"));
                if (last.HasValue)
                {
                    var day = AccountText(last.Value.ToString("d MMM", Locale), muted: true);
                    day.TextAlignment = TextAlignment.Right;
                    date.Children.Add(day);
                }
                SetCell(line, date, 6);
                SetCell(line, Ui.Icon("IconChevronRightGeo", Ui.Theme("TextMuted"), 14), 7, true);
                var link = AccountLink(line, $"Abrir {entity} {entry.Title}", () => { if (entry.Id is { } id) open(id); });
                link.IsEnabled = entry.Id is not null && (!chats || entry.Id.Length > 0);
                var hint = DirectoryHint(entry, chats, !filtered && !weekly && hasWeekly, priceText, tokens)
                    + Environment.NewLine + (filtered ? $"{selectedSkill} · {skillText}" : skillText);
                link.ToolTip = hint;
                AutomationProperties.SetHelpText(link, hint);
                table.Children.Add(WindowLine(link));
            }
        }
        table.SizeChanged += (_, e) => { if (e.WidthChanged) Draw(e.NewSize.Width); };
        Draw(body.ActualWidth);
        if (entries.Length <= state.Entries.PageSize) return;
        var pager = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        AddPageButtons(pager, entity + "s", state.Entries, entries.Length, redraw);
        body.Children.Add(pager);
    }

    private static string DirectoryHint(ActivityDirectoryEntry row, bool chat, bool showWeek, string price, string tokens)
    {
        var lines = new List<string> { row.Title };
        if (row.Last is { } last) lines.Add($"Última actividad · {LocalTime(last)}");
        if (chat && row.Preview is { } preview) lines.Add(CleanPromptPreview(preview).ReplaceLineEndings(" "));
        if (!chat && row.LatestChat is { } title) lines.Add($"{CountLabel(row.Chats, "chat")} · {title}");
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

    private static FrameworkElement QuotaLabel(double? measured, double estimated, string missing = "—")
    {
        if (!measured.HasValue && estimated <= 0) return AccountText(missing, muted: true);
        var amounts = new WrapPanel();
        var mixed = measured.HasValue && estimated > 0;
        if (measured is { } amount)
        {
            var text = AccountText(Percent(amount), bold: true);
            text.FontSize = mixed ? 12 : 14;
            if (mixed) text.Margin = new Thickness(0, 0, 7, 0);
            amounts.Children.Add(text);
        }
        if (estimated > 0)
        {
            var estimate = AccountText(QuotaEstimate.Format(estimated), bold: true);
            estimate.Foreground = Ui.Theme("AccentPrimary");
            estimate.FontSize = mixed ? 12 : 14;
            amounts.Children.Add(estimate);
        }
        return amounts;
    }
}

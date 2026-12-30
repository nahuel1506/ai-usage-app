using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static FrameworkElement RecentActivity(ActivityFeed feed, Action rememberPosition)
    {
        var prompts = feed.Prompts;
        ActivityDirectoryEntry? currentChat = null;
        var state = feed.State;
        var index = state.BrowsedPrompt is { } cursor
            ? Array.FindIndex(prompts, m => m.Session == cursor.Session && m.Key == cursor.Key) : 0;
        if (index <= 0) { state.BrowsedPrompt = null; index = 0; }

        var chatCaption = AccountText("", muted: true);
        var chatIcon = Ui.Icon("IconChatGeo", "AccentPrimary", 16, new Thickness(0, 0, 8, 0));
        var heading = new DockPanel();
        heading.Children.Add(chatIcon);
        heading.Children.Add(chatCaption);
        var chatContent = new StackPanel();
        chatContent.Children.Add(heading);
        var chat = ActivityLink(chatContent, "Ver chat reciente", _ => feed.OpenChat(prompts[index].Session));
        var details = new StackPanel();
        var prompt = ActivityLink(details, "Ver prompt destacado", _ => feed.Inspect(prompts[index]));
        var clock = new DockPanel();
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(tools, Dock.Right);
        clock.Children.Add(tools);
        clock.Children.Add(Ui.Icon("IconClockGeo", "TextMuted", 16, new Thickness(0, 0, 8, 0)));
        var caption = AccountText("", muted: true);
        clock.Children.Add(caption);
        var right = new StackPanel();
        right.Children.Add(clock);
        right.Children.Add(prompt);
        var root = SplitArea(chat, right, new GridLength(42, GridUnitType.Star), 785, 20, 26);
        root.Margin = new Thickness(0, 0, 0, 21);
        chat.VerticalAlignment = VerticalAlignment.Top;
        chatCaption.FontSize = caption.FontSize = 14;
        chatCaption.FontWeight = caption.FontWeight = FontWeights.Medium;
        heading.Height = clock.Height = 24;
        var latest = ActivityLink(LinkText("Volver al último"), "Volver al último prompt del período", muted: true);
        latest.Padding = new Thickness(6, 1, 6, 1);
        tools.Children.Add(latest);
        var older = Arrow(1, "Prompt anterior");
        var newer = Arrow(-1, "Prompt siguiente");
        latest.Click += (_, _) => GoTo(0);
        older.Click += (_, _) => GoTo(index + 1);
        newer.Click += (_, _) => GoTo(index - 1);
        tools.Visibility = prompts.Length > 1 ? Visibility.Visible : Visibility.Collapsed;

        Button Arrow(int step, string label)
        {
            var icon = Ui.Icon("IconChevronRightGeo", "TextMuted", 13, new Thickness(), 1.6);
            if (step > 0) icon.LayoutTransform = new RotateTransform(180);
            var button = ActivityLink(icon, label, muted: true);
            button.ToolTip = label + (step > 0 ? " (←)" : " (→)");
            button.Width = 30;
            button.Height = 24;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            tools.Children.Add(button);
            return button;
        }

        void GoTo(int next)
        {
            if (next < 0 || next >= prompts.Length) return;
            index = next;
            var item = prompts[index];
            var source = feed.Source(item);
            if (feed.Chats) currentChat = source.Entry;
            else if (currentChat is null || !currentChat.Source.Equals(item.Chat))
                currentChat = source.Entry.ChatFor(item);
            var entry = currentChat;
            var row = item.ToRow(feed.Weekly);
            var single = entry.IsOnlyPrompt(row.Quota.Attributed);
            var count = CountLabel(entry.Prompts, "prompt") + (single ? " en este período" : "");
            var context = feed.Chats ? count : $"{source.Entry.Title}   ·   {count}";
            var amount = TotalCaption(entry);
            var chatStatus = feed.Weekly ? "Total semanal" : "Total de 5 h";
            var info = string.Join("    ·    ", new[] { row.ModelAndEffort, row.Duration,
                UsdAmount(row.CostUsd, row.PartialCost) }.Where(s => s.Length > 0 && s != "—"));
            state.BrowsedPrompt = index == 0 ? null : (item.Session, item.Key);
            rememberPosition();
            chatCaption.Text = index == 0 ? "Chat más reciente" : "Chat del prompt";
            ((System.Windows.Shapes.Path)chatIcon.Child).Stroke = source.Color;
            if (chatContent.Children.Count > 1) chatContent.Children.RemoveAt(1);
            chatContent.Children.Add(RecentBody(entry.Title, AccountText(context, muted: true), single ? null : amount, chatStatus,
                entry.Total.HasValue, accent: false));
            SetAction(chat, !string.IsNullOrEmpty(item.Session), $"{entry.Title} · {context}\n{chatStatus} · {amount}");
            var name = index != 0 ? $"Prompt {Number(index + 1)} de {Number(prompts.Length)}"
                : prompts.Length == 1 ? "Único prompt" : "Último prompt";
            caption.Text = $"{name}   ·   {PromptPreview.ShortStamp(item.At)}";
            var note = single ? "Total del chat" : row.Quota.Reading switch
            {
                ActivityReading.Partial => "Medición parcial",
                ActivityReading.Shared when row.Quota.Estimate is null => "Uso simultáneo",
                ActivityReading.Missing when !row.Quota.CrossedReset => "Sin medición",
                _ when entry.Total.HasValue && row.Quota.Attributed <= entry.Total + .005 => "Incluido en el total",
                _ => row.Quota.Status
            };
            details.Children.Clear();
            var meta = new DockPanel();
            if (row.CostUsd.HasValue)
            {
                var cost = AccountText(UsdAmount(row.CostUsd, row.PartialCost), muted: true);
                cost.Margin = new Thickness(12, 0, 0, 0);
                DockPanel.SetDock(cost, Dock.Right);
                meta.Children.Add(cost);
            }
            meta.HorizontalAlignment = HorizontalAlignment.Left;
            var model = new ModelMetadata { Model = row.Model, Effort = row.Effort, Duration = row.Duration };
            System.Windows.Documents.TextElement.SetFontSize(model, 12.5);
            meta.Children.Add(model);
            details.Children.Add(RecentBody(row.Label, meta, row.Quota.ListAmount, note,
                row.Quota.Attributed.HasValue, accent: true));
            SetAction(prompt, feed.CanInspect(item), $"{row.Label}\n{info}\n{row.Quota.Hint}");
            bool needsFocus = latest.IsKeyboardFocused && index == 0 || older.IsKeyboardFocused && index == prompts.Length - 1 ||
                newer.IsKeyboardFocused && index == 0;
            older.IsEnabled = index < prompts.Length - 1;
            newer.IsEnabled = index > 0;
            latest.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (needsFocus) (index == 0 ? older : newer).Focus();
            if (root.IsMouseOver) feed.Measurement.Preview(source.Index);
        }
        root.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Left or Key.Right)) return;
            GoTo(index + (e.Key == Key.Left ? 1 : -1));
            e.Handled = true;
        };
        root.MouseEnter += (_, _) => feed.Measurement.Preview(feed.Source(prompts[index]).Index);
        root.MouseLeave += (_, _) => feed.Measurement.Preview(null);
        GoTo(index);
        return root;
    }

    private static void SetAction(Button control, bool available, string hint)
    {
        control.IsHitTestVisible = control.Focusable = available;
        AutomationProperties.SetHelpText(control, hint);
    }

    private static FrameworkElement RecentBody(string title, FrameworkElement meta, string? amount, string caption,
        bool numeric, bool accent)
    {
        var line = new DockPanel();
        var arrow = Ui.Icon("IconChevronRightGeo", accent ? "AccentPrimary" : "TextMuted", 14, new Thickness(9, 0, 0, 18));
        DockPanel.SetDock(arrow, Dock.Right);
        line.Children.Add(arrow);
        if (amount is not null)
        {
            var qty = AccountText(amount, bold: true);
            qty.FontSize = numeric ? accent ? 25 : 23 : 15;
            if (accent && numeric) qty.Foreground = Ui.Theme("AccentPrimary");
            qty.HorizontalAlignment = HorizontalAlignment.Right;
            var number = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
            var box = new Viewbox { MaxWidth = 148, Height = 32, HorizontalAlignment = HorizontalAlignment.Right,
                StretchDirection = StretchDirection.DownOnly, Child = qty };
            number.Children.Add(box);
            var label = AccountText(caption, muted: true);
            label.TextAlignment = TextAlignment.Right;
            label.Margin = new Thickness(0, 2, 0, 0);
            number.Children.Add(label);
            DockPanel.SetDock(number, Dock.Right);
            line.Children.Add(number);
        }
        var name = LinkText(title, bold: true, size: accent ? 16 : 18);
        name.FontWeight = accent ? FontWeights.Medium : FontWeights.SemiBold;
        var words = new StackPanel();
        words.Children.Add(new Grid { Height = 32, Children = { name } });
        meta.Margin = new Thickness(0, 2, 0, 0);
        words.Children.Add(meta);
        line.Children.Add(words);
        return line;
    }
}

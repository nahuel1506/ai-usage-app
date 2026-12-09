using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static void RenderDistribution(StackPanel body, JsonElement window, bool weekly, bool showPool,
        bool hasWeekly, string? project, JsonElement[] projects, WindowEntry[] chats, WindowBenchmarkSummary benchmarks,
        ActivityDirectoryState state, Action redraw, Action<string> openProject, Action<string> openChat, Action? openBenchmarks,
        JsonElement modelHistory)
    {
        var period = WindowSelection(window, weekly ? 10080 : 300);
        if (project is not null && chats.Length == 0)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 48, 0, 40) };
            empty.Children.Add(Ui.Icon("IconChatGeo", Ui.Theme("TextMuted"), 23, new Thickness(0, 0, 0, 10)));
            var message = AccountText("Sin actividad en este período", bold: true);
            message.FontSize = 15;
            empty.Children.Add(message);
            var date = AccountText(ContextLabel(period), muted: true);
            date.HorizontalAlignment = HorizontalAlignment.Center;
            date.Margin = new Thickness(0, 5, 0, 0);
            empty.Children.Add(date);
            body.Children.Add(empty);
            return;
        }
        var allocation = ActivityAllocationData.From(window, weekly, project, null, benchmarkPp: benchmarks.AttributedDropPp);
        var heading = period.CalendarWeek ? ContextLabel(period) :
            !weekly ? period.Label : period.IsCurrent ? "Esta semana" :
            ActivityPeriod.FormatInterval(period.Start, period.End, weekly, period.Label);
        if (showPool && period.Pool is { } pool) heading = Ui.PoolLabel(pool) + "  ·  " + heading;
        var details = new DockPanel();
        var counters = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        AddCounter("IconNavActivityGeo", CountLabel(chats.Length, "chat"));
        AddCounter("IconListGeo", CountLabel(chats.Sum(c => c.Items.Length), "prompt"));
        void AddCounter(string icon, string content)
        {
            counters.Children.Add(Ui.Icon(icon, Ui.Theme("TextMuted"), 15, new Thickness(14, 0, 6, 0)));
            counters.Children.Add(AccountText(content, muted: true));
        }
        DockPanel.SetDock(counters, Dock.Right);
        details.Children.Add(counters);
        var title = AccountText(heading, bold: true);
        title.FontSize = 15;
        title.TextWrapping = TextWrapping.Wrap;
        title.ToolTip = period.Label;
        details.Children.Add(title);
        body.Children.Add(details);

        var ring = new ActivityAccountRing(allocation.Usage, project is not null);
        var figure = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        figure.Children.Add(ring);
        if ((project is null ? allocation.Balance : allocation.Account) is { } value)
        {
            var amount = AccountText("", muted: true);
            if (project is not null) amount.Inlines.Add(new Run("Cuenta · "));
            amount.Inlines.Add(new Run(Percent(value)) { Foreground = Ui.Theme("TextPrimary"), FontWeight = FontWeights.SemiBold });
            amount.Inlines.Add(new Run(project is not null ? " usada" : period.IsCurrent ? " disponible" : " sin usar"));
            amount.HorizontalAlignment = HorizontalAlignment.Center;
            amount.Margin = new Thickness(0, 8, 0, 0);
            figure.Children.Add(amount);
        }

        var split = new Grid { Margin = new Thickness(0, 12, 0, 18) };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(29, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(71, GridUnitType.Star) });
        split.Children.Add(figure);
        var table = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 0, 0, 0) };
        Grid.SetColumn(table, 1);
        split.Children.Add(table);
        body.Children.Add(new Border { BorderBrush = Ui.Theme("BorderSubtle"), BorderThickness = new Thickness(0, 0, 0, 1), Child = split });
        split.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            var width = e.NewSize.Width;
            ring.Width = ring.Height = Math.Clamp(width * .22, 122, 180);
            table.Margin = new Thickness(width < 620 ? 10 : 22, 0, 0, 0);
        };

        if (project is null)
            AccountProjects(table, ring, projects, allocation, weekly, window, benchmarks, openProject, openBenchmarks, state, redraw);
        else
            ProjectChats(table, ring, chats, allocation, weekly, hasWeekly, period.IsCurrent, project, state, redraw, openProject, openChat);
        var models = AccountModelUsage.Group(chats.SelectMany(c => c.Items), weekly);
        if (models.Length != 0)
            AccountModels(body, models, state.Models, redraw, weekly: weekly,
                history: model => ModelQuotaHistory.ForScope(modelHistory, period.Pool, project, weekly, model));
        if (project is null && benchmarks.Runs.Length > 0) RenderWindowBenchmarks(body, benchmarks, openBenchmarks);
    }

    private static TextBlock AccountText(string text, bool bold = false, bool muted = false) => new()
    {
        Text = text, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, FontSize = muted ? 12 : 13,
        Foreground = Ui.Theme(muted ? "TextMuted" : "TextPrimary"), VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static Button AccountLink(FrameworkElement content, string name, Action action)
    {
        var button = Command("", action);
        button.Content = content;
        button.Padding = button.BorderThickness = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static FrameworkElement AccountCaption(string text, string icon)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        line.Children.Add(Ui.Icon(icon, Ui.Theme("TextMuted"), 14, new Thickness(0, 0, 6, 0)));
        line.Children.Add(AccountText(text, muted: true));
        return line;
    }

    private static StackPanel WithInfo(FrameworkElement label)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        line.Children.Add(label);
        line.Children.Add(Ui.Icon("IconInfoGeo", Ui.Theme("TextMuted"), 14, new Thickness(5, 0, 0, 0)));
        return line;
    }
}

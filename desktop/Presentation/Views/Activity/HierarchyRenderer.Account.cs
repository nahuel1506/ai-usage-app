using System.Text.Json;
using QuotaLab.Core.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Shapes;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static void RenderDistribution(StackPanel body, JsonElement window, bool weekly, bool showPool,
        bool hasWeekly, string? project, string? projectName, ActivityDirectoryEntry[] entries, WindowBenchmarkSummary benchmarks,
        ActivityDirectoryState state, Action<string> open, Action<string> openChat, Action<BenchmarkRun>? openBenchmarks,
        JsonElement modelHistory, JsonElement accountUsage, Action<ActivityPromptSelection>? inspect, Action? timeline,
        Action<string?>? onSelectSkill)
    {
        var period = WindowSelection(window, weekly ? 10080 : 300);
        var allocation = ActivityAllocationData.From(window, weekly, project, null, benchmarkPp: benchmarks.AttributedDropPp);
        var chats = project is not null;
        var scope = showPool && period.Pool is { } pool ? Ui.PoolLabel(pool) : null;
        if (period.CalendarWeek) scope = "Actividad por fecha";
        if (period.Start is null || period.End is null) timeline = null;

        var directory = new StackPanel();
        body.Children.Add(directory);
        var history = SkillHistory.Directory(entries, projectName, period);
        state.ResolveSkill(history.Skills);
        if (entries.Length == 0) state.Reset();

        void SelectSkill(string? name)
        {
            if (onSelectSkill != null)
            {
                onSelectSkill(name);
                return;
            }
            state.SetSkill(name == state.SelectedSkill ? null : name);
            Draw();
            directory.BringIntoView(new Rect(0, 0, 1, 1));
        }

        void Draw()
        {
            directory.Children.Clear();
            var visible = state.SelectedSkill is not { } selected ? entries
                : entries.Select(e => e.ForSkill(selected)).OfType<ActivityDirectoryEntry>().ToArray();
            var feed = new ActivityFeed(visible, period, window.Date("through"), chats, state, open, openChat, inspect);
            if (feed.Prompts.Length > 0)
                directory.Children.Add(RecentActivity(feed));
            var table = RenderDirectory(feed, hasWeekly, scope, timeline, () => SelectSkill(null));
            if (entries.Length > 0 || !chats && allocation.Account.HasValue)
            {
                var overview = DirectoryTotal(allocation, window, period, accountUsage, feed);
                var split = SplitArea(overview, table, new GridLength(24, GridUnitType.Star), 755, 0, 28);
                var distribution = new StackPanel();
                distribution.Children.Add(split);
                distribution.Children.Add(feed.Measurement);
                distribution.PreviewKeyDown += feed.Measurement.HandleEscape;
                var comparison = WindowLine(distribution);
                comparison.BorderThickness = new Thickness(0, feed.Prompts.Length > 0 ? 1 : 0, 0, 0);
                comparison.Padding = new Thickness(0, 16, 0, 24);
                directory.Children.Add(comparison);
            }
            else directory.Children.Add(table);
            if (!chats && allocation.Account is null && (!period.CalendarWeek || entries.Length == 0))
                directory.Children.Add(AccountText("Sin lectura de la cuenta", muted: true));
            if (chats && allocation.Usage > allocation.Account)
                directory.Children.Add(AccountText("La medición del proyecto supera la de la cuenta.", muted: true));
            if (visible.Length == 0) return;
            var summaries = WindowLine(DirectorySummaries(visible, weekly, state,
                model => ModelQuotaHistory.ForScope(modelHistory, period.Pool, project, weekly, model),
                history, SelectSkill));
            summaries.Padding = new Thickness(0, 24, 0, 16);
            directory.Children.Add(summaries);
            AddDirectoryNotes(directory, visible);
        }
        Draw();

        if (!chats && benchmarks.Runs.Length > 0)
        {
            var runs = new StackPanel();
            body.Children.Add(runs);
            void DrawRuns()
            {
                runs.Children.Clear();
                RenderWindowBenchmarks(runs, benchmarks, state.Benchmarks, DrawRuns, openBenchmarks);
            }
            DrawRuns();
        }
    }

    private static Grid SplitArea(FrameworkElement left, FrameworkElement right, GridLength first,
        int breakpoint, int leftGap, int rightGap)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = first });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - first.Value, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(left);
        var divider = new Border { BorderBrush = Ui.Theme("BorderSubtle"), Child = right };
        grid.Children.Add(divider);
        void Arrange(bool wide)
        {
            Grid.SetColumnSpan(left, wide ? 1 : 2);
            Grid.SetColumnSpan(divider, wide ? 1 : 2);
            Grid.SetColumn(divider, wide ? 1 : 0);
            Grid.SetRow(divider, wide ? 0 : 1);
            left.Margin = wide ? new Thickness(0, 0, leftGap, 0) : new Thickness(0, 0, 0, 14);
            divider.BorderThickness = wide ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);
            divider.Padding = wide ? new Thickness(rightGap, 0, 0, 0) : new Thickness(0, 14, 0, 0);
        }
        Arrange(true);
        grid.SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= breakpoint;
            if (wide != (Grid.GetRow(divider) == 0)) Arrange(wide);
        };
        return grid;
    }

    private static void AddDirectoryNotes(StackPanel body, ActivityDirectoryEntry[] entries)
    {
        var notes = new List<string>();
        if (entries.Any(e => e.Estimated > 0))
            notes.Add("≈ indica que el total incluye estimaciones.");
        var partial = PartialUsageNote(entries.Any(e => e.Usage.PartialCost), entries.Any(e => e.Usage.PartialTokens));
        if (partial.Length > 0) notes.Add(partial);
        var prices = entries.Any(e => e.Usage.Cost.HasValue);
        if (!prices && notes.Count == 0) return;
        var panel = new DockPanel();
        if (prices)
        {
            var price = AccountText("Equivalente API en dólares de referencia", muted: true);
            price.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(price, Dock.Right);
            panel.Children.Add(price);
            panel.SizeChanged += (_, e) => DockPanel.SetDock(price, e.NewSize.Width < 620 ? Dock.Bottom : Dock.Right);
        }
        if (notes.Count > 0)
        {
            panel.Children.Add(Ui.Icon("IconInfoGeo", "TextMuted", 15));
            var text = AccountText(string.Join(" ", notes), muted: true);
            text.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(text);
        }
        var footer = WindowLine(panel);
        footer.Padding = new Thickness(0, 17, 0, 2);
        body.Children.Add(footer);
    }

    internal static string PartialUsageNote(bool price, bool tokens) => (price, tokens) switch
    {
        (true, true) => "* Precio o tokens parciales",
        (true, false) => "* Precio parcial",
        (false, true) => "* Tokens parciales",
        _ => ""
    };

    private static TextBlock AccountText(string text, bool bold = false, bool muted = false) => new()
    {
        Text = text, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, FontSize = muted ? 12 : 13,
        Foreground = Ui.Theme(muted ? "TextMuted" : "TextPrimary"), VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    // Only the action label follows the link's foreground. Figures and supporting text stay put.
    private static TextBlock LinkText(string text, bool bold = false, double size = 13)
    {
        var label = AccountText(text, bold);
        label.ClearValue(TextBlock.ForegroundProperty);
        label.FontSize = size;
        return label;
    }

    private static Button ActivityLink(FrameworkElement? content, string name, Action<Button>? action = null, bool muted = false)
    {
        var button = new Button
        {
            Style = Ui.FindStyle(muted ? "MutedReadingLink" : "ReadingLink"), Content = content
        };
        if (content is Viewbox { Child: Shape icon })
            icon.SetBinding(Shape.StrokeProperty, new Binding(nameof(Button.Foreground)) { Source = button });
        if (action is not null) button.Click += (_, _) => action(button);
        AutomationProperties.SetName(button, name);
        return button;
    }

}

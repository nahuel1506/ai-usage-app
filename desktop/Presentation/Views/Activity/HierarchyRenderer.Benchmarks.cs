using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    internal static void RenderWindowBenchmarks(StackPanel body, WindowBenchmarkSummary summary,
        PaginatorState pager, Action redraw, Action<BenchmarkRun>? open)
    {
        var (page, _) = pager.Slice(summary.Runs);
        var header = new DockPanel
        {
            Margin = new Thickness(0, 16, 0, 6),
            ToolTip = "Las corridas de este período se contabilizan por separado de los chats.",
        };
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        AddPageButtons(tools, "corridas", pager, summary.Runs.Length, redraw);
        DockPanel.SetDock(tools, Dock.Right);
        header.Children.Add(tools);
        header.Children.Add(Ui.Icon("IconNavBenchmarksGeo", "TextMuted", 16, new Thickness(0, 0, 8, 0)));
        var heading = AccountText($"Benchmarks ({Number(summary.Runs.Length)})", bold: true);
        heading.FontSize = 15;
        header.Children.Add(heading);
        body.Children.Add(header);

        var grid = new UniformGrid { Columns = 1 };
        if (page.Length > 1)
            grid.SizeChanged += (_, args) => grid.Columns = args.NewSize.Width >= 700 ? 2 : 1;
        foreach (var entry in page)
        {
            var run = entry.Run;
            var attempt = run.Attempt;
            var title = VersusEngine.ShortTaskName(run.Task);
            var name = ModelLabel(attempt.Model, attempt.Effort);
            var row = new DockPanel { Margin = new Thickness(6, 8, 6, 8) };
            var reading = entry.DropPp is { } drop ? Percent(drop)
                : entry.IsRunning ? "En curso" : entry.Status == "shared" ? "Compartida" : "Sin lectura";
            var amount = AccountText(reading, muted: !entry.DropPp.HasValue, bold: entry.DropPp.HasValue);
            amount.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(amount, Dock.Right);
            row.Children.Add(amount);

            var left = new StackPanel();
            left.Children.Add(AccountText(title, bold: true));
            var meta = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            if (!entry.IsRunning)
            {
                var (verdict, brush) = Ui.FormatVerdict(run);
                var label = AccountText(verdict, muted: true);
                label.Margin = new Thickness(8, 0, 0, 0);
                label.Foreground = brush;
                DockPanel.SetDock(label, Dock.Right);
                meta.Children.Add(label);
            }
            meta.Children.Add(new ModelMetadata { Model = attempt.Model, Effort = attempt.Effort,
                Duration = entry.IsRunning ? null : PromptDuration(attempt.DurationMs) });
            left.Children.Add(meta);
            row.Children.Add(left);
            var caption = $"{title} · {LocalTime(attempt.Sent)} · {name} · {reading}";
            FrameworkElement cell = open is null ? row : ActivityLink(row, caption, _ => open(run));
            cell.ToolTip = $"{caption}\n{attempt.NormalizedSkills}";
            grid.Children.Add(WindowLine(cell));
        }
        body.Children.Add(grid);
    }
}

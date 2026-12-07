using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Charts;

internal static partial class ChartRenderer
{
    internal static void DrawQuotaBlocksChart(
        Canvas canvas, TextBlock emptyLabel, Panel legendHost, IEnumerable<JsonElement> blocks,
        int minutes, string? selectedKey, bool projectScoped, Action<JsonElement> onSelectBlock)
    {
        canvas.Children.Clear();
        var recentFirst = QuotaHierarchyService.RecentFirst(blocks).ToArray();
        emptyLabel.Visibility = recentFirst.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (recentFirst.Length == 0)
        {
            legendHost.Children.Clear();
            legendHost.Visibility = Visibility.Collapsed;
            return;
        }

        legendHost.Visibility = Visibility.Visible;
        Ui.RenderTimelineLegend(legendHost, scopedToSubset: projectScoped, "Clic en una barra para inspeccionar");

        var plotW = canvas.ActualWidth - 56;
        if (plotW < 84 || canvas.ActualHeight < 80) return;

        var capacity = Math.Clamp((int)(plotW / 54), 5, 28);
        var slice = recentFirst.Take(capacity).ToArray();
        if (selectedKey is not null && !slice.Any(b => QuotaHierarchyService.WindowKey(b, minutes) == selectedKey))
        {
            var selected = recentFirst.FirstOrDefault(b => QuotaHierarchyService.WindowKey(b, minutes) == selectedKey);
            if (selected.ValueKind == JsonValueKind.Object) slice[^1] = selected;
        }

        var weekly = minutes == 10080;
        var ordered = QuotaHierarchyService.ChronoOrder(slice).ToArray();
        var specs = ordered.Select(block =>
        {
            var used = block.Number("usedPct");
            var active = QuotaHierarchyService.IsCurrent(block);
            var key = QuotaHierarchyService.WindowKey(block, minutes);
            var pool = block.Text("pool");
            var start = block.Date("startsAt")?.ToLocalTime();
            var end = block.Date("endsAt")?.ToLocalTime();
            var range = weekly ? QuotaHierarchyService.FormatShortWeekRange(start, end) : QuotaHierarchyService.Format5hRange(start, end);
            var poolLabel = Ui.PoolLabel(pool);
            var usage = used.HasValue ? $"{Formatters.Percent(used)} {(projectScoped ? "medido" : "usado")}" : "Sin baja medida";
            var exactPp = block.Number("exactPp") ?? 0;
            var partialPp = block.Number("partialPp") ?? 0;
            var accountPct = projectScoped ? block.Number("accountUsedPct") : used;

            var tip = new List<string> { $"{range} · {poolLabel}" + (active ? " · En curso" : ""), usage };
            if (projectScoped && accountPct.HasValue)
                tip.Add($"Total de la cuenta · {Formatters.Percent(accountPct)} usado");
            if (used.HasValue || exactPp > 0 || partialPp > 0)
            {
                tip.Add($"Exactos medidos: {Formatters.Percent(exactPp)} · Parciales: {Formatters.Percent(partialPp)}");
                if (!projectScoped) tip.Add($"Sin aislar / otros: {Formatters.Percent(block.Number("unassignedPp"))}");
            }

            return new TimelineBarSpec(
                key, pool, block.Date("startsAt"), active, key == selectedKey,
                PrimaryPct: used, AccountPct: accountPct, ExactPp: exactPp, PartialPp: partialPp,
                Tooltip: string.Join("\n", tip),
                AutomationName: $"{range} · {usage}",
                OnClick: () => onSelectBlock(block));
        }).ToArray();

        DrawQuotaTimelineChart(canvas, specs, weekly, scopedToSubset: projectScoped);
    }

    internal sealed record ChatTimelineBar(
        string Key,
        string Label,
        DateTimeOffset? StartsAt,
        DateTimeOffset? EndsAt,
        string? Pool,
        bool Active,
        double? ChatDropPp,
        double ExactPp,
        double PartialPp,
        double? AccountUsedPct,
        long Prompts,
        long Measured,
        long Partial,
        string? WeeklySummary);

    internal static void DrawChatQuotaBlocksChart(
        Canvas canvas,
        TextBlock emptyLabel,
        Panel legendHost,
        IReadOnlyList<ChatTimelineBar> bars,
        bool weekly,
        string? selectedKey,
        Action<string> onSelectKey)
    {
        canvas.Children.Clear();
        emptyLabel.Visibility = bars.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (bars.Count == 0)
        {
            legendHost.Children.Clear();
            legendHost.Visibility = Visibility.Collapsed;
            return;
        }

        legendHost.Visibility = Visibility.Visible;
        Ui.RenderTimelineLegend(legendHost, scopedToSubset: true, "Clic en una barra para filtrar");

        var plotW = canvas.ActualWidth - 56;
        if (plotW < 84 || canvas.ActualHeight < 80) return;

        var capacity = Math.Clamp((int)(plotW / 58), 4, 24);
        var recentFirst = bars
            .OrderByDescending(b => b.Active)
            .ThenByDescending(b => b.StartsAt ?? DateTimeOffset.MinValue)
            .ToArray();
        var slice = recentFirst.Take(capacity).ToArray();
        if (selectedKey is not null && !slice.Any(b => b.Key == selectedKey))
        {
            var match = recentFirst.FirstOrDefault(b => b.Key == selectedKey);
            if (match is not null) slice[^1] = match;
        }

        var ordered = slice
            .OrderBy(b => b.Active ? 1 : 0)
            .ThenBy(b => b.StartsAt ?? DateTimeOffset.MinValue)
            .ToArray();

        var specs = ordered.Select(bar =>
        {
            var selected = bar.Key == selectedKey;
            var tipLines = new List<string>
            {
                bar.Label + (bar.Active ? " · En curso" : ""),
                bar.ChatDropPp is > 0 ? $"Este chat bajó: {Formatters.Percent(bar.ChatDropPp)}"
                    : bar.ChatDropPp == 0 ? "Este chat: 0 % observado" : "Este chat: sin baja medida",
            };
            if (bar.ExactPp > 0 || bar.PartialPp > 0)
                tipLines.Add($"Exactos medidos: {Formatters.Percent(bar.ExactPp)} · Parciales: {Formatters.Percent(bar.PartialPp)}");
            if (!string.IsNullOrEmpty(bar.WeeklySummary)) tipLines.Add(bar.WeeklySummary);
            if (bar.AccountUsedPct.HasValue) tipLines.Add($"Total de la cuenta en esta ventana: {Formatters.Percent(bar.AccountUsedPct)}");
            tipLines.Add($"{Formatters.Number(bar.Prompts)} {(bar.Prompts == 1 ? "prompt" : "prompts")} ({Formatters.Number(bar.Measured)} medidos"
                + (bar.Partial > 0 ? $", {Formatters.Number(bar.Partial)} parciales" : "") + ")");
            tipLines.Add(selected ? "Clic para volver a ver todo el chat." : "Clic para filtrar los prompts de esta ventana.");

            return new TimelineBarSpec(
                bar.Key, bar.Pool, bar.StartsAt, bar.Active, selected,
                PrimaryPct: bar.ChatDropPp, AccountPct: bar.AccountUsedPct, ExactPp: bar.ExactPp, PartialPp: bar.PartialPp,
                Tooltip: string.Join("\n", tipLines),
                AutomationName: bar.Label,
                OnClick: () => onSelectKey(bar.Key));
        }).ToArray();

        DrawQuotaTimelineChart(canvas, specs, weekly, scopedToSubset: true);
    }
}

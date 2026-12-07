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
    private static int ResolveSlidingViewportStart(int total, int capacity, int selectedIndex, int currentStart, bool followSelection)
    {
        if (total <= capacity) return 0;
        var maxStart = total - capacity;
        var start = currentStart < 0 ? maxStart : Math.Clamp(currentStart, 0, maxStart);
        if (followSelection && selectedIndex >= 0)
        {
            if (selectedIndex < start)
                start = selectedIndex;
            else if (selectedIndex >= start + capacity)
                start = selectedIndex - capacity + 1;
        }
        return Math.Clamp(start, 0, maxStart);
    }

    internal static int DrawQuotaBlocksChart(
        Canvas canvas,
        TextBlock emptyLabel,
        Panel legendHost,
        IEnumerable<JsonElement> blocks,
        int minutes,
        string? selectedKey,
        bool projectScoped,
        Action<JsonElement> onSelectBlock,
        int viewportStart = -1,
        bool followSelection = true,
        Action<int>? onPanViewport = null,
        Func<JsonElement, (double AttributedPp, int RunCount, int RunningCount)>? benchmarkSummaryForBlock = null)
    {
        canvas.Children.Clear();
        var orderedAll = QuotaHierarchyService.ChronoOrder(blocks).ToArray();
        emptyLabel.Visibility = orderedAll.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (orderedAll.Length == 0)
        {
            legendHost.Children.Clear();
            legendHost.Visibility = Visibility.Collapsed;
            return -1;
        }

        var plotW = canvas.ActualWidth - 56;
        if (plotW < 84 || canvas.ActualHeight < 80)
        {
            legendHost.Visibility = Visibility.Visible;
            Ui.RenderTimelineViewportHeader(legendHost, 0, orderedAll.Length, orderedAll.Length, "Clic en una barra para inspeccionar", null);
            return viewportStart;
        }

        var capacity = Math.Clamp((int)(plotW / 54), 5, 28);
        var selectedIdx = selectedKey is not null
            ? Array.FindIndex(orderedAll, b => QuotaHierarchyService.WindowKey(b, minutes) == selectedKey)
            : -1;
        var resolvedStart = ResolveSlidingViewportStart(orderedAll.Length, capacity, selectedIdx, viewportStart, followSelection);
        var visible = orderedAll.Skip(resolvedStart).Take(capacity).ToArray();

        legendHost.Visibility = Visibility.Visible;
        Ui.RenderTimelineViewportHeader(
            legendHost,
            resolvedStart,
            visible.Length,
            orderedAll.Length,
            "Clic en una barra para inspeccionar",
            onPanViewport);

        var weekly = minutes == 10080;
        var specs = visible.Select(block =>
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
            var rawUnassigned = block.Number("unassignedPp") ?? Math.Max(0, (used ?? 0) - exactPp - partialPp);
            var accountPct = projectScoped ? block.Number("accountUsedPct") : used;

            var bm = !projectScoped && benchmarkSummaryForBlock is not null
                ? benchmarkSummaryForBlock(block)
                : (AttributedPp: 0.0, RunCount: 0, RunningCount: 0);
            var benchmarkPp = Math.Min(rawUnassigned, bm.AttributedPp);
            var otherPp = Math.Max(0, rawUnassigned - benchmarkPp);

            var tip = new List<string> { $"{range} · {poolLabel}" + (active ? " · En curso" : ""), usage };
            if (projectScoped && accountPct.HasValue)
                tip.Add($"Total de la cuenta · {Formatters.Percent(accountPct)} usado");
            if (used.HasValue || exactPp > 0 || partialPp > 0 || bm.RunCount > 0)
            {
                if (exactPp > 0 || partialPp > 0)
                    tip.Add($"Chats · exactos: {Formatters.Percent(exactPp)} · parciales: {Formatters.Percent(partialPp)}");
                if (!projectScoped && bm.RunCount > 0)
                {
                    var bmNote = benchmarkPp > 0
                        ? $"Benchmarks: {Formatters.Percent(benchmarkPp)} ({bm.RunCount} {(bm.RunCount == 1 ? "corrida" : "corridas")})"
                        : bm.RunningCount > 0
                            ? $"Benchmarks: {bm.RunningCount} en curso"
                            : $"Benchmarks: {bm.RunCount} {(bm.RunCount == 1 ? "corrida" : "corridas")} en esta ventana";
                    tip.Add(bmNote);
                }
                if (!projectScoped && otherPp > 0)
                    tip.Add($"Sin aislar / otros: {Formatters.Percent(otherPp)}");
            }

            return new TimelineBarSpec(
                key, pool, block.Date("startsAt"), active, key == selectedKey,
                PrimaryPct: used, AccountPct: accountPct, ExactPp: exactPp, PartialPp: partialPp,
                Tooltip: string.Join("\n", tip),
                AutomationName: $"{range} · {usage}",
                OnClick: () => onSelectBlock(block));
        }).ToArray();

        DrawQuotaTimelineChart(canvas, specs, weekly, scopedToSubset: projectScoped);
        return resolvedStart;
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

    internal static int DrawChatQuotaBlocksChart(
        Canvas canvas,
        TextBlock emptyLabel,
        Panel legendHost,
        IReadOnlyList<ChatTimelineBar> bars,
        bool weekly,
        string? selectedKey,
        Action<string> onSelectKey,
        int viewportStart = -1,
        bool followSelection = true,
        Action<int>? onPanViewport = null)
    {
        canvas.Children.Clear();
        emptyLabel.Visibility = bars.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (bars.Count == 0)
        {
            legendHost.Children.Clear();
            legendHost.Visibility = Visibility.Collapsed;
            return -1;
        }

        var orderedAll = bars
            .OrderBy(b => b.Active ? 1 : 0)
            .ThenBy(b => b.StartsAt ?? DateTimeOffset.MinValue)
            .ToArray();

        var plotW = canvas.ActualWidth - 56;
        if (plotW < 84 || canvas.ActualHeight < 80)
        {
            legendHost.Visibility = Visibility.Visible;
            Ui.RenderTimelineViewportHeader(legendHost, 0, orderedAll.Length, orderedAll.Length, "Clic en una barra para filtrar", null);
            return viewportStart;
        }

        var capacity = Math.Clamp((int)(plotW / 58), 4, 24);
        var selectedIdx = selectedKey is not null
            ? Array.FindIndex(orderedAll, b => b.Key == selectedKey)
            : -1;
        var resolvedStart = ResolveSlidingViewportStart(orderedAll.Length, capacity, selectedIdx, viewportStart, followSelection);
        var visible = orderedAll.Skip(resolvedStart).Take(capacity).ToArray();

        legendHost.Visibility = Visibility.Visible;
        Ui.RenderTimelineViewportHeader(
            legendHost,
            resolvedStart,
            visible.Length,
            orderedAll.Length,
            "Clic en una barra para filtrar",
            onPanViewport);

        var specs = visible.Select(bar =>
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
        return resolvedStart;
    }
}

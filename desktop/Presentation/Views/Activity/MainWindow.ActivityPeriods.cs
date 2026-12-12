using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private void RenderActivityWindows(JsonElement[] windows, int minutes, string? projectFilter)
    {
        var weekly = minutes == 10080;
        var selection = hierarchySelections[activeProvider];
        var key = weekly ? selection.WeekKey : selection.BlockKey;
        activityWindows.Remove(activeProvider);
        var periods = new ActivityPeriod[windows.Length];
        for (var i = 0; i < windows.Length; i++)
        {
            var w = windows[i];
            var period = HierarchyRenderer.WindowSelection(w, minutes);
            if (period.Key == key) activityWindows[activeProvider] = period;
            var account = period.CalendarWeek ? null : w.Number("usedPct");
            var measured = account;
            double? estimate = null;
            var empty = false;
            var hints = new List<string>();
            if (projectFilter is not null)
            {
                var projects = HierarchyRenderer.WindowProjects(w, weekly, projectFilter);
                empty = projects.Length == 0;
                measured = HierarchyRenderer.MeasuredUsage(projects, weekly);
                var estimatedPp = projects.Sum(p => p.Number(weekly ? "estimatedWeekPp" : "estimated5hPp") ?? 0);
                if (estimatedPp > 0) estimate = estimatedPp;
                if (account.HasValue) hints.Add("Cuenta · " + Percent(account) + " usado");
                AddQuotaParts(hints, measured, estimate);
                if (projects.Any(p => p.Number(weekly ? "partialWeekPp" : "partial5hPp") > 0)) hints.Add("Medición parcial");
            }
            if (period.CalendarWeek) hints.Add("Semana de calendario sin lectura oficial");
            periods[i] = new(period.Key, period.Label, period.Start, period.End, period.IsCurrent,
                weekly, measured, string.Join(Environment.NewLine, hints), empty, estimate);
        }
        void Select(string id)
        {
            var index = Array.FindIndex(periods, p => p.Key == id);
            if (index < 0 || id == key) return;
            OpenActivityWindow(HierarchyRenderer.WindowSelection(windows[index], minutes));
        }

        AggregateUi.AccountPeriods.Show(periods, key, weekly, Current.QuotaFor(AggregatePool).Both, Select,
            showWeek => SelectWindowScale(showWeek ? "week" : "5h"),
            selection.ViewportStart, selection.FollowSelection, selection.MoveViewport, SelectedProjectLabel());
    }

    // A calendar grouping has no session quota window. Use the same turn ids as the list,
    // so opening it cannot pull in unrelated turns or invent a quota reset.
    private HashSet<string> CalendarTurnIds(ChatBlockSelection block, string chat)
    {
        var week = Current.CurrentAnalytics.Get("periods").Get("30d").Rows("quotaHierarchy")
            .FirstOrDefault(w => HierarchyRenderer.WindowKey(w, 10080) == block.Key);
        return HierarchyRenderer.WeekProjects(week, SelectedProjectFilter()).SelectMany(p => p.Rows("chats"))
            .Where(c => c.Text("session") == chat).SelectMany(c => c.Rows("items"))
            .Select(t => t.Text("reference")).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    private static void AddQuotaParts(List<string> hints, double? measured, double? estimated)
    {
        if (estimated is not > 0) return;
        if (measured.HasValue) hints.Add("Cuota medida · " + Percent(measured));
        hints.Add("Cuota estimada · " + QuotaEstimate.Format(estimated.Value));
    }

    private sealed record ChatQuotaEntry(ChatBlockSelection Selection, JsonElement Window, JsonElement Total)
    {
        internal bool Active => Selection.IsCurrent;
        internal bool HasActivity => Total.Count("activities") > 0;
        internal ActivityPeriod Period(bool showWeekly, JsonElement account, ActivityAllocationData? detail)
        {
            var info = new List<string>();
            var accountUsed = account.Number("usedPct") ?? Total.Number("usedPct") ?? Window.Number("usedPct");
            if (accountUsed.HasValue) info.Add("Cuenta · " + Percent(accountUsed) + " usado");
            if (Total.Count("activities") is > 0 and var count)
                info.Add($"{Number(Total.Count("measured") ?? 0)} de {Number(count)} con medición");
            var measured = Total.Number("deltaPp");
            var estimated = Total.Number("estimatedPp");
            AddQuotaParts(info, measured, estimated);
            if (detail?.State == ActivityReading.Shared) info.Add("Medición compartida");
            if (Total.Count("partial") > 0 || detail?.State == ActivityReading.Partial) info.Add("Medición parcial");
            if (Selection.Minutes == 300 && showWeekly)
            {
                var parts = detail is null ? Window.Rows("weekly").Select(w => w.Get("questions").Number("deltaPp"))
                    : detail.WeeklyParts.Select(w => w.Usage);
                var weekly = parts.OfType<double>().Select(p => Percent(p)).ToArray();
                if (weekly.Length > 0) info.Add("Semanal · " + string.Join(" / ", weekly));
            }
            return new(Selection.Key, Selection.Label, Selection.Start, Selection.End, Active,
                Selection.Minutes == 10080, measured, string.Join(Environment.NewLine, info),
                !HasActivity && !Selection.CalendarWeek, estimated);
        }
    }

    private JsonElement RenderSessionQuota(ProviderState state, QuotaAvailability quota, bool weekly, SessionOption session)
    {
        var selection = hierarchySelections[activeProvider];
        var parent = SelectedProjectLabel() ?? "Todos los proyectos";
        void Show(ActivityPeriod[] periods, Action<string> select) =>
            ChatUi.ChatPeriods.Show(periods, state.SelectedChatBlock?.Key, weekly, quota.Both, select,
                showWeek => SelectWindowScale(showWeek ? "week" : "5h"),
                selection.ViewportStart, selection.FollowSelection, selection.MoveViewport, parent, session.Label);
        UpdateActivityHeadings();
        if (!quota.Any)
        {
            state.SelectedChatBlock = null;
            Show([], _ => { });
            ChatUi.SetHistory(false, false, "Sin lecturas de cuota para este grupo");
            return default;
        }

        var minutes = weekly ? 10080 : 300;
        var pool = SelectedChatQuotaPool();
        var source = state.SelectedChatBlock;
        if (source?.Pool is not null && pool is not null && source.Pool != pool)
        {
            source = null;
            state.SelectLatestChatWindow = true;
        }
        if (source is not null && source.Minutes != minutes)
        {
            source = CorrespondingChatPeriod(minutes, source);
            state.SelectLatestChatWindow = source is null;
        }
        // Keep the account's recent intervals in place when moving from a list into a chat.
        // Only a matching session slice can contribute a percentage or a turn.
        var account = Current.CurrentAnalytics.Get("periods").Get("30d").Rows("quotaHierarchy")
            .Where(w => pool is null || w.Text("pool") == pool).ToArray();
        var accountWindows = HierarchyRenderer.OrderedWindows(account, weekly);
        var byKey = accountWindows.DistinctBy(w => HierarchyRenderer.WindowKey(w, minutes))
            .ToDictionary(w => HierarchyRenderer.WindowKey(w, minutes), StringComparer.Ordinal);
        var entries = ChatWindows(minutes)
            .Select(w =>
            {
                var selection = HierarchyRenderer.WindowSelection(w, minutes);
                if (byKey.TryGetValue(selection.Key, out var matching))
                    selection = selection with { IsCurrent = HierarchyRenderer.IsCurrent(matching) };
                return new ChatQuotaEntry(selection, w, (weekly ? w : w.Get("short")).Get("questions"));
            })
            .Concat(accountWindows.Where(w => !weekly || w.Get("hasOfficialWeek").ValueKind == JsonValueKind.True)
                .Select(w => new ChatQuotaEntry(HierarchyRenderer.WindowSelection(w, minutes), default, default)))
            .DistinctBy(entry => entry.Selection.Key, StringComparer.Ordinal)
            .ToList();
        if (source is not null && entries.All(e => e.Selection.Key != source.Key))
            entries.Add(new(source, default, default));
        var ordered = entries.OrderBy(e => e.Active).ThenBy(e => e.Selection.Start).ToArray();
        var selected = state.SelectLatestChatWindow
            ? ordered.LastOrDefault(e => e.HasActivity) ?? ordered.LastOrDefault()
            : ordered.FirstOrDefault(e => e.Selection.Key == source?.Key);
        if (selected is not null) state.SelectLatestChatWindow = false;
        state.SelectedChatBlock = selected?.Selection;
        void Select(string key)
        {
            if (state != Current || session.Reference != Current.SelectedChatFilter || key == state.SelectedChatBlock?.Key) return;
            OpenActivityWindow(ordered.First(e => e.Selection.Key == key).Selection);
        }

        ChatUi.SetHistory(ordered.Length > 0, selected is null,
            ordered.Length == 0 ? "Todavía no hay períodos con actividad registrada."
                : weekly ? "Todo el historial · Cuota semanal por prompt" : "Todo el historial · Cuota de 5 h por prompt");
        if (selected is null)
        {
            Show([], Select);
            return default;
        }

        var periods = ordered.Select(entry =>
        {
            var window = byKey.GetValueOrDefault(entry.Selection.Key);
            var detail = entry == selected && entry.Window.ValueKind == JsonValueKind.Object
                ? ActivityAllocationData.From(window, weekly, SelectedProjectFilter(), session.Reference, entry.Window) : null;
            return entry.Period(quota.HasWeekly, window, detail);
        }).ToArray();
        Show(periods, Select);
        return selected.Window;
    }
}

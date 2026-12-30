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
            // Project attribution can be partial even when the provider has an exact account reading.
            if (projectFilter is not null)
            {
                var projects = HierarchyRenderer.WindowProjects(w, weekly, projectFilter);
                empty = projects.Length == 0;
                measured = HierarchyRenderer.MeasuredUsage(projects, weekly);
                var estimatedPp = projects.Sum(p => p.Number(weekly ? "estimatedWeekPp" : "estimated5hPp") ?? 0);
                if (estimatedPp > 0) estimate = estimatedPp;
                if (projects.Any(p => p.Number(weekly ? "partialWeekPp" : "partial5hPp") > 0)) hints.Add("Medición parcial");
            }
            if (period.CalendarWeek) hints.Add("Semana de calendario sin lectura oficial");
            periods[i] = new(period.Key, period.Label, period.Start, period.End, period.IsCurrent,
                weekly, measured, string.Join(Environment.NewLine, hints), empty, estimate, account, w.Date("earlyResetObservedAt"),
                period.CalendarWeek, ActivityPeriod.FormatResetRange(w));
        }
        void Select(string id)
        {
            var index = Array.FindIndex(periods, p => p.Key == id);
            if (index < 0 || id == key) return;
            OpenActivityWindow(HierarchyRenderer.WindowSelection(windows[index], minutes));
        }

        AggregateUi.AccountPeriods.Show(periods, key, weekly, ActivityWindowsFor(AggregatePool).Both, Select,
            showWeek => SelectWindowScale(showWeek ? "week" : "5h"),
            SelectedProjectLabel(), timeline: selection.Timeline);
    }

    // A calendar grouping has no session quota window. Use the same turn ids as the list,
    // so opening it cannot pull in unrelated turns or invent a quota reset.
    private static ChatQuotaEntry AccountEntry(JsonElement week, ChatPeriodSource source)
    {
        var period = HierarchyRenderer.WindowSelection(week, source.Minutes);
        if (!period.CalendarWeek) return new(period, default, default);
        var chat = HierarchyRenderer.WeekProjects(week, source.Project).SelectMany(p => p.Rows("chats"))
            .FirstOrDefault(c => c.Text("session") == source.Session);
        var ids = chat.Rows("items").Select(t => t.Text("reference")).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return new(period, default, chat, ids);
    }

    private sealed record ChatQuotaEntry(ChatBlockSelection Selection, JsonElement Window, JsonElement Total,
        HashSet<string>? CalendarIds = null)
    {
        internal bool Active => Selection.IsCurrent;
        internal bool HasActivity => CalendarIds is { Count: > 0 } || Total.Count("activities") > 0;

        internal bool MissingRecentPrompts(JsonElement details)
        {
            var questions = details.Rows("turns").Where(t => t.Text("kind") == "question");
            if (!HasActivity) return questions.Any();
            if (Selection.Start is not { } start) return false;
            var slice = Selection.Minutes == 300 ? Window.Get("short") : Window;
            var ids = CalendarIds ?? slice.Rows("turns").Select(t => t.Text("reference")).OfType<string>().ToHashSet(StringComparer.Ordinal);
            return questions.Any(t => (t.Date("sentAt") ?? t.Date("startedAt") ?? t.Date("lastRequestAt")) >= start &&
                (t.Text("reference") is not { } id || !ids.Contains(id)));
        }

        internal ActivityPeriod Period(bool showWeekly, JsonElement account, ActivityAllocationData? detail)
        {
            var info = new List<string>();
            var accountUsed = account.Number("usedPct") ?? Total.Number("usedPct") ?? Window.Number("usedPct");
            if (Total.Count("activities") is > 0 and var count)
                info.Add($"{Number(Total.Count("measured") ?? 0)} de {CountLabel(count, "prompt")} con medición directa.");
            var measured = Total.Number("deltaPp");
            var estimated = Total.Number(Selection.CalendarWeek ? "estimatedWeekPp" : "estimatedPp");
            if (Selection.CalendarWeek && estimated > 0)
                info.Add("Reparto estimado entre informes de Claude Desktop. La semana es de calendario.");
            if (detail?.State == ActivityReading.Shared && estimated is not > 0)
                info.Add("La lectura abarca varios chats simultáneos.");
            else if (info.Count == 0 && (Total.Count("partial") > 0 || detail?.State == ActivityReading.Partial))
                info.Add("Las lecturas cubren solo parte del período.");
            if (Selection.Minutes == 300 && showWeekly)
            {
                var parts = detail is null ? Window.Rows("weekly").Select(w => w.Get("questions").Number("deltaPp"))
                    : detail.WeeklyParts.Select(w => w.Usage);
                var weekly = parts.OfType<double>().Select(p => Percent(p)).ToArray();
                if (weekly.Length > 0) info.Add("Semanal · " + string.Join(" / ", weekly));
            }
            return new(Selection.Key, Selection.Label, Selection.Start, Selection.End, Active,
                Selection.Minutes == 10080, measured, string.Join(Environment.NewLine, info),
                !HasActivity && !Selection.CalendarWeek, estimated, accountUsed,
                account.Date("earlyResetObservedAt") ?? Window.Date("earlyResetObservedAt"), Selection.CalendarWeek,
                ActivityPeriod.FormatResetRange(account) ?? ActivityPeriod.FormatResetRange(Window),
                Total.Number(Selection.CalendarWeek ? "partialWeekPp" : "partialPp"));
        }
    }

    // Keep one index for the active chat. Window IDs can recur in a new report, so
    // identity includes both immutable JSON inputs, not just the session and dates.
    private readonly record struct ChatPeriodSource(JsonElement History, JsonElement Account, string Session,
        string? Project, string? Pool, int Minutes, bool HasWeekly, ProviderKind Provider, TimeZoneInfo Zone);

    private sealed record ChatPeriodIndex(ChatPeriodSource Source, Dictionary<string, JsonElement> ByKey,
        ChatQuotaEntry[] Chat, ChatQuotaEntry[] Account)
    {
        private readonly Dictionary<ChatQuotaEntry, ActivityPeriod> summaries = new(ReferenceEqualityComparer.Instance);

        internal ActivityPeriod Period(ChatQuotaEntry entry, bool selected)
        {
            if (!selected && summaries.TryGetValue(entry, out var summary)) return summary;
            var window = ByKey.GetValueOrDefault(entry.Selection.Key);
            var detail = selected && entry.Window.ValueKind == JsonValueKind.Object
                ? ActivityAllocationData.From(window, Source.Minutes == 10080, Source.Project, Source.Session, entry.Window) : null;
            var period = entry.Period(Source.HasWeekly, window, detail);
            if (!selected) summaries.Add(entry, period);
            return period;
        }
    }

    private ChatPeriodIndex? chatPeriodIndex;

    private ChatPeriodIndex PeriodsForChat(ChatPeriodSource source)
    {
        if (chatPeriodIndex?.Source == source) return chatPeriodIndex;
        var minutes = source.Minutes;
        var weekly = minutes == 10080;
        var account = source.Account.Rows("quotaHierarchy")
            .Where(w => source.Pool is null || w.Text("pool") == source.Pool).ToArray();
        var windows = HierarchyRenderer.OrderedWindows(account, weekly);
        var byKey = windows.DistinctBy(w => HierarchyRenderer.WindowKey(w, minutes))
            .ToDictionary(w => HierarchyRenderer.WindowKey(w, minutes), StringComparer.Ordinal);
        var chat = ChatWindows(source.History, minutes, source.Pool).Select(w =>
        {
            var selection = HierarchyRenderer.WindowSelection(w, minutes);
            if (byKey.TryGetValue(selection.Key, out var matching))
                selection = selection with { IsCurrent = HierarchyRenderer.IsCurrent(matching) };
            return new ChatQuotaEntry(selection, w, (weekly ? w : w.Get("short")).Get("questions"));
        }).ToArray();
        return chatPeriodIndex = new(source, byKey, chat,
            windows.Select(w => AccountEntry(w, source)).ToArray());
    }

    private JsonElement RenderSessionQuota(ProviderState state, QuotaAvailability quota, bool weekly, SessionOption session,
        out HashSet<string>? calendar)
    {
        calendar = null;
        var parent = SelectedProjectLabel() ?? "Todos los proyectos";
        void Show(ActivityPeriod[] periods, Action<string> select) =>
            ChatUi.ChatPeriods.Show(periods, state.SelectedChatBlock?.Key, weekly, quota.Both, select,
                showWeek => SelectWindowScale(showWeek ? "week" : "5h"),
                parent, session.Label);
        UpdateActivityHeadings();
        if (!quota.Any)
        {
            chatPeriodIndex = null;
            state.SelectedChatBlock = null;
            Show([], _ => { });
            ChatUi.SetHistory(false, false, "Sin lecturas de cuota para este grupo");
            return default;
        }

        var minutes = weekly ? 10080 : 300;
        var pool = SelectedChatQuotaPool();
        var source = state.SelectLatestChatWindow ? null : state.SelectedChatBlock;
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
        var index = PeriodsForChat(new(state.CurrentInteractions.Get("sessionQuotaHistory"),
            state.CurrentAnalytics.Get("periods").Get("30d"), session.Reference, SelectedProjectFilter(),
            pool, minutes, quota.HasWeekly, state.Kind, TimeZoneInfo.Local));
        var entries = index.Chat
            .Concat(index.Account.Where(e => !e.Selection.CalendarWeek || e.Selection.Key == source?.Key ||
                state.Kind == ProviderKind.ClaudeCode && e.HasActivity))
            .DistinctBy(entry => entry.Selection.Key, StringComparer.Ordinal)
            .ToList();
        if (source is not null && !source.IsCurrent && entries.All(e => e.Selection.Key != source.Key))
            entries.Add(new(source, default, default));
        var ordered = entries.OrderBy(e => e.Active).ThenBy(e => e.Selection.Start).ToArray();
        // The account report can lag the chat index. Follow the newest period with prompts by date,
        // even when another account window is marked active or the current one is empty.
        ChatQuotaEntry? selected;
        if (state.SelectLatestChatWindow)
            selected = ordered.MaxBy(e => (e.HasActivity, e.Selection.Start, e.Active));
        else if (source?.IsCurrent == true)
            selected = ordered.LastOrDefault(e => e.Active || e.HasActivity) ?? ordered.LastOrDefault();
        else
            selected = ordered.FirstOrDefault(e => e.Selection.Key == source?.Key);
        // Claude can deliver local prompts before the next status line. Keep them visible in
        // history without assigning them to a quota window, then retry on the next index.
        var pending = state.SelectLatestChatWindow && state.Kind == ProviderKind.ClaudeCode &&
            selected?.MissingRecentPrompts(state.CurrentInteractions) == true;
        if (pending)
        {
            hierarchySelections[activeProvider].HistoryOrigin = selected?.Selection;
            selected = null;
        }
        state.SelectedChatBlock = selected?.Selection;
        void Select(string key)
        {
            if (state != Current || session.Reference != Current.SelectedChatFilter || key == state.SelectedChatBlock?.Key) return;
            OpenActivityWindow(ordered.First(e => e.Selection.Key == key).Selection);
        }

        ChatUi.SetHistory(ordered.Length > 0, selected is null,
            ordered.Length == 0 ? "Todavía no hay períodos con actividad registrada."
                : pending ? "Todo el historial · Hay prompts recientes sin ventana de cuota."
                : weekly ? "Todo el historial · Cuota semanal por prompt" : "Todo el historial · Cuota de 5 h por prompt");
        if (selected is null)
        {
            Show([], Select);
            return default;
        }

        var periods = ordered.Select(entry => index.Period(entry, ReferenceEquals(entry, selected))).ToArray();
        Show(periods, Select);
        calendar = selected.CalendarIds;
        return selected.Window;
    }
}

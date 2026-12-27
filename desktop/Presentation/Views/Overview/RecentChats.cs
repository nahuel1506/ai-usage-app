using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Overview;

internal sealed record RecentChatAmount(string Text, string Status, bool Estimated = false, bool Numeric = false)
{
    public string Caption => Status == "Parcial" || (Estimated && !Text.StartsWith('≈')) ? Status : "";
    internal string Description => Numeric ? $"{Text} · {Status}" : Text;

    internal static RecentChatAmount For(JsonElement source, bool weekly, bool prompt, bool partialHistory = false)
    {
        var statusKey = weekly ? "statusWeek" : "status5h";
        var estimateKey = weekly ? "estimatedWeekPp" : "estimated5hPp";
        var status = source.Text(statusKey);
        var measured = source.Number(weekly ? "dropWeek" : "drop5h");
        if (measured < 0 || prompt && status is not ("observed" or "partial")) measured = null;
        if (source.Number(estimateKey) is > 0 and <= 100 and var estimate && (!prompt || status == "shared"))
        {
            // As in Chats, an estimated share can coexist with a partial reading.
            var incomplete = partialHistory || !prompt && source.Rows("items").Any(item =>
                item.Text(statusKey) != "observed" && item.Number(estimateKey) is not > 0);
            return new(ActivityPeriod.FormatTotal(measured, estimate), incomplete ? "Parcial" : "Estimada",
                Estimated: true, Numeric: true);
        }
        var reading = prompt ? status switch
        {
            "partial" => ActivityReading.Partial,
            "shared" => ActivityReading.Shared,
            _ => ActivityReading.Complete,
        } : ActivityAllocationData.ScopeState(source, chat: true, weekly, measured);
        if (measured is null)
        {
            var missing = reading == ActivityReading.Shared ? "Compartida" : "Sin lectura";
            return new(missing, missing);
        }
        return new(Percent(measured), partialHistory || reading == ActivityReading.Partial ? "Parcial" : "Medida", Numeric: true);
    }
}

internal sealed record RecentChatRow(string Session, string Title, string Project, string Stamp, string Hint,
    RecentChatAmount Prompt, RecentChatAmount Total, bool CanOpen, string? PromptKey = null, long? DurationMs = null)
{
    public string AccessibleName => $"Abrir chat {Title} · {Project} · {Stamp}";
}

internal sealed record RecentChats(int? Minutes, RecentChatRow[] Rows, string Note)
{
    public bool HasRows => Rows.Length > 0;
    public string PromptHeading => Minutes is null ? "" : "Último prompt";
    public string TotalHeading => Minutes switch { 10080 => "Chat · semana", 300 => "Chat · 5 h", _ => "" };

    internal static RecentChats For(ProviderState state, string? pool, DateTimeOffset now, bool preferFiveHours = false)
    {
        var sample = state.AccountBalance;
        if (state.LatestSample is not null && sample is null)
            return new(null, [], "Esperando la lectura de esta cuenta.");
        var key = pool ?? state.Kind.DefaultPool();
        var weeks = state.CurrentAnalytics.Get("periods").Get("30d").Rows("quotaHierarchy")
            .Where(w => w.Text("pool") == key).ToArray();
        if (sample?.AvailableWindows(pool).Any != true || string.IsNullOrEmpty(sample.AccountScope))
            return LocalHistory(state, weeks, now);
        if (state.QuotaRevision != state.AnalyticsRevision)
            return new(null, [], "Actualizando el historial de consumo…");

        // A 5 h block may sit under a calendar week or an earlier official week.
        // Only the block's own dates and reset determine whether it is current.
        RecentChats? emptyBlock = null;
        foreach (var minutes in preferFiveHours ? new[] { 300, 10080 } : new[] { 10080, 300 })
        {
            var weekly = minutes == 10080;
            var live = sample.Window(minutes, pool);
            var reset = live.Date("resetsAt");
            if (live.Number("usedPercent") is null || reset <= now) continue;
            var windows = weekly ? weeks.Where(w => w.Get("hasOfficialWeek").ValueKind == JsonValueKind.True)
                : weeks.SelectMany(w => w.Rows("blocks5h"));
            var jitter = TimeSpan.FromMinutes(weekly ? 15 : 2);
            var matches = windows.Where(w => QuotaHierarchyService.IsCurrent(w) && w.Text("pool") == key &&
                    w.Count("minutes") == minutes && w.Date("startsAt") <= now && now < w.Date("endsAt") &&
                    (reset is null || w.Date("resetsAt") is { } end && (end - reset.Value).Duration() <= jitter) &&
                    (w.Text("plan") is not { } plan || sample.Quota.Text("plan") is not { } current ||
                        plan.Equals(current, StringComparison.OrdinalIgnoreCase)))
                .DistinctBy(w => QuotaHierarchyService.WindowKey(w, minutes)).Take(2).ToArray();
            if (matches.Length != 1) continue;
            var projects = HierarchyRenderer.WindowProjects(matches[0], weekly, null);
            var rows = Latest(projects).Select(item =>
            {
                var prompt = RecentChatAmount.For(item.Prompt, weekly, prompt: true);
                var partial = state.AvailableSessions.Any(s => s.Reference == item.Session && s.Partial);
                var total = RecentChatAmount.For(item.Chat, weekly, prompt: false, partialHistory: partial);
                var hint = $"Último prompt · {prompt.Description}\nChat · {total.Description}";
                return Row(state, item.Session, item.Chat.Text("title"), item.Project, item.At, now, hint, prompt, total)
                    with { PromptKey = item.Prompt.Text("reference"), DurationMs = item.Prompt.Count("durationMs") };
            }).ToArray();
            var period = weekly ? "semanal" : "de 5 horas";
            var result = new RecentChats(minutes, rows, rows.Length == 0
                ? "Todavía no hay chats en este período."
                : $"Ambos porcentajes usan la cuota {period}. El símbolo ≈ indica una estimación.");
            if (!preferFiveHours || weekly || rows.Length > 0) return result;
            emptyBlock = result;
        }
        return emptyBlock ?? new(null, [], "Todavía no hay chats con una lectura de cuota vigente. En Ver todos podés consultar el historial.");
    }

    // The collector orders by consumption. Rank only by the most recent question
    // within each chat, then read the two selected totals from that same window.
    private static IEnumerable<(string Session, string? Project, JsonElement Chat, JsonElement Prompt, DateTimeOffset At)>
        Latest(IEnumerable<JsonElement> projects) =>
        projects.SelectMany(project => project.Rows("chats").Select(chat =>
        {
            var last = chat.Rows("items").Select(item => (Item: item, At: item.Date("at"))).DefaultIfEmpty().MaxBy(x => x.At);
            return (Session: chat.Text("session"), Project: project.Text("project"), Chat: chat, last.Item, last.At);
        }))
        .Where(x => x.Session is { Length: > 0 } && x.At.HasValue)
        .OrderByDescending(x => x.At).DistinctBy(x => x.Session).Take(2)
        .Select(x => (x.Session!, x.Project, x.Chat, x.Item, x.At!.Value));

    private static RecentChats LocalHistory(ProviderState state, JsonElement[] weeks, DateTimeOffset now)
    {
        RecentChatAmount empty = new("", "");
        var rows = state.Kind == ProviderKind.Antigravity
            ? Latest(weeks.SelectMany(w => w.Rows("directProjects"))).Select(item =>
                Row(state, item.Session, item.Chat.Text("title"), item.Project, item.At, now, "", empty, empty))
            : state.AvailableSessions.Where(s => !string.IsNullOrEmpty(s.Reference)).OrderByDescending(s => s.UpdatedAt)
                .Take(2).Select(s =>
                {
                    var project = state.AvailableProjects.FirstOrDefault(p => p.Reference == s.ProjectReference)?.DisplayName;
                    return Row(state, s.Reference, s.Label, project, s.UpdatedAt, now, "", empty, empty);
                });
        var history = rows.ToArray();
        return new(null, history, history.Length == 0 ? "Todavía no hay chats registrados para esta cuenta."
            : "Historial local. Todavía no hay lecturas comparables de cuota.");
    }

    private static RecentChatRow Row(ProviderState state, string session, string? title, string? project,
        DateTimeOffset? at, DateTimeOffset now, string detail, RecentChatAmount prompt, RecentChatAmount total)
    {
        var stamp = at?.ToLocalTime();
        var time = stamp?.ToString(stamp.Value.Date == now.LocalDateTime.Date ? "HH:mm" : "dd/MM HH:mm", Locale) ?? "—";
        var name = string.IsNullOrWhiteSpace(title) ? "Chat local" : title.ReplaceLineEndings(" ");
        var label = string.IsNullOrWhiteSpace(project) ? "Sin proyecto" : project.ReplaceLineEndings(" ");
        var canOpen = state.AvailableSessions.Any(s => s.Reference == session);
        var hint = $"{name} · {label}\n{time}";
        if (detail.Length != 0) hint += "\n" + detail;
        if (!canOpen) hint += "\nEste chat no figura en el historial local.";
        return new(session, name, label, time, hint, prompt, total, canOpen);
    }
}

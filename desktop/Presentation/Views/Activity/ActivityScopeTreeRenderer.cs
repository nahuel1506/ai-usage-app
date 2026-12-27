using System.Collections.ObjectModel;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed record ExplorerRow(string Kind, string Reference, string Label, string Caption, string Hint,
    bool Active, bool Pinned = false, bool RecentlyActive = false, int Angle = 0, bool Searching = false,
    bool Previous = false)
{
    public bool IsChat => Kind == "chat";
    public string ExpandHint => (Angle == 90 ? "Contraer " : "Expandir ") + (Kind == "history" ? "proyectos anteriores" : "proyecto");
    public string PinHint => Pinned ? "Desfijar chat" : "Fijar chat";
}

internal static class ActivityScopeTreeRenderer
{
    internal const string HistoryKey = ":history";

    internal static void Render(ObservableCollection<ExplorerRow> rows, IReadOnlyList<ProjectOption> projects,
        SessionOption[] sessions, string projectRef, string chatRef, HashSet<string> expanded, string query,
        HashSet<string> pins, string prefix)
    {
        query = query.Trim();
        var next = new List<ExplorerRow> {
            new("all", "*", "Todos los proyectos", "", $"Ver todos los proyectos · {Number(sessions.Length)} chats", projectRef == "*" && chatRef == "*")
        };
        var names = projects.DistinctBy(p => p.Reference).ToDictionary(p => p.Reference, p => p.RawName ?? p.Label, StringComparer.Ordinal);
        var previous = projects.Where(p => p.FolderMissing).Select(p => p.Reference).ToHashSet(StringComparer.Ordinal);
        var grouped = sessions.ToLookup(s => s.ProjectReference, StringComparer.Ordinal);
        var keys = names.Keys.Where(key => key != "*" && key != "")
            .Union(grouped.Select(g => g.Key), StringComparer.Ordinal)
            .OrderBy(key => previous.Contains(key))
            .ThenBy(key => key == "")
            .ThenByDescending(key => grouped[key].Max(c => c.UpdatedAt));
        var showPrevious = query.Length > 0 || expanded.Contains(HistoryKey);
        var addedHistory = false;
        foreach (var key in keys)
        {
            var name = names.GetValueOrDefault(key, "Sin proyecto");
            var match = name.Contains(query, StringComparison.OrdinalIgnoreCase);
            // Collapsed projects only need their count. Resolve pins and sort only visible chats.
            var chats = match ? grouped[key]
                : grouped[key].Where(c => c.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            var count = chats.Count();
            if (!match && count == 0) continue;
            var missing = previous.Contains(key);
            if (missing && !addedHistory)
            {
                next.Add(new("history", HistoryKey, "Proyectos anteriores", "", "Chats de carpetas que ya no están en el equipo",
                    !showPrevious && previous.Contains(projectRef), Angle: showPrevious ? 90 : 0, Searching: query.Length > 0));
                addedHistory = true;
            }
            if (missing && !showPrevious) break;
            var open = count > 0 && (query.Length > 0 || expanded.Contains(key));
            next.Add(new("project", key, name, "", $"{name} · {Number(count)} {(count == 1 ? "chat" : "chats")}",
                projectRef == key && (chatRef == "*" || !open), Angle: open ? 90 : 0, Searching: query.Length > 0, Previous: missing));
            if (!open) continue;
            var visible = chats.Select(chat => (Chat: chat, Pinned: pins.Contains(prefix + chat.Reference)))
                .OrderByDescending(item => item.Pinned).ThenByDescending(item => item.Chat.UpdatedAt);
            foreach (var (chat, pinned) in visible)
            {
                var caption = chat.UpdatedAt is { } at ? FormatRelativeAge(at) : "—";
                var hint = chat.Label + Environment.NewLine + name + Environment.NewLine
                    + (chat.UpdatedAt is { } time ? "Última actividad · " + LocalTime(time) : "Sin fecha de actividad");
                if (chat.RecentlyActive) hint += Environment.NewLine + "Turno sin cierre con actividad reciente";
                next.Add(new("chat", chat.Reference, chat.Label, caption, hint, chat.Reference == chatRef,
                    pinned, chat.RecentlyActive, Previous: missing));
            }
        }

        // Keep recycled containers and the scroll position across collector refreshes.
        for (var i = 0; i < next.Count; i++)
        {
            if (i == rows.Count) rows.Add(next[i]);
            else if (rows[i] != next[i]) rows[i] = next[i];
        }
        while (rows.Count > next.Count) rows.RemoveAt(rows.Count - 1);
    }

    private static string FormatRelativeAge(DateTimeOffset when)
    {
        var elapsed = DateTimeOffset.UtcNow - when;
        if (elapsed.TotalMinutes < 1) return "ahora";
        if (elapsed.TotalHours < 1) return $"{(int)elapsed.TotalMinutes} min";
        if (elapsed.TotalDays < 1) return $"{(int)elapsed.TotalHours} h";
        if (elapsed.TotalDays < 30) return $"{(int)elapsed.TotalDays} d";
        return when.ToLocalTime().ToString("dd/MM", Locale);
    }
}

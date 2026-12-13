using System.Collections.ObjectModel;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed record ExplorerRow(string Kind, string Reference, string Label, string Caption, string Hint,
    bool Active, bool Pinned = false, bool RecentlyActive = false, int Angle = 0, bool Searching = false)
{
    public bool IsChat => Kind == "chat";
    public string ExpandHint => Angle == 90 ? "Contraer proyecto" : "Expandir proyecto";
    public string PinHint => Pinned ? "Desfijar chat" : "Fijar chat";
}

internal static class ActivityScopeTreeRenderer
{
    internal static void Render(ObservableCollection<ExplorerRow> rows, IReadOnlyList<ProjectOption> projects,
        SessionOption[] sessions, string projectRef, string chatRef, HashSet<string> expanded, string query,
        HashSet<string> pins, string prefix)
    {
        query = query.Trim();
        var next = new List<ExplorerRow> {
            new("all", "*", "Todos los proyectos", "", $"Ver todos los proyectos · {Number(sessions.Length)} chats", projectRef == "*" && chatRef == "*")
        };
        var names = projects.DistinctBy(p => p.Reference).ToDictionary(p => p.Reference, p => p.RawName ?? p.Label, StringComparer.Ordinal);
        var grouped = sessions.ToLookup(s => s.ProjectReference, StringComparer.Ordinal);
        var keys = names.Keys.Where(key => key != "*" && key != "")
            .Union(grouped.Select(g => g.Key), StringComparer.Ordinal)
            .OrderBy(key => key == "")
            .ThenByDescending(key => grouped[key].Max(c => c.UpdatedAt));
        foreach (var key in keys)
        {
            var name = names.GetValueOrDefault(key, "Sin proyecto");
            var match = name.Contains(query, StringComparison.OrdinalIgnoreCase);
            var chats = grouped[key].Where(c => match || c.Label.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => pins.Contains(prefix + c.Reference))
                .ThenByDescending(c => c.UpdatedAt)
                .ToArray();
            if (!match && chats.Length == 0) continue;
            var open = chats.Length > 0 && (query.Length > 0 || expanded.Contains(key));
            next.Add(new("project", key, name, "", $"{name} · {Number(chats.Length)} {(chats.Length == 1 ? "chat" : "chats")}",
                projectRef == key && (chatRef == "*" || !open), Angle: open ? 90 : 0, Searching: query.Length > 0));
            if (!open) continue;
            foreach (var chat in chats)
            {
                var caption = chat.UpdatedAt is { } at ? FormatRelativeAge(at) : "—";
                var hint = chat.Label + Environment.NewLine + name + Environment.NewLine
                    + (chat.UpdatedAt is { } time ? "Última actividad · " + LocalTime(time) : "Sin fecha de actividad");
                if (chat.RecentlyActive) hint += Environment.NewLine + "Turno sin cierre con actividad reciente";
                next.Add(new("chat", chat.Reference, chat.Label, caption, hint, chat.Reference == chatRef,
                    pins.Contains(prefix + chat.Reference), chat.RecentlyActive));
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

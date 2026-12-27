using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Analytics;

internal sealed record TimelineTurn(string Key, DateTimeOffset Start, DateTimeOffset End, JsonElement Item);

internal sealed record TimelineChat(string Session, string Title, string Project, JsonElement Source, TimelineTurn[] Turns);

internal readonly record struct TimelineSpan(DateTimeOffset Start, DateTimeOffset End, double? Before = null, double? After = null)
{
    internal bool IsDrop => Before > After;
    // A missing duration marks just the submission. Don't stretch it to the next observation.
    internal bool Contains(TimelineTurn turn) => Start == End
        ? turn.Start <= Start && Start <= turn.End
        : turn.Start == turn.End ? turn.Start > Start && turn.Start <= End
        : turn.Start < End && turn.End > Start;
}

// Correlate times only. Amounts come from the collector's window records, never from
// distributing the difference between two consecutive balance readings.
internal sealed record ChatTimeline(DateTimeOffset Start, DateTimeOffset End, bool Weekly,
    BalancePoint[] Points, TimelineChat[] Chats, TimelineSpan[] Spans)
{
    internal static bool SameReset(DateTimeOffset window, DateTimeOffset reading, bool weekly) =>
        (window - reading).Duration() <= TimeSpan.FromMinutes(weekly ? 15 : 2);

    internal static ChatTimeline? Create(JsonElement window, bool weekly, string? projectFilter, IReadOnlyList<BalancePoint> readings)
    {
        if (window.Date("startsAt") is not { } start || window.Date("endsAt") is not { } end || start >= end)
            return null;
        var points = new List<BalancePoint>();
        var spans = new List<TimelineSpan>();
        if ((!weekly || window.Get("hasOfficialWeek").ValueKind == JsonValueKind.True) && window.Date("resetsAt") is { } reset)
        {
            bool adjacent = false;
            foreach (var point in readings)
            {
                if (point.At < start || point.At >= end || point.Reset is not { } observed ||
                    !SameReset(reset, observed, weekly))
                {
                    adjacent = false;
                    continue;
                }
                var connected = adjacent && point.Connected;
                if (connected && points[^1].Value - point.Value > .000001)
                    spans.Add(new(points[^1].At, point.At, points[^1].Value, point.Value));
                points.Add(point with { Connected = connected });
                adjacent = true;
            }
        }
        var projects = weekly ? QuotaHierarchyService.WeekProjects(window, projectFilter)
            : QuotaHierarchyService.ProjectRows(window, "projects", projectFilter);
        var chats = new List<TimelineChat>();
        foreach (var project in projects)
        foreach (var chat in project.Rows("chats"))
        {
            var turns = new List<TimelineTurn>();
            foreach (var item in chat.Rows("items"))
            {
                if (item.Date("at") is not { } at || at >= end) continue;
                var duration = item.Count("durationMs");
                var until = duration is > 0 && duration < (DateTimeOffset.MaxValue - at).TotalMilliseconds
                    ? at.AddMilliseconds(duration.Value) : at;
                if (until < start || until == start && at < start) continue;
                turns.Add(new(item.Text("reference") ?? "", at < start ? start : at, until > end ? end : until, item));
            }
            if (turns.Count == 0) continue;
            chats.Add(new(chat.Text("session") ?? "", (chat.Text("title") ?? "Chat local").ReplaceLineEndings(" "),
                (project.Text("project") ?? "Sin proyecto").ReplaceLineEndings(" "), chat,
                turns.OrderBy(t => t.Start).ToArray()));
        }

        // Also keep turns outside a measured drop selectable, including old periods
        // for which the rolling balance archive no longer has any readings.
        var drops = spans.Count;
        int next = 0;
        foreach (var turn in chats.SelectMany(c => c.Turns).OrderBy(t => t.Start))
        {
            while (next < drops && spans[next].End < turn.Start) next++;
            if (next < drops && spans[next].Contains(turn) ||
                next + 1 < drops && spans[next + 1].Contains(turn)) continue;
            spans.Add(new(turn.Start, turn.End));
        }
        return new(start, end, weekly, points.ToArray(), chats.OrderByDescending(c => c.Turns[^1].Start).ToArray(),
            spans.Distinct().OrderBy(s => s.End).ThenBy(s => s.Start).ToArray());
    }

    internal int InitialSpan((DateTimeOffset Start, DateTimeOffset End)? requested)
    {
        var selected = Spans.Length - 1;
        double largest = 0;
        for (int i = 0; i < Spans.Length; i++)
        {
            var span = Spans[i];
            if (requested == (span.Start, span.End)) return i;
            if (span.Before - span.After is not { } drop || drop <= largest) continue;
            largest = drop;
            selected = i;
        }
        return selected;
    }
}

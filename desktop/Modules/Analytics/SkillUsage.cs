using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Analytics;

internal sealed record SkillUsage(string Name, int Manual, int Agent, int Unknown, int Reach = 0)
{
    internal int Total => Manual + Agent + Unknown;
    internal string OriginLabel => string.Join(" · ", new[] {
        Manual > 0 ? "Por vos" : null, Agent > 0 ? "Agente" : null, Unknown > 0 ? "Sin definir" : null
    }.Where(label => label is not null));

    internal static PromptSkill[] Read(JsonElement turn, ChatBlockSelection? period)
    {
        var items = turn.Get("skills");
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0) return [];
        var skills = new List<PromptSkill>(items.GetArrayLength());
        foreach (var item in items.EnumerateArray())
        {
            if (item.Text("name") is not { Length: > 0 } name || item.Date("at") is not { } at ||
                at < period?.Start || at >= period?.End) continue;
            skills.Add(new(name, at, item.Text("origin") ?? "unknown", item.Text("evidence") ?? ""));
        }
        return skills.Count < 2 ? skills.ToArray()
            : skills.OrderBy(s => s.At).DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static PromptSkill? Find(PromptSkill[] skills, string name)
    {
        foreach (var skill in skills)
            if (skill.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return skill;
        return null;
    }

    // The summary may be scoped to a period and the detail may be a partially refreshed turn.
    internal static PromptSkill[] ForDetail(JsonElement turn, PromptSkill[] summary)
    {
        var full = Read(turn, null);
        if (full.Length == 0) return summary;
        if (summary.Length == 0 || full.SequenceEqual(summary)) return full;
        return full.Concat(summary).DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).OrderBy(s => s.At).ToArray();
    }

    internal static SkillUsage[] Rank(IEnumerable<InteractionRow> rows) => Rank(rows.SelectMany(row => row.Skills));

    internal static SkillUsage[] Rank(IEnumerable<PromptSkill> skills) =>
        Ordered(skills.GroupBy(skill => skill.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new SkillUsage(group.Key, group.Count(s => s.Origin == "manual"),
                group.Count(s => s.Origin == "agent"), group.Count(s => s.Origin is not ("manual" or "agent")))));

    // Each directory entry already has one row per skill. Count entries, not prompts, for reach.
    internal static SkillUsage[] RankDirectory(IEnumerable<ActivityDirectoryEntry> entries) =>
        Combine(entries.SelectMany(e => e.Skills));

    internal static SkillUsage[] Combine(IEnumerable<SkillUsage> rankings) =>
        Ordered(rankings.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SkillUsage(g.Key, g.Sum(s => s.Manual), g.Sum(s => s.Agent), g.Sum(s => s.Unknown), g.Count())));

    private static SkillUsage[] Ordered(IEnumerable<SkillUsage> rows) =>
        rows.OrderByDescending(row => row.Total).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
}

// Without quota readings a prompt may appear in several calendar groups (one per pool).
internal sealed record CalendarSkillPrompt(string Session, string Project, JsonElement[] Items, PromptSkill[] Skills)
{
    internal static CalendarSkillPrompt[] Collect(IEnumerable<JsonElement> weeks, SessionOption[] sessions)
    {
        var projects = sessions.DistinctBy(s => s.Reference).ToDictionary(s => s.Reference, s => s.ProjectReference);
        var items = from week in weeks
                    from project in week.Rows("directProjects")
                    from chat in project.Rows("chats")
                    let session = chat.Text("session")
                    where session != null && projects.ContainsKey(session)
                    from item in chat.Rows("items")
                    let reference = item.Text("reference")
                    where reference != null
                    group item by (Session: session!, Reference: reference);
        return items.Select(g => new CalendarSkillPrompt(g.Key.Session, projects[g.Key.Session], g.ToArray(),
            g.SelectMany(item => SkillUsage.Read(item, null)).OrderBy(s => s.At)
                .DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray())).ToArray();
    }
}

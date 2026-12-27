using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed record SkillPrompt(string Session, string Key, string Chat, string? Project, DateTimeOffset At,
    string Origin, string Preview, JsonElement Source)
{
    internal string Stamp => $"{PromptPreview.ShortDay(At)} · {At.LocalDateTime:HH:mm}";

    internal (string Text, bool Partial) ReadText(JsonElement detail)
    {
        var messages = detail.Rows("messages").ToArray();
        if (messages.Length == 0)
        {
            var full = detail.Text("promptFullText");
            return string.IsNullOrWhiteSpace(full) ? (Preview, true) : (full, false);
        }
        var partial = false;
        var text = new List<string>();
        foreach (var message in messages)
        {
            var full = message.Text("fullText");
            partial |= string.IsNullOrWhiteSpace(full) || message.Get("truncated").ValueKind == JsonValueKind.True;
            text.Add(string.IsNullOrWhiteSpace(full) ? CleanPromptPreview(message.Text("preview") ?? Preview) : full);
        }
        return (string.Join(Environment.NewLine + Environment.NewLine, text), partial);
    }
}

// Keep the window behind the ranking, before search, skill filters or pagination.
// Only the chosen skill needs a chronological list of messages.
internal sealed record SkillHistory(SkillUsage[] Skills, int WithSkills, int Total, string Scope, string Period,
    Func<string, IEnumerable<SkillPrompt>> Read)
{
    internal SkillPrompt[] For(string name) => Read(name).OrderByDescending(p => p.At).ToArray();

    internal static SkillHistory Directory(ActivityDirectoryEntry[] entries, string? project, ChatBlockSelection period)
    {
        IEnumerable<SkillPrompt> Read(string name)
        {
            foreach (var entry in entries)
            foreach (var moment in entry.Moments)
            {
                var skill = SkillUsage.Find(moment.Skills, name);
                if (skill is null) continue;
                yield return new(moment.Session, moment.Key, moment.Title, project is null ? entry.Title : null,
                    moment.At ?? skill.At, skill.Origin, moment.Preview, moment.Item);
            }
        }
        return new(SkillUsage.RankDirectory(entries), entries.Sum(e => e.WithSkills), entries.Sum(e => e.Prompts),
            project ?? "Todos los proyectos", PeriodName(period), Read);
    }

    internal static SkillHistory Calendar(CalendarSkillPrompt[] prompts, string? project, SessionOption[] sessions,
        ProjectOption[] projects)
    {
        var skills = SkillUsage.Combine(prompts.GroupBy(p => project is null ? p.Project : p.Session)
            .SelectMany(g => SkillUsage.Rank(g.SelectMany(p => p.Skills))));
        IEnumerable<SkillPrompt> Read(string name)
        {
            var titles = sessions.DistinctBy(s => s.Reference).ToDictionary(s => s.Reference, s => s.Label);
            var folders = projects.ToDictionary(p => p.Reference, p => p.DisplayName);
            foreach (var prompt in prompts)
            {
                var skill = SkillUsage.Find(prompt.Skills, name);
                if (skill is null) continue;
                var item = prompt.Items[0];
                yield return new(prompt.Session, item.Text("reference") ?? "", titles.GetValueOrDefault(prompt.Session, "Chat local"),
                    project is null ? folders.GetValueOrDefault(prompt.Project, "Sin proyecto") : null,
                    item.Date("at") ?? skill.At, skill.Origin, CleanPromptPreview(item.Text("preview")), item);
            }
        }
        return new(skills, prompts.Count(p => p.Skills.Length != 0), prompts.Length,
            project ?? "Todos los proyectos", "Últimos 30 días", Read);
    }

    internal static SkillHistory Chat(InteractionRow[] rows, SessionOption session, ChatBlockSelection? period)
    {
        IEnumerable<SkillPrompt> Read(string name)
        {
            foreach (var row in rows)
            {
                var skill = SkillUsage.Find(row.Skills, name);
                if (skill is null) continue;
                yield return new(session.Reference, row.Key, session.Label, null, row.At ?? skill.At,
                    skill.Origin, row.Label, row.Raw);
            }
        }
        return new(SkillUsage.Rank(rows), rows.Count(r => r.Skills.Length > 0), rows.Length, session.Label,
            period is null ? "Todo el historial" : PeriodName(period), Read);
    }

    private static string PeriodName(ChatBlockSelection period) => period switch
    {
        { IsCurrent: true, Minutes: 10080 } => "Esta semana",
        { IsCurrent: true, Minutes: 300 } => "Bloque actual de 5 h",
        _ => period.Label
    };
}

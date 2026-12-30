using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Analytics;

// Totals are derived from the selected window before ordering or paging the directory.
internal sealed record ActivityDirectoryEntry(
    JsonElement Source, string? Id, string Title, int Chats, ActivityMoment[] Moments,
    int Prompts, double? Measured, double Estimated, ActivityReading Reading, string? SelectedSkill = null)
{
    internal double? Total => Estimated > 0 ? Measured.GetValueOrDefault() + Estimated : Measured;
    internal double Partial { get; private init; }
    internal QuotaBreakdown Breakdown => QuotaBreakdown.FromTotals(Measured, Partial, Estimated);
    internal bool IsOnlyPrompt(double? value) => Prompts == 1 && Total is { } total &&
        value is { } amount && Math.Abs(total - amount) < .005;
    internal ActivityMoment? Latest { get; } = Moments.Where(m => m.At.HasValue).MaxBy(m => m.At);
    internal DateTimeOffset? Last => Latest?.At;
    internal string? LatestChat => Latest?.Title;
    internal string? Preview => Latest?.Preview;
    internal UsageTotals Usage { get; } = UsageTotals.Sum(Moments.Select(m => m.Usage), Prompts > Moments.Length);
    internal int Complete { get; } = Moments.Count(m => m.Quota.Reading == ActivityReading.Complete);
    internal string[] Models { get; } = Moments.Select(m => m.Model).OfType<string>()
        .Where(model => model is not ("" or "—")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    internal SkillUsage[] Skills { get; } = SkillUsage.Rank(Moments.SelectMany(m => m.Skills));
    internal int SkillCount => Skills.Length;
    internal int WithSkills { get; } = Moments.Count(m => m.Skills.Length > 0);
    internal string SkillOrigin => Skills.FirstOrDefault(s =>
        s.Name.Equals(SelectedSkill, StringComparison.OrdinalIgnoreCase))?.OriginLabel ?? "";

    internal static ActivityDirectoryEntry From(JsonElement source, bool chat, bool weekly)
    {
        var chats = chat ? [source] : source.Rows("chats").ToArray();
        var moments = chats.SelectMany((c, index) =>
            c.Rows("items").Select(item => new ActivityMoment(item, c, index, weekly))).ToArray();
        return FromReport(source, chat, weekly, chats.Length, moments);
    }

    // Reuse the same slices for the recent chat, including any active filter.
    internal ActivityDirectoryEntry ChatFor(ActivityMoment prompt)
    {
        var moments = Chats == 1 ? Moments : Moments.Where(m => m.ChatIndex == prompt.ChatIndex).ToArray();
        return SelectedSkill is null ? FromReport(prompt.Chat, true, prompt.Weekly, 1, moments)
            : FromMatches(prompt.Chat, prompt.Session, prompt.Title, moments, SelectedSkill);
    }

    internal ActivityDirectoryEntry? ForSkill(string name)
    {
        if (!Skills.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return null;
        var matches = Moments.Where(m => SkillUsage.Find(m.Skills, name) is not null).ToArray();
        return FromMatches(Source, Id, Title, matches, name);
    }

    // Full totals come from the report even when a legacy report omits some of its prompts.
    private static ActivityDirectoryEntry FromReport(JsonElement source, bool chat, bool weekly,
        int chatCount, ActivityMoment[] moments)
    {
        var measured = source.Number(weekly ? "dropWeek" : "drop5h");
        var estimated = source.Number(weekly ? "estimatedWeekPp" : "estimated5hPp") ?? 0;
        return new(source, chat ? source.Text("session") : source.Text("projectReference") ?? source.Text("project"),
            (chat ? source.Text("title") ?? "Chat local" : source.Text("project") ?? "Sin proyecto").ReplaceLineEndings(" "),
            chatCount, moments, (int)Math.Max(moments.Length, source.Count("prompts") ?? 0),
            measured, estimated, ActivityAllocationData.ScopeState(source, chat, weekly, measured))
        {
            Partial = source.Number(weekly ? "partialWeekPp" : "partial5hPp")
                ?? moments.Where(m => m.Quota.Reading == ActivityReading.Partial).Sum(m => m.Quota.Measured ?? 0)
        };
    }

    // A filter can use only the selected prompts, never the source's aggregate.
    private static ActivityDirectoryEntry FromMatches(JsonElement source, string? id, string title,
        ActivityMoment[] moments, string skill)
    {
        double? measured = null;
        double estimated = 0;
        double partial = 0;
        var complete = true;
        var shared = false;
        var chats = 0;
        var previous = -1;
        foreach (var moment in moments)
        {
            // Moments are grouped by conversation before sorting the chronological strip.
            if (previous != moment.ChatIndex) chats++;
            previous = moment.ChatIndex;
            if (moment.Quota.Measured is { } value) measured = (measured ?? 0) + value;
            if (moment.Quota.Reading == ActivityReading.Partial) partial += moment.Quota.Measured ?? 0;
            estimated += moment.Quota.Estimated;
            complete &= moment.Quota.Reading == ActivityReading.Complete;
            shared |= moment.Quota.Reading == ActivityReading.Shared;
        }
        var reading = measured.HasValue ? (complete ? ActivityReading.Complete : ActivityReading.Partial)
            : shared ? ActivityReading.Shared : ActivityReading.Missing;
        return new(source, id, title, chats, moments, moments.Length, measured, estimated, reading, skill) { Partial = partial };
    }
}

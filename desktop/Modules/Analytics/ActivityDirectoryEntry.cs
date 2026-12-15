using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Analytics;

// Totals are derived from the selected window before ordering or paging the directory.
internal sealed record ActivityDirectoryEntry(
    JsonElement Source, string? Id, string Title, string? LatestChat, int Chats, JsonElement[] Items,
    int Prompts, int Complete, DateTimeOffset? Last, string? Preview, string[] Models,
    double? Measured, double Estimated, ActivityReading Reading,
    double? Cost, bool PartialCost, long? Tokens, bool PartialTokens)
{
    internal double? Total => Estimated > 0 ? Measured.GetValueOrDefault() + Estimated : Measured;
    internal SkillUsage[] Skills { get; init; } = [];
    internal int SkillCount => Skills.Length;
    internal int WithSkills { get; init; }
    internal string SkillOrigin { get; init; } = "";

    internal static ActivityDirectoryEntry From(JsonElement source, bool chat, bool weekly, string? selectedSkill = null)
    {
        var chats = chat ? [source] : source.Rows("chats").ToArray();
        var items = new List<JsonElement>();
        var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var metric = weekly ? "dropWeek" : "drop5h";
        var status = weekly ? "statusWeek" : "status5h";
        var estimate = weekly ? "estimatedWeekPp" : "estimated5hPp";
        var measured = selectedSkill is null ? source.Number(metric) : null;
        var estimated = selectedSkill is null ? source.Number(estimate) ?? 0 : 0;
        var skills = new List<PromptSkill>();
        int withSkills = 0, matchingChats = 0;
        var shared = false;
        string? latestChat = null, preview = null;
        DateTimeOffset? last = null;
        double? cost = null;
        long? tokens = null;
        var complete = 0;
        bool partialCost = false, partialTokens = false;
        foreach (var conversation in chats)
        {
            var before = items.Count;
            foreach (var item in conversation.Rows("items"))
            {
                var used = SkillUsage.Read(item, null);
                if (selectedSkill is not null && !used.Any(s => s.Name.Equals(selectedSkill, StringComparison.OrdinalIgnoreCase))) continue;
                if (used.Length > 0) withSkills++;
                skills.AddRange(used);
                items.Add(item);
                if (item.Text("model") is { Length: > 0 } model && model != "—") models.Add(model);
                var reading = item.Text(status);
                var delta = item.Number(metric);
                if (reading == "observed" && delta.HasValue) complete++;
                if (selectedSkill is not null)
                {
                    // A shared account delta cannot be attributed to an individual prompt.
                    if (reading is "observed" or "partial" && delta is >= 0 and var value)
                        measured = (measured ?? 0) + value;
                    else if (item.Number(estimate) is > 0 and var share) estimated += share;
                    shared |= reading == "shared";
                }
                var time = item.Date("at");
                if (items.Count == 1 || time.HasValue && (last is null || time > last))
                {
                    last = time;
                    latestChat = conversation.Text("title");
                    preview = item.Text("preview");
                }
                var price = ApiPriceCoverage.Read(item);
                if (price.Usd is >= 0 and var usd) cost = (cost ?? 0) + usd;
                else partialCost = true;
                partialCost |= price.IsPartial;
                var samples = item.Count("tokenSamples");
                if (item.Count("tokens") is >= 0 and var amount && samples != 0)
                    tokens = (tokens ?? 0) + amount;
                else partialTokens = true;
                if (samples < item.Count("steps")) partialTokens = true;
            }
            if (items.Count > before) matchingChats++;
        }
        var count = selectedSkill is null ? (int)Math.Max(items.Count, source.Count("prompts") ?? 0) : items.Count;
        var state = selectedSkill is null ? ActivityAllocationData.ScopeState(source, chat, weekly, measured)
            : measured.HasValue ? (complete == count ? ActivityReading.Complete : ActivityReading.Partial)
            : shared ? ActivityReading.Shared : ActivityReading.Missing;
        var ranked = SkillUsage.Rank(skills);
        return new(source, chat ? source.Text("session") : source.Text("projectReference") ?? source.Text("project"),
            (chat ? source.Text("title") ?? "Chat local" : source.Text("project") ?? "Sin proyecto").ReplaceLineEndings(" "),
            latestChat, selectedSkill is null ? chats.Length : matchingChats, items.ToArray(), count, complete, last, preview, models.ToArray(),
            measured, estimated, state,
            cost, cost.HasValue && (partialCost || count > items.Count),
            tokens, tokens.HasValue && (partialTokens || count > items.Count))
        {
            Skills = ranked, WithSkills = withSkills,
            SkillOrigin = ranked.FirstOrDefault(s => s.Name.Equals(selectedSkill, StringComparison.OrdinalIgnoreCase))?.OriginLabel ?? ""
        };
    }
}

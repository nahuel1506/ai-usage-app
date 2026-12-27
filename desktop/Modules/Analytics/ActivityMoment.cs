using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Analytics;

// A shared drop belongs to the account. Only an explicit estimate can be assigned to its prompt.
internal readonly record struct WindowPromptQuota(double? Measured, double Estimated, ActivityReading Reading)
{
    internal double? Total => Measured ?? (Estimated > 0 ? Estimated : null);

    internal static WindowPromptQuota Read(JsonElement item, bool weekly)
    {
        var status = item.Text(weekly ? "statusWeek" : "status5h");
        if (status == "shared")
        {
            var estimate = item.Number(weekly ? "estimatedWeekPp" : "estimated5hPp");
            return new(null, estimate is > 0 and <= 100 ? estimate.Value : 0, ActivityReading.Shared);
        }
        if (status is "observed" or "partial" && item.Number(weekly ? "dropWeek" : "drop5h") is >= 0 and var value)
            return new(value, 0, status == "observed" ? ActivityReading.Complete : ActivityReading.Partial);
        return new(null, 0, ActivityReading.Missing);
    }

    internal PromptQuotaCell Cell(JsonElement item, bool weekly)
    {
        var label = weekly ? "Semanal" : "5 h";
        if (Estimated > 0)
        {
            var evidence = item.Get(weekly ? "estimateWeek" : "estimate5h");
            var estimate = QuotaEstimate.FromEvidence(Estimated, evidence);
            return new(null, ActivityReading.Shared, $"{label} · {estimate.Amount}\n{estimate.Hint}",
                Estimate: estimate);
        }
        if (Measured.HasValue)
            return new(Measured, Reading, $"{label} · {PromptQuotaCell.Label(Reading)} · {Percent(Measured)}");
        if (weekly && item.Rows("weekDrops").Take(2).Count() > 1)
            return new(null, ActivityReading.Missing, "La ventana abarcó dos semanas de cuota.", CrossedReset: true);
        return new(null, Reading, $"{label} · {PromptQuotaCell.Label(Reading)}");
    }
}

// Interpret each window slice once for the directory, model totals and skill history.
// Keep long previews and quota labels lazy until the user opens a prompt.
internal sealed class ActivityMoment(JsonElement item, JsonElement chat, int chatIndex, bool weeklyWindow)
{
    internal JsonElement Item { get; } = item;
    internal JsonElement Chat { get; } = chat;
    internal int ChatIndex { get; } = chatIndex;
    internal bool Weekly { get; } = weeklyWindow;
    internal DateTimeOffset? At { get; } = item.Date("at");
    internal WindowPromptQuota Quota { get; } = WindowPromptQuota.Read(item, weeklyWindow);
    internal string? Model { get; } = item.Text("model");
    internal PromptSkill[] Skills { get; } = SkillUsage.Read(item, null);
    internal UsageTotals Usage { get; } = UsageTotals.From(item);
    internal string Key => Item.Text("reference") ?? "";
    internal string Session => Chat.Text("session") ?? "";
    internal string Title => (Chat.Text("title") ?? "Chat local").ReplaceLineEndings(" ");
    internal string Preview => CleanPromptPreview(Item.Text("preview")).ReplaceLineEndings(" ");

    internal InteractionRow ToRow(bool weekly)
    {
        var duration = Item.Count("durationMs");
        var shortRead = Weekly ? WindowPromptQuota.Read(Item, false) : Quota;
        var weekRead = Weekly ? Quota : WindowPromptQuota.Read(Item, true);
        return new(Key, At, At is { } date ? LocalTime(date) : "—", Preview, "",
            Model ?? "—", Item.Text("effort") is { Length: > 0 } effort and not "unspecified" ? effort : "—",
            Item.Count("steps"), Usage.Tokens, Usage.Cost,
            shortRead.Cell(Item, false), weekRead.Cell(Item, true), weekly,
            duration is >= 0 && duration < TimeSpan.MaxValue.TotalMilliseconds ? duration : null, Item)
        {
            ApiCost = Item.Get("apiCost"), PartialCost = Usage.PartialCost,
            PartialTokens = Usage.PartialTokens, Skills = this.Skills
        };
    }
}

internal sealed record ActivityPromptSelection(ActivityMoment[] Prompts, int Index, ChatBlockSelection Period,
    double? PeriodCost)
{
    internal ActivityMoment Current => Prompts[Index];
}

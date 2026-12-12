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

    internal static ActivityDirectoryEntry From(JsonElement source, bool chat, bool weekly)
    {
        var chats = chat ? [source] : source.Rows("chats").ToArray();
        var items = new List<JsonElement>();
        var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var metric = weekly ? "dropWeek" : "drop5h";
        var status = weekly ? "statusWeek" : "status5h";
        var measured = source.Number(metric);
        var estimated = source.Number(weekly ? "estimatedWeekPp" : "estimated5hPp") ?? 0;
        string? latestChat = null, preview = null;
        DateTimeOffset? last = null;
        double? cost = null;
        long? tokens = null;
        var complete = 0;
        bool partialCost = false, partialTokens = false;
        foreach (var conversation in chats)
        {
            foreach (var item in conversation.Rows("items"))
            {
                items.Add(item);
                if (item.Text("model") is { Length: > 0 } model && model != "—") models.Add(model);
                if (item.Text(status) == "observed" && item.Number(metric).HasValue) complete++;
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
        }
        var count = (int)Math.Max(items.Count, source.Count("prompts") ?? 0);
        return new(source, chat ? source.Text("session") : source.Text("projectReference") ?? source.Text("project"),
            (chat ? source.Text("title") ?? "Chat local" : source.Text("project") ?? "Sin proyecto").ReplaceLineEndings(" "),
            latestChat, chats.Length, items.ToArray(), count, complete, last, preview, models.ToArray(),
            measured, estimated, ActivityAllocationData.ScopeState(source, chat, weekly, measured),
            cost, cost.HasValue && (partialCost || count > items.Count),
            tokens, tokens.HasValue && (partialTokens || count > items.Count));
    }
}

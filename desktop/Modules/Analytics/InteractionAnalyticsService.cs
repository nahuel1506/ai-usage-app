using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Analytics;

// Provider-specific semantics are normalized per request in Node, before aggregation.
internal readonly record struct TokenComposition(long FreshInput, long CacheRead, long CacheWrite,
    long Output, long Reasoning, long Samples)
{
    internal long Cache => CacheRead + CacheWrite;
    internal long Context => FreshInput + Cache;
    internal long Total => Context + Output + Reasoning;

    internal static TokenComposition Read(JsonElement row)
    {
        var parts = row.Get("tokenComposition");
        if (parts.Count("samples") is not > 0) return default;
        return new(parts.Count("freshInput") ?? 0, parts.Count("cacheRead") ?? 0, parts.Count("cacheWrite") ?? 0,
            parts.Count("output") ?? 0, parts.Count("reasoning") ?? 0, parts.Count("samples") ?? 0);
    }
}

internal readonly record struct ChatPoolOptions(bool Gemini, bool ClaudeGpt)
{
    internal bool Both => Gemini && ClaudeGpt;
    internal string? Single => Both ? null : Gemini ? "gemini" : ClaudeGpt ? "claude_gpt" : null;

    internal string? Resolve(string? preferred, string? aggregate) =>
        Both ? preferred ?? aggregate ?? "gemini" : Single;

    internal static ChatPoolOptions FromTurns(IEnumerable<JsonElement> turns)
    {
        var gemini = false;
        var claudeGpt = false;
        foreach (var pool in turns.SelectMany(InteractionAnalyticsService.ChatTurnPools))
        {
            gemini |= pool == "gemini";
            claudeGpt |= pool == "claude_gpt";
            if (gemini && claudeGpt) break;
        }
        return new(gemini, claudeGpt);
    }
}

internal sealed record PromptQuotaSummary(double? Median, int Measured, int Partial)
{
    // Both chat rows and account windows use the same statistic, including valid zeroes.
    internal static PromptQuotaSummary FromCompleteReadings(List<double> values, int partial)
    {
        if (values.Count == 0) return new(null, 0, partial);
        values.Sort();
        var median = (values[(values.Count - 1) / 2] + values[values.Count / 2]) / 2;
        return new(median, values.Count, partial);
    }
}

internal static class InteractionAnalyticsService
{
    // Codex records omit the group on individual turns, but their windows use "codex".
    internal static bool MatchesPool(JsonElement impact, string? pool) =>
        pool is null || (impact.Text("pool") ?? "codex") == pool;

    internal static JsonElement TurnImpact(JsonElement turn, int minutes, string? pool) =>
        turn.Rows("quota").FirstOrDefault(row => row.Count("minutes") == minutes && MatchesPool(row, pool));

    private static string? LegacyPool(string? model) => Formatters.ResolveModelFamily(model) switch
    {
        "gemini" => "gemini",
        "claude" or "openai" => "claude_gpt",
        _ => null,
    };

    internal static IEnumerable<string> ChatTurnPools(JsonElement turn)
    {
        // An explicit empty list means the requests could not be assigned reliably.
        if (turn.Get("quotaPools").ValueKind == JsonValueKind.Array)
            return turn.Rows("quotaPools").Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!);
        var measured = turn.Rows("quota").Select(q => q.Text("pool")).OfType<string>().Distinct().ToArray();
        if (measured.Length > 0) return measured;
        return turn.Rows("configuredModels").Where(m => m.ValueKind == JsonValueKind.String)
            .Select(m => LegacyPool(m.GetString())).OfType<string>().Distinct();
    }

    internal static QuotaAvailability ChatWindows(JsonElement details, string? pool, QuotaAvailability live)
    {
        if (pool is null) return default;
        var history = details.Get("sessionQuotaHistory");
        bool HasWindow(string key) => history.Rows(key).Any(row => row.Text("pool") == pool);
        return new(live.HasFiveHours || HasWindow("blocks") || HasWindow("current"),
            live.HasWeekly || HasWindow("weeks"));
    }

    internal static JsonElement TurnForPool(JsonElement turn, string? pool)
    {
        if (pool is not ("gemini" or "claude_gpt")) return turn;
        if (turn.Get("byPool") is { ValueKind: JsonValueKind.Object } groups) return groups.Get(pool);
        // Older mixed reports have no per-pool calls. Their combined totals cannot
        // be assigned to either group.
        return ChatTurnPools(turn).SequenceEqual([pool]) ? turn : default;
    }

    internal static string JoinLabels(JsonElement container, string field)
    {
        var items = container.Rows(field)
            .Where(item => item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            .Select(item => item.GetString()!).Distinct().ToArray();
        return items.Length == 0 ? "—" : string.Join(", ", items);
    }
}

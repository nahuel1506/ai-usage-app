using System.Text.Json;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;

namespace QuotaLab.Core.Models;

internal enum ProviderKind
{
    Codex,
    Antigravity,
    ClaudeCode,
}

internal static class ProviderKindExtensions
{
    internal static string DisplayName(this ProviderKind kind) => kind switch
    {
        ProviderKind.Codex => "Codex",
        ProviderKind.Antigravity => "Antigravity",
        ProviderKind.ClaudeCode => "Claude Code",
        _ => kind.ToString(),
    };

    internal static string Tag(this ProviderKind kind) => kind switch
    {
        ProviderKind.Codex => "codex",
        ProviderKind.Antigravity => "antigravity",
        ProviderKind.ClaudeCode => "claude",
        _ => "codex",
    };

    internal static string DefaultPool(this ProviderKind kind) => kind switch
    {
        ProviderKind.Codex => "codex",
        ProviderKind.Antigravity => "gemini",
        ProviderKind.ClaudeCode => "claude",
        _ => "codex",
    };

    internal static ProviderKind FromTag(string? tag) => (tag ?? "").Trim().ToLowerInvariant() switch
    {
        "antigravity" => ProviderKind.Antigravity,
        "claude" or "claudecode" or "claude-code" => ProviderKind.ClaudeCode,
        _ => ProviderKind.Codex,
    };

    internal static bool TryParseName(string? name, out ProviderKind kind)
    {
        switch ((name ?? "").Trim().ToLowerInvariant())
        {
            case "codex": kind = ProviderKind.Codex; return true;
            case "antigravity": kind = ProviderKind.Antigravity; return true;
            case "claude":
            case "claudecode":
            case "claude code":
            case "claude-code":
                kind = ProviderKind.ClaudeCode; return true;
            default:
                kind = ProviderKind.Codex; return false;
        }
    }
}

internal enum ProviderStatusLevel
{
    Neutral,
    Live,
    Warning,
}

internal readonly record struct QuotaAvailability(bool HasFiveHours, bool HasWeekly)
{
    internal bool Any => HasFiveHours || HasWeekly;
    internal bool Both => HasFiveHours && HasWeekly;
    internal bool WeeklyOnly => HasWeekly && !HasFiveHours;
}

internal sealed record QuotaSample(DateTimeOffset At, JsonElement Root, bool Saved, ProviderKind Provider)
{
    internal JsonElement Quota => Root.Get("quota");
    internal string? AccountScope => Root.Text("accountScope");

    internal static QuotaSample? From(JsonElement root, bool saved, ProviderKind provider) =>
        root.Text("type") == "sample" && root.Get("quota").Date("observedAt") is { } time &&
        root.Get("quota").Rows("windows").Any()
            ? new QuotaSample(time, root, saved, provider) : null;

    internal JsonElement Window(int minutes, string? pool = null)
    {
        var targetPool = pool ?? Provider.DefaultPool();
        var match = Quota.Rows("windows").FirstOrDefault(window =>
            window.Text("pool") == targetPool && window.Count("minutes") == minutes);
        if (match.ValueKind != JsonValueKind.Undefined) return match;
        if (pool is null)
            return Quota.Rows("windows").FirstOrDefault(window => window.Count("minutes") == minutes);
        return default;
    }

    internal QuotaAvailability AvailableWindows(string? pool = null) =>
        new(Left(300, pool).HasValue, Left(10080, pool).HasValue);

    internal bool IsWeeklyOnly => AvailableWindows().WeeklyOnly;

    internal double? Left(int minutes, string? pool = null) =>
        Window(minutes, pool).Number("usedPercent") is { } used ? Math.Clamp(100 - used, 0, 100) : null;

    internal bool? OrdinaryUsageAllowed => Quota.Get("ordinaryUsageAllowed").ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    internal string? RateLimitReachedType => Quota.Text("rateLimitReachedType");

    internal int ResetCreditsAvailable => (int)Math.Max(0, Quota.Get("resetCredits").Count("availableCount") ?? 0);

    internal string? ResetCreditsTooltip
    {
        get
        {
            var count = ResetCreditsAvailable;
            if (count <= 0) return null;
            var lines = new List<string>
            {
                count == 1
                    ? "1 crédito de reset disponible en Codex."
                    : $"{count} créditos de reset disponibles en Codex."
            };
            foreach (var item in Quota.Get("resetCredits").Rows("credits").Take(5))
            {
                var title = item.Text("title") ?? item.Text("description") ?? "Crédito de reset";
                var expires = item.Date("expiresAt") is { } exp
                    ? $" · vence {exp.ToLocalTime().ToString("d MMM", Formatters.Locale)}"
                    : "";
                lines.Add($"• {title}{expires}");
            }
            return string.Join(Environment.NewLine, lines);
        }
    }
}

internal sealed record ChatBlockSelection(
    string Key,
    string Label,
    int Minutes,
    DateTimeOffset? Start = null,
    DateTimeOffset? End = null,
    bool CalendarWeek = false,
    string? Pool = null,
    bool IsCurrent = false);

internal sealed record ProjectOption(string Reference, string Label, string? RawName = null);

internal sealed record SessionOption(
    string Reference,
    string Label,
    DateTimeOffset? UpdatedAt,
    bool Partial,
    string ProjectReference,
    bool RecentlyActive);

internal sealed record PromptSkill(string Name, DateTimeOffset At, string Origin, string Evidence);

internal sealed record InteractionRow(
    string Key,
    DateTimeOffset? At,
    string Time,
    string Label,
    string ExtraMessages,
    string Model,
    string Effort,
    long? Count,
    string TokensShort,
    long TotalTokens,
    double? CostUsd,
    PromptQuotaCell ShortQuota,
    PromptQuotaCell WeeklyQuota,
    bool Weekly,
    long? DurationMs,
    JsonElement Raw)
{
    public PromptQuotaCell Quota => Weekly ? WeeklyQuota : ShortQuota;
    internal PromptSkill[] Skills { get; init; } = [];
    public int SkillCount => Skills.Length;
    public string? SkillHint => Skills.Length == 0 ? null : string.Join(" · ", Skills.Select(skill => skill.Name));
    public string Clock => At?.ToLocalTime().ToString("HH:mm", Formatters.Locale) ?? Time;
    public string? Day => At?.ToLocalTime().ToString("d MMM", Formatters.Locale);
    public bool PartialCost { get; init; }
    internal JsonElement ApiCost { get; init; }
    public string ApiAmount => Formatters.Money(CostUsd).TrimStart('$') + (PartialCost ? "*" : "");
    public string ApiHint => !CostUsd.HasValue ? "Sin tarifa o datos suficientes" : PartialCost
        ? "Equivalente parcial. Hay llamadas sin precio." : "Equivalente estimado en USD, no es un cargo.";
    public string Duration => Formatters.PromptDuration(DurationMs);
    public string ModelAndEffort => Effort is "" or "—" ? Model : $"{Model} · {Effort}";
    public string Metadata
    {
        get
        {
            var parts = new List<string>(3) { ModelAndEffort };
            if (Count.HasValue) parts.Add(Count == 1 ? "1 llamada" : $"{Formatters.Number(Count)} llamadas");
            if (TokensShort != "—") parts.Add($"{TokensShort} tokens");
            return string.Join(" · ", parts);
        }
    }

    public string? TimeHint => At?.ToLocalTime().ToString("dd/MM HH:mm:ss", Formatters.Locale);
}

internal sealed record QuotaEstimate(double Pp, bool Calibrated, long Training, long Validation, double? Error)
{
    internal static QuotaEstimate? Read(JsonElement impact)
    {
        var item = impact.Get("estimate");
        return item.Number("pp") is > 0 and <= 100 and var pp &&
            impact.Get("crossedReset").ValueKind != JsonValueKind.True &&
            (impact.Text("status") == "shared" || impact.Count("otherTurns") > 0)
            ? new(pp, item.Text("method") == "calibrated", item.Count("training") ?? 0,
                item.Count("validation") ?? 0, item.Number("maePp")) : null;
    }

    internal static string Format(double pp) => pp < 0.005 ? "< 0,01 %" : $"≈ {Formatters.Percent(pp)}";
    internal string Amount => Format(Pp);
    internal string Method => Calibrated ? "Calibrada con tu historial" : "Proporcional al costo API";
    internal string Reliability => Validation > 0 && Error.HasValue
        ? $"Error medio de calibración · {Error.Value.ToString("0.###", Formatters.Locale)} pp en {Validation} pruebas"
        : "Sin validación suficiente";
    internal string Hint => $"{Method} · {Training} muestras previas\n{Reliability}\n" +
        "La validación usa prompts aislados. No mide el error del reparto entre chats simultáneos.";
}

internal sealed record PromptQuotaCell(double? Value, string Text, string Status, string Hint, bool IsShared = false, bool CrossedReset = false, double? AccountDelta = null, QuotaEstimate? Estimate = null)
{
    public double? Attributed => Value ?? Estimate?.Pp;
    public string ListAmount => Attributed.HasValue || CrossedReset ? Text : Status;
    internal bool Complete => Status == "Medida" && Value.HasValue && !IsShared && !CrossedReset;
    public string DisplayStatus => Status == "Medida" ? "Completa" : Status;
}

using System.Text.Json;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;

namespace QuotaLab.Core.Models;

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
    internal bool AccountComparable => Root.Get("accountComparable").ValueKind != JsonValueKind.False;
    internal bool FromClaudeDesktop => Provider == ProviderKind.ClaudeCode && Quota.Text("source") == "claude-desktop";
    internal DateTimeOffset? ValidUntil => Quota.Date("validUntil");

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

    internal bool HasActiveWindow(DateTimeOffset now) =>
        !(ValidUntil <= now) && Quota.Rows("windows").Any(w => w.Number("usedPercent") is not null &&
            (w.Date("resetsAt") is not { } reset || reset > now));

    internal bool IsWeeklyOnly => AvailableWindows().WeeklyOnly;

    internal double? Left(int minutes, string? pool = null, DateTimeOffset? asOf = null)
    {
        var window = Window(minutes, pool);
        if (asOf is not null && (ValidUntil <= asOf || window.Date("resetsAt") <= asOf)) return null;
        return window.Number("usedPercent") is { } used ? Math.Clamp(100 - used, 0, 100) : null;
    }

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

internal sealed record ProjectOption(string Reference, string Label, string? RawName = null, bool FolderMissing = false)
{
    public string DisplayName => FolderMissing ? $"{RawName ?? Label} · carpeta ausente" : RawName ?? Label;
}

internal sealed record SessionOption(
    string Reference,
    string Label,
    DateTimeOffset? UpdatedAt,
    bool Partial,
    string ProjectReference,
    bool RecentlyActive);

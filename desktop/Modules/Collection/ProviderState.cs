using System.Diagnostics;
using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Collection;

/// <summary>
/// Live telemetry and session state for one AI provider.
/// Strictly presentation-agnostic (no WPF Brushes or controls).
/// </summary>
internal sealed class ProviderState(ProviderKind kind)
{
    public ProviderKind Kind { get; } = kind;
    public bool Detected { get; set; }
    internal string? CliPath { get; private set; }
    internal string? SetupError { get; set; }
    internal string? QuotaFailure { get; set; }
    internal string? ClaudeUsageStatus { get; set; }
    internal bool ReaderAvailable { get; private set; }
    internal bool NeedsReader => !ReaderAvailable || QuotaFailure == ProviderCli.For(Kind).MissingReason;

    internal void SetCliPath(string? path)
    {
        CliPath = path;
        ReaderAvailable = path is not null;
    }

    // A stale report can explain a missing reading, but cannot supply a balance.
    private DateTimeOffset? staleDesktopAt;
    internal DateTimeOffset? StaleDesktopAt => QuotaFailure == "claude-desktop-stale" ? staleDesktopAt : null;
    internal DateTimeOffset? LastReportAt => StaleDesktopAt ?? AccountBalance?.At;

    internal void RecordReaderResult(bool succeeded, string? reason, DateTimeOffset? lastReportAt = null)
    {
        QuotaFailure = succeeded ? null : reason;
        staleDesktopAt = Kind == ProviderKind.ClaudeCode && QuotaFailure == "claude-desktop-stale" &&
            lastReportAt is { } at && at <= DateTimeOffset.UtcNow && at > (AccountBalance?.At ?? DateTimeOffset.MinValue)
                ? at : null;
        if (succeeded)
        {
            SetupError = null;
            // Antigravity's probe can find agy on PATH even without a desktop-discovered path.
            if (Kind == ProviderKind.Antigravity) ReaderAvailable = true;
        }
        else if (reason == ProviderCli.For(Kind).MissingReason)
        {
            SetCliPath(null);
            ProviderCli.For(Kind).Invalidate();
        }
    }

    public List<QuotaSample> Samples { get; } = [];
    internal BalanceHistory Balances { get; set; } = new();
    public QuotaSample? LatestSample { get; set; }
    internal QuotaSample? AccountBalance => LatestSample is { } sample && sample.AccountScope == AccountScope && sample.Provider == Kind ? sample : null;

    private static TimeSpan ReadingLifetime => TimeSpan.FromSeconds(2 * Modules.Collection.Collector.IntervalSeconds);

    private bool ReaderActive => LatestSucceeded && (!WatchProcess || Recording);

    internal bool HasFreshReading(DateTimeOffset now) =>
        AccountBalance is { Saved: false, AccountComparable: true } sample && ReaderActive &&
        !sample.FromClaudeDesktop && (now - sample.At).Duration() <= ReadingLifetime;

    // Claude reports changes on events. Polling the same file is not a new balance for forecasts.
    internal bool HasPassiveReading(DateTimeOffset now) =>
        Kind == ProviderKind.ClaudeCode && ReaderActive && AccountBalance is { Saved: false } sample &&
        sample.Quota.Text("source") is "claude-statusline" or "claude-jsonl" or "claude-cache" or "claude-desktop" or "claude-usage" &&
        !HasFreshReading(now) && sample.At <= now && sample.HasActiveWindow(now);

    internal DateTimeOffset? NextBalanceExpiry(string? pool, DateTimeOffset now)
    {
        if (AccountBalance is not { } sample) return null;
        DateTimeOffset? expiry = HasFreshReading(now) ? sample.At + ReadingLifetime : null;
        if (expiry is null && Kind != ProviderKind.ClaudeCode) return null;
        if (sample.ValidUntil is { } until && until > now && (expiry is null || until < expiry)) expiry = until;
        foreach (var minutes in new[] { 300, 10080 })
            if (sample.Window(minutes, pool).Date("resetsAt") is { } reset && reset > now && (expiry is null || reset < expiry))
                expiry = reset;
        return expiry;
    }

    // A saved, paused or expired reading can be plotted but can't predict a new balance.
    internal double? FreshBalance(int minutes, string? pool, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(AccountScope) || !HasFreshReading(now)) return null;
        return AccountBalance?.Left(minutes, pool, now);
    }

    // The worker can finish while background monitoring is paused. A closing
    // reading updates the live balance only, without resuming or recording samples.
    internal bool AcceptBenchmarkBalance(QuotaSample sample, DateTimeOffset now)
    {
        if (sample.Provider != Kind || string.IsNullOrWhiteSpace(AccountScope) || sample.AccountScope != AccountScope
            || sample.At < LatestSample?.At || (now - sample.At).Duration() > TimeSpan.FromMinutes(1)) return false;
        LatestSample = sample;
        LatestSucceeded = true;
        RecordReaderResult(true, null);
        return true;
    }

    public QuotaAvailability QuotaFor(string? pool = null) => LatestSample?.AvailableWindows(pool) ?? default;
    public string? PrimaryQuotaPool => Kind switch
    {
        ProviderKind.Codex => null,
        ProviderKind.Antigravity => QuotaFor("gemini").Any ? "gemini" : QuotaFor("claude_gpt").Any ? "claude_gpt" : null,
        _ => Kind.DefaultPool(),
    };
    public string? AccountScope { get; set; }
    public Collector? Collector { get; set; }
    public Process? Active { get; set; }
    public SemaphoreSlim CommandLock { get; } = new(1, 1);
    public bool WatchProcess { get; set; }
    public bool Busy { get; set; }
    public bool Recording { get; set; }
    public bool ManualRefreshPending { get; set; }
    public bool Stopping { get; set; }
    public bool LatestSucceeded { get; set; }
    public int ReconnectAttempts { get; set; }
    public string StatusMessage { get; set; } = "Preparando…";
    public ProviderStatusLevel StatusLevel { get; set; } = ProviderStatusLevel.Neutral;
    public JsonElement CurrentInteractions { get; set; }
    public DateTimeOffset? InteractionsThrough { get; set; }
    public JsonElement CurrentAnalytics { get; set; }
    public JsonElement SourceEvidence { get; set; }
    public ProjectOption[] AvailableProjects { get; set; } = [];
    public SessionOption[] AvailableSessions { get; set; } = [];
    public HashSet<string> ExpandedProjects { get; } = new(StringComparer.Ordinal);
    public string? PendingSession { get; set; }
    public string? SessionSelectionId { get; set; }
    public long QuotaRevision { get; set; }
    public long AnalyticsRevision { get; set; }
    public long ChatRevision { get; set; }
    public JsonElement TurnDetail { get; set; }
    public long TurnDetailRevision { get; set; }
    public (string Key, string Id, long Revision)? TurnDetailRequest { get; set; }
    public string? TurnDetailError { get; set; }
    public string SelectedProject { get; set; } = "*";
    public string SelectedChatFilter { get; set; } = "*";
    public bool SelectLatestChatWindow { get; set; } = true;
    public ChatBlockSelection? SelectedChatBlock { get; set; }
    public string? SelectedChatBlockSession { get; set; }
    public bool PromptDetailOpen { get; set; }

    public PaginatorState PromptsPager { get; } = new(4);
    public PaginatorState ToolsPager { get; } = new(15);
    public PaginatorState RequestsPager { get; } = new(15);
}

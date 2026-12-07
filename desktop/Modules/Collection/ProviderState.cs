using System.Diagnostics;
using System.Text.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Collection;

/// <summary>
/// Live telemetry and session state for one AI provider (Codex or Antigravity).
/// Strictly presentation-agnostic (no WPF Brushes or controls).
/// </summary>
internal sealed class ProviderState(ProviderKind kind)
{
    public ProviderKind Kind { get; } = kind;
    public bool Detected { get; set; }
    public List<QuotaSample> Samples { get; } = [];
    public QuotaSample? LatestSample { get; set; }
    public QuotaAvailability QuotaFor(string? pool = null) => LatestSample?.AvailableWindows(pool) ?? default;
    public string? PrimaryQuotaPool => Kind switch
    {
        ProviderKind.Codex => null,
        ProviderKind.ClaudeCode => "claude",
        _ => QuotaFor("gemini").Any ? "gemini" : QuotaFor("claude_gpt").Any ? "claude_gpt" : null,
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
    public string SubLabel { get; set; } = "Iniciando…";
    public JsonElement CurrentInteractions { get; set; }
    public JsonElement CurrentAnalytics { get; set; }
    public JsonElement SourceEvidence { get; set; }
    public ProjectOption[] AvailableProjects { get; set; } = [];
    public SessionOption[] AvailableSessions { get; set; } = [];
    public HashSet<string> ExpandedProjects { get; } = new(StringComparer.Ordinal);
    public string ExplorerSearch { get; set; } = "";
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
    public ChatBlockSelection? SelectedChatBlock { get; set; }
    public string? SelectedChatBlockSession { get; set; }
    public int ChatTimelineViewportStart { get; set; } = -1;
    public bool ChatTimelineFollowSelection { get; set; } = true;
    public bool PromptDetailOpen { get; set; }

    public PaginatorState ModelEffortPager { get; } = new(10);
    public PaginatorState PromptsPager { get; } = new(20);
    public PaginatorState ToolsPager { get; } = new(15);
    public PaginatorState RequestsPager { get; } = new(15);
    public PaginatorState SessionCompPager { get; } = new(10);
}

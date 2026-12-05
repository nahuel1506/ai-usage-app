using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;

namespace AIUsage;

internal sealed class ProviderState(ProviderKind kind, Brush initialColor)
{
    public ProviderKind Kind { get; } = kind;
    public List<QuotaSample> Samples { get; } = [];
    public QuotaSample? LatestSample { get; set; }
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
    public bool HistoryDirty { get; set; } = true;
    public string StatusMessage { get; set; } = "Preparando…";
    public Brush StatusColor { get; set; } = initialColor;
    public string SubLabel { get; set; } = "Iniciando…";
    public JsonElement CurrentInteractions { get; set; }
    public JsonElement CurrentAnalytics { get; set; }
    public JsonElement SourceEvidence { get; set; }
    public SessionOption[] AvailableSessions { get; set; } = [];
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
    public string SelectedChatFilter { get; set; } = "*"; // "*" = all chats (aggregate/project view), else session reference
    public ChatBlockSelection? SelectedChatBlock { get; set; }
    public string? SelectedChatBlockSession { get; set; }
    public bool PromptDetailOpen { get; set; }

    // Coherent pagination state per view
    public PaginatorState HistoryPager { get; } = new(15);
    public PaginatorState RankingPager { get; } = new(15);
    public PaginatorState ModelEffortPager { get; } = new(10);
    public PaginatorState ChatBlocksPager { get; } = new(8);
    public PaginatorState PromptsPager { get; } = new(20);
    public PaginatorState ToolsPager { get; } = new(15);
    public PaginatorState RequestsPager { get; } = new(15);
    public PaginatorState SessionCompPager { get; } = new(10);
}

internal sealed record ChatBlockSelection(
    string Key,
    string Label,
    int Minutes);

internal sealed record ProjectOption(string Reference, string Label, string? RawName = null);

internal sealed record SessionOption(
    string Reference,
    string Label,
    DateTimeOffset? UpdatedAt,
    bool Partial,
    string ProjectReference,
    string? ProjectSource);

internal sealed record RankingRow(
    string? Session,
    string Title,
    string Project,
    string Pool,
    string Drop,
    string Prompts,
    string Detail,
    string? DetailHint,
    string Time);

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
    string Calls,
    string Measurement,
    string MeasurementHint,
    JsonElement Raw)
{
    public string? TimeHint => At?.ToLocalTime().ToString("dd/MM HH:mm:ss", Formatters.Locale);
}

internal sealed record PromptQuotaCell(double? Value, string Text, string Status, string Hint);

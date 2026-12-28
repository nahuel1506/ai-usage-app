using System.Text.Json;
using System.Text.Json.Serialization;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal sealed record LabCandidate(string Provider, string Model, string Effort, string Pool = "", string[]? Skills = null)
{
    internal (ProviderKind Provider, string Pool)? QuotaGroup()
    {
        if (!ProviderKindExtensions.TryParseName(Provider, out var kind)) return null;
        return kind.ModelPool(Model, Pool) is { } pool ? (kind, pool) : null;
    }
}

internal sealed record LabCriterion(string Name, double Weight);
internal sealed record LabRubric(string Name, LabCriterion[] Criteria);
internal sealed record LabInspection(int Files, string Hash);

internal sealed record LabSpec
{
    public string Name { get; init; } = "";
    public string Source { get; init; } = "";
    public string CopiesDir { get; init; } = "";
    public bool Working { get; init; }
    public string Prompt { get; init; } = "";
    public string[] CommonRules { get; init => field = CheckedRules(value); } = [];
    public string[] ProjectRules { get; init => field = CheckedRules(value); } = [];
    [JsonIgnore] public string Message => LabRules.Compose(Source, CommonRules, ProjectRules, Prompt);
    public string Category { get; init; } = "";
    public bool ReviewOnly { get; init; }
    public string Mode { get; init; } = "native";
    public int MaxSteps { get; init; } = 60;
    public string InspectedHash { get; init; } = "";
    public bool Blind { get; init; } = true;
    public string Image { get; init; } = "node:22-bookworm";
    public bool Npm { get; init; }
    public string Setup { get; init; } = "";
    public string Tests { get; init; } = "";
    public string HiddenDir { get; init; } = "";
    public string HiddenTests { get; init; } = "";
    public string Performance { get; init; } = "";
    public string Preview { get; init; } = "";
    public int Port { get; init; } = 3000;
    public int Timeout { get; init; }
    public int Rounds { get; init; } = 1;
    public int Parallelism { get; init; } = 1;
    public LabCandidate[] Candidates { get; init; } = [];
    internal long AttemptCount => (long)Rounds * Candidates.Length;
    public LabCriterion[] Criteria { get; init; } = [];
    public string ParentId { get; init; } = "";
    public string ParentSlot { get; init; } = "";
    internal bool HasLegacyCommands => Npm || new[] { Setup, Tests, HiddenDir, HiddenTests, Performance, Preview }
        .Any(value => !string.IsNullOrWhiteSpace(value));

    private static string[] CheckedRules(string[]? rules) => rules is null || rules.Any(line => line is null)
        ? throw new JsonException("Las reglas de esta prueba no se pudieron leer.") : rules;
}

internal sealed record LabCheck(string Name, bool Passed, string Log, long DurationMs, int? Completed = null, int? Total = null,
    double? LineCoverage = null, int? Compared = null, int? Regressions = null, int? Fixes = null,
    int? Skipped = null, int? Missing = null, string Status = "", long[]? SamplesMs = null, string Reason = "");
internal sealed record LabFile(string Path, string Status, string Patch);
internal sealed record LabUsage(long Calls, long MeasuredCalls, long? MeasuredTokens, long DurationMs);
internal sealed record LabMessage(string Kind, string Text, DateTimeOffset At);
internal sealed record LabRunUpdate(string Status, string Slot = "", string Caption = "", LabMessage? Message = null,
    bool Finished = false);
internal readonly record struct LabAttempt(int Index, int Round, string Slot, string Label);
internal sealed record LabResult
{
    public string Slot { get; init; } = "";
    public int Round { get; init; } = 1;
    public LabCandidate? Candidate { get; init; }
    public string Report { get; init; } = "";
    public LabMessage[] Conversation { get; init; } = [];
    public string Error { get; init; } = "";
    public long DurationMs { get; init; }
    public long? Tokens { get; init; }
    public BenchmarkTokenUsage[]? Billing { get; init; }
    public long? MeasuredTokens { get; init; }
    public long? MeasuredCalls { get; init; }
    public long? Calls { get; init; }
    public long? Operations { get; init; }
    public string Short { get; init; } = "";
    public string Week { get; init; } = "";
    public string SkillsHash { get; init; } = "";
    public string? Plan { get; init; }
    public BenchmarkReading? ShortReading { get; init; }
    public BenchmarkReading? WeekReading { get; init; }
    public LabCheck[] Checks { get; init; } = [];
    public LabFile[] Files { get; init; } = [];

    // Older experiments only saved the label. Newer ones retain both account readings.
    internal string ShortQuota => ShortReading is null ? Short : FormatQuota(ShortReading);
    internal string WeekQuota => WeekReading is null ? Week : FormatQuota(WeekReading);

    internal static string FormatQuota(BenchmarkReading reading) => reading switch
    {
        { Status: "shared" } => "Actividad compartida",
        { Rollover: not null } or { Status: "reset" or "split" } => "Reinicio",
        { ObservedDrop: { } drop } => $"{drop:0.##} % observado",
        { Status: "partial" } => "Lectura parcial",
        { Status: "discontinuity" } => "Reinicio o cambio de plan",
        { Status: "unverified" } => "Cuenta sin verificar",
        _ => ""
    };
}

internal sealed record LabReview(string Vote, Dictionary<string, double[]> Scores, string Notes = "");
internal sealed record LabExperiment
{
    public string Id { get; init; } = "";
    public DateTimeOffset Created { get; init; }
    public LabSpec Spec { get; init; } = new();
    public string Hash { get; init; } = "";
    public string Revision { get; init; } = "";
    public string Status { get; init; } = "";
    public LabResult[] Results { get; init; } = [];
    public LabReview? Review { get; init; }
}

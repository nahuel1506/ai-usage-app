using System.Text.Json;

namespace AIUsage;

internal sealed record TaskTemplate(
    string Id,
    string Label,
    string Source,
    string Checks,
    string? HarborTask = null,
    int? Criteria = null,
    bool NeedsLocalNetwork = false,
    string? NativeTask = null,
    bool IsCustom = false,
    int DifficultyRank = 2, // 1=Media, 2=Alta, 3=Muy alta, 4=Personalizado, 5=Extrema (Docker), 6=Manual
    string DifficultyLabel = "Media",
    string Methodology = "",
    string? EmpiricalSummary = null)
{
    internal bool CanRunIsolated => NativeTask is not null || IsCustom || (HarborTask is not null && !NeedsLocalNetwork);
    internal bool UsesDocker => HarborTask is not null && NativeTask is null && !IsCustom;

    internal bool CanRunWith(ProviderKind provider) => CanRunIsolated;

    public string TooltipText =>
        $"Dificultad relativa: {DifficultyLabel}"
        + (string.IsNullOrEmpty(EmpiricalSummary) ? " (se ajustará con tus corridas reales)" : $"\n{EmpiricalSummary}")
        + $"\n\nQué evalúa:\n{Checks}"
        + (string.IsNullOrEmpty(Methodology) ? "" : $"\n\nMetodología:\n{Methodology}");
}

internal sealed record CustomBenchmarkSpec(
    string TaskId,
    string Prompt,
    string? BaseDir,
    string EvalMode, // "auto" | "visual"
    string? EvalDir,
    string? EvalCmd);

internal sealed record SkillOption(
    string Name,
    string FilePath,
    string FolderPath,
    string ShortHash,
    string SourceLabel,
    string Group)
{
    public string DisplayLabel => $"{Name}";
    public string DetailHint => $"Grupo: {Group} · Origen: {SourceLabel} · #{ShortHash[..Math.Min(6, ShortHash.Length)]}\n{FilePath}";
}

internal sealed class SkillCheckItem : System.ComponentModel.INotifyPropertyChanged
{
    private bool selected;

    public SkillCheckItem(SkillOption skill, bool isSelected)
    {
        Skill = skill;
        selected = isSelected;
    }

    public SkillOption Skill { get; }
    public string Name => Skill.Name;
    public string Group => Skill.Group;
    public string PillLabel => Skill.Name;
    public string Hint => Skill.DetailHint;

    public bool IsSelected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            selected = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

internal sealed record BenchmarkModelOption(
    string Id,
    string Label,
    string? Pool,
    string? DefaultEffort,
    BenchmarkEffortOption[] Efforts);

internal sealed record BenchmarkEffortOption(string Id, string Label, string Variant);

internal sealed record BenchmarkRun(
    string Task,
    bool? Passed,
    BenchmarkCandidate Attempt,
    BenchmarkEvaluation? Evaluation = null,
    string? RunId = null,
    string? RunStatus = null,
    string? BatchId = null);

internal sealed record BenchmarkEvaluation(
    string Method,
    int? Completed,
    int? Total,
    string? TaskRef,
    string? TaskChecksum,
    string? Detail = null,
    string? ArtifactsDir = null,
    string? EntryFile = null,
    string[]? PassedTests = null,
    string[]? FailedTests = null);

internal sealed record BenchmarkCandidate(
    DateTimeOffset Sent,
    DateTimeOffset Ended,
    string Provider,
    string? Plan,
    string Pool,
    string Model,
    string Effort,
    long DurationMs,
    long? Calls,
    BenchmarkReading Short,
    BenchmarkReading Week,
    string? Scope = null,
    BenchmarkReading[]? ShortReadings = null,
    BenchmarkReading[]? WeekReadings = null,
    string? SkillsLabel = null,
    string? SkillsHash = null,
    string? CliVersion = null,
    long? TokensTotal = null,
    long? CachedTokens = null,
    double? CacheHitPct = null,
    string? CacheNonce = null,
    string? ExecutionMode = null,
    string[]? SkillsActivated = null)
{
    internal string NormalizedSkills => string.IsNullOrWhiteSpace(SkillsLabel) ? "Sin skills" : SkillsLabel;
    internal bool HasSkills => !string.Equals(NormalizedSkills, "Sin skills", StringComparison.OrdinalIgnoreCase);
}

internal sealed record BenchmarkReading(
    string Status,
    double? Drop,
    DateTimeOffset? Before,
    DateTimeOffset? After,
    DateTimeOffset? Reset)
{
    internal static BenchmarkReading Unavailable { get; } = new("unavailable", null, null, null, null);

    internal static BenchmarkReading From(JsonElement impact, DateTimeOffset sent, DateTimeOffset ended, bool combined)
    {
        var before = impact.Get("before").Date("at");
        var after = impact.Get("after").Date("at");
        var drop = impact.Number("deltaPp");
        var status = impact.Text("status") ?? "unavailable";
        if (combined) status = "combined";
        else if (impact.Count("otherTurns") is > 0) status = "shared";
        else if (status == "observed" && (before is null || after is null ||
            before > sent || after < ended || sent - before > TimeSpan.FromMinutes(1) || after - ended > TimeSpan.FromMinutes(1) ||
            impact.Get("fluctuated").ValueKind == JsonValueKind.True))
            status = "partial";
        return new BenchmarkReading(status, drop, before, after, impact.Date("resetsAt"));
    }
}

internal sealed record BenchmarkUsageTelemetry(
    long? Calls,
    long? TokensTotal,
    long? CachedTokens,
    double? CacheHitPct,
    string? CliVersion,
    string? ExecutionMode,
    string[]? SkillsActivated = null);

internal sealed record SkillDeltaRow(
    string Task,
    string Setup,
    string Scope,
    string Skills,
    string PassComparison,
    string PassDelta,
    string ShortDelta,
    string WeekDelta,
    string CallsDelta,
    string TimeDelta,
    string CacheAudit);

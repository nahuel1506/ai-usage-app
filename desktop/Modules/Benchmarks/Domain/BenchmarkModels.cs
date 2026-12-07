using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal sealed record BenchmarkProcess(int Id, long StartedAtUtcTicks)
{
    internal static BenchmarkProcess? Identify(Process process)
    {
        try { return new(process.Id, process.StartTime.ToUniversalTime().Ticks); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception) { return null; }
    }

    internal bool IsAlive()
    {
        try
        {
            using var process = Process.GetProcessById(Id);
            return !process.HasExited && Identify(process) == this;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }
}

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
    int DifficultyRank = 2, // 1=Frontera (Nativo), 2=Extrema (Nativo), 3=Extrema (Docker), 4=Personalizado, 5=Manual
    string DifficultyLabel = "Media",
    string Methodology = "",
    string? EmpiricalSummary = null,
    bool SupportsAntigravity = true,
    string RequiredRuntime = "any")
{
    internal bool CanRunIsolated => NativeTask is not null || IsCustom || (HarborTask is not null && !NeedsLocalNetwork);
    internal bool UsesDocker => HarborTask is not null && NativeTask is null && !IsCustom;
    internal bool RequiresPython => RequiredRuntime.Equals("python", StringComparison.OrdinalIgnoreCase);
    internal bool RequiresNode => RequiredRuntime.Equals("node", StringComparison.OrdinalIgnoreCase);

    public string TooltipText =>
        $"Dificultad relativa: {DifficultyLabel}"
        + (string.IsNullOrEmpty(EmpiricalSummary) ? "" : $"\n{EmpiricalSummary}")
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
    string ShortHash,
    string SourceLabel,
    string Group)
{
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
    BenchmarkEffortOption[] Efforts);

internal sealed record BenchmarkEffortOption(string Id, string Variant);

internal sealed record BenchmarkRun(
    string Task,
    bool? Passed,
    BenchmarkCandidate Attempt,
    BenchmarkEvaluation? Evaluation = null,
    string? RunId = null,
    string? RunStatus = null,
    string? BatchId = null,
    BenchmarkProcess? Owner = null,
    BenchmarkProcess? Runner = null,
    BenchmarkTrial? Trial = null)
{
    internal const string Running = "En ejecución";
    internal const string Interrupted = "Interrumpido";
}

internal sealed record BenchmarkTrial(int Slot, int Round, int Rounds, bool ComparesSkills);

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
    string[]? SkillsActivated = null,
    BenchmarkTokenUsage? BillingTokens = null,
    string? DeclaredPlan = null)
{
    internal string? PlanForValue
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Plan)
                && !Plan.Equals(Provider, StringComparison.OrdinalIgnoreCase)
                && !Plan.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                return Plan;
            if (!string.IsNullOrWhiteSpace(DeclaredPlan))
                return DeclaredPlan;
            if (Provider.Equals("Antigravity", StringComparison.OrdinalIgnoreCase))
                return Short.Status == "unavailable" && Week.Status != "unavailable" ? "Solo semanal" : "5 h + semanal";
            return null;
        }
    }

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

internal sealed record BenchmarkTokenUsage(long Input, long CacheRead, long Output, long CacheWrite = 0)
{
    internal static BenchmarkTokenUsage? From(JsonElement usage) =>
        usage.Count("input_tokens") is { } input && usage.Count("cached_input_tokens") is { } cache
            && usage.Count("output_tokens") is { } output && (input > 0 || output > 0)
                ? new BenchmarkTokenUsage(input, cache, output, usage.Count("cache_write_input_tokens") ?? 0)
                : null;
}

internal sealed record BenchmarkUsageTelemetry(
    long? Calls,
    long? TokensTotal,
    long? CachedTokens,
    double? CacheHitPct,
    string? CliVersion,
    string? ExecutionMode,
    string[]? SkillsActivated = null,
    BenchmarkTokenUsage? BillingTokens = null);

internal sealed record SkillDeltaRow(
    string Task,
    string Setup,
    string Skills,
    string SkillsHint,
    string ScoreComparison,
    string ScoreDelta,
    string ShortDelta,
    string WeekDelta,
    string ApiDelta,
    string CallsDelta,
    string TimeDelta);

internal sealed record HeatmapColumn(
    string Key,
    string Header,
    string SubHeader,
    string Tooltip);

internal sealed record HeatmapCell(
    int Passed,
    int Total,
    double? PassRatePct,
    string Display,
    string Tooltip);

internal sealed record HeatmapRow(
    string TestId,
    string DisplayLabel,
    string TaskShort,
    bool HasDisagreement,
    HeatmapCell[] Cells);

internal sealed record TestHeatmapData(
    HeatmapColumn[] Columns,
    HeatmapRow[] Rows,
    int DisagreementCount);

internal sealed record VersionDriftRow(
    string Task,
    string Setup,
    string Span,
    string RunsLabel,
    string ScoreTrend,
    string ScoreDelta,
    string ShortDelta,
    string WeekDelta,
    string ApiDelta,
    string Tooltip);

internal sealed record BenchmarkApiCost(double Low, double High)
{
    internal string FormatCompact() => Formatters.MoneyRange(Low, High);

    internal string FormatTooltip() =>
        Math.Abs(High - Low) < 0.0005
            ? $"Equivalente a precio de lista API: USD {Low.ToString("0.000", Formatters.Locale)}."
            : $"Rango equivalente API: USD {Low.ToString("0.00", Formatters.Locale)} (tarifa estándar) a USD {High.ToString("0.00", Formatters.Locale)} (cota superior con contexto largo).";
}

internal sealed record LeaderboardEntry(
    string Key,
    int Rank,
    string Provider,
    string Model,
    string Effort,
    int EffortOrder,
    string SkillsLabel,
    string SkillsHint,
    bool HasSkills,
    double ScorePct,
    double? ScoreStdDev,
    int EvaluatedCount,
    int TotalRuns,
    int PassedRuns,
    int DistinctTaskCount,
    double? AvgTestsPassed,
    int? SingleTaskTestTotal,
    double? Median5h,
    int Obs5hCount,
    double? MedianWeek,
    int ObsWeekCount,
    double MedianDurationMs,
    double? AvgCachePct,
    BenchmarkRun[] Runs,
    double? MedianApiLow = null,
    double? MedianApiHigh = null,
    int ApiPricedCount = 0,
    bool WeekIsEstimated = false,
    bool WeekIsSubOnePct = false,
    double? RawMedianWeek = null,
    string? WeekCalibrationNote = null)
{
    public BenchmarkApiCost? MedianApiCost => MedianApiLow.HasValue && MedianApiHigh.HasValue
        ? new BenchmarkApiCost(MedianApiLow.Value, MedianApiHigh.Value) : null;
    public string RankText => $"#{Rank}";
    public string ScoreHint => EvaluatedCount == 0
        ? "Corridas sin veredicto todavía."
        : (DistinctTaskCount > 1
            ? $"{Formatters.Percent(ScorePct)} promedio ponderado por igual en {DistinctTaskCount} tareas ({EvaluatedCount} corridas · {PassedRuns}/{EvaluatedCount} al 100 %)"
            : $"{Formatters.Percent(ScorePct)} promedio en {EvaluatedCount} {(EvaluatedCount == 1 ? "corrida evaluada" : "corridas evaluadas")} ({PassedRuns}/{EvaluatedCount} al 100 %)")
            + (DistinctTaskCount == 1 && SingleTaskTestTotal is > 0 && AvgTestsPassed.HasValue
                ? (EvaluatedCount == 1
                    ? $"\nTests aprobados: {AvgTestsPassed.Value.ToString("0", Formatters.Locale)}/{SingleTaskTestTotal.Value}"
                    : $"\nPromedio por corrida: {AvgTestsPassed.Value.ToString("0.#", Formatters.Locale)}/{SingleTaskTestTotal.Value} tests")
                : "")
            + (ScoreStdDev is >= 0.05 ? $"\nVariación entre corridas: ±{Formatters.Percent(ScoreStdDev)}" : "");
    public string DurationDisplay => Formatters.FormatDuration((long)Math.Max(0, MedianDurationMs));
}

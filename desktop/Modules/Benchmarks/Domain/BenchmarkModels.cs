using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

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
    string RequiredRuntime = "any",
    string? QueueLabel = null,
    string Category = "Otras tareas")
{
    internal bool CanRunIsolated => NativeTask is not null || IsCustom || (HarborTask is not null && !NeedsLocalNetwork);
    internal bool IsHard51 => NativeTask?.StartsWith("hard51-", StringComparison.Ordinal) == true;
    internal bool UsesDocker => HarborTask is not null && NativeTask is null && !IsCustom;
    internal bool Supports(ProviderKind provider) => provider switch
    {
        ProviderKind.ClaudeCode => !UsesDocker,
        ProviderKind.Antigravity => SupportsAntigravity,
        _ => true
    };
    internal string? DigestKey => NativeTask is not null ? $"native/{NativeTask}" : UsesDocker ? $"terminal/{HarborTask}" : null;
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
    string EvalMode, // "auto" | "visual"
    string? EvalDir,
    string? EvalCmd);

internal sealed record SkillOption(
    string Name,
    string FilePath,
    string ContentHash,
    string SourceLabel,
    string Group)
{
    public string DetailHint => $"Grupo: {Group} · Origen: {SourceLabel} · #{ContentHash[..Math.Min(6, ContentHash.Length)].ToLowerInvariant()}\n{FilePath}";
}

internal sealed record BenchmarkModelOption(
    string Id,
    string Label,
    string? Pool,
    BenchmarkEffortOption[] Efforts,
    string? Source = null);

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
    BenchmarkTrial? Trial = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Origin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AccountKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BenchmarkForecast? Forecast = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BenchmarkProtocol? Protocol = null)
{
    internal const string Suite = "suite";
    internal const string VisualReview = "Revisar visual";
    internal const string Capture = "capture";
    internal const string Imported = "imported";

    internal bool IsOptimization => IsOptimizationTask(Task);

    // Only native tasks with this contract may replace the ordinary correctness score.
    internal static bool IsOptimizationTask(string task) =>
        string.Equals(task, "native/polyomino-layout-v1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(task, "native/rail-network-v1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(task, "native/cycle-scheduler-v1", StringComparison.OrdinalIgnoreCase);

    internal static string? LocalKey(string? scope) =>
        scope is { Length: 64 } && scope.All(Uri.IsHexDigit) ? scope.ToLowerInvariant() : null;

    // A missing origin is ambiguous even in files with a run ID (older imports also have IDs).
    internal bool BelongsTo(string? account) => Origin == Suite && Attempt.Scope is "Suite" or "Versus"
        && AccountKey is { Length: 64 } && string.Equals(AccountKey, account, StringComparison.OrdinalIgnoreCase)
        && AccountKey.All(Uri.IsHexDigit);

    // Captures have no run ID. The same timestamp can occur in two accounts or quota pools.
    internal bool SameEntry(BenchmarkRun? other, bool includeTask = true)
    {
        if (other is null || Origin != other.Origin || AccountKey != other.AccountKey) return false;
        if (RunId is not null || other.RunId is not null) return RunId == other.RunId;
        return (!includeTask || Task == other.Task) && Attempt.Provider == other.Attempt.Provider
            && Attempt.Pool == other.Attempt.Pool && Attempt.Sent == other.Attempt.Sent
            && (Attempt.Scope ?? "Prompt") == (other.Attempt.Scope ?? "Prompt");
    }

    internal bool MatchesPlan(string? plan) => !string.IsNullOrWhiteSpace(plan)
        && !plan.Equals("unknown", StringComparison.OrdinalIgnoreCase)
        && string.Equals(Attempt.ComparisonPlan, plan, StringComparison.OrdinalIgnoreCase);

    internal const string Running = "En ejecución";
    internal const string Interrupted = "Interrumpido";

    // Harbor's package digest identifies the pinned task. Its workspace checksum can
    // include the per-attempt nonce. Native runs persist NativeTask.digest as TaskRef.
    internal string? TaskVersion
    {
        get
        {
            var reference = Evaluation?.TaskRef?.Trim();
            var checksum = Evaluation?.TaskChecksum?.Trim();
            var version = Task.StartsWith("terminal-bench@", StringComparison.OrdinalIgnoreCase) && IsTaskDigest(reference)
                ? reference : string.IsNullOrEmpty(checksum) ? reference : checksum;
            if (string.IsNullOrEmpty(version) || version.Equals("unknown", StringComparison.OrdinalIgnoreCase)) return null;
            if (version.Length == 64 && version.All(Uri.IsHexDigit)) version = "sha256:" + version;
            return IsTaskDigest(version) ? version.ToLowerInvariant() : version;
        }
    }

    internal static bool IsTaskDigest(string? value) => value is { Length: 71 }
        && value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
        && !value.AsSpan(7).ContainsAnyExcept("0123456789abcdefABCDEF");
}

// BatchId identifica una prueba. SuiteId reúne todas las pruebas elegidas al iniciar una tanda.
internal sealed record BenchmarkTrial(int Slot, int Round, int Rounds, bool ComparesSkills,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SuiteId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? SkillNames = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SuiteSize = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Parallelism = null);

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
    string[]? FailedTests = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? QualityPct = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double?[]? CaseQuality = null)
{
    // The verifier already averages over *all* instances. Each invalid instance adds
    // zero, so validity is an upper bound (within the verifier's six-digit rounding).
    internal double? ValidQuality => QualityPct is >= 0 and <= 100
        && Completed is >= 0 && Total == 12 && Completed <= Total
        && QualityPct <= 100d * Completed / Total + 0.000001 ? QualityPct : null;

    internal bool HasCaseQuality => CaseQuality is { Length: 12 } scores && ValidQuality is double quality
        && scores.Count(n => n.HasValue) == Completed && scores.All(n => n is null or >= 0 and <= 100)
        && Math.Abs(scores.Sum(n => n ?? 0) / scores.Length - quality) <= 0.000001;
}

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
    // Canonicalize at the boundary, including old JSON exports and record copies.
    public string Provider { get; init => field = CanonicalProvider(value); } = CanonicalProvider(Provider);
    public BenchmarkReading Short { get; init; } = Short ?? BenchmarkReading.Unavailable;
    public BenchmarkReading Week { get; init; } = Week ?? BenchmarkReading.Unavailable;

    // Keep the original readings for storage and per-window attribution. Recheck legacy
    // observations against the actual attempt before displaying or aggregating them.
    internal BenchmarkReading Measurement(bool weekly) =>
        (weekly ? Week : Short).ForAttempt(Sent, Ended, weekly);

    private static string CanonicalProvider(string? name) =>
        ProviderKindExtensions.TryParseName(name, out var kind) ? kind.ToString() : name?.Trim() ?? "";

    internal bool IsProvider(ProviderKind provider) => Provider == provider.ToString();

    internal static string? ObservedPlan(QuotaSample? sample, ProviderKind provider, string pool)
    {
        if (sample is null) return null;
        var plan = sample.Quota.Text("plan");
        if (provider != ProviderKind.Antigravity || !string.IsNullOrWhiteSpace(plan)
            && !plan.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            && !plan.Equals("Antigravity", StringComparison.OrdinalIgnoreCase)) return plan;
        var limits = sample.AvailableWindows(pool);
        return limits.WeeklyOnly ? "Solo semanal" : limits.HasFiveHours && limits.HasWeekly ? "5 h + semanal" : null;
    }

    internal string? PlanForValue
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Plan)
                && !CanonicalProvider(Plan).Equals(Provider, StringComparison.OrdinalIgnoreCase)
                && !Plan.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                return Plan;
            if (!string.IsNullOrWhiteSpace(DeclaredPlan))
                return DeclaredPlan;
            if (IsProvider(ProviderKind.Antigravity) && (Short.Status != "unavailable" || Week.Status != "unavailable"))
                return Short.Status == "unavailable" ? "Solo semanal" : "5 h + semanal";
            return null;
        }
    }

    internal string ComparisonPlan => IsProvider(ProviderKind.Antigravity)
        && !string.IsNullOrWhiteSpace(DeclaredPlan) ? DeclaredPlan : PlanForValue ?? "";

    internal string NormalizedSkills => string.IsNullOrWhiteSpace(SkillsLabel)
        ? string.IsNullOrWhiteSpace(SkillsHash) ? "Sin skills" : "Con skills" : SkillsLabel;
    internal bool HasSkills => !string.IsNullOrWhiteSpace(SkillsHash)
        || !string.Equals(NormalizedSkills, "Sin skills", StringComparison.OrdinalIgnoreCase);
}

internal sealed record BenchmarkRollover(DateTimeOffset PreviousReset, DateTimeOffset LastPreviousSample,
    double PreviousDrop, double NewDrop);

// Account balances are only useful for an isolated interval. The detailed export removes them.
internal sealed record BenchmarkBalance(double Before, double After);

internal sealed record BenchmarkSharedQuota(string GroupId, int Count = 0, double? Total = null);

internal sealed record BenchmarkReading(
    string Status,
    double? Drop,
    DateTimeOffset? Before,
    DateTimeOffset? After,
    DateTimeOffset? Reset)
{
    internal static BenchmarkReading Unavailable { get; } = new("unavailable", null, null, null, null);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BenchmarkBalance? Available { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BenchmarkSharedQuota? Shared { get; init; }

    internal BenchmarkReading WithUsage(double? start, double? end) =>
        Status is "observed" or "partial" && Drop is { } drop && Rollover is null &&
        start is >= 0 and <= 100 && end is >= 0 and <= 100 && end >= start &&
        Math.Abs(end.Value - start.Value - drop) < 0.0001
            ? this with { Available = new(100 - start.Value, 100 - end.Value) } : this;

    public BenchmarkRollover? Rollover { get; init; }
    public bool ActivatedFromIdle { get; init; }

    internal static BenchmarkReading Combine(BenchmarkReading[] readings, bool planChanged)
    {
        if (readings.Length == 1) return readings[0];
        if (readings.All(reading => reading.Status == "unavailable"))
            return BenchmarkReading.Unavailable;
        var ordered = readings.OrderBy(reading => reading.Before).ToArray();
        var complete = ordered.All(reading => reading.ObservedDrop.HasValue && reading.Reset.HasValue);
        if (!complete || planChanged || ordered.Zip(ordered.Skip(1)).Any(pair => pair.First.After > pair.Second.Before))
            return new BenchmarkReading("partial", null, null, null, null);
        if (ordered.Select(reading => reading.Reset).Distinct().Count() > 1)
            return new BenchmarkReading("split", null, null, null, null);
        var total = Math.Round(ordered.Sum(reading => reading.Drop!.Value), 6);
        if (total > 100) return BenchmarkReading.Unavailable;
        return new BenchmarkReading("observed", total,
            ordered[0].Before, ordered[^1].After, ordered[0].Reset)
        {
            ActivatedFromIdle = ordered[0].ActivatedFromIdle,
        };
    }

    internal BenchmarkReading ForAttempt(DateTimeOffset sent, DateTimeOffset ended, bool weekly)
    {
        if (Status == "shared") return this;
        if (Rollover is not null) return this with { Status = "reset", Drop = null };
        if (Status is not ("observed" or "partial")) return this;

        // Old records can lack the explicit split but still contain the new window's anchor.
        if (!ActivatedFromIdle && Reset is { Year: >= 2000 } reset)
        {
            var boundary = reset.AddMinutes(weekly ? -10080 : -300);
            if (Before < boundary && boundary <= After)
                return this with { Status = "reset", Drop = null };
        }

        var overlaps = ended > sent && After > Before && Before < ended && After > sent;
        if (!overlaps || Drop is not (>= 0 and <= 100))
            return Status == "partial" ? this with { Drop = null } : Unavailable;
        if (Status == "partial" || (Before <= sent && After >= ended)) return this;
        return this with { Status = "partial" };
    }

    internal double? ObservedDrop => Status == "observed" && Rollover is null && After > Before &&
        Drop is >= 0 and <= 100 ? Drop : null;

    internal static BenchmarkReading From(JsonElement impact, DateTimeOffset sent, DateTimeOffset ended, bool combined)
    {
        var before = impact.Get("before").Date("at");
        var after = impact.Get("after").Date("at");
        var drop = impact.Number("deltaPp");
        var status = impact.Text("status") ?? "unavailable";
        if (impact.Get("crossedReset").ValueKind == JsonValueKind.True)
            return new BenchmarkReading("reset", null, before, after, impact.Date("resetsAt"));
        if (combined) status = "combined";
        else if (impact.Count("otherTurns") is > 0) status = "shared";
        else if (status == "observed" && (before is null || after is null ||
            before > sent || after < ended || sent - before > TimeSpan.FromMinutes(1) || after - ended > TimeSpan.FromMinutes(1) ||
            impact.Get("fluctuated").ValueKind == JsonValueKind.True))
            status = "partial";
        return new BenchmarkReading(status, drop, before, after, impact.Date("resetsAt"))
        {
            ActivatedFromIdle = impact.Get("activatedFromIdle").ValueKind == JsonValueKind.True,
        }.WithUsage(impact.Get("before").Number("usedPercent"), impact.Get("after").Number("usedPercent"));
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

internal sealed record BenchmarkApiCost(double Low, double High)
{
    internal static BenchmarkApiCost? Sum(IEnumerable<BenchmarkApiCost?> amounts)
    {
        double low = 0, high = 0;
        var any = false;
        foreach (var amount in amounts)
        {
            if (amount is null) return null;
            any = true;
            low += amount.Low;
            high += amount.High;
        }
        return any ? new(low, high) : null;
    }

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
    internal string PlanLabel => Runs[0].Attempt.ComparisonPlan is { Length: > 0 } plan
        ? $"{Provider} · {plan}" : Provider;
    public string ScoreHint => EvaluatedCount == 0
        ? "Corridas sin veredicto todavía."
        : (DistinctTaskCount > 1
            ? $"{Formatters.Percent(ScorePct)} promedio por tarea en {DistinctTaskCount} tareas ({EvaluatedCount} corridas · {PassedRuns}/{EvaluatedCount} al 100 %)"
            : $"{Formatters.Percent(ScorePct)} promedio en {EvaluatedCount} {(EvaluatedCount == 1 ? "corrida evaluada" : "corridas evaluadas")} ({PassedRuns}/{EvaluatedCount} al 100 %)")
            + (DistinctTaskCount == 1 && SingleTaskTestTotal is > 0 && AvgTestsPassed.HasValue
                ? (EvaluatedCount == 1
                    ? $"\nTests aprobados: {AvgTestsPassed.Value.ToString("0", Formatters.Locale)}/{SingleTaskTestTotal.Value}"
                    : $"\nPromedio por corrida: {AvgTestsPassed.Value.ToString("0.#", Formatters.Locale)}/{SingleTaskTestTotal.Value} tests")
                : "")
            + (ScoreStdDev is >= 0.05 ? $"\nVariación entre corridas: ±{Formatters.Percent(ScoreStdDev)}" : "");
    public string DurationDisplay => Formatters.FormatDuration((long)Math.Max(0, MedianDurationMs));
}

using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

/// <summary>
/// Scalable N-contender Versus engine supporting cascading (Family -> Model -> Effort) selection,
/// concrete race inspection vs historical aggregation, and optional real-world usage context.
/// </summary>
internal sealed record VersusOption(
    string Key,
    ProviderKind Provider,
    string FamilyKey,
    string FamilyLabel,
    string Model,
    string EffortRaw,
    string EffortLabel,
    string? VariantId = null,
    string? Pool = null)
{
    internal string QuotaPool => Provider switch
    {
        ProviderKind.Codex => "codex",
        ProviderKind.ClaudeCode => "claude",
        _ => Pool ?? "gemini",
    };
}

internal enum BenchmarkSkillMode { Without, With, Compare }

internal sealed record PlannedTrial(VersusOption Option, int Slot, int Round, bool WithSkills);

internal sealed record VersusResultCase(int Slot, VersusOption Option, bool? WithSkills, int? PlannedRuns = null);

internal sealed record VersusRaceSummary(
    string BatchId,
    string Task,
    string ShortTask,
    DateTimeOffset StartedAt,
    string SkillsSummary,
    BenchmarkRun[] Runs)
{
    public string DisplayLabel
    {
        get
        {
            var local = StartedAt.ToLocalTime();
            var when = local.Date == DateTime.Today
                ? $"Hoy {local:HH:mm}"
                : local.ToString("dd/MM HH:mm", Locale);
            var stateTag = Runs.Any(r => r.RunStatus == BenchmarkRun.Running) ? " · En curso"
                : Runs.Any(r => r.RunStatus == BenchmarkRun.Interrupted) ? " · Interrumpida"
                : $" · {Runs.Length} ejec.";
            return $"{when} · {ShortTask} · {SkillsSummary}{stateTag}";
        }
    }
}

internal sealed record VersusContenderSnapshot(
    string SlotLabel,
    int ColorIndex,
    VersusOption Option,
    // Live usage metrics (selected period, shown in optional collapsible section)
    long UsageTurns,
    double? UsageAvgSteps,
    double? UsageAvg5hDrop,
    long UsageMeasured5h,
    double? UsageAvgWeekDrop,
    long UsageMeasuredWeek,
    double? UsageCacheHitPct,
    double? UsageAvgCostUsd,
    // Benchmark metrics (either for a concrete race or historical filter)
    int BmRuns,
    int BmEvaluated,
    int BmPassed,
    double? BmPassRatePct,
    int BmTestsPassed,
    int BmTestsTotal,
    double? BmTestScorePct,
    double? BmMed5hDrop,
    double? BmMedWeekDrop,
    double? BmMedDurationSec,
    double? BmMedCalls,
    double? BmMedTokens,
    double? BmMedCachePct,
    BenchmarkRun? LatestRun,
    string? SkillCondition = null,
    int? PlannedRuns = null,
    int Observed5h = 0,
    int ObservedWeek = 0,
    BenchmarkRun[]? Runs = null,
    BenchmarkApiCost? BmMedApiCost = null)
{
    internal string ConditionLabel => SkillCondition is null ? SlotLabel : $"{SlotLabel} · {SkillCondition}";
}

internal sealed record VersusMatrixRow(
    string Metric,
    string[] Values,
    string Summary,
    int? BestIndex,
    string? BestDelta = null,
    string?[]? Tooltips = null);

internal static class VersusEngine
{
    internal static readonly string[] SlotLetters = ["A", "B", "C", "D", "E", "F"];

    internal static PlannedTrial[] BuildSchedule(IReadOnlyList<VersusOption> options, BenchmarkSkillMode skills, int rounds) =>
        BuildSchedule(options.Select(o => (o, skills)).ToArray(), rounds);

    internal static PlannedTrial[] BuildSchedule(IReadOnlyList<(VersusOption Option, BenchmarkSkillMode SkillMode)> slots, int rounds)
    {
        var schedule = new List<PlannedTrial>();
        for (var round = 1; round <= rounds; round++)
        {
            for (var step = 0; step < slots.Count; step++)
            {
                var slot = (step + round - 1) % slots.Count;
                var (option, mode) = slots[slot];
                var withSkills = mode == BenchmarkSkillMode.With
                    || mode == BenchmarkSkillMode.Compare && (round + slot) % 2 == 0;
                schedule.Add(new PlannedTrial(option, slot, round, withSkills));
                if (mode == BenchmarkSkillMode.Compare)
                    schedule.Add(new PlannedTrial(option, slot, round, !withSkills));
            }
        }
        return schedule.ToArray();
    }

    internal static VersusResultCase[] BuildRaceCases(VersusRaceSummary race, IReadOnlyList<VersusOption> options)
    {
        var anyMixedSkills = race.Runs.Any(run => run.Trial?.ComparesSkills == true)
            || (race.Runs.Any(run => run.Attempt.HasSkills) && race.Runs.Any(run => !run.Attempt.HasSkills));
        var cases = new List<VersusResultCase>();
        foreach (var group in race.Runs.GroupBy(run => OptionKey(run.Attempt), StringComparer.OrdinalIgnoreCase))
        {
            var option = options.FirstOrDefault(o => string.Equals(o.Key, group.Key, StringComparison.OrdinalIgnoreCase));
            if (option is null) continue;
            var groupRuns = group.ToArray();
            var trial = groupRuns.FirstOrDefault(run => run.Trial is not null)?.Trial;
            var slot = trial?.Slot ?? cases.Select(row => row.Slot).Distinct().Count();
            var slotCompares = groupRuns.Any(r => r.Trial?.ComparesSkills == true)
                || (groupRuns.Any(r => r.Attempt.HasSkills) && groupRuns.Any(r => !r.Attempt.HasSkills));
            if (slotCompares)
            {
                cases.Add(new VersusResultCase(slot, option, false, trial?.Rounds));
                cases.Add(new VersusResultCase(slot, option, true, trial?.Rounds));
            }
            else if (anyMixedSkills)
            {
                var withSkills = groupRuns.Any(r => r.Attempt.HasSkills);
                cases.Add(new VersusResultCase(slot, option, withSkills, trial?.Rounds));
            }
            else
            {
                cases.Add(new VersusResultCase(slot, option, null, trial?.Rounds));
            }
        }
        return cases.OrderBy(row => row.Slot).ThenBy(row => row.WithSkills).ToArray();
    }

    private static string OptionKey(BenchmarkCandidate attempt) =>
        $"{attempt.Provider}|{attempt.Model}|{NormalizeEffortKey(attempt.Effort)}";

    internal static string ModelFamily(string modelName)
    {
        var lower = (modelName ?? "").Trim().ToLowerInvariant();
        if (lower.Contains("gemini", StringComparison.Ordinal)) return "Gemini";
        if (lower.Contains("claude", StringComparison.Ordinal)) return "Claude";
        if (lower.Contains("gpt", StringComparison.Ordinal) || lower.StartsWith("o1", StringComparison.Ordinal)
            || lower.StartsWith("o3", StringComparison.Ordinal) || lower.StartsWith("o4", StringComparison.Ordinal)
            || lower.Contains("codex", StringComparison.Ordinal)) return "GPT";
        return "Otros";
    }

    internal static int ModelFamilyOrder(string modelName) => ModelFamily(modelName) switch
    {
        "Gemini" => 0,
        "Claude" => 1,
        "GPT" => 2,
        _ => 3,
    };

    internal static string ShortTaskName(string taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId)) return "—";
        var idx = taskId.IndexOf('/');
        return idx >= 0 && idx + 1 < taskId.Length ? taskId[(idx + 1)..] : taskId;
    }

    internal static VersusOption[] CollectOptions(
        IReadOnlyDictionary<ProviderKind, JsonElement> analyticsByProvider,
        IReadOnlyList<BenchmarkRun> benchmarkRuns,
        IReadOnlyDictionary<ProviderKind, BenchmarkModelOption[]>? liveCatalogs = null)
    {
        var map = new Dictionary<string, VersusOption>(StringComparer.OrdinalIgnoreCase);

        void Add(ProviderKind provider, string model, string effortRaw, string? variantId = null, string? pool = null)
        {
            if (string.IsNullOrWhiteSpace(model) || model is "—" or "Sin identificar") return;
            var normEffort = NormalizeEffortKey(effortRaw);
            var effortDisp = normEffort == "unspecified" ? "Predeterminado" : EffortLabel(normEffort);
            var family = ModelFamily(model);
            var familyKey = $"{provider}|{family}";
            var familyLabel = $"{provider.DisplayName()} · {family}";
            var key = $"{provider}|{model}|{normEffort}";
            if (!map.TryGetValue(key, out var existing))
            {
                map[key] = new VersusOption(key, provider, familyKey, familyLabel, model, normEffort, effortDisp, variantId, pool);
            }
            else if (existing.VariantId is null && variantId is not null)
            {
                map[key] = existing with { VariantId = variantId, Pool = pool ?? existing.Pool };
            }
        }

        // 1. Live provider catalogs first (ensures runnable VariantId & Pool are populated)
        if (liveCatalogs is not null)
        {
            foreach (var (kind, catalog) in liveCatalogs)
            {
                foreach (var m in catalog)
                {
                    foreach (var eff in m.Efforts)
                        Add(kind, m.Label, eff.Id, eff.Variant, m.Pool);
                }
            }
        }

        // 2. Recorded benchmarks
        foreach (var run in benchmarkRuns)
        {
            var kind = ProviderKindExtensions.TryParseName(run.Attempt.Provider, out var parsedKind)
                ? parsedKind : ProviderKind.Codex;
            Add(kind, run.Attempt.Model, run.Attempt.Effort, pool: run.Attempt.Pool);
        }

        // 3. Live analytics (30d covers 7d and 24h)
        foreach (var (kind, analytics) in analyticsByProvider)
        {
            var period = analytics.Get("periods").Get("30d");
            foreach (var row in period.Rows("byModelEffort"))
            {
                var model = row.Text("model");
                var effort = row.Text("effort") ?? "unspecified";
                if (!string.IsNullOrWhiteSpace(model)) Add(kind, model, effort);
            }
        }

        return map.Values
            .OrderBy(o => o.Provider)
            .ThenBy(o => ModelFamilyOrder(o.Model))
            .ThenBy(o => o.Model, TextOrder)
            .ThenBy(o => EffortOrder(o.EffortRaw) ?? 99)
            .ToArray();
    }

    /// <summary>
    /// Groups concrete Versus races (by explicit BatchId, or by clustering legacy Versus runs
    /// of the same task started within 8 minutes of each other).
    /// </summary>
    internal static VersusRaceSummary[] CollectRaces(IReadOnlyList<BenchmarkRun> allBenchmarks)
    {
        var races = new List<VersusRaceSummary>();

        // 1. Explicit BatchId runs
        foreach (var g in allBenchmarks.Where(r => !string.IsNullOrWhiteSpace(r.BatchId)).GroupBy(r => r.BatchId!))
        {
            var ordered = g.OrderBy(r => r.Attempt.Sent).ToArray();
            var first = ordered[0];
            var skillsSummary = ordered.Any(r => r.Trial?.ComparesSkills == true) ? "A/B"
                : ordered.All(r => !r.Attempt.HasSkills) ? "Sin skills"
                : ordered.All(r => r.Attempt.HasSkills) ? "Con skills"
                : "A/B";
            races.Add(new VersusRaceSummary(g.Key, first.Task, ShortTaskName(first.Task), first.Attempt.Sent, skillsSummary, ordered));
        }

        // 2. Legacy runs without BatchId (cluster Versus runs of same task within 8 minutes)
        var legacy = allBenchmarks
            .Where(r => string.IsNullOrWhiteSpace(r.BatchId) && string.Equals(r.Attempt.Scope, "Versus", StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Attempt.Sent)
            .ToList();

        var clusters = new List<List<BenchmarkRun>>();
        foreach (var run in legacy)
        {
            var match = clusters.LastOrDefault(c =>
                string.Equals(c[0].Task, run.Task, StringComparison.OrdinalIgnoreCase) &&
                (run.Attempt.Sent - c[^1].Attempt.Sent).Duration() <= TimeSpan.FromMinutes(8));
            if (match is not null) match.Add(run);
            else clusters.Add([run]);
        }

        for (var i = 0; i < clusters.Count; i++)
        {
            var arr = clusters[i].ToArray();
            var first = arr[0];
            var batchId = $"legacy-{first.Attempt.Sent.ToUnixTimeSeconds()}-{i}";
            var skillsSummary = arr.All(r => !r.Attempt.HasSkills) ? "Sin skills"
                : arr.All(r => r.Attempt.HasSkills) ? "Con skills"
                : "A/B";
            races.Add(new VersusRaceSummary(batchId, first.Task, ShortTaskName(first.Task), first.Attempt.Sent, skillsSummary, arr));
        }

        return races.OrderByDescending(r => r.StartedAt).ToArray();
    }

    internal static VersusContenderSnapshot BuildSnapshot(
        int slotIndex,
        VersusOption option,
        IReadOnlyDictionary<ProviderKind, JsonElement> analyticsByProvider,
        string periodKey,
        IReadOnlyList<BenchmarkRun> scopeBenchmarks,
        string? taskFilter,
        string skillsFilter,
        bool showSkillCondition = false,
        int? plannedRuns = null,
        IReadOnlyDictionary<string, BenchmarkApiCost>? apiCosts = null)
    {
        // Live usage row in provider's period analytics (shown only in collapsible bottom section)
        long turns = 0, m5 = 0, mw = 0;
        double? avgSteps = null, d5 = null, dw = null, cache = null, avgUsd = null;

        if (analyticsByProvider.TryGetValue(option.Provider, out var analytics))
        {
            var period = analytics.Get("periods").Get(periodKey);
            foreach (var row in period.Rows("byModelEffort"))
            {
                if (!string.Equals(row.Text("model"), option.Model, StringComparison.OrdinalIgnoreCase)) continue;
                var rowEffort = NormalizeEffortKey(row.Text("effort"));
                if (!string.Equals(rowEffort, option.EffortRaw, StringComparison.OrdinalIgnoreCase)) continue;
                turns = row.Count("turns") ?? 0;
                avgSteps = row.Number("avgStepsPerTurn");
                d5 = row.Number("avg5hDropPp");
                m5 = row.Count("measured5hTurns") ?? 0;
                dw = row.Number("avgWeekDropPp");
                mw = row.Count("measuredWeekTurns") ?? 0;
                cache = row.Number("cacheHitRatePct");
                avgUsd = row.Number("avgCostPerTurnUsd");
                break;
            }
        }

        // Match benchmarks inside the active scope (concrete race OR historical pool)
        var matchedBm = scopeBenchmarks.Where(run =>
            string.Equals(run.Attempt.Provider, option.Provider.ToString(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(run.Attempt.Model, option.Model, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(NormalizeEffortKey(run.Attempt.Effort), option.EffortRaw, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrEmpty(taskFilter) || taskFilter == "Todas las tareas" || string.Equals(run.Task, taskFilter, StringComparison.OrdinalIgnoreCase)) &&
            (skillsFilter == "Todas"
                || (skillsFilter == "Sin skills" && !run.Attempt.HasSkills)
                || (skillsFilter == "Con skills" && run.Attempt.HasSkills)))
            .OrderByDescending(r => r.Attempt.Sent)
            .ToArray();

        var latest = matchedBm.FirstOrDefault();
        var bmEval = matchedBm.Count(r => r.Passed.HasValue);
        var bmPass = matchedBm.Count(r => r.Passed == true);
        double? bmPassRate = bmEval > 0 ? 100.0 * bmPass / bmEval : null;

        // Mathematically consistent pooled test counts and percentage
        var scored = matchedBm.Where(r => r.Evaluation is { Completed: not null, Total: > 0 }).ToArray();
        var sumPassed = scored.Sum(r => r.Evaluation!.Completed!.Value);
        var sumTotal = scored.Sum(r => r.Evaluation!.Total!.Value);
        double? bmTestPct = sumTotal > 0 ? 100.0 * sumPassed / sumTotal : null;

        var bmMed5h = BenchmarkLeaderboardEngine.MedianObserved(matchedBm.Select(r => r.Attempt.Short));
        var bmMedW = BenchmarkLeaderboardEngine.MedianObserved(matchedBm.Select(r => r.Attempt.Week));
        var finished = matchedBm.Where(r => r.RunStatus != BenchmarkRun.Running
            && r.RunStatus != BenchmarkRun.Interrupted && r.Attempt.DurationMs > 0).ToArray();
        double? bmMedSec = finished.Length > 0 ? BenchmarkLeaderboardEngine.Median(finished.Select(r => r.Attempt.DurationMs / 1000.0)) : null;
        var bmMedCalls = BenchmarkLeaderboardEngine.MedianNullable(finished.Select(r => r.Attempt.Calls.HasValue ? (double?)r.Attempt.Calls.Value : null));
        var bmMedTokens = BenchmarkLeaderboardEngine.MedianNullable(finished.Select(r => r.Attempt.TokensTotal.HasValue ? (double?)r.Attempt.TokensTotal.Value : null));
        var bmMedCache = BenchmarkLeaderboardEngine.MedianNullable(finished.Select(r => r.Attempt.CacheHitPct));

        BenchmarkApiCost? bmMedApi = null;
        if (apiCosts is not null)
        {
            var priced = matchedBm
                .Select(r => r.RunId is not null && apiCosts.TryGetValue(r.RunId, out var c) ? c : null)
                .OfType<BenchmarkApiCost>().ToArray();
            if (priced.Length > 0)
                bmMedApi = new BenchmarkApiCost(
                    BenchmarkLeaderboardEngine.Median(priced.Select(c => c.Low)),
                    BenchmarkLeaderboardEngine.Median(priced.Select(c => c.High)));
        }

        var letter = slotIndex < SlotLetters.Length ? SlotLetters[slotIndex] : $"#{slotIndex + 1}";
        return new VersusContenderSnapshot(
            letter, slotIndex, option,
            turns, avgSteps, d5, m5, dw, mw, cache, avgUsd,
            matchedBm.Length, bmEval, bmPass, bmPassRate, sumPassed, sumTotal, bmTestPct,
            bmMed5h, bmMedW, bmMedSec, bmMedCalls, bmMedTokens, bmMedCache, latest,
            showSkillCondition ? skillsFilter : null, plannedRuns,
            matchedBm.Count(run => run.Attempt.Short is { Status: "observed", Drop: not null }),
            matchedBm.Count(run => run.Attempt.Week is { Status: "observed", Drop: not null }), matchedBm, bmMedApi);
    }

    internal static VersusMatrixRow[] BuildBenchmarkMatrix(IReadOnlyList<VersusContenderSnapshot> snapshots, bool isConcreteRace,
        Func<VersusContenderSnapshot, QuotaAvailability> quotaFor)
    {
        if (snapshots.Count == 0) return [];
        var rows = new List<VersusMatrixRow>();
        var medians = !isConcreteRace || snapshots.Any(s => s.BmRuns > 1 || s.PlannedRuns > 1);
        var completeBatch = !isConcreteRace || snapshots.All(s =>
            s.BmEvaluated > 0 && s.BmEvaluated == (s.PlannedRuns ?? s.BmRuns));
        var samePool = snapshots.Select(s => (s.Option.Provider, s.Option.QuotaPool.ToLowerInvariant())).Distinct().Count() == 1;
        var comparableTests = completeBatch && snapshots.Select(s => s.BmTestsTotal).Distinct().Count() == 1;

        if (isConcreteRace && snapshots.Any(s => s.PlannedRuns is > 1))
        {
            rows.Add(new VersusMatrixRow("Corridas evaluadas",
                snapshots.Select(s => $"{s.BmEvaluated}/{s.PlannedRuns ?? s.BmRuns}").ToArray(),
                completeBatch ? "" : "Prueba incompleta", null));
        }

        var singleRunWithTests = isConcreteRace && !medians && snapshots.Any(s => s.BmTestsTotal > 0);
        if (singleRunWithTests)
        {
            AddComparisonRow(rows, snapshots,
                "Resultado",
                s => s.BmTestScorePct ?? s.BmPassRatePct,
                s => s.BmTestsTotal > 0
                    ? $"{(s.BmPassed == s.BmEvaluated && s.BmEvaluated > 0 ? "✓ " : s.BmEvaluated > 0 ? "✗ " : "")}{s.BmTestsPassed}/{s.BmTestsTotal} tests ({Percent(s.BmTestScorePct)})"
                    : s.BmEvaluated > 0 ? (s.BmPassed > 0 ? "✓ Pasó" : "✗ Falló") : RunStatusText(s),
                lowerIsBetter: false, isPercentPoint: true, compare: comparableTests);
        }
        else
        {
            AddComparisonRow(rows, snapshots,
                "Tarea aprobada",
                s => s.BmPassRatePct,
                s => s.BmEvaluated > 0 ? $"{s.BmPassed}/{s.BmEvaluated} ({Percent(s.BmPassRatePct)})" : RunStatusText(s),
                lowerIsBetter: false, isPercentPoint: true, compare: completeBatch);

            if (snapshots.Any(s => s.BmTestsTotal > 0))
            {
                AddComparisonRow(rows, snapshots,
                    "Tests aprobados",
                    s => s.BmTestScorePct,
                    s => s.BmTestsTotal > 0 ? $"{s.BmTestsPassed}/{s.BmTestsTotal} ({Percent(s.BmTestScorePct)})" : RunStatusText(s),
                    lowerIsBetter: false, isPercentPoint: true, compare: comparableTests);
            }
        }

        if (snapshots.Any(s => quotaFor(s).HasFiveHours))
            AddComparisonRow(rows, snapshots,
                medians ? "Cuota 5 h (mediana)" : "Cuota 5 h",
                s => quotaFor(s).HasFiveHours ? s.BmMed5hDrop : null,
                s => quotaFor(s).HasFiveHours ? FormatQuota(s.BmMed5hDrop, s.Observed5h, medians, s.LatestRun?.Attempt.Short) : "—",
                lowerIsBetter: true, isPercentPoint: true,
                compare: samePool && completeBatch && snapshots.All(s => quotaFor(s).HasFiveHours &&
                    (s.Observed5h == s.BmEvaluated || !isConcreteRace)));

        if (snapshots.Any(s => quotaFor(s).HasWeekly))
            AddComparisonRow(rows, snapshots,
                medians ? "Cuota semanal (mediana)" : "Cuota semanal",
                s => quotaFor(s).HasWeekly ? s.BmMedWeekDrop : null,
                s => quotaFor(s).HasWeekly ? FormatQuota(s.BmMedWeekDrop, s.ObservedWeek, medians, s.LatestRun?.Attempt.Week) : "—",
                lowerIsBetter: true, isPercentPoint: true,
                compare: samePool && completeBatch && snapshots.All(s => quotaFor(s).HasWeekly &&
                    (s.ObservedWeek == s.BmEvaluated || !isConcreteRace)));

        if (snapshots.Any(s => s.BmMedApiCost is not null))
        {
            AddComparisonRow(rows, snapshots,
                medians ? "Costo API equiv. (mediana)" : "Costo API equiv.",
                s => s.BmMedApiCost?.Low,
                s => s.BmMedApiCost?.FormatCompact() ?? "—",
                lowerIsBetter: true, compare: completeBatch,
                tooltips: snapshots.Select(s => s.BmMedApiCost?.FormatTooltip()).ToArray());
        }

        AddComparisonRow(rows, snapshots,
            medians ? "Tiempo (mediana)" : "Tiempo",
            s => s.BmMedDurationSec,
            s => s.BmMedDurationSec.HasValue ? FormatDuration((long)(s.BmMedDurationSec.Value * 1000.0)) : "—",
            lowerIsBetter: true, unitSuffix: " s", compare: completeBatch);

        AddComparisonRow(rows, snapshots,
            medians ? "Pasos · tokens (mediana)" : "Pasos · tokens",
            s => s.BmMedCalls,
            s => s.BmMedCalls.HasValue || s.BmMedTokens.HasValue
                ? $"{s.BmMedCalls?.ToString("0.#", Locale) ?? "—"} p. · "
                    + (s.BmMedTokens is { } tokens ? $"{ShortNumber((long)Math.Round(tokens))} tok" : "—")
                    + (s.BmMedCachePct is { } cache ? $" · {Percent(cache)} caché" : "")
                : "—",
            lowerIsBetter: true, compare: false);

        return rows.ToArray();
    }

    internal static VersusMatrixRow[] BuildUsageMatrix(IReadOnlyList<VersusContenderSnapshot> snapshots,
        Func<VersusContenderSnapshot, QuotaAvailability> quotaFor)
    {
        if (snapshots.Count == 0) return [];
        var rows = new List<VersusMatrixRow>();

        if (snapshots.Any(s => quotaFor(s).HasFiveHours))
            AddComparisonRow(rows, snapshots, "Baja 5 h / prompt", s => quotaFor(s).HasFiveHours ? s.UsageAvg5hDrop : null,
                s => quotaFor(s).HasFiveHours && s.UsageAvg5hDrop.HasValue ? $"{Percent(s.UsageAvg5hDrop)} ({s.UsageMeasured5h})" : "—",
                lowerIsBetter: true, isPercentPoint: true);
        if (snapshots.Any(s => quotaFor(s).HasWeekly))
            AddComparisonRow(rows, snapshots, "Baja semanal / prompt", s => quotaFor(s).HasWeekly ? s.UsageAvgWeekDrop : null,
                s => quotaFor(s).HasWeekly && s.UsageAvgWeekDrop.HasValue ? $"{Percent(s.UsageAvgWeekDrop)} ({s.UsageMeasuredWeek})" : "—",
                lowerIsBetter: true, isPercentPoint: true);
        AddComparisonRow(rows, snapshots, "Pasos / prompt", s => s.UsageAvgSteps,
            s => s.UsageAvgSteps.HasValue ? s.UsageAvgSteps.Value.ToString("0.#", Locale) : "—", lowerIsBetter: true);
        AddComparisonRow(rows, snapshots, "Tasa de caché", s => s.UsageCacheHitPct,
            s => Percent(s.UsageCacheHitPct), lowerIsBetter: false, isPercentPoint: true);
        AddComparisonRow(rows, snapshots, "Equivalente API / prompt", s => s.UsageAvgCostUsd,
            s => Money(s.UsageAvgCostUsd), lowerIsBetter: true);
        AddComparisonRow(rows, snapshots, "Prompts en el período", s => s.UsageTurns > 0 ? s.UsageTurns : null,
            s => s.UsageTurns > 0 ? Number(s.UsageTurns) : "0", lowerIsBetter: false);

        return rows.ToArray();
    }

    private static string RunStatusText(VersusContenderSnapshot snapshot) =>
        snapshot.LatestRun?.RunStatus
        ?? (snapshot.LatestRun is null ? "Sin corrida" : "Sin evaluar");

    private static string FormatQuota(double? value, int observed, bool median, BenchmarkReading? latest) =>
        value.HasValue ? Percent(value) + (median ? $" ({observed} med.)" : "") : latest?.Status switch
        {
            "discontinuity" => "Reinicio",
            "shared" => "Compartida",
            "partial" => "Parcial",
            "unverified" => "Sin confirmar",
            _ => "Sin lectura",
        };

    private static void AddComparisonRow(
        List<VersusMatrixRow> rows,
        IReadOnlyList<VersusContenderSnapshot> snapshots,
        string metric,
        Func<VersusContenderSnapshot, double?> numeric,
        Func<VersusContenderSnapshot, string> format,
        bool lowerIsBetter,
        bool isPercentPoint = false,
        string unitSuffix = "",
        bool compare = true,
        string?[]? tooltips = null)
    {
        var vals = snapshots.Select(format).ToArray();
        if (snapshots.Count == 1 || !compare)
        {
            rows.Add(new VersusMatrixRow(metric, vals, "", null, null, tooltips));
            return;
        }
        var nums = snapshots.Select(numeric).Select(n => isPercentPoint && n.HasValue ? Math.Round(n.Value, 2) : n).ToArray();
        var present = nums.Select((v, i) => (Value: v, Index: i)).Where(x => x.Value.HasValue).ToArray();
        if (present.Length == 0)
        {
            rows.Add(new VersusMatrixRow(metric, vals, "Sin datos", null, null, tooltips));
            return;
        }
        var bestValue = lowerIsBetter ? present.Min(x => x.Value!.Value) : present.Max(x => x.Value!.Value);
        var best = present.Where(x => Math.Abs(x.Value!.Value - bestValue) < 0.001).ToArray();
        string summary;
        string? bestDelta = null;
        int? bestIndex = null;
        if (present.Length < snapshots.Count)
        {
            summary = $"{present.Length}/{snapshots.Count} medidos";
        }
        else if (best.Length == snapshots.Count)
        {
            summary = "Empate";
        }
        else if (best.Length == 1)
        {
            bestIndex = best[0].Index;
            var winnerVal = nums[bestIndex.Value]!.Value;
            var runnerUpVal = present.Where(x => x.Index != bestIndex.Value)
                .Select(x => x.Value!.Value)
                .Aggregate((a, b) => lowerIsBetter ? Math.Min(a, b) : Math.Max(a, b));
            var signed = winnerVal - runnerUpVal;
            if (isPercentPoint)
            {
                var mag = Math.Abs(signed).ToString("0.##", Locale);
                bestDelta = lowerIsBetter ? $"−{mag} pp" : $"+{mag} pp";
                summary = $"Mejor {snapshots[bestIndex.Value].ConditionLabel} ({bestDelta})";
            }
            else if (Math.Abs(runnerUpVal) > 0.0001)
            {
                var pct = (signed / runnerUpVal) * 100.0;
                bestDelta = $"{pct.ToString("+0;-0;0", Locale)} %";
                summary = $"Mejor {snapshots[bestIndex.Value].ConditionLabel} ({bestDelta})";
            }
            else
            {
                bestDelta = $"{signed.ToString("+0.##;-0.##;0", Locale)}{unitSuffix}";
                summary = $"Mejor {snapshots[bestIndex.Value].ConditionLabel} ({bestDelta})";
            }
        }
        else
        {
            summary = string.Join(" / ", best.Select(x => snapshots[x.Index].ConditionLabel));
        }

        rows.Add(new VersusMatrixRow(metric, vals, summary, bestIndex, bestDelta, tooltips));
    }

    internal static string NormalizeEffortKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw is "—" or "Sin especificar" or "Predeterminado" or "Por defecto" or "default")
            return "unspecified";
        var key = QuotaLab.Core.Formatting.Formatters.NormalizeEffortKey(raw);
        return key == "default" ? "unspecified" : key;
    }
}

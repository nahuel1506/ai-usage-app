using System.Text.Json;
using static AIUsage.Formatters;

namespace AIUsage;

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
    public string DisplayLabel => $"{Provider} · {Model} · {EffortLabel}";
}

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
            var running = Runs.Any(r => r.RunStatus == "En ejecución");
            var stateTag = running ? " · En curso" : $" · {Runs.Length} corr.";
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
    double? UsageTotalCostUsd,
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
    BenchmarkRun? LatestRun);

internal sealed record VersusMatrixRow(
    string Metric,
    string[] Values,
    string Summary,
    int? BestIndex);

internal static class VersusEngine
{
    internal static readonly string[] SlotLetters = ["A", "B", "C", "D", "E", "F"];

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
        IReadOnlyDictionary<ProviderKind, ProviderState> providers,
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
            var familyLabel = $"{provider} · {family}";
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
            var kind = string.Equals(run.Attempt.Provider, "Antigravity", StringComparison.OrdinalIgnoreCase)
                ? ProviderKind.Antigravity : ProviderKind.Codex;
            Add(kind, run.Attempt.Model, run.Attempt.Effort, pool: run.Attempt.Pool);
        }

        // 3. Live analytics (30d covers 7d and 24h)
        foreach (var (kind, state) in providers)
        {
            var period = state.CurrentAnalytics.Get("periods").Get("30d");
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
            var skillsSummary = ordered.All(r => !r.Attempt.HasSkills) ? "Sin skills"
                : ordered.All(r => r.Attempt.HasSkills) ? "Con skills"
                : "Mixto";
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
                : "Mixto";
            races.Add(new VersusRaceSummary(batchId, first.Task, ShortTaskName(first.Task), first.Attempt.Sent, skillsSummary, arr));
        }

        return races.OrderByDescending(r => r.StartedAt).ToArray();
    }

    internal static VersusContenderSnapshot BuildSnapshot(
        int slotIndex,
        VersusOption option,
        IReadOnlyDictionary<ProviderKind, ProviderState> providers,
        string periodKey,
        IReadOnlyList<BenchmarkRun> scopeBenchmarks,
        string? taskFilter,
        string skillsFilter)
    {
        // Live usage row in provider's period analytics (shown only in collapsible bottom section)
        long turns = 0, m5 = 0, mw = 0;
        double? avgSteps = null, d5 = null, dw = null, cache = null, avgUsd = null, totalUsd = null;

        if (providers.TryGetValue(option.Provider, out var state))
        {
            var period = state.CurrentAnalytics.Get("periods").Get(periodKey);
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
                totalUsd = row.Number("usd");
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

        var bmMed5h = BenchmarkStore.MedianObserved(matchedBm.Select(r => r.Attempt.Short));
        var bmMedW = BenchmarkStore.MedianObserved(matchedBm.Select(r => r.Attempt.Week));
        var finished = matchedBm.Where(r => r.RunStatus != "En ejecución").ToArray();
        double? bmMedSec = finished.Length > 0 ? BenchmarkStore.Median(finished.Select(r => r.Attempt.DurationMs / 1000.0)) : null;
        var bmMedCalls = BenchmarkStore.MedianNullable(finished.Select(r => r.Attempt.Calls.HasValue ? (double?)r.Attempt.Calls.Value : null));
        var bmMedTokens = BenchmarkStore.MedianNullable(finished.Select(r => r.Attempt.TokensTotal.HasValue ? (double?)r.Attempt.TokensTotal.Value : null));
        var bmMedCache = BenchmarkStore.MedianNullable(finished.Select(r => r.Attempt.CacheHitPct));

        var letter = slotIndex < SlotLetters.Length ? SlotLetters[slotIndex] : $"#{slotIndex + 1}";
        return new VersusContenderSnapshot(
            letter, slotIndex, option,
            turns, avgSteps, d5, m5, dw, mw, cache, avgUsd, totalUsd,
            matchedBm.Length, bmEval, bmPass, bmPassRate, sumPassed, sumTotal, bmTestPct,
            bmMed5h, bmMedW, bmMedSec, bmMedCalls, bmMedTokens, bmMedCache, latest);
    }

    internal static VersusMatrixRow[] BuildBenchmarkMatrix(IReadOnlyList<VersusContenderSnapshot> snapshots, bool isConcreteRace)
    {
        if (snapshots.Count == 0) return [];
        var rows = new List<VersusMatrixRow>();

        AddComparisonRow(rows, snapshots,
            isConcreteRace ? "Tests aprobados" : "Tests aprobados (total)",
            s => s.BmTestScorePct ?? s.BmPassRatePct,
            s => s.BmTestsTotal > 0
                ? $"{s.BmTestsPassed}/{s.BmTestsTotal} ({Percent(s.BmTestScorePct)})"
                : s.BmEvaluated > 0 ? $"{Percent(s.BmPassRatePct)} ({s.BmPassed}/{s.BmEvaluated})"
                : s.LatestRun?.RunStatus ?? "—",
            lowerIsBetter: false, isPercentPoint: true);

        if (!isConcreteRace)
        {
            AddComparisonRow(rows, snapshots,
                "Corridas aprobadas",
                s => s.BmPassRatePct,
                s => s.BmEvaluated > 0 ? $"{s.BmPassed}/{s.BmEvaluated} ({Percent(s.BmPassRatePct)})" : "—",
                lowerIsBetter: false, isPercentPoint: true);
        }

        AddComparisonRow(rows, snapshots,
            isConcreteRace ? "Cuota 5 h" : "Cuota 5 h (mediana)",
            s => s.BmMed5hDrop,
            s => s.BmMed5hDrop.HasValue ? Percent(s.BmMed5hDrop) : (s.LatestRun is not null ? ShortQuotaFallback(s.LatestRun.Attempt.Short) : "—"),
            lowerIsBetter: true, isPercentPoint: true);

        AddComparisonRow(rows, snapshots,
            isConcreteRace ? "Cuota semanal" : "Cuota semanal (mediana)",
            s => s.BmMedWeekDrop,
            s => s.BmMedWeekDrop.HasValue ? Percent(s.BmMedWeekDrop) : (s.LatestRun is not null ? ShortQuotaFallback(s.LatestRun.Attempt.Week) : "—"),
            lowerIsBetter: true, isPercentPoint: true);

        AddComparisonRow(rows, snapshots,
            isConcreteRace ? "Tiempo" : "Tiempo (mediana)",
            s => s.BmMedDurationSec,
            s => s.BmMedDurationSec.HasValue ? TimeSpan.FromSeconds(s.BmMedDurationSec.Value).ToString(@"m\:ss") : "—",
            lowerIsBetter: true, unitSuffix: " s");

        AddComparisonRow(rows, snapshots,
            "Pasos · tokens",
            s => s.BmMedCalls,
            s => s.BmMedCalls.HasValue
                ? $"{s.BmMedCalls.Value.ToString("0.#", Locale)} pasos" + (s.BmMedTokens.HasValue ? $" · {CompactTokens(s.BmMedTokens.Value)}" : "")
                : "—",
            lowerIsBetter: true);

        return rows.ToArray();
    }

    internal static VersusMatrixRow[] BuildUsageMatrix(IReadOnlyList<VersusContenderSnapshot> snapshots)
    {
        if (snapshots.Count == 0) return [];
        var rows = new List<VersusMatrixRow>();

        AddComparisonRow(rows, snapshots, "Baja 5 h / prompt", s => s.UsageAvg5hDrop,
            s => s.UsageAvg5hDrop.HasValue ? $"{Percent(s.UsageAvg5hDrop)} ({s.UsageMeasured5h})" : "—", lowerIsBetter: true, isPercentPoint: true);
        AddComparisonRow(rows, snapshots, "Baja semanal / prompt", s => s.UsageAvgWeekDrop,
            s => s.UsageAvgWeekDrop.HasValue ? $"{Percent(s.UsageAvgWeekDrop)} ({s.UsageMeasuredWeek})" : "—", lowerIsBetter: true, isPercentPoint: true);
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

    private static string ShortQuotaFallback(BenchmarkReading r) => r.Status switch
    {
        "discontinuity" => "Reinicio",
        "shared" => "Compartida",
        "partial" => "Parcial",
        _ => "—",
    };

    internal static string CompactTokens(double tokens) => tokens switch
    {
        >= 1_000_000 => (tokens / 1_000_000.0).ToString("0.#", Locale) + "M tok",
        >= 1_000 => (tokens / 1_000.0).ToString("0.#", Locale) + "k tok",
        _ => Math.Round(tokens).ToString("0", Locale) + " tok",
    };

    private static void AddComparisonRow(
        List<VersusMatrixRow> rows,
        IReadOnlyList<VersusContenderSnapshot> snapshots,
        string metric,
        Func<VersusContenderSnapshot, double?> numeric,
        Func<VersusContenderSnapshot, string> format,
        bool lowerIsBetter,
        bool isPercentPoint = false,
        string unitSuffix = "")
    {
        var vals = snapshots.Select(format).ToArray();
        var nums = snapshots.Select(numeric).ToArray();
        var present = nums.Select((v, i) => (Value: v, Index: i)).Where(x => x.Value.HasValue).ToArray();
        if (present.Length == 0)
        {
            rows.Add(new VersusMatrixRow(metric, vals, "Sin datos", null));
            return;
        }
        var best = lowerIsBetter
            ? present.OrderBy(x => x.Value!.Value).First()
            : present.OrderByDescending(x => x.Value!.Value).First();

        string summary;
        if (snapshots.Count == 2 && nums[0].HasValue && nums[1].HasValue)
        {
            var a = nums[0]!.Value;
            var b = nums[1]!.Value;
            var diff = b - a;
            if (Math.Abs(diff) < 0.001)
                summary = "Empate";
            else if (isPercentPoint)
                summary = $"Mejor {snapshots[best.Index].SlotLabel} ({diff.ToString("+0.##;-0.##;0", Locale)} pp)";
            else if (Math.Abs(a) > 0.0001)
            {
                var pct = (diff / a) * 100.0;
                summary = $"Mejor {snapshots[best.Index].SlotLabel} ({pct.ToString("+0.#;-0.#;0", Locale)} %)";
            }
            else
            {
                summary = $"Mejor {snapshots[best.Index].SlotLabel} ({diff.ToString("+0.##;-0.##;0", Locale)}{unitSuffix})";
            }
        }
        else if (present.Length >= 2)
        {
            summary = $"Mejor: {snapshots[best.Index].SlotLabel}";
        }
        else
        {
            summary = "Solo 1 medido";
        }

        rows.Add(new VersusMatrixRow(metric, vals, summary, present.Length >= 2 ? best.Index : null));
    }

    internal static string NormalizeEffortKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw is "—" or "Sin especificar" or "Predeterminado" or "default")
            return "unspecified";
        return raw.Trim().ToLowerInvariant() switch
        {
            "sin esfuerzo" or "none" => "none",
            "mínimo" or "minimo" or "minimal" => "minimal",
            "bajo" or "low" => "low",
            "medio" or "medium" => "medium",
            "alto" or "high" => "high",
            "muy alto" or "xhigh" => "xhigh",
            "máximo" or "maximo" or "max" => "max",
            "ultra" => "ultra",
            var other => other,
        };
    }
}

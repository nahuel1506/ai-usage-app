using System.Text.Json;
using static AIUsage.Formatters;

namespace AIUsage;

/// <summary>
/// Scalable N-contender Versus engine comparing 2..N (Provider, Model, Effort, Skills) setups
/// across both live historical usage/quota telemetry and isolated benchmark results.
/// </summary>
internal sealed record VersusOption(
    string Key,
    ProviderKind Provider,
    string Model,
    string EffortRaw,
    string EffortLabel,
    string? VariantId = null,
    string? Pool = null)
{
    public string DisplayLabel => $"{Provider} · {Model} · {EffortLabel}";
}

internal sealed record VersusContenderSnapshot(
    string SlotLabel,
    int ColorIndex,
    VersusOption Option,
    string SkillsFilter,
    // Live usage metrics (selected period)
    long UsageTurns,
    double? UsageAvgSteps,
    double? UsageAvg5hDrop,
    long UsageMeasured5h,
    double? UsageAvgWeekDrop,
    long UsageMeasuredWeek,
    double? UsageCacheHitPct,
    double? UsageAvgCostUsd,
    double? UsageTotalCostUsd,
    // Benchmark metrics (selected task filter)
    int BmRuns,
    int BmEvaluated,
    int BmPassed,
    double? BmPassRatePct,
    double? BmAvgTestScorePct,
    string? BmTestScoreLabel,
    double? BmMed5hDrop,
    double? BmMedWeekDrop,
    double? BmMedDurationSec,
    double? BmMedCalls,
    double? BmMaxCachePct);

internal sealed record VersusMatrixRow(
    string Metric,
    string Category,
    string[] Values,
    string Summary,
    int? BestIndex);

internal static class VersusEngine
{
    internal static readonly string[] SlotLetters = ["A", "B", "C", "D", "E", "F"];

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
            var effortDisp = normEffort == "unspecified" ? "Sin especificar" : EffortLabel(normEffort);
            var key = $"{provider}|{model}|{normEffort}";
            if (!map.TryGetValue(key, out var existing))
            {
                map[key] = new VersusOption(key, provider, model, normEffort, effortDisp, variantId, pool);
            }
            else if (existing.VariantId is null && variantId is not null)
            {
                map[key] = existing with { VariantId = variantId, Pool = pool ?? existing.Pool };
            }
        }

        // 1. From live analytics (30d covers 7d and 24h too)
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

        // 2. From recorded benchmarks
        foreach (var run in benchmarkRuns)
        {
            var kind = string.Equals(run.Attempt.Provider, "Antigravity", StringComparison.OrdinalIgnoreCase)
                ? ProviderKind.Antigravity : ProviderKind.Codex;
            Add(kind, run.Attempt.Model, run.Attempt.Effort, pool: run.Attempt.Pool);
        }

        // 3. From live provider model catalogs (so you can also race models you haven't used yet!)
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

        return map.Values
            .OrderBy(o => o.Provider)
            .ThenBy(o => o.Model, TextOrder)
            .ThenBy(o => EffortOrder(o.EffortRaw) ?? 99)
            .ToArray();
    }

    internal static VersusContenderSnapshot BuildSnapshot(
        int slotIndex,
        VersusOption option,
        IReadOnlyDictionary<ProviderKind, ProviderState> providers,
        string periodKey,
        IReadOnlyList<BenchmarkRun> allBenchmarks,
        string? taskFilter,
        string skillsFilter)
    {
        // Match live usage row in provider's period analytics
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

        // Match recorded benchmarks for this contender
        var matchedBm = allBenchmarks.Where(run =>
            string.Equals(run.Attempt.Provider, option.Provider.ToString(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(run.Attempt.Model, option.Model, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(NormalizeEffortKey(run.Attempt.Effort), option.EffortRaw, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrEmpty(taskFilter) || taskFilter == "Todas las tareas" || string.Equals(run.Task, taskFilter, StringComparison.OrdinalIgnoreCase)) &&
            (skillsFilter == "Todas"
                || (skillsFilter == "Sin skills" && !run.Attempt.HasSkills)
                || (skillsFilter == "Con skills" && run.Attempt.HasSkills)
                || string.Equals(run.Attempt.NormalizedSkills, skillsFilter, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        var bmEval = matchedBm.Count(r => r.Passed.HasValue);
        var bmPass = matchedBm.Count(r => r.Passed == true);
        double? bmPassRate = bmEval > 0 ? 100.0 * bmPass / bmEval : null;
        var scored = matchedBm.Where(r => r.Evaluation is { Completed: not null, Total: > 0 }).ToArray();
        double? bmTestPct = scored.Length > 0
            ? scored.Average(r => 100.0 * r.Evaluation!.Completed!.Value / r.Evaluation.Total!.Value)
            : null;
        string? bmTestLabel = scored.Length == 1
            ? $"{Percent(bmTestPct)} ({scored[0].Evaluation!.Completed}/{scored[0].Evaluation!.Total})"
            : scored.Length > 1
                ? $"{Percent(bmTestPct)} ({scored.Sum(r => r.Evaluation!.Completed!.Value)}/{scored.Sum(r => r.Evaluation!.Total!.Value)})"
                : null;
        var bmMed5h = BenchmarkStore.MedianObserved(matchedBm.Select(r => r.Attempt.Short));
        var bmMedW = BenchmarkStore.MedianObserved(matchedBm.Select(r => r.Attempt.Week));
        double? bmMedSec = matchedBm.Length > 0 ? BenchmarkStore.Median(matchedBm.Select(r => r.Attempt.DurationMs / 1000.0)) : null;
        var bmMedCalls = BenchmarkStore.MedianNullable(matchedBm.Select(r => r.Attempt.Calls.HasValue ? (double?)r.Attempt.Calls.Value : null));
        var bmCaches = matchedBm.Where(r => r.Attempt.CacheHitPct.HasValue).Select(r => r.Attempt.CacheHitPct!.Value).ToArray();
        double? bmMaxCache = bmCaches.Length > 0 ? bmCaches.Max() : null;

        var letter = slotIndex < SlotLetters.Length ? SlotLetters[slotIndex] : $"#{slotIndex + 1}";
        return new VersusContenderSnapshot(
            letter, slotIndex, option, skillsFilter,
            turns, avgSteps, d5, m5, dw, mw, cache, avgUsd, totalUsd,
            matchedBm.Length, bmEval, bmPass, bmPassRate, bmTestPct, bmTestLabel, bmMed5h, bmMedW, bmMedSec, bmMedCalls, bmMaxCache);
    }

    internal static VersusMatrixRow[] BuildMatrix(IReadOnlyList<VersusContenderSnapshot> snapshots)
    {
        if (snapshots.Count == 0) return [];
        var rows = new List<VersusMatrixRow>();

        void AddRow(
            string metric,
            string category,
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
                rows.Add(new VersusMatrixRow(metric, category, vals, "Sin datos", null));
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
                    summary = $"Mejor {snapshots[best.Index].SlotLabel}  (B vs A: {diff.ToString("+0.##;-0.##;0", Locale)} pp)";
                else if (Math.Abs(a) > 0.0001)
                {
                    var pct = (diff / a) * 100.0;
                    summary = $"Mejor {snapshots[best.Index].SlotLabel}  (B vs A: {pct.ToString("+0.#;-0.#;0", Locale)} %)";
                }
                else
                {
                    summary = $"Mejor {snapshots[best.Index].SlotLabel}  ({diff.ToString("+0.##;-0.##;0", Locale)}{unitSuffix})";
                }
            }
            else if (present.Length >= 2)
            {
                summary = $"Mejor: {snapshots[best.Index].SlotLabel}";
            }
            else
            {
                summary = "Solo 1 con datos";
            }

            rows.Add(new VersusMatrixRow(metric, category, vals, summary, present.Length >= 2 ? best.Index : null));
        }

        // Benchmark rows first (primary Versus focus)
        AddRow("Aprobación (benchmarks)", "Benchmark", s => s.BmPassRatePct,
            s => s.BmEvaluated > 0 ? $"{Percent(s.BmPassRatePct)} ({s.BmPassed}/{s.BmEvaluated})" : "—", lowerIsBetter: false, isPercentPoint: true);
        AddRow("Tests aprobados (bm)", "Benchmark", s => s.BmAvgTestScorePct,
            s => s.BmTestScoreLabel ?? "—", lowerIsBetter: false, isPercentPoint: true);
        AddRow("Mediana cuota 5 h (bm)", "Benchmark", s => s.BmMed5hDrop,
            s => Percent(s.BmMed5hDrop), lowerIsBetter: true, isPercentPoint: true);
        AddRow("Mediana cuota sem. (bm)", "Benchmark", s => s.BmMedWeekDrop,
            s => Percent(s.BmMedWeekDrop), lowerIsBetter: true, isPercentPoint: true);
        AddRow("Pasos medianos (bm)", "Benchmark", s => s.BmMedCalls,
            s => s.BmMedCalls.HasValue ? s.BmMedCalls.Value.ToString("0.#", Locale) : "—", lowerIsBetter: true);
        AddRow("Tiempo mediano (bm)", "Benchmark", s => s.BmMedDurationSec,
            s => s.BmMedDurationSec.HasValue ? TimeSpan.FromSeconds(s.BmMedDurationSec.Value).ToString(@"m\:ss") : "—", lowerIsBetter: true, unitSuffix: " s");
        AddRow("Caché máx. (bm)", "Benchmark", s => s.BmMaxCachePct,
            s => Percent(s.BmMaxCachePct), lowerIsBetter: true, isPercentPoint: true);

        // Real-world usage rows (complementary context)
        AddRow("Baja 5 h / prompt", "Uso real", s => s.UsageAvg5hDrop,
            s => s.UsageAvg5hDrop.HasValue ? $"{Percent(s.UsageAvg5hDrop)} ({s.UsageMeasured5h})" : "—", lowerIsBetter: true, isPercentPoint: true);
        AddRow("Baja semanal / prompt", "Uso real", s => s.UsageAvgWeekDrop,
            s => s.UsageAvgWeekDrop.HasValue ? $"{Percent(s.UsageAvgWeekDrop)} ({s.UsageMeasuredWeek})" : "—", lowerIsBetter: true, isPercentPoint: true);
        AddRow("Pasos / prompt", "Uso real", s => s.UsageAvgSteps,
            s => s.UsageAvgSteps.HasValue ? s.UsageAvgSteps.Value.ToString("0.#", Locale) : "—", lowerIsBetter: true);
        AddRow("Tasa de caché", "Uso real", s => s.UsageCacheHitPct,
            s => Percent(s.UsageCacheHitPct), lowerIsBetter: false, isPercentPoint: true);
        AddRow("Equivalente API / prompt", "Uso real", s => s.UsageAvgCostUsd,
            s => Money(s.UsageAvgCostUsd), lowerIsBetter: true);
        AddRow("Prompts en el período", "Uso real", s => s.UsageTurns > 0 ? s.UsageTurns : null,
            s => s.UsageTurns > 0 ? Number(s.UsageTurns) : "0", lowerIsBetter: false);

        return rows.ToArray();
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

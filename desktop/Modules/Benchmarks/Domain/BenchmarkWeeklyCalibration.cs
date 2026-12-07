using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal sealed record WeeklyCalibrationPool(
    double Sum5h,
    double SumWeek,
    int SampleCount,
    double WeeklyPer5h,
    int MaxRelativeErrorPct,
    string SourceLabel)
{
    internal double Ratio5hPer1PctWeek => SumWeek > 0 ? Sum5h / SumWeek : 0;
}

internal sealed record ResolvedWeeklyReading(
    double? EffectiveDrop,
    double? RawDrop,
    bool IsEstimated,
    bool IsSubOnePct,
    string Display,
    string? Tooltip);

/// <summary>
/// Pure domain calibration exclusively for integer-quantized providers (Codex, 1 pp whole steps).
/// Float-precision providers (Antigravity 4-decimal, Claude Code statusLine float) always use direct readings.
/// Calibration activates ONLY when statistically grounded (sumWeek >= 5 %, sum5h >= 25 %, error bound <= 20 %),
/// preferring high-sample contiguous same-account telemetry over small benchmark pools.
/// When evidence is insufficient, refuses to fabricate estimates and displays honest raw readings or "< 1 %".
/// </summary>
internal static class BenchmarkWeeklyCalibration
{
    private const double MinSum5hForCalibration = 25.0;
    private const double MinSumWeekForCalibration = 5.0;
    private const int MinBenchmarkPairsForCalibration = 4;
    private const int MaxAllowedRelativeErrorPct = 20;
    private const double QuantizationThresholdPp = 5.0;

    internal static bool IsIntegerQuantizedProvider(string? provider) =>
        string.Equals(provider, "Codex", StringComparison.OrdinalIgnoreCase);

    internal static string PoolKey(string? provider, string? pool, string? plan) =>
        $"{(provider ?? "").Trim().ToLowerInvariant()}|{(pool ?? "").Trim().ToLowerInvariant()}|{(plan ?? "").Trim().ToLowerInvariant()}";

    internal static string PoolKey(BenchmarkCandidate attempt) =>
        PoolKey(attempt.Provider, attempt.Pool, attempt.Plan);

    internal static IReadOnlyDictionary<string, WeeklyCalibrationPool> BuildMap(
        IEnumerable<BenchmarkRun> allRuns,
        IReadOnlyDictionary<ProviderKind, JsonElement>? analyticsByProvider = null)
    {
        var map = new Dictionary<string, WeeklyCalibrationPool>(StringComparer.OrdinalIgnoreCase);

        // 1. High-sample empirical calibration from the account's own contiguous monotonic telemetry (Codex only).
        if (analyticsByProvider is not null && analyticsByProvider.TryGetValue(ProviderKind.Codex, out var codexAnalytics)
            && codexAnalytics.ValueKind == JsonValueKind.Object)
        {
            foreach (var row in codexAnalytics.Rows("quotaCalibration"))
            {
                if (row.Get("isIntegerMeter").ValueKind != JsonValueKind.True) continue;
                var sum5h = row.Number("sum5h") ?? 0;
                var sumWeek = row.Number("sumWeek") ?? 0;
                var ratio = row.Number("weeklyPer5h") ?? 0;
                var errPct = (int)(row.Count("maxRelativeErrorPct") ?? 100);
                var segments = (int)(row.Count("segments") ?? 0);
                if (sumWeek < MinSumWeekForCalibration || sum5h < MinSum5hForCalibration
                    || ratio is < 0.01 or > 1.0 || errPct > MaxAllowedRelativeErrorPct || segments < 1)
                {
                    continue;
                }
                var pool = row.Text("pool") ?? "codex";
                var plan = row.Text("plan") ?? "";
                var cal = new WeeklyCalibrationPool(sum5h, sumWeek, segments, ratio, errPct, "historial de la cuenta");
                map[PoolKey("Codex", pool, plan)] = cal;
                // Also register plan-agnostic fallback only if unique for that pool (handles legacy runs missing Plan).
                var fallbackKey = PoolKey("Codex", pool, "");
                if (!map.ContainsKey(fallbackKey))
                    map[fallbackKey] = cal;
            }
        }

        // 2. Strictly gated fallback from paired benchmark runs (Codex only, >= 4 runs, >= 5 % wk, >= 25 % 5h).
        var accum = new Dictionary<string, (double Sum5h, double SumWeek, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var run in allRuns)
        {
            var att = run.Attempt;
            if (!IsIntegerQuantizedProvider(att.Provider)) continue;
            if (att.Short is not { Status: "observed", Drop: { } d5 } || d5 <= 0) continue;
            if (att.Week is not { Status: "observed", Drop: { } dw } || dw < 0) continue;
            var key = PoolKey(att);
            if (!accum.TryGetValue(key, out var cur))
                cur = (0, 0, 0);
            accum[key] = (cur.Sum5h + d5, cur.SumWeek + dw, cur.Count + 1);
        }

        foreach (var (key, val) in accum)
        {
            if (map.ContainsKey(key)) continue;
            if (val.Count < MinBenchmarkPairsForCalibration || val.Sum5h < MinSum5hForCalibration || val.SumWeek < MinSumWeekForCalibration)
                continue;
            var ratio = val.SumWeek / val.Sum5h;
            if (ratio is < 0.01 or > 1.0) continue;
            // Conservative independent-run rounding error bound: sqrt(n) * 0.5 pp / sumWeek.
            var errPct = (int)Math.Clamp(Math.Round((Math.Sqrt(val.Count) * 0.5 / val.SumWeek) * 100.0), 1, 100);
            if (errPct > MaxAllowedRelativeErrorPct) continue;
            map[key] = new WeeklyCalibrationPool(val.Sum5h, val.SumWeek, val.Count, ratio, errPct, $"{val.Count} corridas");
        }
        return map;
    }

    internal static ResolvedWeeklyReading ResolveRun(
        BenchmarkRun run,
        IReadOnlyDictionary<string, WeeklyCalibrationPool>? calibration)
    {
        var att = run.Attempt;
        var week = att.Week;
        var shortR = att.Short;
        var quantized = IsIntegerQuantizedProvider(att.Provider);

        if (week.Status != "observed" || !week.Drop.HasValue)
        {
            var fallbackText = week.Status switch
            {
                "partial" when week.Drop.HasValue => $"{Percent(week.Drop)} (parcial)",
                "discontinuity" or "reset" => "Reinició",
                "shared" => "Compartido",
                _ => "—",
            };
            return new ResolvedWeeklyReading(null, week.Drop, false, false, fallbackText, null);
        }

        var rawW = week.Drop.Value;
        if (!quantized)
            return new ResolvedWeeklyReading(rawW, rawW, false, false, Percent(rawW), $"Lectura semanal directa: {Percent(rawW)}");

        var raw5h = shortR is { Status: "observed", Drop: { } d5 } && d5 > 0 ? d5 : (double?)null;
        WeeklyCalibrationPool? pool = null;
        if (calibration is not null)
        {
            if (!calibration.TryGetValue(PoolKey(att), out pool) && string.IsNullOrWhiteSpace(att.Plan))
                calibration.TryGetValue(PoolKey(att.Provider, att.Pool, ""), out pool);
        }

        if (rawW <= QuantizationThresholdPp && raw5h.HasValue && pool is not null)
        {
            var est = Math.Round(raw5h.Value * pool.WeeklyPer5h, 2);
            var tip = $"Semanal proporcional: ~{Percent(est)} (derivado de {Percent(raw5h)} en cuota 5 h).\n"
                + $"Lectura entera directa: {Percent(rawW)} (Codex reporta enteros de 1 %, con arrastre de corridas previas).\n"
                + $"Base empírica ({pool.SourceLabel} · margen ≤ ±{pool.MaxRelativeErrorPct} %): "
                + $"{Percent(pool.SumWeek)} sem. / {Percent(pool.Sum5h)} de 5 h (1 % sem. ≈ {pool.Ratio5hPer1PctWeek.ToString("0.#", Locale)} % de 5 h).";
            return new ResolvedWeeklyReading(est, rawW, true, false, $"~{Percent(est)}", tip);
        }

        if (rawW <= 0.001 && raw5h.HasValue)
        {
            var tip = "Consumo semanal menor a 1 % (lectura entera directa: 0 %).\n"
                + "Codex reporta cuota en enteros de 1 %; sin suficiente historial (≥ 5 % semanal acumulado) no se proyecta una fracción estimada.";
            return new ResolvedWeeklyReading(rawW, rawW, false, true, "< 1 %", tip);
        }

        var intTip = $"Lectura entera directa: {Percent(rawW)}.\n"
            + "Codex reporta cuota en enteros de 1 %; corridas chicas pueden cruzar un umbral acumulado de corridas previas (±1 pp).";
        return new ResolvedWeeklyReading(rawW, rawW, false, false, Percent(rawW), intTip);
    }

    internal static (double? MedianEffective, double? MedianRaw, bool IsEstimated, bool IsSubOnePct, string? CalibrationNote) ResolveGroup(
        IReadOnlyList<BenchmarkRun> runs,
        IReadOnlyDictionary<string, WeeklyCalibrationPool>? calibration)
    {
        var resolved = runs
            .Select(r => ResolveRun(r, calibration))
            .Where(x => x.EffectiveDrop.HasValue)
            .ToArray();
        if (resolved.Length == 0)
            return (null, null, false, false, null);

        var effMed = BenchmarkLeaderboardEngine.Median(resolved.Select(x => x.EffectiveDrop!.Value));
        var rawMed = BenchmarkLeaderboardEngine.Median(resolved.Select(x => x.RawDrop!.Value));
        var anyEst = resolved.Any(x => x.IsEstimated);
        var allSubOne = !anyEst && resolved.All(x => x.IsSubOnePct);

        string? note = null;
        if (anyEst && calibration is not null)
        {
            WeeklyCalibrationPool? pool = null;
            foreach (var r in runs)
            {
                if (calibration.TryGetValue(PoolKey(r.Attempt), out pool)) break;
                if (string.IsNullOrWhiteSpace(r.Attempt.Plan)
                    && calibration.TryGetValue(PoolKey(r.Attempt.Provider, r.Attempt.Pool, ""), out pool)) break;
            }
            if (pool is not null)
            {
                note = $"Proporcional a cuota 5 h · lectura entera directa: {Percent(rawMed)} "
                    + $"({pool.SourceLabel}, margen ≤ ±{pool.MaxRelativeErrorPct} %: 1 % sem. ≈ {pool.Ratio5hPer1PctWeek.ToString("0.#", Locale)} % de 5 h)";
            }
        }
        else if (allSubOne)
        {
            note = "Consumo semanal menor a 1 % (paso entero de 1 %)";
        }
        return (Math.Round(effMed, 2), Math.Round(rawMed, 2), anyEst, allSubOne, note);
    }
}

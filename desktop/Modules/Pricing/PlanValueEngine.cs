using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Pricing;

internal sealed record ValueScope(
    string Task,
    string ModelEffort,
    string SkillsShort,
    string SkillsTooltip,
    string ProviderName,
    string PlanLabel,
    double? Median5h,
    BenchmarkRun[] Runs);

internal sealed record ValueRange(
    double? Low,
    double? High,
    int Samples = 0,
    double? Attempts = null,
    double? PerPctLow = null,
    double? PerPctHigh = null);

internal sealed record ValueSummary(
    ValueRange? PerRun,
    int Samples,
    ValueRange Block,
    ValueRange Week,
    ValueRange? BlockEstimate,
    ValueRange? WeekEstimate);

internal sealed record CalibrationBand(double Low, double High, int Samples, string SourceLabel)
{
    internal double Mid => (Low + High) / 2.0;

    internal string Format(double scale = 1.0) => MoneyRange(Low * scale, High * scale);
}

internal sealed record PlanCalibration(
    CalibrationBand? Short5h,
    CalibrationBand? Week,
    ApiPriceCoverage Realized30d);

internal readonly record struct ApiPriceCoverage(double? Usd, long? PricedRequests, long? TotalRequests)
{
    internal bool IsComplete => PricedRequests is > 0 and var priced && priced == TotalRequests;
    internal bool IsPartial => PricedRequests is > 0 and var priced && priced < TotalRequests;

    internal string? CoverageLabel => (PricedRequests, TotalRequests) switch
    {
        (_, 0) => "Sin llamadas registradas",
        ({ } priced, { } total) => $"{Number(priced)} de {Number(total)} {(total == 1 ? "llamada tarifada" : "llamadas tarifadas")}",
        _ => null
    };

    internal static ApiPriceCoverage Read(JsonElement summary)
    {
        var cost = summary.Get("apiCost");
        return new(cost.Number("usd"), cost.Count("pricedRequests"),
            cost.Count("totalRequests") ?? summary.Count("observedRequests"));
    }
}

/// <summary>
/// Cohesive domain engine for API-equivalent benchmark pricing, empirical plan calibration,
/// and Artificial Analysis -> subscription quota translation.
/// </summary>
internal static class PlanValueEngine
{
    internal const double WeeksPerMonth = 365.2425 / 7.0 / 12.0;

    private static readonly JsonSerializerOptions ValueJson = new() { PropertyNameCaseInsensitive = true };

    internal static PlanCalibration ComputeCalibration(
        ProviderKind kind,
        JsonElement currentAnalytics,
        IReadOnlyList<BenchmarkRun> allRuns,
        IReadOnlyDictionary<string, BenchmarkApiCost> benchmarkApiCosts,
        int modeIndex)
    {
        var p30 = currentAnalytics.Get("periods").Get("30d");
        var p7 = currentAnalytics.Get("periods").Get("7d");
        var p24 = currentAnalytics.Get("periods").Get("24h");
        var realized30d = ApiPriceCoverage.Read(p30);

        CalibrationBand? ReadChatBand(string usdField, string countField)
        {
            foreach (var (period, label) in new[] { (p30, "30 d"), (p7, "7 d"), (p24, "24 h") })
            {
                if (period.ValueKind != JsonValueKind.Object) continue;
                var qa = period.Get("quotaAverages");
                var usd = qa.Number(usdField);
                var n = (int)(qa.Count(countField) ?? 0);
                if (usd is > 0 && n > 0)
                    return new CalibrationBand(usd.Value, usd.Value, n, $"chats {label}");
            }
            return null;
        }

        var chat5h = ReadChatBand("usdPer1Pct5h", "calibrated5hTurns");
        var chatW = ReadChatBand("usdPer1PctWeek", "calibratedWeekTurns");

        var minDate = DateTimeOffset.UtcNow.AddDays(-30);
        var provName = kind.ToString();
        var bmRuns = allRuns.Where(r =>
            r.Passed.HasValue && r.RunId is not null
            && string.Equals(r.Attempt.Provider, provName, StringComparison.OrdinalIgnoreCase)
            && r.Attempt.Sent >= minDate
            && benchmarkApiCosts.ContainsKey(r.RunId)).ToArray();

        CalibrationBand? ReadBmBand(bool weekly)
        {
            double sumLow = 0, sumHigh = 0, sumDrop = 0;
            var count = 0;
            var maxMs = weekly ? 7 * 24 * 3_600_000L : 5 * 3_600_000L;
            foreach (var r in bmRuns)
            {
                if (r.Attempt.Measurement(weekly).ObservedDrop is not { } drop) continue;
                if (r.Attempt.DurationMs <= 0 || r.Attempt.DurationMs > maxMs) continue;
                var cost = benchmarkApiCosts[r.RunId!];
                sumLow += cost.Low;
                sumHigh += cost.High;
                sumDrop += drop;
                count++;
            }
            if (count == 0 || sumDrop <= 0) return null;
            return new CalibrationBand(sumLow / sumDrop, sumHigh / sumDrop, count, "benchmarks");
        }

        static CalibrationBand? Combine(CalibrationBand? chat, CalibrationBand? bm, int mode)
        {
            if (mode == 1) return chat;
            if (mode == 2) return bm;
            if (chat is null) return bm;
            if (bm is null) return chat;
            var totalN = chat.Samples + bm.Samples;
            var lo = (chat.Low * chat.Samples + bm.Low * bm.Samples) / totalN;
            var hi = (chat.High * chat.Samples + bm.High * bm.Samples) / totalN;
            return new CalibrationBand(Math.Min(lo, hi), Math.Max(lo, hi), totalN, "chats + benchmarks");
        }

        return new PlanCalibration(
            Combine(chat5h, ReadBmBand(weekly: false), modeIndex),
            Combine(chatW, ReadBmBand(weekly: true), modeIndex),
            realized30d);
    }

    internal static async Task<BenchmarkApiCost?[]> EstimateRunsApiCostAsync(
        BenchmarkRun[] runs,
        Func<BenchmarkRun, BenchmarkTokenUsage?> tokenReader)
    {
        if (runs.Length == 0) return [];

        var fingerprint = BenchmarkApiCostCache.ComputePricingFingerprint();
        var tokensByIndex = new BenchmarkTokenUsage?[runs.Length];
        var keys = new (string? RunId, string InputKey)[runs.Length];
        for (var i = 0; i < runs.Length; i++)
        {
            var tokens = tokenReader(runs[i]);
            tokensByIndex[i] = tokens;
            keys[i] = (runs[i].RunId, BenchmarkApiCostCache.ComputeRunInputKey(runs[i], tokens));
        }

        var (results, missing) = BenchmarkApiCostCache.ReadBatch(fingerprint, keys);
        if (missing.Count == 0)
            return results;

        var payload = missing.Select(idx => new
        {
            runs[idx].Attempt.Model,
            runs[idx].Attempt.Provider,
            runs[idx].Attempt.Calls,
            At = runs[idx].Attempt.Sent.ToUnixTimeMilliseconds(),
            Tokens = tokensByIndex[idx],
        }).ToArray();

        var raw = await RunNodeAsync(JsonSerializer.Serialize(payload)).ConfigureAwait(false);
        var computed = JsonSerializer.Deserialize<BenchmarkApiCost?[]>(raw, ValueJson) ?? [];
        var toStore = new List<(string? RunId, string InputKey, BenchmarkApiCost? Cost)>(missing.Count);

        for (var j = 0; j < missing.Count; j++)
        {
            var idx = missing[j];
            var cost = j < computed.Length ? computed[j] : null;
            results[idx] = cost;
            toStore.Add((keys[idx].RunId, keys[idx].InputKey, cost));
        }

        BenchmarkApiCostCache.WriteBatch(fingerprint, toStore);
        return results;
    }

    internal static async Task<ValueSummary[]> EstimateBenchmarkValueAsync(
        ValueScope[] scopes,
        Func<BenchmarkRun, BenchmarkTokenUsage?> tokenReader)
    {
        if (scopes.Length == 0) return [];

        var allRuns = new List<BenchmarkRun>();
        var runIndices = new int[scopes.Length][];
        for (var s = 0; s < scopes.Length; s++)
        {
            var scopeRuns = scopes[s].Runs;
            var indices = new int[scopeRuns.Length];
            for (var r = 0; r < scopeRuns.Length; r++)
            {
                indices[r] = allRuns.Count;
                allRuns.Add(scopeRuns[r]);
            }
            runIndices[s] = indices;
        }

        var costs = await EstimateRunsApiCostAsync(allRuns.ToArray(), tokenReader).ConfigureAwait(false);
        var minDate = DateTimeOffset.UtcNow.AddDays(-30);
        var summaries = new ValueSummary[scopes.Length];

        for (var s = 0; s < scopes.Length; s++)
        {
            var scopeRuns = scopes[s].Runs;
            var indices = runIndices[s];
            var priced = new List<(BenchmarkRun Run, BenchmarkApiCost Cost, bool CanProject)>(scopeRuns.Length);
            for (var r = 0; r < scopeRuns.Length; r++)
            {
                var idx = indices[r];
                if (idx < costs.Length && costs[idx] is { } cost)
                    priced.Add((scopeRuns[r], cost, scopeRuns[r].Attempt.Sent >= minDate));
            }

            var blockStats = ComputeWindowStats(priced, weekly: false, limitMs: 5L * 3_600_000L);
            var weekStats = ComputeWindowStats(priced, weekly: true, limitMs: 7L * 24L * 3_600_000L);
            var perRun = priced.Count > 0
                ? new ValueRange(
                    Median(priced.Select(p => p.Cost.Low)),
                    Median(priced.Select(p => p.Cost.High)))
                : null;
            var blockStrict = blockStats.Samples < 3
                ? new ValueRange(null, null, blockStats.Samples, null)
                : new ValueRange(blockStats.Low, blockStats.High, blockStats.Samples, blockStats.Attempts);
            var weekStrict = weekStats.Samples < 3
                ? new ValueRange(null, null, weekStats.Samples, null)
                : new ValueRange(weekStats.Low, weekStats.High, weekStats.Samples, weekStats.Attempts);

            summaries[s] = new ValueSummary(perRun, priced.Count, blockStrict, weekStrict, blockStats, weekStats);
        }

        return summaries;
    }

    private static double Median(IEnumerable<double> values)
    {
        var ordered = values.OrderBy(v => v).ToArray();
        var middle = ordered.Length / 2;
        return ordered.Length % 2 == 1 ? ordered[middle] : (ordered[middle - 1] + ordered[middle]) / 2.0;
    }

    private static ValueRange ComputeWindowStats(
        List<(BenchmarkRun Run, BenchmarkApiCost Cost, bool CanProject)> priced,
        bool weekly,
        long limitMs)
    {
        double sumLow = 0, sumHigh = 0, percent = 0;
        var count = 0;
        foreach (var (run, cost, canProject) in priced)
        {
            if (!canProject) continue;
            if (run.Attempt.Measurement(weekly).ObservedDrop is not { } drop) continue;
            if (run.Attempt.DurationMs is not (> 0) || run.Attempt.DurationMs > limitMs) continue;
            sumLow += cost.Low;
            sumHigh += cost.High;
            percent += drop;
            count++;
        }

        if (count == 0 || percent <= 0)
            return new ValueRange(null, null, 0, null, null, null);

        return new ValueRange(
            Low: 100.0 * sumLow / percent,
            High: 100.0 * sumHigh / percent,
            Samples: count,
            Attempts: Math.Floor(count * 100.0 / percent),
            PerPctLow: sumLow / percent,
            PerPctHigh: sumHigh / percent);
    }

    internal static string FormatPctImpact(double loPct, double hiPct)
    {
        static string One(double p) => p >= 100
            ? $"{p.ToString("0", Locale)} %"
            : p >= 10 ? $"{p.ToString("0.#", Locale)} %"
            : $"{p.ToString("0.##", Locale)} %";
        var a = One(Math.Min(loPct, hiPct));
        var b = One(Math.Max(loPct, hiPct));
        return a == b ? $"~{a}" : $"~{a}–{b}";
    }

    internal static string FormatMultipleRange(double low, double high)
    {
        var a = $"{Math.Min(low, high).ToString("0.0", Locale)}×";
        var b = $"{Math.Max(low, high).ToString("0.0", Locale)}×";
        return a == b ? a : $"{a}–{b}";
    }

    internal static (string ShortLabel, string Tooltip) CompactSkills(string normalizedSkills)
    {
        if (string.IsNullOrWhiteSpace(normalizedSkills) || normalizedSkills == "Sin skills")
            return ("Sin skills", "Ejecutado sin skills adicionales.");
        var paren = normalizedSkills.IndexOf('(');
        var shortLabel = paren > 0 ? normalizedSkills[..paren].Trim() : normalizedSkills;
        if (shortLabel.Length > 18) shortLabel = shortLabel[..17].TrimEnd() + "…";
        return (shortLabel, normalizedSkills);
    }

    private static async Task<string> RunNodeAsync(string stdinJson)
    {
        var start = new ProcessStartInfo(AppConfig.Current.ResolveNode())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        var script = AppConfig.FindBundledFile("poc", "benchmark-value.mjs")
            ?? throw new FileNotFoundException("No se encontró poc/benchmark-value.mjs.");
        start.ArgumentList.Add(script);
        start.ArgumentList.Add("--runs");

        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar Node.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteAsync(stdinJson.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            await error;
            if (process.ExitCode != 0) throw new InvalidOperationException("No se pudo calcular la equivalencia.");
            return await output;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
    }
}

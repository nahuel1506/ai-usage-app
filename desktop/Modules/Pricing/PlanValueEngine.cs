using System.Diagnostics;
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
    string Model,
    string Effort,
    string SkillsShort,
    string SkillsTooltip,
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

internal sealed record CalibrationBand(double Low, double High, int Samples, string SourceLabel, double? Points = null)
{
    internal double Mid => (Low + High) / 2.0;

    internal string Format(double scale = 1.0) => MoneyRange(Low * scale, High * scale);
}

// The visible value uses the midpoint of the measured API rate. Preserve the
// full interval so that the explanation can show uncertainty without double counting.
internal readonly record struct PlanProjection(double Minimum, double Maximum, double Usage, double? After, bool ExceedsBalance)
{
    internal static PlanProjection? For(CalibrationBand? band, double? usd, double? balance)
    {
        if (band is not { Low: > 0 } || band.High < band.Low || usd is not > 0) return null;
        var low = usd.Value / band.High;
        var high = usd.Value / band.Low;
        if (!double.IsFinite(high) || !double.IsFinite(low)) return null;
        var usage = usd.Value / band.Mid;
        double? after = balance is { } left ? Math.Clamp(left - usage, 0, 100) : null;
        return new(low, high, usage, after, usage > balance);
    }
}

internal sealed record PlanCalibration(
    CalibrationBand? Short5h,
    CalibrationBand? Week,
    ApiPriceCoverage Realized30d);

/// <summary>
/// Cohesive domain engine for API-equivalent benchmark pricing, empirical plan calibration,
/// and translation from API prices to subscription quota.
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
        int modeIndex,
        string? pool = null,
        string? currentPlan = null)
    {
        pool ??= kind.DefaultPool();
        var plan = currentAnalytics.Get("plan");
        var minimumDrop = kind == ProviderKind.Codex ? 1d : .05;
        var p30 = currentAnalytics.Get("periods").Get("30d");
        var p7 = currentAnalytics.Get("periods").Get("7d");
        var p24 = currentAnalytics.Get("periods").Get("24h");
        var realized30d = ApiPriceCoverage.Read(p30);

        CalibrationBand? ReadChatBand(int minutes, string usdField, string countField)
        {
            if (modeIndex == 2) return null;
            if (plan.ValueKind == JsonValueKind.Object)
            {
                var row = plan.Rows("readings").FirstOrDefault(r =>
                    r.Text("pool") == pool && r.Count("minutes") == minutes);
                if (!string.IsNullOrEmpty(currentPlan) && row.Text("plan") is { Length: > 0 } measured &&
                    !currentPlan.Equals(measured, StringComparison.OrdinalIgnoreCase)) return null;
                if (row.Number("usd") is not (> 0 and var dollars) ||
                    row.Number("points") is not { } points || points < minimumDrop ||
                    row.Count("samples") is not (> 0 and <= int.MaxValue and var count)) return null;
                var rate = dollars / points;
                return new CalibrationBand(rate, rate, (int)count, "chats", points);
            }
            // Older reports did not split Antigravity by quota group.
            if (kind == ProviderKind.Antigravity) return null;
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

        var chat5h = ReadChatBand(300, "usdPer1Pct5h", "calibrated5hTurns");
        var chatW = ReadChatBand(10080, "usdPer1PctWeek", "calibratedWeekTurns");

        var minDate = DateTimeOffset.UtcNow.AddDays(-30);
        var bmRuns = modeIndex == 1 ? [] : allRuns.Where(r =>
            r.Passed.HasValue && r.RunId is not null
            && r.Attempt.IsProvider(kind)
            && (kind != ProviderKind.Antigravity || r.Attempt.Pool == pool)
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
                if (cost.Low < 0 || cost.High < cost.Low || !double.IsFinite(cost.High)) continue;
                sumLow += cost.Low;
                sumHigh += cost.High;
                sumDrop += drop;
                count++;
            }
            if (count == 0 || sumLow <= 0 || sumDrop < minimumDrop) return null;
            return new CalibrationBand(sumLow / sumDrop, sumHigh / sumDrop, count, "benchmarks", sumDrop);
        }

        static CalibrationBand? Combine(CalibrationBand? chat, CalibrationBand? bm, int mode)
        {
            if (mode == 1) return chat;
            if (mode == 2) return bm;
            if (chat is null) return bm;
            if (bm is null) return chat;
            var totalN = chat.Samples + bm.Samples;
            // Each rate is expressed in USD per percentage point. Pool the observed
            // drops, falling back to sample counts only with legacy chat summaries.
            var points = chat.Points + bm.Points;
            var weight = (chat.Points ?? chat.Samples) / (points ?? totalN);
            var lo = chat.Low * weight + bm.Low * (1 - weight);
            var hi = chat.High * weight + bm.High * (1 - weight);
            return new CalibrationBand(lo, hi, totalN, "chats + benchmarks", points);
        }

        return new PlanCalibration(
            Combine(chat5h, ReadBmBand(weekly: false), modeIndex),
            Combine(chatW, ReadBmBand(weekly: true), modeIndex),
            realized30d);
    }

    internal sealed record PriceRequest(string Model, string Provider, long? Calls, long At,
        BenchmarkTokenUsage? Tokens, [property: System.Text.Json.Serialization.JsonIgnore] string? Slot = null);

    private static async Task<BenchmarkApiCost?[]> PriceRequestsAsync(PriceRequest[] requests)
    {
        if (requests.Length == 0) return [];
        var raw = await RunNodeAsync("--runs", JsonSerializer.Serialize(requests)).ConfigureAwait(false);
        return JsonSerializer.Deserialize<BenchmarkApiCost?[]>(raw, ValueJson) ?? [];
    }

    // A controlled step has its own context. CLI sessions and local copies report aggregate usage.
    internal static PriceRequest[] ProjectRequests(LabExperiment experiment)
    {
        var requests = new List<PriceRequest>();
        var at = experiment.Created.ToUnixTimeMilliseconds();
        foreach (var result in experiment.Results)
        {
            if (result.Slot == "Original" || !string.IsNullOrWhiteSpace(result.Error) ||
                result.Candidate is not { } agent || result.Tokens is not > 0 ||
                result.Billing is not { Length: > 0 and <= 240 } usage ||
                usage.Any(u => u is null || u.Input < 0 || u.Output < 0 || u.CacheRead < 0 || u.CacheWrite < 0)) continue;

            var calls = experiment.Spec.Mode switch
            {
                "session" when usage.Length == 1 => Math.Max(1, (result.Operations ?? 0) + 1),
                "native" when usage.Length == 1 && result.Calls == result.MeasuredCalls => result.Calls,
                "controlled" when result.Calls == usage.Length && result.MeasuredCalls == usage.Length => 1L,
                _ => null
            };
            if (calls is not > 0) continue;
            var total = usage.Sum(u => (decimal)u.Input + u.Output +
                (agent.Provider == "Codex" ? 0 : (decimal)u.CacheRead + u.CacheWrite));
            if (total != result.Tokens) continue;
            requests.AddRange(usage.Select(u => new PriceRequest(agent.Model, agent.Provider, calls, at, u, result.Slot)));
        }
        return requests.ToArray();
    }

    internal static async Task<Dictionary<string, BenchmarkApiCost>> EstimateProjectApiCostAsync(LabExperiment experiment)
    {
        var requests = ProjectRequests(experiment);
        var amounts = await PriceRequestsAsync(requests).ConfigureAwait(false);
        var costs = new Dictionary<string, BenchmarkApiCost>();
        if (amounts.Length != requests.Length) return costs;
        foreach (var group in requests.Zip(amounts).GroupBy(pair => pair.First.Slot!))
            if (BenchmarkApiCost.Sum(group.Select(pair => pair.Second)) is { } price)
                costs[group.Key] = price;
        return costs;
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

        var payload = missing.Select(idx => new PriceRequest(runs[idx].Attempt.Model,
            runs[idx].Attempt.Provider, runs[idx].Attempt.Calls, runs[idx].Attempt.Sent.ToUnixTimeMilliseconds(),
            tokensByIndex[idx])).ToArray();
        var computed = await PriceRequestsAsync(payload).ConfigureAwait(false);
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

    internal static ValueSummary Summarize(ValueScope scope, IReadOnlyDictionary<string, BenchmarkApiCost> costs, DateTimeOffset since)
    {
        var priced = new List<(BenchmarkRun Run, BenchmarkApiCost Cost, bool CanProject)>(scope.Runs.Length);
        foreach (var run in scope.Runs)
            if (run.RunId is { } id && costs.TryGetValue(id, out var cost))
                priced.Add((run, cost, run.Attempt.Sent >= since));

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

        return new ValueSummary(perRun, priced.Count, blockStrict, weekStrict, blockStats, weekStats);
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

    internal static async Task<JsonElement> RefreshPricingAsync(CancellationToken token)
    {
        var raw = await RunNodeAsync("--refresh-pricing", "", token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<JsonElement>(raw);
    }

    private static async Task<string> RunNodeAsync(string command, string stdinJson, CancellationToken token = default)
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
        start.ArgumentList.Add(command);
        start.Environment["QUOTALAB_DATA_DIR"] = AppConfig.Current.DataDir;

        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar Node.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(command == "--refresh-pricing" ? 65 : 10));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteAsync(stdinJson.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            await error;
            if (process.ExitCode != 0) throw new InvalidOperationException("No se pudo ejecutar la consulta de precios.");
            return await output;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
    }
}

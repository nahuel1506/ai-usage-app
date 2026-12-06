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
    double? Realized30dUsd);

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
        var realized30d = p30.ValueKind == JsonValueKind.Object ? p30.Get("apiCost").Number("usd") : null;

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
                var reading = weekly ? r.Attempt.Week : r.Attempt.Short;
                if (reading.Status != "observed" || reading.Drop is not (> 0 and <= 100)) continue;
                if (r.Attempt.DurationMs <= 0 || r.Attempt.DurationMs > maxMs) continue;
                var cost = benchmarkApiCosts[r.RunId!];
                sumLow += cost.Low;
                sumHigh += cost.High;
                sumDrop += reading.Drop.Value;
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
        var payload = runs.Select(run => new
        {
            run.Attempt.Model,
            run.Attempt.Provider,
            run.Attempt.Calls,
            At = run.Attempt.Sent.ToUnixTimeMilliseconds(),
            Tokens = tokenReader(run),
        }).ToArray();

        var raw = await RunNodeAsync(JsonSerializer.Serialize(payload), runsMode: true).ConfigureAwait(false);
        return JsonSerializer.Deserialize<BenchmarkApiCost?[]>(raw, ValueJson) ?? [];
    }

    internal static async Task<ValueSummary[]> EstimateBenchmarkValueAsync(
        ValueScope[] scopes,
        Func<BenchmarkRun, BenchmarkTokenUsage?> tokenReader)
    {
        var minDate = DateTimeOffset.UtcNow.AddDays(-30);
        var groups = scopes.Select(scope => scope.Runs.Select(run =>
        {
            var attempt = run.Attempt;
            var canProject = attempt.Sent >= minDate;
            return new
            {
                attempt.Model,
                attempt.Provider,
                attempt.Calls,
                attempt.DurationMs,
                At = attempt.Sent.ToUnixTimeMilliseconds(),
                Tokens = tokenReader(run),
                Short = canProject ? new { attempt.Short.Status, attempt.Short.Drop } : null,
                Week = canProject ? new { attempt.Week.Status, attempt.Week.Drop } : null,
            };
        }).ToArray()).ToArray();

        var raw = await RunNodeAsync(JsonSerializer.Serialize(groups), runsMode: false).ConfigureAwait(false);
        return JsonSerializer.Deserialize<ValueSummary[]>(raw, ValueJson) ?? [];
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

    private static async Task<string> RunNodeAsync(string stdinJson, bool runsMode)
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
        if (runsMode) start.ArgumentList.Add("--runs");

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

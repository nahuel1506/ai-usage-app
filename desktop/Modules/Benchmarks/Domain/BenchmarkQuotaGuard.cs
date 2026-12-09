using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal sealed record BenchmarkQuotaGuard(int Minutes, double? Remaining, DateTimeOffset? Reset)
{
    private static readonly BenchmarkQuotaGuard Retry = new(0, null, null);

    // A run can use both windows. Resume when the last limiting window resets.
    internal static BenchmarkQuotaGuard? Evaluate(QuotaSample? sample, string pool, int threshold, DateTimeOffset now)
    {
        if (sample is null || (now - sample.At).Duration() > TimeSpan.FromMinutes(1)) return Retry;
        BenchmarkQuotaGuard? limit = null;
        var found = false;
        var uncertain = false;
        foreach (var minutes in new[] { 300, 10080 })
        {
            var window = sample.Window(minutes, pool);
            if (window.ValueKind == JsonValueKind.Undefined) continue; // Some plans only have a weekly window.
            found = true;
            var used = window.Number("usedPercent");
            var reset = window.Date("resetsAt");
            if (used is not (>= 0 and <= 100) || reset <= now || reset > now.AddMinutes(minutes + 1))
            {
                uncertain = true;
                continue;
            }
            var remaining = 100 - used.Value;
            if (remaining >= threshold) continue;
            if (reset is null)
            {
                uncertain = true;
                continue;
            }
            if (limit is null || reset > limit.Reset)
                limit = new BenchmarkQuotaGuard(minutes, remaining, reset);
        }
        return limit ?? (!found || uncertain ? Retry : null);
    }
}

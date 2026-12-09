using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private QuotaAvailability BenchmarkWindows(BenchmarkCandidate attempt)
    {
        if (ProviderKindExtensions.TryParseName(attempt.Provider, out var kind)
            && providers[kind] is { Detected: true, LatestSample: not null } provider)
            return provider.QuotaFor(kind == ProviderKind.Antigravity ? attempt.Pool : kind.DefaultPool());
        return new QuotaAvailability(HasReading(attempt.Short), HasReading(attempt.Week));
    }

    private static bool HasReading(BenchmarkReading reading) =>
        reading.Drop.HasValue || reading.Before.HasValue || reading.After.HasValue;

    private QuotaAvailability BenchmarkWindows(BenchmarkRun[] runs) => runs.Length > 0
        ? CombineWindows(runs.Select(run => BenchmarkWindows(run.Attempt)))
        : CombineWindows(DetectedProviders().Select(state => state.QuotaFor()));

    // Un cambio de plan no debe ocultar las mediciones históricas de otra cuenta o período.
    private QuotaAvailability RecordedBenchmarkWindows(BenchmarkRun[] runs)
    {
        var recorded = CombineWindows(runs.Select(r => new QuotaAvailability(
            HasReading(r.Attempt.Short), HasReading(r.Attempt.Week))));
        return recorded.Any ? recorded : ResultWindows(runs);
    }

    private static QuotaAvailability CombineWindows(IEnumerable<QuotaAvailability> windows) =>
        windows.Aggregate(default(QuotaAvailability), (combined, quota) =>
            new QuotaAvailability(combined.HasFiveHours || quota.HasFiveHours, combined.HasWeekly || quota.HasWeekly));

    private QuotaAvailability VersusWindows(VersusContenderSnapshot snapshot) =>
        snapshot.LatestRun is { } run
            ? BenchmarkWindows(run.Attempt)
            : providers[snapshot.Option.Provider].QuotaFor(snapshot.Option.QuotaPool);

    private string FormatBenchmarkQuota(BenchmarkCandidate attempt)
    {
        var windows = BenchmarkWindows(attempt);
        var parts = new List<string>(2);
        if (windows.HasFiveHours)
        {
            var r5 = Ui.FormatReading(attempt.Measurement(false));
            if (r5 != "—") parts.Add($"5 h {r5}");
        }
        if (windows.HasWeekly)
        {
            var rw = Ui.FormatReading(attempt.Measurement(true));
            if (rw != "—") parts.Add($"Semanal {rw}");
        }
        return string.Join(" · ", parts);
    }

    private void RenderBenchmarkCandidateQuota(BenchmarkCandidate attempt)
    {
        var quota = FormatBenchmarkQuota(attempt);
        var cache = attempt.CacheHitPct is { } percent ? $"Caché {Percent(percent)}" : "";
        RunUi.BenchmarkCandidateQuota.Text = string.Join(" · ", new[] { quota, cache }.Where(part => part.Length > 0));
    }
}

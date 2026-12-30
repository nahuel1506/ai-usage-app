using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Analytics;

// All parts are percentage points of the original quota window. Partial readings
// are already included in the measured amount, estimates are not.
internal readonly record struct QuotaBreakdown(
    double Complete, double Partial, double Estimated, double Unassigned = 0, double Benchmarks = 0)
{
    internal double Total => Complete + Partial + Estimated + Unassigned + Benchmarks;

    internal static QuotaBreakdown FromTotals(double? measured, double partial, double estimated)
    {
        var known = Math.Max(0, measured ?? 0);
        var incomplete = Math.Clamp(partial, 0, known);
        return new(known - incomplete, incomplete, Math.Max(0, estimated));
    }

    internal static QuotaBreakdown FromPrompt(PromptQuotaCell cell)
    {
        var value = Math.Max(0, cell.Attributed ?? 0);
        return cell.Complete ? new(value, 0, 0) : cell.Partial ? new(0, value, 0) : new(0, 0, value);
    }
}

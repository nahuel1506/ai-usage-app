using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record BenchmarkChoice(VersusOption Option, string[] Skills, bool Compare = false)
{
    // Library comparisons occupy one slot. A project needs a separate copy for each variant.
    internal static BenchmarkChoice[] ForProject(BenchmarkChoice[] entries)
    {
        var result = new List<BenchmarkChoice>();
        foreach (var entry in entries)
        {
            if (entry.Compare && entry.Skills.Length > 0) result.Add(new(entry.Option, []));
            result.Add(entry with { Compare = false });
        }
        return result.ToArray();
    }

    internal static BenchmarkChoice[] ForLibrary(BenchmarkChoice[] entries)
    {
        var result = new List<BenchmarkChoice>();
        foreach (var group in entries.GroupBy(c => c.Option.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() == 2 && !group.Any(c => c.Compare) && group.Count(c => c.Skills.Length == 0) == 1)
                result.Add(group.Single(c => c.Skills.Length > 0) with { Compare = true });
            else
                result.AddRange(group);
        }
        return result.ToArray();
    }
}

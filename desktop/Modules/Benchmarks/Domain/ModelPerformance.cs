using System.Text.RegularExpressions;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Modules.Benchmarks.Domain;

// These views vary one dimension at a time, using all rounds of the latest valid batch.
internal static partial class ModelPerformance
{
    internal sealed record Efforts(Row[] Rows)
    {
        internal BenchmarkRun Sample => Rows[0].Runs[0];
        internal string Model => Sample.Attempt.Model;
        internal bool HasShort => Rows.Any(row => row.Runs.Any(run => run.Attempt.Short.Status != "unavailable"));
        internal static double? Quota(Row row, bool weekly) => weekly ? row.Amounts.Weekly : row.Amounts.FiveHours;

        internal Row? Choice(int minimum, bool weekly)
        {
            var reached = Rows.Where(row => row.ScorePct + 1e-8 >= minimum).ToArray();
            if (reached.Any(row => !Quota(row, weekly).HasValue)) return null;
            return reached.OrderBy(row => Quota(row, weekly)).ThenByDescending(row => row.ScorePct)
                .ThenBy(row => row.Amounts.DurationMs ?? double.MaxValue).FirstOrDefault();
        }
    }

    internal sealed record Generation(string Model, string Version, Row[] Tasks)
    {
        internal double? Mean(Func<Row, double?> metric)
        {
            var values = Tasks.Select(metric).ToArray();
            return values.Any(v => v == null) ? null : values.Average();
        }
    }

    internal sealed record Trend(string Family, string Effort, Generation[] Versions)
    {
        internal BenchmarkRun Sample => Versions[^1].Tasks[0].Runs[0];
    }

    private static (string? Cli, string? Mode, int Parallelism, int Rounds) Conditions(BenchmarkRun run) =>
        (run.Attempt.CliVersion, run.Attempt.ExecutionMode, run.Trial?.Parallelism ?? 1, run.Trial?.Rounds ?? 1);

    private static bool Suitable(Row row)
    {
        var sample = row.Runs[0];
        var conditions = Conditions(sample);
        // An invalid round must not disappear from the denominator and improve a level's score.
        return sample.BelongsTo(sample.AccountKey) && sample.MatchesPlan(sample.Attempt.ComparisonPlan)
            && conditions.Rounds == row.Runs.Length
            && row.Runs.All(r => BenchmarkComparisons.NoSkills(r)
                && Conditions(r) == conditions && (r.Trial == null || r.Trial.Round > 0 && r.Trial.Round <= conditions.Rounds));
    }

    private static string Deployment(BenchmarkRun run)
    {
        var variant = run.Protocol?.Variant ?? "";
        if (run.Attempt.IsProvider(ProviderKind.Antigravity) && variant.LastIndexOf('-') is > 0 and var separator &&
            variant[(separator + 1)..].Equals(NormalizeEffortKey(run.Attempt.Effort), StringComparison.OrdinalIgnoreCase))
            return variant[..separator];
        return variant;
    }

    internal static Efforts[] ByEffort(IEnumerable<Row> samples) => samples.Where(Suitable)
        .GroupBy(row =>
        {
            var r = row.Runs[0];
            return (row.QuotaScope, r.Task, r.Attempt.Model, Deployment: Deployment(r), Settings: Conditions(r));
        })
        .Select(group => group.DistinctBy(row => NormalizeEffortKey(row.Runs[0].Attempt.Effort))
            .OrderBy(row => EffortRank(row.Runs[0].Attempt.Effort)).ToArray())
        .Where(rows => rows.Length >= 2)
        .OrderByDescending(rows => rows.Max(row => row.Runs[0].Attempt.Sent))
        .Select(rows => new Efforts(rows)).ToArray();

    // Preserve the product on both sides of the version. Opus and Sonnet, or Astra and
    // Sol, are not successive generations. Do not infer an ordering from execution dates.
    [GeneratedRegex(@"^(?<prefix>gpt|gemini|(?:claude[ -])?(?:opus|sonnet|haiku|fable))[ -](?<major>[0-9]{1,3})(?:[.-](?<minor>[0-9]{1,3}))?(?<suffix>(?:[ -][a-z][a-z0-9 -]*)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionedName();

    private static (string Name, string Version, Version Order)? Parse(string model)
    {
        var match = VersionedName().Match(model.Trim());
        if (!match.Success) return null;
        var major = match.Groups["major"].Value;
        var minor = match.Groups["minor"].Value;
        var prefix = match.Groups["prefix"].Value.Replace('-', ' ');
        var suffix = match.Groups["suffix"].Value.Trim(' ', '-').Replace('-', ' ');
        var name = suffix.Length == 0 ? prefix : prefix + " · " + suffix;
        return (name, minor.Length == 0 ? major : $"{major}.{minor}", new(int.Parse(major), minor.Length == 0 ? 0 : int.Parse(minor)));
    }

    internal static Trend[] ByGeneration(IEnumerable<Row> samples, string scope)
    {
        string[] tasks = scope.Length == 0 ? [.. GeneralRanking.CoreTasks] : [scope];
        var entries = samples.Where(row => tasks.Contains(row.Runs[0].Task, StringComparer.OrdinalIgnoreCase) && Suitable(row))
            .GroupBy(row => row.Id)
            .Select(group =>
            {
                var rows = group.OrderBy(row => Array.FindIndex(tasks, task =>
                    task.Equals(row.Runs[0].Task, StringComparison.OrdinalIgnoreCase))).ToArray();
                var run = rows[0].Runs[0];
                var deployment = Deployment(run);
                var model = Parse(run.Attempt.Model);
                if (model == null || rows.Length != tasks.Length || rows.Any(row => Conditions(row.Runs[0]) != Conditions(run)))
                    return null;
                var line = Parse(deployment)?.Name ?? deployment;
                var key = (rows[0].QuotaScope, Family: model.Value.Name.ToLowerInvariant(), Deployment: line.ToLowerInvariant(),
                    Effort: NormalizeEffortKey(run.Attempt.Effort), Settings: Conditions(run));
                return new { Key = key, Parsed = model.Value, Result = new Generation(run.Attempt.Model, model.Value.Version, rows) };
            }).Where(entry => entry != null).Select(entry => entry!);
        return entries.GroupBy(entry => entry.Key)
            .Select(group =>
            {
                var versions = group.OrderBy(entry => entry.Parsed.Order)
                    .ThenByDescending(entry => entry.Result.Tasks.Max(row => row.Runs[0].Attempt.Sent))
                    .DistinctBy(entry => entry.Parsed.Order).ToArray();
                return new Trend(versions[^1].Parsed.Name, group.Key.Effort, versions.Select(entry => entry.Result).ToArray());
            })
            .Where(trend => trend.Versions.Length > 1)
            .OrderByDescending(trend => trend.Sample.Attempt.Sent).ToArray();
    }
}

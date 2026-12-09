using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal sealed record DecisionScope(ProviderKind Provider, string Pool, string Plan, string Account);

internal sealed record DecisionSetup(string Model, string Effort, string? Bundle);

internal sealed record DecisionMeter(double? Typical, double? PerPercent, int Readings, int LeastPerTask, bool PositiveMedians);
internal sealed record DecisionRow(DecisionSetup Config, string Skills, int Count, int LeastPerTask,
    double Score, DecisionMeter Short, DecisionMeter Week);
internal sealed record DecisionChange(DecisionRow From, DecisionRow To, bool Skills)
{
    internal double Score => To.Score - From.Score;
    internal double? Short => To.Short.Typical - From.Short.Typical;
    internal double? Week => To.Week.Typical - From.Week.Typical;
}
internal sealed record DecisionComparison(string[] TaskIds, DecisionRow[] Rows, DecisionChange[] Changes)
{
    internal int Tasks => TaskIds.Length;
}
internal readonly record struct DecisionCapacity(long? FiveHours, long? Week, long? Remaining);

internal sealed record DecisionSection(DecisionScope Scope, string Category, string Mode, string Cli,
    IReadOnlyDictionary<string, BenchmarkRun[]> Tasks)
{
    internal DecisionComparison Compare(string? task) => BenchmarkDecisions.Compare(Tasks, task);
}

internal static class BenchmarkDecisions
{
    internal static bool Rated(BenchmarkRun r) =>
        r.BelongsTo(r.AccountKey) && r.Passed.HasValue && string.IsNullOrEmpty(r.RunStatus) &&
        (r.Task.StartsWith("native/", StringComparison.Ordinal) || r.Task.StartsWith("terminal-bench@", StringComparison.Ordinal)) &&
        BenchmarkRun.IsTaskDigest(r.TaskVersion) && !string.IsNullOrWhiteSpace(r.Attempt.Model) &&
        !string.IsNullOrWhiteSpace(r.Attempt.CliVersion) && !string.IsNullOrWhiteSpace(r.Attempt.ExecutionMode) &&
        r.Attempt.Ended > r.Attempt.Sent &&
        (!r.Attempt.HasSkills || !string.IsNullOrWhiteSpace(r.Attempt.SkillsHash)) &&
        (r.Evaluation is { Total: > 0, Completed: not null } ||
            r.Task.StartsWith("terminal-bench@", StringComparison.Ordinal) && r.Evaluation is { Total: null, Completed: null }) &&
        BenchmarkLeaderboardEngine.RunScorePct(r).HasValue;

    internal static DecisionSetup Setup(BenchmarkRun r) => new(r.Attempt.Model,
        VersusEngine.NormalizeEffortKey(r.Attempt.Effort), r.Attempt.HasSkills ? r.Attempt.SkillsHash : null);

    // Select one observed revision per task before comparing configurations. A different
    // rubric or runner changes the experiment, even when the task ID stayed the same.
    internal static BenchmarkRun[] LatestRevision(IEnumerable<BenchmarkRun> runs)
    {
        var ordered = runs.OrderByDescending(r => r.Attempt.Sent).ToArray();
        if (ordered.Length == 0) return [];
        var newest = ordered[0];
        static string? Method(BenchmarkRun r) => r.Evaluation?.Method?.Replace(" · reanudada", "", StringComparison.Ordinal);
        return ordered.Where(r => r.TaskVersion == newest.TaskVersion && r.Evaluation?.Total == newest.Evaluation?.Total
            && Method(r) == Method(newest)).ToArray();
    }

    internal static string? Difficulty(IEnumerable<BenchmarkRun> history)
    {
        var latestGroup = history.Where(Rated)
            .GroupBy(r => (r.AccountKey, r.Attempt.Provider, r.Attempt.Pool, r.Attempt.ComparisonPlan,
                r.Attempt.ExecutionMode, r.Attempt.CliVersion))
            .MaxBy(g => g.Max(r => r.Attempt.Sent));
        if (latestGroup is null) return null;
        var runs = LatestRevision(latestGroup);
        var setups = runs.GroupBy(Setup).ToArray();
        var unresolved = 100 - setups.Average(g => g.Average(r => BenchmarkLeaderboardEngine.RunScorePct(r)!.Value));
        var status = setups.Length < 2 ? "Falta otra configuración para comparar."
            : runs.All(r => r.Passed == true && BenchmarkLeaderboardEngine.RunScorePct(r) == 100) ? "Todas pasaron. La tarea no distinguió las configuraciones."
            : setups.Min(g => g.Count()) < 3 ? "Muestra inicial." : "Tres o más corridas por configuración.";
        var attempt = runs[0].Attempt;
        return $"{attempt.Provider} · {attempt.ComparisonPlan} · {Percent(unresolved)} de criterios sin resolver " +
            $"({runs.Length} {(runs.Length == 1 ? "corrida" : "corridas")}, {setups.Length} {(setups.Length == 1 ? "configuración" : "configuraciones")}). {status}";
    }

    // The public ranking can contain imported and other-account scores. Form the
    // local population before applying either the repetition cutoff or common tasks.
    internal static DecisionSection[] ForResults(IEnumerable<BenchmarkRun> filtered, Func<BenchmarkRun, bool> current,
        int minimum, bool commonOnly)
    {
        var catalog = BenchmarkCatalog.Tasks.ToLookup(t => t.Id, StringComparer.OrdinalIgnoreCase);
        var groups = filtered.Where(r => Rated(r) && current(r) && ProviderKindExtensions.TryParseName(r.Attempt.Provider, out _))
            .GroupBy(r => new DecisionScope(ProviderKindExtensions.FromTag(r.Attempt.Provider),
                r.Attempt.Pool, r.Attempt.ComparisonPlan, r.AccountKey!));
        return groups.SelectMany(g => Sections(g, g.Key,
                id => catalog[id].FirstOrDefault()?.Category ?? "Otras tareas", minimum, commonOnly))
            .OrderByDescending(s => s.Tasks.Values.Max(rows => rows.Max(r => r.Attempt.Sent))).ToArray();
    }

    internal static DecisionSection[] Sections(IEnumerable<BenchmarkRun> history, DecisionScope scope,
        Func<string, string> category, int minimum = 1, bool commonOnly = false)
    {
        var runs = history.Where(r => r.BelongsTo(scope.Account) && r.Attempt.IsProvider(scope.Provider)
            && r.Attempt.Pool == scope.Pool && r.MatchesPlan(scope.Plan) && Rated(r));
        var sections = new List<DecisionSection>();
        foreach (var group in runs.GroupBy(r => (Category: category(r.Task),
                     Mode: r.Attempt.ExecutionMode ?? "", Cli: r.Attempt.CliVersion ?? "")))
        {
            var tasks = group.GroupBy(r => r.Task).SelectMany(LatestRevision)
                .GroupBy(r => (r.Task, Config: Setup(r))).Where(g => g.Count() >= minimum)
                .SelectMany(g => g).GroupBy(r => r.Task).OrderByDescending(g => g.Max(r => r.Attempt.Sent))
                .ToDictionary(g => g.Key, g => g.ToArray());
            if (commonOnly)
            {
                var configurations = tasks.Values.SelectMany(r => r).Select(Setup).Distinct().Count();
                if (configurations < 2) continue;
                tasks = tasks.Where(pair => pair.Value.Select(Setup).Distinct().Count() == configurations)
                    .ToDictionary(pair => pair.Key, pair => pair.Value);
            }
            if (tasks.Count > 0)
                sections.Add(new(scope, group.Key.Category, group.Key.Mode, group.Key.Cli, tasks));
        }
        return sections.ToArray();
    }

    internal static DecisionComparison Compare(IReadOnlyDictionary<string, BenchmarkRun[]> tasks, string? task)
    {
        var populations = tasks.Where(t => task is null || t.Key == task)
            .Select(t => (Name: t.Key, Runs: t.Value.ToLookup(Setup))).ToArray();
        var configs = populations.SelectMany(t => t.Runs.Select(g => g.Key)).Distinct().ToArray();
        var shared = populations.Where(t => t.Runs.Count == configs.Length).ToArray();
        if (shared.Length == 0) return new([], [], []);
        var rows = configs.Select(config =>
        {
            var samples = shared.Select(t => t.Runs[config].ToArray()).ToArray();
            return new DecisionRow(config, samples[0][0].Attempt.NormalizedSkills,
                samples.Sum(s => s.Length), samples.Min(s => s.Length),
                samples.Average(s => s.Average(r => BenchmarkLeaderboardEngine.RunScorePct(r)!.Value)),
                Meter(samples, false), Meter(samples, true));
        }).ToArray();
        var changes = new List<DecisionChange>();
        foreach (var g in rows.GroupBy(r => (r.Config.Model, r.Config.Bundle)))
        {
            var ordered = g.Where(r => EffortRank(r.Config.Effort) < 8).OrderBy(r => EffortRank(r.Config.Effort)).ToArray();
            for (var i = 1; i < ordered.Length; i++) changes.Add(new(ordered[i - 1], ordered[i], false));
        }
        foreach (var g in rows.GroupBy(r => (r.Config.Model, r.Config.Effort)))
            if (g.FirstOrDefault(r => r.Config.Bundle == null) is { } baseline)
                foreach (var withSkills in g.Where(r => r.Config.Bundle != null))
                    changes.Add(new(baseline, withSkills, true));
        return new(shared.Select(t => t.Name).ToArray(), rows, changes.ToArray());
    }

    private static DecisionMeter Meter(BenchmarkRun[][] tasks, bool weekly)
    {
        // Score and consumption use exactly the same attempts. Equal task weights
        // prevent a repeatedly executed easy task from dominating the category.
        var samples = tasks.Select(t => t.Select(r => (Run: r, Drop: r.Attempt.Measurement(weekly).ObservedDrop))
            .Where(p => p.Drop.HasValue).ToArray()).ToArray();
        int n = samples.Sum(s => s.Length), least = samples.Min(s => s.Length);
        if (least == 0) return new(null, null, n, least, false);
        var medians = samples.Select(s => BenchmarkLeaderboardEngine.Median(s.Select(p => p.Drop!.Value))).ToArray();
        var cost = samples.Average(s => s.Average(p => p.Drop!.Value));
        var score = samples.Average(s => s.Average(p => BenchmarkLeaderboardEngine.RunScorePct(p.Run)!.Value));
        return new(medians.Average(), cost > 0 && double.IsFinite(score / cost) ? score / cost : null, n, least, medians.All(v => v > 0));
    }

    internal static DecisionCapacity Capacity(DecisionRow row, DecisionScope scope, QuotaSample? sample, DateTimeOffset now)
    {
        if (sample == null || sample.Provider != scope.Provider || sample.AccountScope != scope.Account
            || (now - sample.At).Duration() > TimeSpan.FromMinutes(1)) return default;
        var plan = BenchmarkCandidate.ObservedPlan(sample, scope.Provider, scope.Pool);
        if (!string.Equals(scope.Plan, plan, StringComparison.OrdinalIgnoreCase)) return default;

        long? Remaining(int minutes, DecisionMeter meter)
        {
            var window = sample.Window(minutes, scope.Pool);
            if (window.Number("usedPercent") is not (>= 0 and <= 100) || window.Date("resetsAt") is not { } reset ||
                reset <= now || reset > now.AddMinutes(minutes + 1) || meter.LeastPerTask < 3 || !meter.PositiveMedians || meter.Typical is not > 0) return null;
            var usage = (decimal)meter.Typical.Value;
            if (usage < 0.000000000000000001m) return null;
            var count = Math.Floor((100m - (decimal)window.Number("usedPercent")!.Value) / usage);
            return count < long.MaxValue ? (long)count : null;
        }
        var shortCount = Remaining(300, row.Short);
        var weekCount = Remaining(10080, row.Week);
        // A present but malformed meter still represents a limit. Do not drop it from the minimum.
        var limits = new QuotaAvailability(sample.Window(300, scope.Pool).ValueKind == System.Text.Json.JsonValueKind.Object,
            sample.Window(10080, scope.Pool).ValueKind == System.Text.Json.JsonValueKind.Object);
        var total = limits.Both ? shortCount is long h && weekCount is long w ? Math.Min(h, w) : (long?)null
            : limits.WeeklyOnly ? weekCount : shortCount;
        return new(shortCount, weekCount, total);
    }
}

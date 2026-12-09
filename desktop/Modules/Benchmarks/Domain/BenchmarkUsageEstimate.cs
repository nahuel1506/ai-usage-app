namespace QuotaLab.Modules.Benchmarks.Domain;

internal readonly record struct BenchmarkUsageEstimate(double? FiveHours, double? Week)
{
    internal static BenchmarkUsageEstimate ForTrial(IEnumerable<BenchmarkRun> history, string task, string? currentDigest, PlannedTrial trial,
        string plan, string? skillsHash, string? account, DateTimeOffset asOf)
    {
        var option = trial.Option;
        if (BenchmarkRun.LocalKey(account) is null || !BenchmarkRun.IsTaskDigest(currentDigest) || string.IsNullOrWhiteSpace(plan)
            || plan.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            || (trial.WithSkills && string.IsNullOrWhiteSpace(skillsHash))) return default;
        var effort = VersusEngine.NormalizeEffortKey(option.EffortRaw);
        var runs = history.Where(run =>
            run.BelongsTo(account) && run.MatchesPlan(plan) &&
            run.Attempt.Ended < asOf && run.Attempt.Ended >= run.Attempt.Sent &&
            run.RunStatus is not (BenchmarkRun.Running or BenchmarkRun.Interrupted) &&
            run.Task.Equals(task, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(run.TaskVersion, currentDigest, StringComparison.OrdinalIgnoreCase) &&
            run.Attempt.IsProvider(option.Provider) &&
            string.Equals(run.Attempt.Pool, option.QuotaPool, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(run.Attempt.Model, option.Model, StringComparison.OrdinalIgnoreCase) &&
            VersusEngine.NormalizeEffortKey(run.Attempt.Effort) == effort &&
            run.Attempt.HasSkills == trial.WithSkills &&
            (!trial.WithSkills || string.Equals(run.Attempt.SkillsHash, skillsHash, StringComparison.OrdinalIgnoreCase)) &&
            BenchmarkLeaderboardEngine.RunScorePct(run).HasValue).ToArray();
        if (runs.Length < 3) return default;

        double? Median(bool weekly)
        {
            var observed = runs.Select(r => r.Attempt)
                .Select(a => a.Measurement(weekly))
                .Where(reading => reading.After < asOf)
                .Select(reading => reading.ObservedDrop)
                .Where(drop => drop.HasValue).Select(drop => drop!.Value).ToArray();
            if (observed.Length < 3) return null;
            // An unchanged rounded counter does not imply that the next trial is free.
            var median = BenchmarkLeaderboardEngine.Median(observed);
            return median > 0 ? median : null;
        }
        return new(Median(false), Median(true));
    }
}

// Only the issued forecast is persisted. Its training snapshot stays in memory.
internal sealed record BenchmarkForecastBasis(IEnumerable<BenchmarkRun> History, string Digest, PlannedTrial Trial)
{
    internal BenchmarkForecast? Issue(string task, BenchmarkCandidate attempt, string? account)
    {
        var opt = Trial.Option;
        if (!attempt.IsProvider(opt.Provider) || attempt.Pool != opt.QuotaPool || attempt.Model != opt.Model
            || VersusEngine.NormalizeEffortKey(attempt.Effort) != VersusEngine.NormalizeEffortKey(opt.EffortRaw)
            || Trial.WithSkills != attempt.HasSkills) return null;
        var estimate = BenchmarkUsageEstimate.ForTrial(History, task, Digest, Trial, attempt.ComparisonPlan,
            attempt.SkillsHash, account, attempt.Sent);
        return estimate == default ? null : new(Digest, attempt.Sent, estimate.FiveHours, estimate.Week);
    }
}

internal sealed record BenchmarkForecast(string Digest, DateTimeOffset IssuedAt, double? FiveHours, double? Week)
{
    internal static (double Predicted, double Actual)? Compare(BenchmarkRun run, bool weekly)
    {
        if (run.Forecast is not { } prediction || !run.BelongsTo(run.AccountKey) ||
            !BenchmarkRun.IsTaskDigest(prediction.Digest) ||
            !string.Equals(prediction.Digest, run.TaskVersion, StringComparison.OrdinalIgnoreCase) ||
            run.RunStatus is BenchmarkRun.Running or BenchmarkRun.Interrupted ||
            prediction.IssuedAt != run.Attempt.Sent || run.Attempt.Ended <= prediction.IssuedAt) return null;
        var reading = run.Attempt.Measurement(weekly);
        var predicted = weekly ? prediction.Week : prediction.FiveHours;
        return predicted is > 0 and <= 100 && reading.ObservedDrop is { } actual
            ? (predicted.Value, actual) : null;
    }

    internal static (int Count, double MeanAbsoluteError)? Error(IEnumerable<BenchmarkRun> runs, bool weekly)
    {
        var count = 0;
        double sum = 0;
        foreach (var run in runs)
            if (Compare(run, weekly) is { } check)
            {
                count++;
                sum += Math.Abs(check.Actual - check.Predicted);
            }
        return count > 0 ? (count, sum / count) : null;
    }
}

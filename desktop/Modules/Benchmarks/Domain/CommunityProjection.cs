using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal static class CommunityProjection
{
    // Capture the entire token. IsValid must see any private suffix instead of
    // accepting the numeric prefix of a custom build as a public release.
    private static readonly Regex Version = new(@"(?:\A|\s)v?([0-9]+\.[0-9]+\.[0-9]+\S*)",
        RegexOptions.NonBacktracking);

    internal static CommunitySelection Prepare(IEnumerable<BenchmarkRun> history, string source,
        IReadOnlyDictionary<ProviderKind, string?> accounts)
    {
        var candidates = new List<BenchmarkRun>();
        var excluded = new Dictionary<string, int>();
        void Skip(string why) => excluded[why] = excluded.GetValueOrDefault(why) + 1;
        foreach (var run in history)
        {
            if (run.Origin != BenchmarkRun.Suite) continue;
            if (!ProviderKindExtensions.TryParseName(run.Attempt.Provider, out var kind)
                || !accounts.TryGetValue(kind, out var account) || !run.BelongsTo(account))
            {
                Skip("Perfil distinto o sin verificar");
                continue;
            }
            candidates.Add(run);
        }

        var entries = new List<CommunityEntry>();
        var ids = new HashSet<string>();
        foreach (var pool in candidates.GroupBy(r => (r.Attempt.Provider, r.Attempt.Pool)))
        {
            // Include other local attempts even when their scores are ineligible. A concurrent
            // failed or private run can still consume the same allowance.
            var usage = new ActivityIndex(pool);
            foreach (var run in pool)
            {
                if (run.Protocol is null)
                {
                    Skip("Sin protocolo de evaluación registrado");
                    continue;
                }
                if (!run.Protocol.AuditClean)
                {
                    Skip("Integridad sin confirmar");
                    continue;
                }
                var row = ConvertRun(run, source, usage);
                if (row is null || !CommunityRanking.IsValid(row))
                {
                    Skip("Tarea, resultado o configuración no compatibles");
                    continue;
                }
                if (!ids.Add(row.Id)) { Skip("Corrida duplicada"); continue; }
                entries.Add(row);
            }
        }
        return new([.. entries], excluded);
    }

    private static CommunityEntry? ConvertRun(BenchmarkRun run, string source, ActivityIndex activity)
    {
        var a = run.Attempt;
        var protocol = run.Protocol!;
        if (run.Passed is not { } passed || string.IsNullOrWhiteSpace(run.RunId)
            || run.RunStatus is not (null or "" or "Tiempo agotado") || run.RunStatus == "Tiempo agotado" && passed
            || run.Evaluation is not { } evaluation || !BenchmarkRun.IsTaskDigest(run.TaskVersion)
            || a.Ended <= a.Sent || a.HasSkills != (protocol.SkillsDigest is not null)
            || a.HasSkills && (string.IsNullOrEmpty(a.SkillsHash)
                || !protocol.SkillsDigest!.StartsWith(a.SkillsHash, StringComparison.OrdinalIgnoreCase))) return null;
        var method = evaluation.Method switch
        {
            "Nativo · tests ocultos" or "Nativo · tiempo agotado" => "native",
            "Terminal-Bench · Docker" => "harbor-docker",
            "Terminal-Bench · entrega" => "harbor-submission",
            _ => ""
        };
        var mode = a.ExecutionMode?.ToLowerInvariant() switch
        {
            "agéntico" or "agentic" => "agent",
            "one-shot" => "one-shot",
            _ => ""
        };
        var binary = method.StartsWith("harbor-", StringComparison.Ordinal)
            && evaluation.Total is null && evaluation.Completed is null;
        var effort = NormalizeEffortKey(a.Effort);
        if (CommunityRanking.PublicModel(a.Provider, a.Pool, protocol.Variant, effort) is not { } model) return null;
        var (plan, kind) = Plan(a);
        var context = new CommunityContext(run.Task, run.TaskVersion!, protocol.Version, a.Provider, a.Pool,
            plan, kind, Version.Match(a.CliVersion ?? "").Groups[1].Value, mode, method, binary ? 1 : evaluation.Total ?? 0,
            protocol.TimeoutSeconds, protocol.SkillsDigest);
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"quotalab.v1:{source}:{run.RunId}")));
        return new(id, source, context, model, effort, protocol.Variant,
            binary ? (passed ? 1 : 0) : evaluation.Completed ?? -1, passed, a.DurationMs,
            Reading(a, false, kind, activity), Reading(a, true, kind, activity));
    }

    private static (string Name, string Kind) Plan(BenchmarkCandidate attempt)
    {
        static string Key(string? raw) => (raw ?? "").Trim().ToLowerInvariant()
            .Replace(" ", "").Replace("-", "").Replace("_", "").Replace("×", "x");
        var observed = Key(attempt.Plan);
        if (CommunityRanking.KnownPlan(observed)) return (observed, "observed");
        var declared = Key(attempt.DeclaredPlan);
        if (CommunityRanking.KnownPlan(declared)) return (declared, "declared");
        return (observed switch { "solosemanal" => "weekly", "5h+semanal" => "both", _ => "unknown" }, "unknown");
    }

    private static CommunityReading Reading(BenchmarkCandidate attempt, bool weekly, string planKind, ActivityIndex activity)
    {
        var input = attempt.Measurement(weekly);
        if (input.ObservedDrop is { } value)
        {
            if (activity.Shared(input.Before!.Value, input.After!.Value)) return new("shared", null);
            // A cached pre-run balance can include unrelated usage even if it spans the attempt.
            if (attempt.Sent - input.Before.Value > TimeSpan.FromMinutes(1) ||
                input.After.Value - attempt.Ended > TimeSpan.FromMinutes(1)) return new("partial", null);
            return planKind == "unknown" ? new("unverified", null) : new("observed", value);
        }
        return new(input.Status switch
        {
            "shared" or "combined" => "shared",
            "reset" or "split" or "discontinuity" => "reset",
            "partial" => "partial",
            "unverified" => "unverified",
            _ => "unavailable"
        }, null);
    }

    // Count intersections with [before, after) in O(log n). A complete reading includes its own attempt.
    private sealed class ActivityIndex
    {
        private readonly long[] starts;
        private readonly long[] ends;

        public ActivityIndex(IEnumerable<BenchmarkRun> runs)
        {
            var times = runs.Select(r => (Start: r.Attempt.Sent.UtcTicks,
                End: r.RunStatus == BenchmarkRun.Running ? long.MaxValue : r.Attempt.Ended.UtcTicks))
                .Where(t => t.End > t.Start).ToArray();
            starts = times.Select(t => t.Start).Order().ToArray();
            ends = times.Select(t => t.End).Order().ToArray();
        }

        internal bool Shared(DateTimeOffset before, DateTimeOffset after) =>
            CountBefore(starts, after.UtcTicks) - CountBefore(ends, before.UtcTicks + 1) > 1;

        private static int CountBefore(long[] ordered, long limit)
        {
            int left = 0, right = ordered.Length;
            while (left < right)
            {
                var mid = (left + right) / 2;
                if (ordered[mid] < limit) left = mid + 1;
                else right = mid;
            }
            return left;
        }
    }
}

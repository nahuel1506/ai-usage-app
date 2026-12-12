using QuotaLab.Core.Config;
using System.Text.RegularExpressions;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal sealed record CommunitySelection(CommunityEntry[] Entries, IReadOnlyDictionary<string, int> Excluded);
internal sealed record CommunityMeter(double? Typical, int Sources, int Count);
internal sealed record CommunityRow(string Model, string Effort, string Variant, int Sources, int Runs,
    double Score, double TimeMs, CommunityMeter Short, CommunityMeter Week);
internal sealed record CommunityGroup(CommunityContext Context, CommunityRow[] Rows);

internal static class CommunityRanking
{
    // User overrides may contain private task names. Only the shipped catalog is public.
    private static readonly Lazy<HashSet<string>> Tasks = new(() =>
        AppConfig.FindBundledFile("config", "benchmarks.json") is { } path
            ? BenchmarkCatalog.ParseCatalogFile(path).Where(t => t.CanRunIsolated && !t.IsCustom && t.DigestKey is not null)
                .Select(t => t.Id).ToHashSet(StringComparer.Ordinal)
            : new(StringComparer.Ordinal));
    private static readonly Regex TaskId = new(
        @"\A(?:native|terminal-bench@[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3})/[a-z0-9]+(?:-[a-z0-9]+)*\z",
        RegexOptions.NonBacktracking);
    private static readonly Regex CliVersion = new(
        @"\A[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,8}(?:-(?:alpha|beta|rc)(?:\.?[0-9]{1,6})?)?\z",
        RegexOptions.NonBacktracking);

    // Never copy provider labels or arbitrary model aliases into a public file. Keep this
    // vocabulary aligned with the executable IDs, not with user-editable price matchers.
    internal static string? PublicModel(string provider, string pool, string? variant, string effort)
    {
        if (variant is not { Length: > 0 and <= 64 }) return null;
        if (provider == "Antigravity")
        {
            var split = variant.LastIndexOf('-');
            if (split > 0 && variant[(split + 1)..] is "minimal" or "low" or "medium" or "high" or "xhigh" or "max")
            {
                if (variant[(split + 1)..] != effort) return null;
                variant = variant[..split];
            }
            else if (effort != "unspecified") return null;
        }

        return (provider, pool) switch
        {
            ("Codex", "codex") => variant switch
            {
                "gpt-6.2-sol" or "gpt-6.2-astra" or "gpt-6.1-sol" or "gpt-6.1-terra" or
                "gpt-6-sol" or "gpt-6-astra" or "gpt-6-terra" or "gpt-6-luna" or
                "gpt-5.6-sol" or "gpt-5.6-luna" or "gpt-5.3-codex" or "gpt-5.2-codex" or
                "gpt-5.1-codex" or "gpt-5-codex" => FormatGpt(variant),
                "gpt-5" or "gpt-5.1" or "gpt-5.2" or "gpt-5.3" or "gpt-5.4" => variant.ToUpperInvariant(),
                _ => null
            },
            ("Antigravity", "gemini") => variant switch
            {
                "gemini-4-neon" => "Gemini 4 Neon",
                "gemini-4-argon" => "Gemini 4 Argon",
                "gemini-4-carbon" => "Gemini 4 Carbon",
                "gemini-4-hydrogen" => "Gemini 4 Hydrogen",
                "gemini-3.8-flash" => "Gemini 3.8 Flash",
                "gemini-3.1-pro" => "Gemini 3.1 Pro",
                "gemini-2.5-pro" => "Gemini 2.5 Pro",
                _ => null
            },
            ("Antigravity", "claude_gpt") when variant == "gpt-oss-120b" => "GPT-OSS 120B",
            ("ClaudeCode", "claude") or ("Antigravity", "claude_gpt") => variant switch
            {
                "claude-opus-5-5" => "Claude Opus 5.5",
                "claude-sonnet-5-5" => "Claude Sonnet 5.5",
                "claude-opus-4-6" => "Claude Opus 4.6",
                "claude-sonnet-4-6" => "Claude Sonnet 4.6",
                "claude-opus-4-5" => "Claude Opus 4.5",
                "claude-sonnet-4-5" => "Claude Sonnet 4.5",
                "claude-haiku-4-5" => "Claude Haiku 4.5",
                _ => null
            },
            _ => null
        };

        static string FormatGpt(string id)
        {
            var family = id.LastIndexOf('-') + 1;
            return id[..family].ToUpperInvariant() + char.ToUpperInvariant(id[family]) + id[(family + 1)..];
        }
    }

    internal static bool KnownPlan(string plan) => plan is "free" or "go" or "plus" or "pro" or "prolite"
        or "pro100" or "prostandard" or "pro200" or "team" or "business" or "enterprise" or "edu"
        or "max" or "max5x" or "max20x" or "ultra" or "googleaipro" or "googleaiultra" or "googleaiplus";

    private static bool Hex(string? value, int length) =>
        value?.Length == length && value.All(char.IsAsciiHexDigitLower) && value.Any(c => c != '0');

    private static bool ValidReading(CommunityReading? value, bool comparable) => value switch
    {
        { Status: "observed", Drop: >= 0 and <= 100 } => comparable,
        { Status: "unavailable" or "reset" or "shared" or "partial" or "unverified", Drop: null } => true,
        _ => false
    };

    internal static bool IsValid(CommunityEntry? entry, bool requireCatalog = true)
    {
        if (entry?.Context is not { } c || !Hex(entry.Id, 64) || !Hex(entry.Source, 32) ||
            c.Task is not { Length: > 0 and <= 128 } || !TaskId.IsMatch(c.Task)
            // The community v1 format carries counts only. Never publish validity as quality.
            || BenchmarkRun.IsOptimizationTask(c.Task)
            || requireCatalog && !Tasks.Value.Contains(c.Task) || !BenchmarkRun.IsTaskDigest(c.Version)
            || !c.Version.StartsWith("sha256:", StringComparison.Ordinal) || !Hex(c.Version[7..], 64)
            || !Hex(c.Protocol, 64) || c.Skills is not null && !Hex(c.Skills, 64)) return false;

        var known = c.PlanKind is "observed" or "declared";
        if (!(known ? KnownPlan(c.Plan) : c.PlanKind == "unknown" && c.Plan is "unknown" or "weekly" or "both"))
            return false;

        var methodMatches = c.Task.StartsWith("native/", StringComparison.Ordinal)
            ? c is { Method: "native", Mode: "agent" } && (!entry.Passed || entry.Completed == c.Total)
            : c is { Provider: "Codex", Method: "harbor-docker", Mode: "agent" }
                or { Provider: "Antigravity", Method: "harbor-submission", Mode: "one-shot" };
        return methodMatches
            && c.TimeoutSeconds is >= 0 and <= 604800
            && c.Total is >= 1 and <= 100000 && entry.Completed >= 0 && entry.Completed <= c.Total
            && entry.DurationMs is > 0 and <= 604800000
            && entry.Effort is "unspecified" or "none" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max" or "ultra"
            && CliVersion.IsMatch(c.Cli ?? "")
            && PublicModel(c.Provider, c.Pool, entry.Variant, entry.Effort) is { } model && entry.Model == model
            && ValidReading(entry.Short, known) && ValidReading(entry.Week, known);
    }

    // A contributor gets one vote per configuration, even if it submitted many files or retries.
    internal static CommunityGroup[] Build(IEnumerable<CommunityEntry> entries) =>
        entries.GroupBy(e => e.Context).Select(context =>
        {
            var rows = context.GroupBy(e => (e.Model, e.Effort, e.Variant)).Select(config =>
            {
                var sources = config.GroupBy(e => e.Source).ToArray();
                var score = sources.Average(s => s.Average(e => 100d * e.Completed / context.Key.Total));
                var duration = BenchmarkLeaderboardEngine.Median(sources.Select(s =>
                    BenchmarkLeaderboardEngine.Median(s.Select(e => (double)e.DurationMs))));
                return new CommunityRow(config.Key.Model, config.Key.Effort, config.Key.Variant,
                    sources.Length, config.Count(), score, duration, Meter(sources, false), Meter(sources, true));
            }).OrderByDescending(r => r.Score).ThenByDescending(r => r.Sources)
                .ThenBy(r => r.Model, StringComparer.Ordinal).ThenBy(r => r.Effort, StringComparer.Ordinal)
                .ThenBy(r => r.Variant, StringComparer.Ordinal).ToArray();
            return new CommunityGroup(context.Key, rows);
        }).OrderByDescending(group => group.Rows.Length).ThenByDescending(group => group.Rows.Sum(r => r.Runs))
            .ThenBy(g => g.Context.Task, StringComparer.Ordinal).ToArray();

    private static CommunityMeter Meter(IEnumerable<IGrouping<string, CommunityEntry>> sources, bool weekly)
    {
        var medians = new List<double>();
        var count = 0;
        foreach (var source in sources)
        {
            var drops = source.Select(entry => weekly ? entry.Week : entry.Short)
                .Where(r => r.Status == "observed" && r.Drop.HasValue).Select(r => r.Drop!.Value).ToArray();
            if (drops.Length == 0) continue;
            count += drops.Length;
            medians.Add(BenchmarkLeaderboardEngine.Median(drops));
        }
        return new(medians.Count == 0 ? null : BenchmarkLeaderboardEngine.Median(medians), medians.Count, count);
    }
}

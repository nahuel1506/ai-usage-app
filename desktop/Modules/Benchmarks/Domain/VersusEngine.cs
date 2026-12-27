using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal sealed record VersusOption(
    string Key,
    ProviderKind Provider,
    string FamilyKey,
    string FamilyLabel,
    string Model,
    string EffortRaw,
    string EffortLabel,
    string? VariantId = null,
    string? Pool = null,
    bool PriceOnly = false)
{
    internal string QuotaPool => Provider.ModelPool(Model, Pool) ?? ProviderKindExtensions.UnknownPool;
}

internal enum BenchmarkSkillMode { Without, With, Compare }

internal sealed record PlannedTrial(VersusOption Option, int Slot, int Round, bool WithSkills);

internal sealed record VersusRaceSummary(string BatchId, BenchmarkRun[] Runs);

internal static class VersusEngine
{
    internal static readonly string[] SlotLetters = ["A", "B", "C", "D", "E", "F"];

    internal static PlannedTrial[] BuildSchedule(IReadOnlyList<(VersusOption Option, BenchmarkSkillMode SkillMode)> slots, int rounds)
    {
        var schedule = new List<PlannedTrial>();
        for (var round = 1; round <= rounds; round++)
        {
            for (var step = 0; step < slots.Count; step++)
            {
                var slot = (step + round - 1) % slots.Count;
                var (option, mode) = slots[slot];
                var withSkills = mode == BenchmarkSkillMode.With
                    || mode == BenchmarkSkillMode.Compare && (round + slot) % 2 == 0;
                schedule.Add(new PlannedTrial(option, slot, round, withSkills));
                if (mode == BenchmarkSkillMode.Compare)
                    schedule.Add(new PlannedTrial(option, slot, round, !withSkills));
            }
        }
        return schedule.ToArray();
    }

    private static (string Label, int Order) FamilyGroup(string model) => ModelFamilies.Identify(model) switch
    {
        ModelFamily.Gemini or ModelFamily.Orchestrator => ("Gemini", 0),
        ModelFamily.Claude => ("Claude", 1),
        ModelFamily.OpenAI => ("GPT", 2),
        _ => ("Otros", 3),
    };

    internal static string ShortTaskName(string taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId)) return "—";
        var idx = taskId.IndexOf('/');
        return idx >= 0 && idx + 1 < taskId.Length ? taskId[(idx + 1)..] : taskId;
    }

    internal static VersusOption[] CollectOptions(
        IReadOnlyDictionary<ProviderKind, JsonElement> analyticsByProvider,
        IReadOnlyList<BenchmarkRun> benchmarkRuns,
        IReadOnlyDictionary<ProviderKind, BenchmarkModelOption[]>? liveCatalogs = null)
    {
        var map = new Dictionary<string, VersusOption>(StringComparer.OrdinalIgnoreCase);
        var catalogOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var nextCatalogRank = 0;

        void Add(ProviderKind provider, string model, string effortRaw, string? variantId = null, string? pool = null, bool priceOnly = false)
        {
            if (string.IsNullOrWhiteSpace(model) || model is "—" or "Sin identificar") return;
            var normEffort = NormalizeEffortKey(effortRaw);
            var key = $"{provider}|{model}|{normEffort}";
            if (!map.TryGetValue(key, out var existing))
            {
                var effortDisp = EffortLabel(normEffort);
                var family = FamilyGroup(model).Label;
                var familyKey = $"{provider}|{family}";
                var familyLabel = $"{provider.DisplayName()} · {family}";
                map[key] = new VersusOption(key, provider, familyKey, familyLabel, model, normEffort, effortDisp, variantId, pool, priceOnly);
            }
            else if (existing.VariantId is null && variantId is not null)
            {
                map[key] = existing with { VariantId = variantId, Pool = pool ?? existing.Pool, PriceOnly = priceOnly };
            }
        }

        // 1. Live provider catalogs first (ensures runnable VariantId, Pool & curated newest-first model order)
        if (liveCatalogs is not null)
        {
            foreach (var (kind, catalog) in liveCatalogs)
            {
                foreach (var m in catalog)
                {
                    var rankKey = $"{kind}|{m.Label}";
                    if (!catalogOrder.ContainsKey(rankKey))
                        catalogOrder[rankKey] = nextCatalogRank++;
                    foreach (var eff in m.Efforts)
                        Add(kind, m.Label, eff.Id, eff.Variant, m.Pool, m.Source == "pricing");
                }
            }
        }

        // 2. Recorded benchmarks
        foreach (var run in benchmarkRuns)
        {
            if (!ProviderKindExtensions.TryParseName(run.Attempt.Provider, out var kind)) continue;
            Add(kind, run.Attempt.Model, run.Attempt.Effort, pool: run.Attempt.Pool);
        }

        // 3. Live analytics (30d covers 7d and 24h)
        foreach (var (kind, analytics) in analyticsByProvider)
        {
            var period = analytics.Get("periods").Get("30d");
            foreach (var row in period.Rows("byModelEffort"))
            {
                var model = row.Text("model");
                var effort = row.Text("effort") ?? "unspecified";
                if (!string.IsNullOrWhiteSpace(model)) Add(kind, model, effort);
            }
        }

        return map.Values
            .OrderBy(o => o.Provider)
            .ThenBy(o => FamilyGroup(o.Model).Order)
            .ThenBy(o => catalogOrder.TryGetValue($"{o.Provider}|{o.Model}", out var rank) ? rank : int.MaxValue)
            .ThenBy(o => o.Model, TextOrder)
            .ThenBy(o => EffortOrder(o.EffortRaw) ?? 99)
            .ToArray();
    }

    /// <summary>
    /// Groups concrete Versus races (by explicit BatchId, or by clustering legacy Versus runs
    /// of the same task started within 8 minutes of each other).
    /// </summary>
    internal static VersusRaceSummary[] CollectRaces(IReadOnlyList<BenchmarkRun> allBenchmarks)
    {
        var races = new List<VersusRaceSummary>();

        // 1. Explicit BatchId runs
        foreach (var g in allBenchmarks.Where(r => !string.IsNullOrWhiteSpace(r.BatchId)).GroupBy(r => r.BatchId!))
        {
            var ordered = g.OrderBy(r => r.Attempt.Sent).ToArray();
            races.Add(new VersusRaceSummary(g.Key, ordered));
        }

        // 2. Legacy runs without BatchId (cluster Versus runs of same task within 8 minutes)
        var legacy = allBenchmarks
            .Where(r => string.IsNullOrWhiteSpace(r.BatchId) && string.Equals(r.Attempt.Scope, "Versus", StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Attempt.Sent)
            .ToList();

        var clusters = new List<List<BenchmarkRun>>();
        foreach (var run in legacy)
        {
            var match = clusters.LastOrDefault(c =>
                string.Equals(c[0].Task, run.Task, StringComparison.OrdinalIgnoreCase) &&
                (run.Attempt.Sent - c[^1].Attempt.Sent).Duration() <= TimeSpan.FromMinutes(8));
            if (match is not null) match.Add(run);
            else clusters.Add([run]);
        }

        for (var i = 0; i < clusters.Count; i++)
        {
            var arr = clusters[i].ToArray();
            var first = arr[0];
            var batchId = $"legacy-{first.Attempt.Sent.ToUnixTimeSeconds()}-{i}";
            races.Add(new VersusRaceSummary(batchId, arr));
        }

        return races.OrderByDescending(r => r.Runs[0].Attempt.Sent).ToArray();
    }
}

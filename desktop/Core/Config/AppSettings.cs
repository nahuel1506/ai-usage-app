using System.IO;
using System.Text.Json;
using AIUsage.Core.Models;

namespace AIUsage.Core.Config;

/// <summary>
/// Persists lightweight user preferences (theme choice and monthly subscription fees per provider/plan)
/// atomically in %LOCALAPPDATA%\AIUsageIntelligence\settings.json with corrupt-file resilience.
/// </summary>
internal static class AppSettings
{
    private static readonly object Sync = new();
    internal static readonly string FilePath = Path.Combine(AppConfig.Current.DataDir, "settings.json");

    internal sealed class State
    {
        public bool? DarkTheme { get; set; }
        public string? CodexExecutablePath { get; set; }
        public Dictionary<string, double> MonthlyPlanPrices { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal static double DefaultMonthlyUsd(ProviderKind provider, string? rawPlan, bool weeklyOnly)
    {
        var plans = AppConfig.Current.Plans;
        if (provider == ProviderKind.Antigravity)
            return weeklyOnly ? plans.AntigravityWeeklyOnlyUsd : plans.AntigravityPaidUsd;
        var norm = (rawPlan ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
        if (!string.IsNullOrEmpty(norm) && plans.CodexMonthlyUsd.TryGetValue(norm, out var mapped))
            return mapped;
        return plans.CodexDefaultUsd;
    }

    internal static State Load()
    {
        lock (Sync)
        {
            var state = new State();
            try
            {
                if (!File.Exists(FilePath)) return state;
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return state;

                if (root.TryGetProperty("DarkTheme", out var dark) && dark.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    state.DarkTheme = dark.GetBoolean();
                if (root.TryGetProperty("CodexExecutablePath", out var codexBin) && codexBin.ValueKind == JsonValueKind.String)
                {
                    var trimmed = codexBin.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(trimmed)) state.CodexExecutablePath = trimmed;
                }
                if (root.TryGetProperty("CodexMonthlyUsd", out var codex) && codex.TryGetDouble(out var cv) && double.IsFinite(cv) && cv >= 0)
                    state.MonthlyPlanPrices["Codex"] = cv;
                if (root.TryGetProperty("AntigravityMonthlyUsd", out var ag) && ag.TryGetDouble(out var av) && double.IsFinite(av) && av >= 0)
                    state.MonthlyPlanPrices["Antigravity"] = av;
                if (root.TryGetProperty("PlanPrices", out var map) && map.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in map.EnumerateObject())
                        if (prop.Value.TryGetDouble(out var pv) && double.IsFinite(pv) && pv >= 0)
                            state.MonthlyPlanPrices[prop.Name] = pv;
                }
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
            return state;
        }
    }

    internal static void SaveTheme(bool dark)
    {
        lock (Sync)
        {
            var current = Load();
            current.DarkTheme = dark;
            WriteLocked(current);
        }
    }

    internal static void SaveCodexExecutablePath(string? path)
    {
        lock (Sync)
        {
            var current = Load();
            current.CodexExecutablePath = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
            WriteLocked(current);
        }
    }

    internal static void SaveMonthlyPlanPrices(IReadOnlyDictionary<string, double> prices)
    {
        lock (Sync)
        {
            var current = Load();
            current.MonthlyPlanPrices.Clear();
            foreach (var kv in prices)
                if (double.IsFinite(kv.Value) && kv.Value >= 0)
                    current.MonthlyPlanPrices[kv.Key] = kv.Value;
            WriteLocked(current);
        }
    }

    private static void WriteLocked(State state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var payload = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (state.DarkTheme.HasValue) payload["DarkTheme"] = state.DarkTheme.Value;
            if (!string.IsNullOrWhiteSpace(state.CodexExecutablePath)) payload["CodexExecutablePath"] = state.CodexExecutablePath;
            if (state.MonthlyPlanPrices.TryGetValue("Codex", out var cv)) payload["CodexMonthlyUsd"] = cv;
            if (state.MonthlyPlanPrices.TryGetValue("Antigravity", out var av)) payload["AntigravityMonthlyUsd"] = av;
            var specific = state.MonthlyPlanPrices
                .Where(kv => kv.Key is not ("Codex" or "Antigravity"))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            if (specific.Count > 0) payload["PlanPrices"] = specific;
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(payload));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

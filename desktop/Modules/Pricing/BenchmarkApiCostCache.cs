using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Modules.Pricing;

/// <summary>
/// Persistent disk cache (<c>%LOCALAPPDATA%\QuotaLab\benchmark-api-costs.json</c>) for per-run
/// API-equivalent benchmark costs. Automatically invalidates whenever bundled/override
/// <c>config/pricing.json</c> or synced <c>pricing-cache.json</c> changes on disk.
/// </summary>
internal static class BenchmarkApiCostCache
{
    private const int SchemaVersion = 1;
    private const int MaxCachedEntries = 2500;

    private sealed record CachedEntry(
        string InputKey,
        bool HasCost,
        double Low,
        double High,
        long UpdatedUtcTicks);

    private sealed record CachePayload(
        int Version,
        string PricingFingerprint,
        Dictionary<string, CachedEntry> Entries);

    private static readonly object SyncRoot = new();
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private static bool loaded;
    private static string? loadedPath;
    private static long loadedFileTicks;
    private static string loadedFingerprint = "";
    private static Dictionary<string, CachedEntry> entries = new(StringComparer.Ordinal);

    internal static string CacheFilePath => Path.Combine(AppConfig.Current.DataDir, "benchmark-api-costs.json");

    internal static string ComputePricingFingerprint()
    {
        var sb = new StringBuilder(256);
        sb.Append("v").Append(SchemaVersion);

        AppendFileStamp(sb, AppConfig.FindBundledFile("config", "pricing.json"));
        AppendFileStamp(sb, Path.Combine(AppConfig.Current.DataDir, "config", "pricing.json"));

        var envCfgDir = Environment.GetEnvironmentVariable("QUOTALAB_CONFIG_DIR")
            ?? Environment.GetEnvironmentVariable("AIUSAGE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(envCfgDir))
            AppendFileStamp(sb, Path.Combine(Environment.ExpandEnvironmentVariables(envCfgDir.Trim()), "pricing.json"));

        AppendFileStamp(sb, Path.Combine(AppConfig.Current.DataDir, "pricing-cache.json"));

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }

    internal static string ComputeRunInputKey(BenchmarkRun run, BenchmarkTokenUsage? tokens)
    {
        var a = run.Attempt;
        var sentMs = a.Sent.ToUnixTimeMilliseconds();
        return tokens is null
            ? string.Create(CultureInfo.InvariantCulture, $"v1|{a.Model}|{a.Provider}|{a.Calls}|{sentMs}|null")
            : string.Create(CultureInfo.InvariantCulture,
                $"v1|{a.Model}|{a.Provider}|{a.Calls}|{sentMs}|{tokens.Input}:{tokens.CacheRead}:{tokens.CacheWrite}:{tokens.Output}");
    }

    internal static (BenchmarkApiCost?[] Results, List<int> MissingIndices) ReadBatch(
        string pricingFingerprint,
        IReadOnlyList<(string? RunId, string InputKey)> items)
    {
        var results = new BenchmarkApiCost?[items.Count];
        var missing = new List<int>();

        lock (SyncRoot)
        {
            EnsureLoadedLocked(pricingFingerprint);
            for (var i = 0; i < items.Count; i++)
            {
                var (runId, inputKey) = items[i];
                if (!string.IsNullOrWhiteSpace(runId)
                    && entries.TryGetValue(runId, out var cached)
                    && string.Equals(cached.InputKey, inputKey, StringComparison.Ordinal))
                {
                    results[i] = cached.HasCost ? new BenchmarkApiCost(cached.Low, cached.High) : null;
                }
                else
                {
                    missing.Add(i);
                }
            }
        }

        return (results, missing);
    }

    internal static void WriteBatch(
        string pricingFingerprint,
        IReadOnlyList<(string? RunId, string InputKey, BenchmarkApiCost? Cost)> computed)
    {
        if (computed.Count == 0) return;

        lock (SyncRoot)
        {
            EnsureLoadedLocked(pricingFingerprint);
            var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
            var changed = false;

            foreach (var (runId, inputKey, cost) in computed)
            {
                if (string.IsNullOrWhiteSpace(runId)) continue;
                entries[runId] = new CachedEntry(
                    inputKey,
                    cost is not null,
                    cost?.Low ?? 0,
                    cost?.High ?? 0,
                    nowTicks);
                changed = true;
            }

            if (!changed) return;

            if (entries.Count > MaxCachedEntries)
            {
                var keep = entries
                    .OrderByDescending(kv => kv.Value.UpdatedUtcTicks)
                    .Take(MaxCachedEntries)
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
                entries = keep;
            }

            PersistLocked(pricingFingerprint);
        }
    }

    private static void EnsureLoadedLocked(string pricingFingerprint)
    {
        var path = CacheFilePath;
        var currentTicks = GetWriteTicks(path);

        if (!loaded || !string.Equals(loadedPath, path, StringComparison.OrdinalIgnoreCase) || loadedFileTicks != currentTicks)
        {
            loaded = true;
            loadedPath = path;
            loadedFileTicks = currentTicks;
            loadedFingerprint = "";
            entries = new Dictionary<string, CachedEntry>(StringComparer.Ordinal);

            if (currentTicks > 0)
            {
                try
                {
                    var raw = File.ReadAllText(path, Encoding.UTF8);
                    var payload = JsonSerializer.Deserialize<CachePayload>(raw, JsonOpts);
                    if (payload is { Version: SchemaVersion }
                        && string.Equals(payload.PricingFingerprint, pricingFingerprint, StringComparison.Ordinal)
                        && payload.Entries is not null)
                    {
                        loadedFingerprint = payload.PricingFingerprint;
                        entries = new Dictionary<string, CachedEntry>(payload.Entries, StringComparer.Ordinal);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // Corrupted or locked cache file: recompute cleanly without blocking the UI.
                }
            }
        }

        if (!string.Equals(loadedFingerprint, pricingFingerprint, StringComparison.Ordinal))
        {
            loadedFingerprint = pricingFingerprint;
            entries.Clear();
        }
    }

    private static void PersistLocked(string pricingFingerprint)
    {
        var path = CacheFilePath;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var payload = new CachePayload(SchemaVersion, pricingFingerprint, entries);
            var json = JsonSerializer.Serialize(payload, JsonOpts);
            var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
            loadedPath = path;
            loadedFileTicks = GetWriteTicks(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort persistence: never fail pricing calculation if disk write is temporarily blocked.
        }
    }

    private static void AppendFileStamp(StringBuilder sb, string? path)
    {
        sb.Append('|');
        if (string.IsNullOrWhiteSpace(path))
        {
            sb.Append("none");
            return;
        }
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                sb.Append("missing");
                return;
            }
            sb.Append(info.LastWriteTimeUtc.Ticks).Append(':').Append(info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sb.Append("err");
        }
    }

    private static long GetWriteTicks(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}

using System.IO;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Modules.Benchmarks.Storage;

internal static class ModelCatalogStore
{
    // Persist only technical ids. A price entry does not imply access and a missed
    // refresh does not make a previously seen model new again.
    internal static string? Record(ProviderKind provider, string? accountScope, BenchmarkModelOption[] options)
    {
        var visible = options.Where(m => m.Source != "pricing").ToArray();
        if (visible.Length == 0) return null;
        var fingerprint = string.IsNullOrEmpty(accountScope) ? "local" :
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(accountScope)))[..16];
        var directory = Path.Combine(AppConfig.Current.DataDir, "config", "models");
        var path = Path.Combine(directory, $"{provider}-{fingerprint}.json");
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            string[]? previous = null;
            if (File.Exists(path))
            {
                try { previous = JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)); }
                catch (JsonException) { /* Rebuild a damaged reference silently. */ }
            }
            var ids = new HashSet<string>(previous ?? [], StringComparer.OrdinalIgnoreCase);
            var additions = visible.Where(m => ids.Add(m.Id)).ToArray();
            if (additions.Length == 0) return null;
            Directory.CreateDirectory(directory);
            File.WriteAllText(temp, JsonSerializer.Serialize(ids));
            File.Move(temp, path, overwrite: true);
            return previous is { Length: > 0 } ? ModelCatalog.DescribeNew(provider, additions) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return null; // Discovery must still work when the data directory is read-only.
        }
    }
}

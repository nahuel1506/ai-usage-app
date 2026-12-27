using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal static class ModelCatalog
{
    // Both the task runner and the project lab pass these arguments to a CLI.
    private static bool Valid(string? value) => value is { Length: > 0 and <= 80 }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

    // Null means an incomplete read. Only an explicit empty array clears the selector.
    internal static BenchmarkModelOption[]? Parse(JsonElement root)
    {
        var models = root.Get("models");
        if (models.ValueKind != JsonValueKind.Array) return null;
        if (models.GetArrayLength() == 0) return [];
        var result = new List<BenchmarkModelOption>();
        var rows = models.EnumerateArray().Where(m => Valid(m.Text("id")))
            .GroupBy(m => m.Text("id")!, StringComparer.OrdinalIgnoreCase);
        foreach (var group in rows)
        {
            // A local entry takes precedence over all tariff-based guesses for this id.
            var observed = group.Where(m => m.Text("source") != "pricing").ToArray();
            var candidates = observed.Length > 0 ? observed : group.ToArray();
            var model = candidates[0];
            var efforts = candidates.SelectMany(m => m.Rows("efforts"))
                .Select(e => new BenchmarkEffortOption(e.Text("id") ?? "default", e.Text("variant") ?? ""))
                .Where(e => Valid(e.Variant) && Valid(e.Id))
                .DistinctBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToArray();
            if (efforts.Length == 0) continue;
            var label = model.Text("label")?.Trim();
            if (string.IsNullOrWhiteSpace(label) || label.Length > 120 || label.Any(char.IsControl)) label = group.Key;
            result.Add(new(group.Key, label, model.Text("pool"), efforts, model.Text("source")));
        }
        if (result.Count == 0) return null;

        // Selectors and old runs use the visible name as a key. Keep distinct
        // deployments selectable even when a provider gives them the same name.
        var duplicates = result.GroupBy(m => m.Label, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids = result.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return result.Select(m => duplicates.Contains(m.Label) || ids.Contains(m.Label) && !m.Label.Equals(m.Id, StringComparison.OrdinalIgnoreCase)
            ? m with { Label = m.Id } : m).ToArray();
    }

    internal static string DescribeNames(IEnumerable<BenchmarkModelOption> models) =>
        Core.Formatting.Formatters.ShortList(models.Select(m => m.Label).ToArray());

    internal static string? DescribeNew(ProviderKind provider, IReadOnlyList<BenchmarkModelOption> added)
    {
        if (added.Count == 0) return null;
        var title = added.Count == 1 ? "Modelo nuevo" : "Modelos nuevos";
        var origin = added.All(m => m.Source == "local") ? "el historial de "
            : added.All(m => m.Source == "configured") ? "la configuración de "
            : added.Any(m => m.Source is "configured" or "local") ? "los datos locales de " : "el catálogo de ";
        return $"{title} en {origin}{provider.DisplayName()} · {DescribeNames(added)}";
    }
}

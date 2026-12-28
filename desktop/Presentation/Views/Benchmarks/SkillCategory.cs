using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

// Organize the full catalog once. Searching for one member must not change its category.
internal sealed record SkillCategory(string Source, string Name, SkillOption[] Skills)
{
    private const string Unsorted = "Sin categorizar";
    internal string Label => $"{Source} · {Name}";

    internal bool Matches(SkillOption skill, string query) =>
        Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        skill.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        skill.FilePath.Contains(query, StringComparison.OrdinalIgnoreCase);

    internal static string? Conflict(IEnumerable<SkillOption> selected) =>
        selected.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Select(s => s.ContentHash).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())?.Key;

    internal static IEnumerable<SkillCategory> From(IEnumerable<SkillOption> catalog)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        foreach (var source in catalog.GroupBy(s => s.SourceLabel, comparer))
        {
            var folders = source.Key + " · ";
            string? Folder(SkillOption skill) => string.IsNullOrWhiteSpace(skill.Group) || comparer.Equals(skill.Group, source.Key)
                ? null : skill.Group.StartsWith(folders, StringComparison.OrdinalIgnoreCase) ? skill.Group[folders.Length..] : skill.Group;

            var families = source.Where(s => Folder(s) == null).Select(s => s.Name).Distinct(comparer)
                .GroupBy(Prefix, comparer).Where(g => g.Key.Length > 0 && g.Count() > 1)
                .Select(g => g.Key).ToHashSet(comparer);
            string Category(SkillOption skill)
            {
                if (Folder(skill) is { } folder) return folder;
                var prefix = Prefix(skill.Name);
                return families.Contains(prefix) ? prefix.ToUpperInvariant() : Unsorted;
            }

            foreach (var group in source.GroupBy(Category, comparer).OrderBy(g => g.Key == Unsorted)
                         .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
                yield return new(source.Key, group.Key, group.ToArray());
        }
    }

    private static string Prefix(string name)
    {
        var split = name.IndexOfAny(['-', '_']);
        return split >= 2 && split < name.Length - 1 ? name[..split] : "";
    }
}

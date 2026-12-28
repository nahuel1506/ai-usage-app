using System.IO;
using System.Text.RegularExpressions;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal sealed record LabRuleSet(string Name, string[] Rules, string Source = "");

internal sealed record LabRules
{
    public string[] Common { get; init; } = [];
    public string[] Project { get; init; } = [];
    public LabRuleSet[] Templates { get; init; } = [];
    public LabRuleSet[] OtherProjects { get; init; } = [];

    internal static string FolderKey(string source) => string.IsNullOrWhiteSpace(source)
        ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Trim()));

    // Keep the original spelling of the first occurrence, including code and meaningful spacing.
    internal static string Key(string text) =>
        Regex.Replace(text.Trim(), @"\s+", " ").TrimEnd('.').TrimEnd().ToUpperInvariant();

    internal static string[] Unique(IEnumerable<string> rules, IEnumerable<string>? excluded = null)
    {
        var seen = excluded?.Select(Key).ToHashSet() ?? [];
        var result = new List<string>();
        foreach (var row in rules)
        foreach (var line in row.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var text = Regex.Replace(line, @"^(?:[-•*]\s+)+", "");
            var key = Key(text);
            if (key.Length > 0 && seen.Add(key)) result.Add(text);
        }
        return [.. result];
    }

    internal static IEnumerable<(string Title, string[] Lines)> Sections(string source, string[] common, string[] project)
    {
        var shared = Unique(common);
        if (shared.Length > 0) yield return ("Reglas para todos los proyectos", shared);

        var local = Unique(project, shared);
        if (local.Length == 0) yield break;
        var name = Path.GetFileName(FolderKey(source));
        yield return (name.Length > 0 ? "Reglas de " + name : "Reglas del proyecto", local);
    }

    internal static string Compose(string source, string[] common, string[] project, string prompt)
    {
        var rules = Sections(source, common, project)
            .Select(part => part.Title + "\n• " + string.Join("\n• ", part.Lines));
        var instructions = string.Join("\n\n", rules);
        return instructions.Length == 0 ? prompt : instructions + "\n\nConsigna\n" + prompt;
    }
}

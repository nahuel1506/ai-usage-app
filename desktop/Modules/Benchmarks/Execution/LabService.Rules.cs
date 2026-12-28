using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Modules.Benchmarks.Execution;

internal sealed partial class LabService
{
    private sealed record RuleFile(string[] Common, Dictionary<string, string[]> Projects, Dictionary<string, string[]> Templates);

    private static readonly Lock RuleLock = new();
    private static readonly JsonSerializerOptions RuleJson = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private string RulesPath => Path.Combine(root, "rules.json");

    private RuleFile ReadRules()
    {
        CheckStoragePath(root);
        try
        {
            if ((File.GetAttributes(RulesPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("El archivo de reglas no puede ser un enlace.");
            var file = JsonSerializer.Deserialize<RuleFile>(File.ReadAllBytes(RulesPath), RuleJson);
            static bool Invalid(string[]? rules) => rules is null || rules.Any(string.IsNullOrWhiteSpace);
            if (file is null || Invalid(file.Common) ||
                file.Projects.Any(p => !Path.IsPathFullyQualified(p.Key) || LabRules.FolderKey(p.Key) != p.Key || Invalid(p.Value)) ||
                file.Templates.Any(t => LabRules.Key(t.Key).Length == 0 || Invalid(t.Value) || t.Value.Length == 0) ||
                file.Templates.Keys.Select(LabRules.Key).Distinct().Count() != file.Templates.Count)
                throw new JsonException();
            return file with { Projects = new(file.Projects, StringComparer.OrdinalIgnoreCase) };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new([], new(StringComparer.OrdinalIgnoreCase), []);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        {
            throw new InvalidDataException("No se pudieron leer las reglas guardadas. Revisá rules.json. El archivo se conservó.", ex);
        }
    }

    internal LabRules Rules(string source)
    {
        var file = ReadRules();
        var folder = LabRules.FolderKey(source);
        return new()
        {
            Common = file.Common,
            Project = LabRules.Unique(file.Projects.GetValueOrDefault(folder, []), file.Common),
            Templates = file.Templates.Select(t => new LabRuleSet(t.Key, t.Value)).ToArray(),
            OtherProjects = file.Projects
                .Where(p => !p.Key.Equals(folder, StringComparison.OrdinalIgnoreCase))
                .Select(p => new LabRuleSet(Path.GetFileName(p.Key), LabRules.Unique(p.Value, file.Common), p.Key))
                .Where(p => p.Rules.Length > 0).ToArray()
        };
    }

    private void UpdateRules(string source, Func<RuleFile, RuleFile> update)
    {
        if (!string.IsNullOrWhiteSpace(source)) Protect(root, LabRules.FolderKey(source));
        lock (RuleLock)
        {
            var next = update(ReadRules());
            Directory.CreateDirectory(root);
            Write(RulesPath, next);
        }
    }

    internal void SaveCommonRules(string source, IEnumerable<string> rules) =>
        UpdateRules(source, file => file with { Common = LabRules.Unique(rules) });

    internal void SaveProjectRules(string source, IEnumerable<string> rules)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new InvalidOperationException("Elegí la carpeta del proyecto.");
        var folder = LabRules.FolderKey(source);
        UpdateRules(folder, file =>
        {
            var local = LabRules.Unique(rules, file.Common);
            if (local.Length == 0) file.Projects.Remove(folder);
            else file.Projects[folder] = local;
            return file;
        });
    }

    private static void AddTemplate(Dictionary<string, string[]> templates, string name, IEnumerable<string> rules)
    {
        var key = LabRules.Key(name);
        if (key.Length == 0 || templates.Keys.Any(n => LabRules.Key(n) == key))
            throw new InvalidOperationException("Elegí un nombre único para la plantilla.");
        var entries = LabRules.Unique(rules);
        if (entries.Length == 0) throw new InvalidOperationException("Escribí al menos una regla.");
        templates.Add(name.Trim(), entries);
    }

    internal void SaveRuleTemplate(string source, string name, IEnumerable<string> rules) =>
        UpdateRules(source, file =>
        {
            AddTemplate(file.Templates, name, rules);
            return file;
        });

    // Editing, renaming and removing templates in Settings is a single local commit.
    internal void SaveRuleSettings(string source, IEnumerable<string> common, IEnumerable<LabRuleSet> templates) =>
        UpdateRules(source, file =>
        {
            var next = new Dictionary<string, string[]>();
            foreach (var t in templates) AddTemplate(next, t.Name, t.Rules);
            return file with { Common = LabRules.Unique(common), Templates = next };
        });
}

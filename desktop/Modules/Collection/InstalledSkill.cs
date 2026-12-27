using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using QuotaLab.Core.Config;

namespace QuotaLab.Modules.Collection;

// The activity log identifies a skill by name, not by a trusted path or a version.
// Resolve only installed documents, on demand, without parsing links or running commands.
internal sealed record InstalledSkill(string Source, string Content, string? Description)
{
    private const int MaxBytes = 256 * 1024;
    private static readonly Regex ValidId = new(@"\A[\p{L}\p{N}](?:[\p{L}\p{N}._-]{0,78}[\p{L}\p{N}_-])?\z");
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static InstalledSkill[] Find(string name)
    {
        var config = AppConfig.Current;
        try
        {
            return Find(name, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                config.ResolveCodexHome(), config.ResolveClaudeHome(), config.ResolveAntigravityHome());
        }
        catch (Exception e) when (Unavailable(e)) { return []; }
    }

    internal static InstalledSkill[] Find(string name, string home, string codex, string claude, string antigravity)
    {
        var parts = name.Split(':');
        if (parts.Length > 2 || parts.Any(p => !ValidId.IsMatch(p))) return [];
        var id = parts[^1];
        var results = new List<InstalledSkill>();
        void Read(string root, string label)
        {
            if (string.IsNullOrEmpty(root) || results.Count >= 12) return;
            try
            {
                var dir = new DirectoryInfo(Path.Combine(root, id));
                if (!LocalDirectory(dir)) return;
                var file = new FileInfo(Path.Combine(dir.FullName, "SKILL.md"));
                if (!file.Exists || file.Length is 0 or > MaxBytes || !Regular(file)) return;
                using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is 0 or > MaxBytes) return;
                var bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                var text = Utf8.GetString(bytes).TrimStart('\uFEFF');
                if (string.IsNullOrWhiteSpace(text) || text.Contains('\0') || results.Any(r => r.Content == text)) return;
                results.Add(new(label, text, Describe(text)));
            }
            catch (Exception e) when (Unavailable(e)) { }
        }

        if (parts.Length == 1)
        {
            if (!string.IsNullOrEmpty(home))
            {
                Read(Path.Combine(home, ".agents", "skills"), "Agentes");
                Read(Path.Combine(home, ".agent", "skills"), "Agente");
                Read(Path.Combine(home, ".gemini", "skills"), "Gemini");
            }
            Read(Path.Combine(codex, "skills"), "Codex");
            Read(Path.Combine(codex, "skills", ".system"), "Codex · Sistema");
            Read(Path.Combine(claude, "skills"), "Claude Code");
            Read(Path.Combine(antigravity, "skills"), "Antigravity");
            Read(Path.Combine(antigravity, "global_skills", "skills"), "Antigravity · Global");
        }
        foreach (var (folder, agent) in new[] { (codex, "Codex"), (claude, "Claude Code") })
        {
            var cache = Path.Combine(folder, "plugins", "cache");
            var versions = from catalog in Children(cache)
                           from plugin in Children(catalog.FullName)
                           where parts.Length == 1 || plugin.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase)
                           from version in Children(plugin.FullName)
                           select (catalog, plugin, version);
            foreach (var (catalog, plugin, version) in versions.Take(512))
                Read(Path.Combine(version.FullName, "skills"), $"{agent} · {catalog.Name}/{plugin.Name} · {version.Name}");
        }
        return results.ToArray();
    }

    private static DirectoryInfo[] Children(string path)
    {
        try
        {
            var dir = new DirectoryInfo(path);
            return LocalDirectory(dir) ? dir.EnumerateDirectories().Where(Regular).Take(128).ToArray() : [];
        }
        catch (Exception e) when (Unavailable(e)) { return []; }
    }

    private static bool Regular(FileSystemInfo item) =>
        (item.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0;

    private static bool LocalDirectory(DirectoryInfo dir)
    {
        if (dir.FullName.StartsWith(@"\\") || new DriveInfo(dir.Root.FullName).DriveType == DriveType.Network) return false;
        // Check parents first so even the existence probe cannot follow a junction.
        var path = new Stack<DirectoryInfo>();
        for (var d = dir; d != null; d = d.Parent) path.Push(d);
        return path.All(d => d.Exists && Regular(d));
    }

    private static bool Unavailable(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    // Read only the plain front matter description. The document itself stays verbatim.
    private static string? Describe(string text)
    {
        using var reader = new StringReader(text);
        if (reader.ReadLine()?.Trim() != "---") return null;
        var description = new StringBuilder();
        var multiline = false;
        while (reader.ReadLine() is { } line)
        {
            if (line.TrimEnd() == "---")
            {
                var value = description.ToString().Trim();
                if (value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0]) value = value[1..^1];
                return value.Length == 0 ? null : value.Length > 240 ? value[..239].TrimEnd() + "…" : value;
            }
            if (line.StartsWith("description:", StringComparison.OrdinalIgnoreCase))
            {
                var value = line["description:".Length..].Trim();
                multiline = value is "" or ">" or ">-" or ">+" or "|" or "|-" or "|+";
                if (!multiline) description.Append(value);
            }
            else if (multiline && line.Length > 0)
            {
                multiline = char.IsWhiteSpace(line[0]);
                if (multiline) description.Append(' ').Append(line.Trim());
            }
        }
        return null;
    }
}

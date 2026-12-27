using System.IO;
using QuotaLab.Core.Config;

namespace QuotaLab.Modules.Collection;

/// <summary>
/// Locates the official Anthropic Claude Code CLI (<c>claude.exe</c> / <c>claude.cmd</c>)
/// and local data home (<c>~/.claude</c> or <c>CLAUDE_CONFIG_DIR</c>) across native installers,
/// npm/pnpm/yarn/bun/volta/nvm/fnm, Scoop/Winget/Chocolatey, VS Code/Cursor/Windsurf extensions,
/// Registry App Paths / Uninstall, running processes, and PATH.
/// </summary>
internal static class ClaudeLocator
{
    /// <summary>
    /// Resolves any user-selected or discovered candidate (<c>claude.exe</c>, <c>claude.cmd</c>,
    /// <c>claude.bat</c>, or folder containing the Claude Code CLI) to a runnable CLI path.
    /// </summary>
    internal static string? ResolveClaudeCliFromCandidate(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        var path = candidate.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path)) return null;

        if (Directory.Exists(path))
        {
            foreach (var rel in new[]
            {
                "claude.exe",
                @"bin\claude.exe",
                @"resources\native-binary\claude.exe",
                "claude.cmd",
                "claude.bat",
            })
            {
                var probe = Path.Combine(path, rel);
                if (File.Exists(probe)) return probe;
            }
            return null;
        }

        if (!File.Exists(path)) return null;
        var name = Path.GetFileName(path);
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return null;

        if (name.Equals("claude.exe", StringComparison.OrdinalIgnoreCase))
        {
            // Avoid selecting the Claude Desktop Electron GUI executable unless it has a bundled CLI binary next to it.
            if (WindowsDiscovery.IsElectronAppDir(dir))
            {
                foreach (var nested in new[]
                {
                    Path.Combine(dir, "resources", "native-binary", "claude.exe"),
                    Path.Combine(dir, "resources", "claude-code", "claude.exe"),
                })
                {
                    if (File.Exists(nested)) return nested;
                }
                return null;
            }
            return path;
        }

        if (name.Equals("claude.cmd", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("claude.bat", StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        // If user picked a .ps1 shim next to claude.cmd/claude.exe, prefer the .exe or .cmd sibling
        if (name.Equals("claude.ps1", StringComparison.OrdinalIgnoreCase))
        {
            var exe = Path.Combine(dir, "claude.exe");
            if (File.Exists(exe)) return exe;
            var cmd = Path.Combine(dir, "claude.cmd");
            if (File.Exists(cmd)) return cmd;
        }

        return null;
    }

    internal static string? FindClaudeCli()
    {
        if (ResolveClaudeCliFromCandidate(AppConfig.Current.ResolveClaudeOverride()) is { } envOverride)
            return envOverride;

        if (ResolveClaudeCliFromCandidate(AppSettings.Load().ClaudeExecutablePath) is { } saved)
            return saved;

        if (WindowsDiscovery.FindFromRunningProcesses(["claude", "claude-code"], ResolveClaudeCliFromCandidate) is { } running)
            return running;

        if (AppConfig.Current.ResolveClaude(requireExists: true) is { } configured &&
            ResolveClaudeCliFromCandidate(configured) is { } validConfigured)
            return validConfigured;

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var candidates = new List<string>
        {
            Path.Combine(profile, ".local", "bin", "claude.exe"),
            Path.Combine(local, "Programs", "claude-code", "claude.exe"),
            Path.Combine(local, "claude-code", "claude.exe"),
            Path.Combine(roaming, "npm", "claude.cmd"),
            Path.Combine(local, "pnpm", "claude.cmd"),
            Path.Combine(local, "Yarn", "bin", "claude.cmd"),
            Path.Combine(profile, ".volta", "bin", "claude.exe"),
            Path.Combine(profile, ".volta", "bin", "claude.cmd"),
            Path.Combine(profile, ".bun", "bin", "claude.exe"),
            Path.Combine(profile, "scoop", "shims", "claude.exe"),
            Path.Combine(profile, "scoop", "shims", "claude.cmd"),
            Path.Combine(local, "Microsoft", "WinGet", "Links", "claude.exe"),
        };

        // Check nvm-windows & fnm active Node installations
        foreach (var nvmVar in new[] { "NVM_SYMLINK", "FNM_MULTISHELL_PATH" })
        {
            var dir = Environment.GetEnvironmentVariable(nvmVar);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                candidates.Add(Path.Combine(dir.Trim(), "claude.exe"));
                candidates.Add(Path.Combine(dir.Trim(), "claude.cmd"));
            }
        }

        foreach (var c in candidates)
        {
            if (ResolveClaudeCliFromCandidate(c) is { } resolved)
                return resolved;
        }

        // Probe additional fixed drives (D:\, E:\, …) and custom Scoop/Chocolatey/Volta/nvm roots
        foreach (var c in WindowsDiscovery.ExpandAcrossDrives(
            @"Program Files\claude-code\claude.exe",
            @"Tools\claude-code\claude.exe",
            @"Dev\claude-code\claude.exe",
            @"scoop\shims\claude.exe",
            @"scoop\shims\claude.cmd",
            @"ProgramData\scoop\shims\claude.exe",
            @"ProgramData\chocolatey\bin\claude.exe",
            @"ProgramData\chocolatey\bin\claude.cmd"))
        {
            if (ResolveClaudeCliFromCandidate(c) is { } resolved)
                return resolved;
        }
        foreach (var pmRoot in WindowsDiscovery.GetPackageManagerRoots())
        {
            foreach (var rel in new[] { @"shims\claude.exe", @"shims\claude.cmd", @"bin\claude.exe", @"bin\claude.cmd", "claude.exe", "claude.cmd" })
            {
                if (ResolveClaudeCliFromCandidate(Path.Combine(pmRoot, rel)) is { } resolved)
                    return resolved;
            }
        }

        if ((FindClaudeHome() is not null || HasDesktopReport(local, roaming)) &&
            FindDesktopCli(local, roaming) is { } desktop) return desktop;

        // Check VS Code / Cursor / Windsurf bundled Claude Code extension binaries
        foreach (var ideFolder in new[] { ".vscode", ".cursor", ".windsurf", ".vscode-insiders" })
        {
            var extRoot = Path.Combine(profile, ideFolder, "extensions");
            if (!Directory.Exists(extRoot)) continue;
            try
            {
                var extDirs = Directory.EnumerateDirectories(extRoot, "anthropic.claude-code-*")
                    .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase);
                foreach (var extDir in extDirs)
                {
                    foreach (var rel in new[] { @"resources\native-binary\claude.exe", @"resources\claude.exe" })
                    {
                        var probe = Path.Combine(extDir, rel);
                        if (File.Exists(probe)) return probe;
                    }
                }
            }
            catch { }
        }

        if (WindowsDiscovery.FindFromRegistry("claude.exe", "Claude Code", ResolveClaudeCliFromCandidate) is { } fromReg)
            return fromReg;

        foreach (var onPath in new[] { "claude.exe", "claude.cmd" })
        {
            if (ResolveClaudeCliFromCandidate(AppConfig.FindOnPath(onPath)) is { } found)
                return found;
        }

        return null;
    }

    private static IEnumerable<string> DesktopRoots(string local, string roaming) =>
        new[]
        {
            Path.Combine(local, "Claude-Data", "claude_pzs8sxrjxfjjc"),
            Path.Combine(local, "Packages", "Claude_pzs8sxrjxfjjc", "LocalCache", "Roaming", "Claude"),
            Path.Combine(roaming, "Claude")
        }.Where(Path.IsPathFullyQualified);

    internal static bool HasDesktopReport(string local, string roaming) =>
        DesktopRoots(local, roaming).Any(root => File.Exists(Path.Combine(root, "plan-usage-history.json")));

    internal static bool HasInstallation(string? home) => HasClaudeData(home) ||
        HasDesktopReport(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    internal static string? FindDesktopCli(string local, string roaming)
    {
        // Desktop can migrate the executable and leave older versions behind.
        Version? newest = null;
        string? result = null;
        foreach (var root in DesktopRoots(local, roaming))
        {
            var code = Path.Combine(root, "claude-code");
            if (!Directory.Exists(code)) continue;
            try
            {
                foreach (var folder in Directory.EnumerateDirectories(code))
                {
                    if (!Version.TryParse(Path.GetFileName(folder), out var version) || version <= newest) continue;
                    if (ResolveClaudeCliFromCandidate(Path.Combine(folder, "claude.exe")) is not { } exe) continue;
                    newest = version;
                    result = exe;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return result;
    }

    internal static string? FindClaudeHome()
    {
        var envVar = Environment.GetEnvironmentVariable(AppConfig.Current.Tools.ClaudeHomeEnvVar);
        if (!string.IsNullOrWhiteSpace(envVar))
        {
            var expanded = Path.GetFullPath(Environment.ExpandEnvironmentVariables(envVar.Trim()));
            if (HasClaudeData(expanded)) return expanded;
        }

        var saved = AppSettings.Load().ClaudeHomePath;
        if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved))
            return Path.GetFullPath(saved);

        var defaultHome = AppConfig.Current.ResolveClaudeHome();
        if (HasClaudeData(defaultHome)) return defaultHome;

        // A plan report alone never makes a directory a writable CLI profile.
        return DesktopRoots(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)).FirstOrDefault(HasClaudeData);
    }

    internal static bool HasClaudeData(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        try
        {
            // Require actual Claude Code credentials or recorded JSONL chats;
            // a standalone settings.json or skills folder does not mean Claude Code is installed.
            if (File.Exists(Path.Combine(dir, ".credentials.json"))) return true;
            var projects = Path.Combine(dir, "projects");
            return Directory.Exists(projects) && Directory.EnumerateFiles(projects, "*.jsonl", SearchOption.AllDirectories).Any();
        }
        catch { return false; }
    }
}

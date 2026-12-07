using System.IO;
using Microsoft.Win32;
using QuotaLab.Core.Config;

namespace QuotaLab.Modules.Collection;

/// <summary>
/// Locates the official Google Antigravity CLI (<c>agy.exe</c>), the Antigravity Desktop IDE,
/// and the local Antigravity data directory (<c>~/.gemini/antigravity</c> or custom overrides)
/// across native installs, Registry App Paths / Uninstall entries, running processes,
/// Scoop/Winget/Chocolatey shims, and PATH.
/// </summary>
internal static class AntigravityLocator
{

    internal static bool IsUsableAgyPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var trimmed = path.Trim();
        return Path.IsPathFullyQualified(trimmed) && File.Exists(trimmed);
    }

    /// <summary>
    /// Resolves any user-selected or discovered candidate (agy.exe, Antigravity.exe IDE binary,
    /// or folder shim) to the real CLI <c>agy.exe</c>.
    /// </summary>
    internal static string? ResolveAgyCliFromCandidate(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        var path = candidate.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path)) return null;

        if (Directory.Exists(path))
        {
            foreach (var rel in new[] { "agy.exe", @"bin\agy.exe", @"resources\agy.exe", @"resources\bin\agy.exe" })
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

        if (name.Equals("agy.exe", StringComparison.OrdinalIgnoreCase))
            return path;

        // If user picked Antigravity.exe (the Desktop IDE), check bundled/adjacent CLI locations.
        foreach (var rel in new[]
        {
            Path.Combine(dir, "agy.exe"),
            Path.Combine(dir, "bin", "agy.exe"),
            Path.Combine(dir, "resources", "agy.exe"),
            Path.Combine(dir, "resources", "bin", "agy.exe"),
            Path.Combine(dir, "resources", "app", "bin", "agy.exe"),
        })
        {
            if (File.Exists(rel)) return rel;
        }

        return null;
    }

    internal static Task<string?> FindAgyCliAsync() => Task.Run(FindAgyCli);

    internal static string? FindAgyCli()
    {
        if (ResolveAgyCliFromCandidate(AppConfig.Current.ResolveAgyOverride()) is { } envOverride)
            return envOverride;

        if (ResolveAgyCliFromCandidate(AppSettings.Load().AgyExecutablePath) is { } saved)
            return saved;

        if (WindowsDiscovery.FindFromRunningProcesses(["agy", "Antigravity", "Antigravity IDE"], ResolveAgyCliFromCandidate) is { } running)
            return running;

        if (AppConfig.Current.ResolveAgy(requireExists: true) is { } configured)
            return configured;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        var extraCandidates = new[]
        {
            Path.Combine(local, "agy", "bin", "agy.exe"),
            Path.Combine(profile, ".local", "bin", "agy.exe"),
            Path.Combine(local, "Programs", "agy", "agy.exe"),
            Path.Combine(local, "Programs", "agy", "bin", "agy.exe"),
            Path.Combine(local, "Programs", "Antigravity", "resources", "bin", "agy.exe"),
            Path.Combine(local, "Programs", "Antigravity", "bin", "agy.exe"),
            Path.Combine(progFiles, "Antigravity", "resources", "bin", "agy.exe"),
            Path.Combine(progFiles, "Antigravity", "bin", "agy.exe"),
            Path.Combine(profile, "scoop", "shims", "agy.exe"),
            Path.Combine(local, "Microsoft", "WinGet", "Links", "agy.exe"),
        };

        foreach (var c in extraCandidates)
        {
            if (File.Exists(c)) return c;
        }

        // Probe additional fixed drives (D:\, E:\, …) and custom Scoop/Chocolatey/Tools roots
        foreach (var c in WindowsDiscovery.ExpandAcrossDrives(
            @"Program Files\Antigravity\resources\bin\agy.exe",
            @"Program Files\Antigravity\bin\agy.exe",
            @"Tools\agy\agy.exe",
            @"Tools\agy\bin\agy.exe",
            @"Dev\agy\agy.exe",
            @"scoop\shims\agy.exe",
            @"ProgramData\scoop\shims\agy.exe",
            @"ProgramData\chocolatey\bin\agy.exe"))
        {
            if (File.Exists(c)) return c;
        }
        foreach (var pmRoot in WindowsDiscovery.GetPackageManagerRoots())
        {
            foreach (var rel in new[] { @"shims\agy.exe", @"bin\agy.exe", "agy.exe" })
            {
                var probe = Path.Combine(pmRoot, rel);
                if (File.Exists(probe)) return probe;
            }
        }

        if (WindowsDiscovery.FindFromRegistry("agy.exe", "Antigravity", ResolveAgyCliFromCandidate) is { } fromReg)
            return fromReg;

        return AppConfig.FindOnPath("agy.exe");
    }

    internal static string? FindDesktop()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        foreach (var name in new[] { "Antigravity", "Antigravity IDE" })
        {
            var exe = name + ".exe";
            var paths = new[]
            {
                Path.Combine(local, "Programs", name, exe),
                Path.Combine(progFiles, name, exe),
                AppConfig.FindOnPath(exe),
            };
            if (Array.Find(paths, File.Exists) is { } path) return path;

            foreach (var process in WindowsDiscovery.SafeGetProcesses(name))
            {
                using (process)
                {
                    if (WindowsDiscovery.TryGetProcessImagePath(process) is { } running && File.Exists(running))
                        return running;
                }
            }
        }

        // Check Registry Uninstall keys for custom installation directories
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var subKeyPath in new[]
            {
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            })
            {
                try
                {
                    using var uninstall = root.OpenSubKey(subKeyPath);
                    if (uninstall is null) continue;
                    foreach (var subName in uninstall.GetSubKeyNames())
                    {
                        try
                        {
                            using var app = uninstall.OpenSubKey(subName);
                            var display = app?.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(display) ||
                                !display.Contains("Antigravity", StringComparison.OrdinalIgnoreCase))
                                continue;
                            var loc = (app?.GetValue("InstallLocation") as string)?.Trim().Trim('"');
                            if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc))
                            {
                                foreach (var exe in new[] { "Antigravity.exe", "Antigravity IDE.exe" })
                                {
                                    var candidate = Path.Combine(loc, exe);
                                    if (File.Exists(candidate)) return candidate;
                                }
                            }
                            var icon = (app?.GetValue("DisplayIcon") as string)?.Split(',')[0].Trim().Trim('"');
                            if (!string.IsNullOrWhiteSpace(icon) && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(icon))
                                return icon;
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        return null;
    }

    internal static string? FindAntigravityHome()
    {
        var envVar = Environment.GetEnvironmentVariable(AppConfig.Current.Tools.AntigravityHomeEnvVar);
        if (!string.IsNullOrWhiteSpace(envVar))
        {
            var expanded = Path.GetFullPath(Environment.ExpandEnvironmentVariables(envVar.Trim()));
            if (HasAntigravityData(expanded)) return expanded;
        }

        var saved = AppSettings.Load().AntigravityHomePath;
        if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved))
            return Path.GetFullPath(saved);

        var defaultHome = AppConfig.Current.ResolveAntigravityHome();
        if (HasAntigravityData(defaultHome)) return defaultHome;

        var roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Antigravity");
        if (HasAntigravityData(roaming)) return roaming;

        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Antigravity");
        if (HasAntigravityData(local)) return local;

        return null;
    }

    internal static bool HasAntigravityData(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        try
        {
            if (File.Exists(Path.Combine(dir, "conversation_summaries.db")) ||
                File.Exists(Path.Combine(dir, "installation_id")))
                return true;
            var convs = Path.Combine(dir, "conversations");
            return Directory.Exists(convs) && Directory.EnumerateFiles(convs, "*.db", SearchOption.TopDirectoryOnly).Any();
        }
        catch { return false; }
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using QuotaLab.Core.Config;

namespace QuotaLab.Modules.Collection;

/// <summary>
/// Locates the native Codex CLI executable (<c>codex.exe</c> speaking <c>app-server</c>) across
/// Microsoft Store / MSIX packages (via native Win32 AppModel, Registry, AppExecutionAlias reparse
/// points, running processes, and PowerShell fallback) as well as standalone, IDE, and npm/pnpm installs.
/// </summary>
internal static class CodexLocator
{
    private const uint InvalidFileAttributes = 0xFFFFFFFF;
    private const uint FileAttributeDirectory = 0x10;
    private const int ErrorAccessDenied = 5;
    private const int ErrorInsufficientBuffer = 122;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FsctlGetReparsePoint = 0x000900A8;
    private const uint IoReparseTagAppExecLink = 0x8000001B;

    private static readonly string[] KnownStoreFamilyNames =
    [
        "OpenAI.Codex_2p2nqsd0c76g0",
        "OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0",
    ];

    private static readonly string[] StoreProcessNames =
    [
        "codex",
        "ChatGPT",
        "chatgpt-desktop",
        "codex-command-runner",
        "codex-windows-sandbox-service",
    ];

    internal static bool IsUsableCodexPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var trimmed = path.Trim();
        if (!Path.IsPathFullyQualified(trimmed)) return false;
        if (File.Exists(trimmed)) return true;

        // Distinguish missing/deleted Store versions (ERROR_FILE_NOT_FOUND / ERROR_PATH_NOT_FOUND)
        // from locked-down WindowsApps ACLs (ERROR_ACCESS_DENIED).
        var attrs = GetFileAttributesW(trimmed);
        if (attrs != InvalidFileAttributes)
            return (attrs & FileAttributeDirectory) == 0;

        var err = Marshal.GetLastWin32Error();
        return err == ErrorAccessDenied &&
               trimmed.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) &&
               trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves any candidate file (CLI binary, Electron Desktop Codex.exe/ChatGPT.exe,
    /// WindowsApps AppExecutionAlias reparse point, or npm/pnpm codex.cmd shim) to the real CLI <c>codex.exe</c>.
    /// </summary>
    internal static string? ResolveCodexCliFromCandidate(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        var path = candidate.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path)) return null;

        // Unwrap WindowsApps AppExecutionAlias reparse points (e.g. chatgpt-desktop.exe, codex-core-command-runner.exe).
        if (TryReadAppExecLinkTarget(path) is { } aliasTarget &&
            !aliasTarget.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            if (ResolveCodexCliFromCandidate(aliasTarget) is { } fromAlias)
                return fromAlias;
        }

        var dir = Path.GetDirectoryName(path);
        var name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return null;

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var nested in new[]
            {
                Path.Combine(dir, "resources", "codex.exe"),
                Path.Combine(dir, "app", "resources", "codex.exe"),
                Path.Combine(dir, "resources", "bin", "codex.exe"),
                Path.Combine(dir, "bin", "codex.exe"),
                Path.Combine(dir, "codex.exe"),
            })
            {
                if (!nested.Equals(path, StringComparison.OrdinalIgnoreCase) && IsUsableCodexPath(nested))
                    return nested;
            }

            if (ExtractWindowsAppsPackageRoot(path) is { } pkgRoot &&
                FindCodexInPackageRoot(pkgRoot) is { } fromPkg)
                return fromPkg;

            if (path.EndsWith(@"\app\Codex.exe", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(@"\app\ChatGPT.exe", StringComparison.OrdinalIgnoreCase))
            {
                var appxCli = Path.Combine(dir, "resources", "codex.exe");
                if (IsUsableCodexPath(appxCli)) return appxCli;
                return null;
            }

            // Never return an Electron GUI executable (ChatGPT.exe, or Codex.exe next to app.asar/icudtl.dat).
            if (!name.Equals("codex.exe", StringComparison.OrdinalIgnoreCase))
                return null;
            if (WindowsDiscovery.IsElectronAppDir(dir))
                return null;

            return IsUsableCodexPath(path) ? path : null;
        }

        if (name.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            var target = arch == "arm64" ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";
            if (FindCodexInNpmRoot(dir, arch, target) is { } direct) return direct;

            try
            {
                if (File.Exists(path))
                {
                    var text = File.ReadAllText(path);
                    foreach (Match match in Regex.Matches(text, @"[""']([^""']*node_modules[^""']*)[""']", RegexOptions.IgnoreCase))
                    {
                        var raw = match.Groups[1].Value
                            .Replace("%dp0%", dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                            .Replace("%~dp0", dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                            .Replace("$basedir", dir, StringComparison.OrdinalIgnoreCase)
                            .Replace('/', Path.DirectorySeparatorChar);
                        raw = Environment.ExpandEnvironmentVariables(raw);
                        var resolved = Path.IsPathRooted(raw) ? raw : Path.GetFullPath(Path.Combine(dir, raw));
                        var idx = resolved.IndexOf("node_modules", StringComparison.OrdinalIgnoreCase);
                        if (idx >= 0)
                        {
                            var parentOfNodeModules = resolved[..idx].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                            if (FindCodexInNpmRoot(parentOfNodeModules, arch, target) is { } fromShim)
                                return fromShim;
                        }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
        }

        return null;
    }

    internal static string? FindCodexHome()
    {
        var envVar = Environment.GetEnvironmentVariable(AppConfig.Current.Tools.CodexHomeEnvVar);
        if (!string.IsNullOrWhiteSpace(envVar))
        {
            var expanded = Path.GetFullPath(Environment.ExpandEnvironmentVariables(envVar.Trim()));
            if (HasCodexData(expanded)) return expanded;
        }

        var saved = AppSettings.Load().CodexHomePath;
        if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved))
            return Path.GetFullPath(saved);

        var defaultHome = AppConfig.Current.ResolveCodexHome();
        if (HasCodexData(defaultHome)) return defaultHome;

        var roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".codex");
        if (HasCodexData(roaming)) return roaming;

        // Check MSIX/Store LocalCache packages in case a Store build writes under virtualized LocalCache
        var packagesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        if (Directory.Exists(packagesRoot))
        {
            foreach (var family in KnownStoreFamilyNames)
            {
                var pkg = Path.Combine(packagesRoot, family);
                foreach (var rel in new[] { @"LocalCache\Roaming\.codex", @"LocalCache\Local\.codex", @"LocalState\.codex" })
                {
                    var candidate = Path.Combine(pkg, rel);
                    if (HasCodexData(candidate)) return candidate;
                }
            }
        }

        return null;
    }

    internal static bool HasCodexData(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        try
        {
            if (File.Exists(Path.Combine(dir, "auth.json"))) return true;
            var sessions = Path.Combine(dir, "sessions");
            if (Directory.Exists(sessions) && Directory.EnumerateFiles(sessions, "rollout-*", SearchOption.AllDirectories).Any())
                return true;
            var archived = Path.Combine(dir, "archived_sessions");
            return Directory.Exists(archived) && Directory.EnumerateFiles(archived, "rollout-*", SearchOption.AllDirectories).Any();
        }
        catch { return false; }
    }

    internal static async Task<string?> FindCodexAsync()
    {
        if (ResolveCodexCliFromCandidate(AppConfig.Current.ResolveCodexOverride()) is { } envOverride)
            return envOverride;

        if (ResolveCodexCliFromCandidate(AppSettings.Load().CodexExecutablePath) is { } savedPath)
            return savedPath;

        if (FindFromRunningProcesses() is { } running)
            return running;

        if (FindFromWin32AppModel() is { } win32Store)
            return win32Store;

        if (FindFromAppxRegistry() is { } regStore)
            return regStore;

        if (FindFromWindowsAppsAliases() is { } aliasStore)
            return aliasStore;

        if (await FindFromPowerShellAppxAsync().ConfigureAwait(false) is { } psStore)
            return psStore;

        return FindStandaloneCodex();
    }

    private static string? FindFromRunningProcesses()
    {
        var appxName = AppConfig.Current.Tools.CodexAppxPackageName;
        string? fallback = null;
        foreach (var procName in StoreProcessNames)
        {
            Process[] list;
            try { list = Process.GetProcessesByName(procName); }
            catch (Win32Exception) { continue; }
            catch (InvalidOperationException) { continue; }

            foreach (var process in list)
            {
                using (process)
                {
                    var rawPath = WindowsDiscovery.TryGetProcessImagePath(process, fallbackToMainModule: true);
                    var resolved = ResolveCodexCliFromCandidate(rawPath);
                    if (resolved is null) continue;
                    if (resolved.Contains($@"\WindowsApps\{appxName}_", StringComparison.OrdinalIgnoreCase))
                        return resolved;
                    fallback ??= resolved;
                }
            }
        }
        return fallback;
    }

    private static string? FindFromWin32AppModel()
    {
        var families = new HashSet<string>(KnownStoreFamilyNames, StringComparer.OrdinalIgnoreCase);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var parent in new[]
        {
            Path.Combine(local, "Packages"),
            Path.Combine(local, "Microsoft", "WindowsApps"),
        })
        {
            if (!Directory.Exists(parent)) continue;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(parent))
                {
                    var folder = Path.GetFileName(dir);
                    if (IsRelevantStorePackageName(folder) && folder.Contains('_'))
                        families.Add(folder);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        var roots = new List<(string FullName, string RootPath)>();
        foreach (var family in families)
        {
            foreach (var fullName in GetPackageFullNamesByFamily(family))
            {
                if (!IsRelevantStorePackageName(fullName)) continue;
                if (GetPackagePathByFullName(fullName) is { } root)
                    roots.Add((fullName, root));
            }
        }
        return PickCodexFromPackageRoots(roots);
    }

    private static string? FindFromAppxRegistry()
    {
        var roots = new List<(string FullName, string RootPath)>();
        ReadAppModelPackagesFromKey(Registry.CurrentUser,
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages",
            "PackageRootFolder", isManifestPath: false, roots);
        ReadAppModelPackagesFromKey(Registry.LocalMachine,
            @"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages",
            "PackageRootFolder", isManifestPath: false, roots);
        ReadAppModelPackagesFromKey(Registry.LocalMachine,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications",
            "Path", isManifestPath: true, roots);
        ReadStateRepositoryPackages(roots);
        return PickCodexFromPackageRoots(roots);
    }

    private static void ReadStateRepositoryPackages(List<(string FullName, string RootPath)> output)
    {
        try
        {
            using var dataKey = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModel\StateRepository\Cache\Package\Data");
            if (dataKey is null) return;
            foreach (var id in dataKey.GetSubKeyNames())
            {
                try
                {
                    using var entry = dataKey.OpenSubKey(id);
                    var fullName = entry?.GetValue("PackageFullName") as string;
                    if (!IsRelevantStorePackageName(fullName)) continue;
                    var location = entry?.GetValue("InstalledLocation") as string;
                    if (!string.IsNullOrWhiteSpace(location) && Path.IsPathFullyQualified(location))
                        output.Add((fullName!, location));
                }
                catch (System.Security.SecurityException) { }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    private static void ReadAppModelPackagesFromKey(
        RegistryKey hive,
        string subKeyPath,
        string valueName,
        bool isManifestPath,
        List<(string FullName, string RootPath)> output)
    {
        try
        {
            using var rootKey = hive.OpenSubKey(subKeyPath);
            if (rootKey is null) return;
            foreach (var pkgName in rootKey.GetSubKeyNames())
            {
                if (!IsRelevantStorePackageName(pkgName)) continue;
                try
                {
                    using var pkgKey = rootKey.OpenSubKey(pkgName);
                    var raw = pkgKey?.GetValue(valueName) as string;
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var folder = isManifestPath ? Path.GetDirectoryName(raw) : raw;
                    if (!string.IsNullOrWhiteSpace(folder) && Path.IsPathFullyQualified(folder))
                        output.Add((pkgName, folder));
                }
                catch (System.Security.SecurityException) { }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    private static string? FindFromWindowsAppsAliases()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var aliasesDir = Path.Combine(local, "Microsoft", "WindowsApps");
        if (!Directory.Exists(aliasesDir)) return null;

        var candidates = new List<string>();
        foreach (var fileName in new[]
        {
            "codex.exe",
            "codex-core-command-runner.exe",
            "codex-chrome-native-host.exe",
            "chatgpt-desktop.exe",
        })
        {
            candidates.Add(Path.Combine(aliasesDir, fileName));
        }

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(aliasesDir))
            {
                var name = Path.GetFileName(dir);
                if (!IsRelevantStorePackageName(name)) continue;
                try
                {
                    foreach (var exe in Directory.EnumerateFiles(dir, "*.exe"))
                        candidates.Add(exe);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        foreach (var alias in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ResolveCodexCliFromCandidate(alias) is { } found)
                return found;
        }
        return null;
    }

    private static async Task<string?> FindFromPowerShellAppxAsync()
    {
        var appxName = AppConfig.Current.Tools.CodexAppxPackageName;
        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(powershell)) return null;

        try
        {
            var query = new ProcessStartInfo(powershell)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            query.ArgumentList.Add("-NoProfile");
            query.ArgumentList.Add("-NonInteractive");
            query.ArgumentList.Add("-Command");
            var safePkg = appxName.Replace("'", "''");
            query.ArgumentList.Add(
                $"$pkgs = @(); " +
                $"$pkgs += @(Get-AppxPackage -Name '{safePkg}' -ErrorAction SilentlyContinue | Sort-Object Version -Descending); " +
                "$pkgs += @(Get-AppxPackage -ErrorAction SilentlyContinue | Where-Object { ($_.Name -like '*OpenAI*' -or $_.Name -like '*Codex*' -or $_.Name -like '*ChatGPT*') -and $_.Name -notlike '*Runtime*' } | Sort-Object Version -Descending); " +
                "$seen = @{}; " +
                "foreach ($p in $pkgs) { " +
                "  if ($p -and $p.InstallLocation -and -not $seen[$p.InstallLocation]) { " +
                "    $seen[$p.InstallLocation] = $true; " +
                "    Write-Output ($p.PackageFullName + '|' + $p.InstallLocation) " +
                "  } " +
                "}");
            using var process = Process.Start(query);
            if (process is null) return null;

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
                await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
                var roots = new List<(string FullName, string RootPath)>();
                foreach (var rawLine in (await stdoutTask.ConfigureAwait(false)).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var line = rawLine.Trim();
                    var sep = line.IndexOf('|');
                    if (sep <= 0 || sep >= line.Length - 1) continue;
                    var fullName = line[..sep].Trim();
                    var rootPath = line[(sep + 1)..].Trim();
                    if (Path.IsPathFullyQualified(rootPath))
                        roots.Add((fullName, rootPath));
                }
                return PickCodexFromPackageRoots(roots);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (Win32Exception) { }
        catch (InvalidOperationException) { }
        return null;
    }

    private static string? PickCodexFromPackageRoots(IEnumerable<(string FullName, string RootPath)> candidates)
    {
        var appxName = AppConfig.Current.Tools.CodexAppxPackageName;
        var ordered = candidates
            .Where(item => !string.IsNullOrWhiteSpace(item.RootPath) && Path.IsPathFullyQualified(item.RootPath))
            .DistinctBy(item => item.RootPath, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(item => item.FullName.StartsWith(appxName + "_", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(item => item.FullName.Contains("Codex", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(item => ParsePackageVersion(item.FullName))
            .ThenByDescending(item => item.FullName, StringComparer.OrdinalIgnoreCase);

        string? restrictedFallback = null;
        foreach (var (fullName, rootPath) in ordered)
        {
            if (FindCodexInPackageRoot(rootPath) is { } found)
                return found;

            if (restrictedFallback is null &&
                (fullName.StartsWith(appxName + "_", StringComparison.OrdinalIgnoreCase) ||
                 fullName.StartsWith("OpenAI.ChatGPT-Desktop_", StringComparison.OrdinalIgnoreCase)))
            {
                var assumed = Path.Combine(rootPath, "app", "resources", "codex.exe");
                if (IsUsableCodexPath(assumed))
                    restrictedFallback = assumed;
            }
        }
        return restrictedFallback;
    }

    private static string? FindCodexInPackageRoot(string packageRoot)
    {
        if (string.IsNullOrWhiteSpace(packageRoot) || !Path.IsPathFullyQualified(packageRoot))
            return null;

        foreach (var rel in new[]
        {
            Path.Combine("app", "resources", "codex.exe"),
            Path.Combine("resources", "codex.exe"),
            Path.Combine("app", "resources", "bin", "codex.exe"),
            Path.Combine("app", "bin", "codex.exe"),
            Path.Combine("bin", "codex.exe"),
            Path.Combine("app", "resources", "codex", "codex.exe"),
        })
        {
            var candidate = Path.Combine(packageRoot, rel);
            if (File.Exists(candidate))
                return candidate;
        }

        if (Directory.Exists(packageRoot))
        {
            try
            {
                var found = Directory.EnumerateFiles(packageRoot, "codex.exe", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = 5,
                    IgnoreInaccessible = true,
                })
                .Where(file => !WindowsDiscovery.IsElectronAppDir(Path.GetDirectoryName(file)))
                .OrderByDescending(file => file.Contains(@"\resources\", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
                if (found is not null) return found;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return null;
    }

    private static string? FindStandaloneCodex()
    {
        if (ResolveCodexCliFromCandidate(AppConfig.FindOnPath("codex.exe")) is { } onPath) return onPath;
        if (ResolveCodexCliFromCandidate(AppConfig.FindOnPath("codex.cmd")) is { } onCmd) return onCmd;

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var target = arch == "arm64" ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";

        foreach (var candidate in new[]
        {
            Path.Combine(local, "Microsoft", "WinGet", "Links", "codex.exe"),
            Path.Combine(local, "Programs", "OpenAI", "Codex", "app", "resources", "codex.exe"),
            Path.Combine(local, "Programs", "OpenAI", "Codex", "resources", "codex.exe"),
            Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe"),
            Path.Combine(local, "Programs", "Codex", "app", "resources", "codex.exe"),
            Path.Combine(local, "Programs", "Codex", "resources", "codex.exe"),
            Path.Combine(local, "Programs", "Codex", "bin", "codex.exe"),
            Path.Combine(programFiles, "OpenAI", "Codex", "app", "resources", "codex.exe"),
            Path.Combine(programFiles, "OpenAI", "Codex", "resources", "codex.exe"),
            Path.Combine(programFiles, "OpenAI", "Codex", "bin", "codex.exe"),
            Path.Combine(programFiles, "Codex", "resources", "codex.exe"),
            Path.Combine(userProfile, ".local", "bin", "codex.exe"),
            Path.Combine(userProfile, ".cargo", "bin", "codex.exe"),
            Path.Combine(userProfile, ".bun", "bin", "codex.exe"),
            Path.Combine(userProfile, ".volta", "bin", "codex.exe"),
            Path.Combine(userProfile, "scoop", "shims", "codex.exe"),
            Path.Combine(userProfile, "scoop", "apps", "codex", "current", "codex.exe"),
        })
        {
            if (ResolveCodexCliFromCandidate(candidate) is { } found) return found;
        }

        // Probe additional fixed drives (D:\, E:\, …) and custom package manager roots
        foreach (var candidate in WindowsDiscovery.ExpandAcrossDrives(
            @"Program Files\OpenAI\Codex\app\resources\codex.exe",
            @"Program Files\OpenAI\Codex\resources\codex.exe",
            @"Program Files\Codex\resources\codex.exe",
            @"Tools\codex\codex.exe",
            @"scoop\shims\codex.exe",
            @"ProgramData\scoop\shims\codex.exe",
            @"ProgramData\chocolatey\bin\codex.exe"))
        {
            if (ResolveCodexCliFromCandidate(candidate) is { } found) return found;
        }
        foreach (var pmRoot in WindowsDiscovery.GetPackageManagerRoots())
        {
            foreach (var rel in new[] { @"shims\codex.exe", @"shims\codex.cmd", @"bin\codex.exe", @"bin\codex.cmd", "codex.exe", "codex.cmd" })
            {
                if (ResolveCodexCliFromCandidate(Path.Combine(pmRoot, rel)) is { } found) return found;
            }
        }

        // WinGet packages and Squirrel-style %LOCALAPPDATA%\Codex\app-*
        foreach (var (rootDir, pattern, depth) in new[]
        {
            (Path.Combine(local, "Microsoft", "WinGet", "Packages"), "*Codex*", 5),
            (Path.Combine(local, "Codex"), "app-*", 4),
        })
        {
            if (FindCodexInSubfolders(rootDir, pattern, depth) is { } found) return found;
        }

        // IDE extensions (VS Code, Cursor, Windsurf, Antigravity, Trae, Kiro, JetBrains)
        foreach (var ideFolder in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf", ".antigravity", ".trae", ".kiro" })
        {
            var extRoot = Path.Combine(userProfile, ideFolder, "extensions");
            if (FindCodexInSubfolders(extRoot, "openai.chatgpt-*", 5) is { } extFound) return extFound;
            if (FindCodexInSubfolders(extRoot, "*codex*", 5) is { } codexExtFound) return codexExtFound;
        }
        foreach (var jbRoot in new[] { Path.Combine(appData, "JetBrains"), Path.Combine(local, "JetBrains") })
        {
            if (!Directory.Exists(jbRoot)) continue;
            try
            {
                foreach (var ideDir in Directory.EnumerateDirectories(jbRoot))
                {
                    var pluginsDir = Path.Combine(ideDir, "plugins");
                    if (FindCodexInSubfolders(pluginsDir, "*codex*", 5) is { } jbCodex) return jbCodex;
                    if (FindCodexInSubfolders(pluginsDir, "*openai*", 5) is { } jbOpenAi) return jbOpenAi;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Global npm / pnpm / Volta / Yarn / NVM installs
        var npmRoots = new List<string>
        {
            Path.Combine(appData, "npm"),
            Path.Combine(local, "pnpm"),
            Path.Combine(local, "pnpm", "global", "5"),
            Path.Combine(local, "Yarn", "Data", "global"),
            Path.Combine(local, "Volta", "tools", "image", "packages", "@openai", "codex"),
        };
        foreach (var envVar in new[] { "NPM_CONFIG_PREFIX", "PNPM_HOME", "NVM_SYMLINK" })
        {
            if (Environment.GetEnvironmentVariable(envVar) is { Length: > 0 } dir)
                npmRoots.Add(dir);
        }
        if (Environment.GetEnvironmentVariable("NVM_HOME") is { Length: > 0 } nvmHome && Directory.Exists(nvmHome))
        {
            try { npmRoots.AddRange(Directory.EnumerateDirectories(nvmHome, "v*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).Take(6)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        foreach (var npmDir in npmRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (FindCodexInNpmRoot(npmDir, arch, target) is { } found) return found;
        }
        return null;
    }

    private static string? FindCodexInSubfolders(string rootDir, string folderPattern, int maxDepth)
    {
        if (!Directory.Exists(rootDir)) return null;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(rootDir, folderPattern)
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var found = Directory.EnumerateFiles(dir, "codex.exe", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = maxDepth,
                    IgnoreInaccessible = true,
                }).Select(ResolveCodexCliFromCandidate).FirstOrDefault(p => p is not null);
                if (found is not null) return found;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private static string? FindCodexInNpmRoot(string npmDir, string arch, string target)
    {
        if (string.IsNullOrWhiteSpace(npmDir) || !Directory.Exists(npmDir)) return null;
        var modules = Path.Combine(npmDir, "node_modules");
        foreach (var root in new[] { Path.Combine(modules, "@openai", "codex", "node_modules"), modules })
        {
            var bundled = Path.Combine(root, "@openai", "codex-win32-" + arch, "vendor", target, "bin", "codex.exe");
            if (File.Exists(bundled)) return bundled;
        }
        var legacy = Path.Combine(modules, "@openai", "codex", "vendor", target, "codex", "codex.exe");
        if (File.Exists(legacy)) return legacy;

        var directExe = Path.Combine(npmDir, "codex.exe");
        if (File.Exists(directExe)) return directExe;

        var openAiDir = Path.Combine(modules, "@openai");
        if (Directory.Exists(openAiDir))
        {
            try
            {
                var found = Directory.EnumerateFiles(openAiDir, "codex.exe", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = 6,
                    IgnoreInaccessible = true,
                }).Select(ResolveCodexCliFromCandidate).FirstOrDefault(p => p is not null);
                if (found is not null) return found;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        var pnpmDir = Path.Combine(modules, ".pnpm");
        if (FindCodexInSubfolders(pnpmDir, "*openai*codex*", 6) is { } pnpmFound)
            return pnpmFound;

        return null;
    }

    private static bool IsRelevantStorePackageName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.Contains("Runtime", StringComparison.OrdinalIgnoreCase)) return false;
        return name.Contains("OpenAI", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Codex", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractWindowsAppsPackageRoot(string path)
    {
        const string marker = @"\WindowsApps\";
        var idx = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var after = idx + marker.Length;
        var nextSep = path.IndexOf(Path.DirectorySeparatorChar, after);
        return nextSep > after ? path[..nextSep] : null;
    }

    private static Version ParsePackageVersion(string fullName)
    {
        var match = Regex.Match(fullName, @"_(\d+\.\d+\.\d+\.\d+)_");
        return match.Success && Version.TryParse(match.Groups[1].Value, out var version)
            ? version
            : new Version(0, 0, 0, 0);
    }

    private static List<string> GetPackageFullNamesByFamily(string packageFamilyName)
    {
        var result = new List<string>();
        try
        {
            uint count = 0;
            uint bufLen = 0;
            var rc = GetPackagesByPackageFamily(packageFamilyName, ref count, null, ref bufLen, IntPtr.Zero);
            if (rc != ErrorInsufficientBuffer || count == 0 || bufLen == 0) return result;

            var ptrs = new IntPtr[count];
            var buf = Marshal.AllocHGlobal(checked((int)(bufLen * sizeof(char))));
            try
            {
                rc = GetPackagesByPackageFamily(packageFamilyName, ref count, ptrs, ref bufLen, buf);
                if (rc != 0) return result;
                for (var i = 0; i < count; i++)
                {
                    var fullName = Marshal.PtrToStringUni(ptrs[i]);
                    if (!string.IsNullOrWhiteSpace(fullName))
                        result.Add(fullName);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
        return result;
    }

    private static string? GetPackagePathByFullName(string packageFullName)
    {
        try
        {
            uint pathLen = 0;
            var rc = GetPackagePathByFullNameNative(packageFullName, ref pathLen, null);
            if (rc != ErrorInsufficientBuffer || pathLen == 0) return null;
            var sb = new StringBuilder(checked((int)pathLen));
            rc = GetPackagePathByFullNameNative(packageFullName, ref pathLen, sb);
            return rc == 0 && sb.Length > 0 ? sb.ToString() : null;
        }
        catch (EntryPointNotFoundException) { return null; }
        catch (DllNotFoundException) { return null; }
    }

    private static string? TryReadAppExecLinkTarget(string path)
    {
        try
        {
            var handle = CreateFileW(path, 0, 7, IntPtr.Zero, 3, FileFlagBackupSemantics | FileFlagOpenReparsePoint, IntPtr.Zero);
            if (handle == new IntPtr(-1) || handle == IntPtr.Zero) return null;
            try
            {
                var buf = new byte[16384];
                if (!DeviceIoControl(handle, FsctlGetReparsePoint, IntPtr.Zero, 0, buf, (uint)buf.Length, out var bytes, IntPtr.Zero))
                    return null;
                if (bytes < 16) return null;
                var tag = BitConverter.ToUInt32(buf, 0);
                if (tag != IoReparseTagAppExecLink) return null;
                var text = Encoding.Unicode.GetString(buf, 12, (int)bytes - 12);
                var parts = text.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                return parts.FirstOrDefault(p => Path.IsPathFullyQualified(p));
            }
            finally { CloseHandle(handle); }
        }
        catch { return null; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackagesByPackageFamily(
        string packageFamilyName,
        ref uint count,
        IntPtr[]? packageFullNames,
        ref uint bufferLength,
        IntPtr buffer);

    [DllImport("kernel32.dll", EntryPoint = "GetPackagePathByFullName", CharSet = CharSet.Unicode)]
    private static extern int GetPackagePathByFullNameNative(
        string packageFullName,
        ref uint pathLength,
        StringBuilder? path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        byte[] lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace QuotaLab.Modules.Collection;

/// <summary>
/// Shared Windows process, Registry (App Paths &amp; Uninstall), and Electron detection primitives
/// reused across CodexLocator, AntigravityLocator, and ClaudeLocator.
/// </summary>
internal static class WindowsDiscovery
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private static readonly string[] UninstallRegistryPaths =
    [
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
        @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    internal static Process[] SafeGetProcesses(string name)
    {
        try { return Process.GetProcessesByName(name); }
        catch (Win32Exception) { return []; }
        catch (InvalidOperationException) { return []; }
    }

    internal static string? TryGetProcessImagePath(Process process, bool fallbackToMainModule = false)
    {
        try
        {
            var handle = OpenProcess(ProcessQueryLimitedInformation, false, process.Id);
            if (handle != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(1024);
                    var len = (uint)sb.Capacity;
                    if (QueryFullProcessImageNameW(handle, 0, sb, ref len) && len > 0)
                        return sb.ToString();
                }
                finally { CloseHandle(handle); }
            }
        }
        catch (Win32Exception) { }
        catch (InvalidOperationException) { }

        if (!fallbackToMainModule) return null;
        try { return process.MainModule?.FileName; }
        catch (Win32Exception) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    internal static string? FindFromRunningProcesses(IEnumerable<string> processNames, Func<string?, string?> resolver)
    {
        foreach (var name in processNames)
        {
            foreach (var process in SafeGetProcesses(name))
            {
                using (process)
                {
                    if (resolver(TryGetProcessImagePath(process)) is { } resolved)
                        return resolved;
                }
            }
        }
        return null;
    }

    internal static string? FindFromRegistry(string appPathExe, string displayFilter, Func<string?, string?> resolver)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var appPath = root.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{appPathExe}");
                if (resolver(appPath?.GetValue(null) as string) is { } direct)
                    return direct;
            }
            catch { }

            foreach (var uninstallPath in UninstallRegistryPaths)
            {
                try
                {
                    using var uninstall = root.OpenSubKey(uninstallPath);
                    if (uninstall is null) continue;
                    foreach (var sub in uninstall.GetSubKeyNames())
                    {
                        try
                        {
                            using var entry = uninstall.OpenSubKey(sub);
                            var name = entry?.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(name) ||
                                !name.Contains(displayFilter, StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (resolver(entry?.GetValue("InstallLocation") as string) is { } fromLoc)
                                return fromLoc;
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }
        return null;
    }

    private static readonly Lazy<SecurityIdentifier?> CodexSandboxGroupSid = new(TryResolveCodexSandboxSid);
    private static readonly SecurityIdentifier UsersSid = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier AuthUsersSid = new(WellKnownSidType.AuthenticatedUserSid, null);
    private static readonly SecurityIdentifier WorldSid = new(WellKnownSidType.WorldSid, null);

    private static SecurityIdentifier? TryResolveCodexSandboxSid()
    {
        try
        {
            return (SecurityIdentifier)new NTAccount("CodexSandboxUsers").Translate(typeof(SecurityIdentifier));
        }
        catch { return null; }
    }

    /// <summary>
    /// Returns all ready fixed drive roots (e.g. C:\, D:\, E:\), ordered with the system drive first.
    /// </summary>
    internal static string[] GetFixedDriveRoots()
    {
        try
        {
            var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            return DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .Select(d => d.RootDirectory.FullName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(r => r.Equals(sysRoot, StringComparison.OrdinalIgnoreCase))
                .ThenBy(r => r, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch { return [@"C:\"]; }
    }

    /// <summary>
    /// Expands relative candidate paths across every fixed Windows drive (C:\, D:\, E:\, …).
    /// </summary>
    internal static IEnumerable<string> ExpandAcrossDrives(params string[] relativePaths)
    {
        foreach (var root in GetFixedDriveRoots())
            foreach (var rel in relativePaths)
                if (!string.IsNullOrWhiteSpace(rel))
                    yield return Path.Combine(root, rel.TrimStart('\\', '/'));
    }

    /// <summary>
    /// Returns package-manager bin/shim roots across env vars and fixed drives (Scoop, Chocolatey, Winget, Volta, fnm, nvm).
    /// </summary>
    internal static string[] GetPackageManagerRoots()
    {
        var roots = new List<string>();
        void AddIfExists(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            var clean = Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"'));
            if (Directory.Exists(clean)) roots.Add(clean);
        }

        foreach (var varName in new[] { "SCOOP", "SCOOP_GLOBAL", "ChocolateyInstall", "NVM_HOME", "NVM_SYMLINK", "FNM_DIR", "VOLTA_HOME", "PYENV", "PYENV_ROOT", "CONDA_PREFIX", "CARGO_HOME" })
            AddIfExists(Environment.GetEnvironmentVariable(varName));

        foreach (var drive in GetFixedDriveRoots())
        {
            AddIfExists(Path.Combine(drive, "scoop"));
            AddIfExists(Path.Combine(drive, "ProgramData", "scoop"));
            AddIfExists(Path.Combine(drive, "ProgramData", "chocolatey"));
            AddIfExists(Path.Combine(drive, "Tools"));
            AddIfExists(Path.Combine(drive, "Dev"));
        }

        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Checks Windows ACLs on an executable and its parent directory to verify whether Codex's restricted
    /// sandbox user (CodexSandboxUsers / BUILTIN\Users / Authenticated Users / Everyone) has Read+Execute access.
    /// Does not modify any permissions.
    /// </summary>
    internal static bool IsCodexSandboxReadable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath)) return false;
        if (executablePath.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var fileInfo = new FileInfo(executablePath);
            if (fileInfo.Length == 0) return false;
            var dirInfo = fileInfo.Directory;
            if (dirInfo is null || !dirInfo.Exists) return false;
            return HasSandboxReadExecute(dirInfo.GetAccessControl(AccessControlSections.Access))
                && HasSandboxReadExecute(fileInfo.GetAccessControl(AccessControlSections.Access));
        }
        catch { return false; }
    }

    private static bool HasSandboxReadExecute(FileSystemSecurity security)
    {
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        var codexSid = CodexSandboxGroupSid.Value;
        var allowed = false;

        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.IdentityReference is not SecurityIdentifier sid) continue;
            var matchesSandbox = sid.Equals(UsersSid)
                || sid.Equals(AuthUsersSid)
                || sid.Equals(WorldSid)
                || (codexSid is not null && sid.Equals(codexSid));
            if (!matchesSandbox) continue;

            var rights = rule.FileSystemRights;
            if (rule.AccessControlType == AccessControlType.Deny)
            {
                if ((rights & (FileSystemRights.ReadData | FileSystemRights.ExecuteFile | FileSystemRights.ReadAndExecute | FileSystemRights.FullControl)) != 0)
                    return false;
            }
            else if (rule.AccessControlType == AccessControlType.Allow)
            {
                if ((rights & FileSystemRights.ReadAndExecute) == FileSystemRights.ReadAndExecute
                    || (rights & FileSystemRights.FullControl) == FileSystemRights.FullControl)
                {
                    allowed = true;
                }
            }
        }
        return allowed;
    }

    internal static bool IsUsableCliPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var trimmed = path.Trim();
        return Path.IsPathFullyQualified(trimmed) && File.Exists(trimmed);
    }

    internal static bool IsElectronAppDir(string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return false;
        return File.Exists(Path.Combine(dir, "resources", "app.asar")) ||
               File.Exists(Path.Combine(dir, "icudtl.dat")) ||
               File.Exists(Path.Combine(dir, "chrome_100_percent.pak"));
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}

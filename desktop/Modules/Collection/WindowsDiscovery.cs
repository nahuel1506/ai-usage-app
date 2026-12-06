using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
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

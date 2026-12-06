using System.IO;
using Microsoft.Win32;

namespace QuotaLab.Core.Config;

/// <summary>
/// Manages per-user Windows auto-start registration under HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// Requires no elevated permissions and launches the current executable minimized to the system tray.
/// </summary>
internal static class WindowsStartup
{
    internal const string MinimizedArgument = "--minimized";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "QuotaLab";
    private const string LegacyValueName = "AIUsageIntelligence";

    internal static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var raw = key?.GetValue(ValueName) as string ?? key?.GetValue(LegacyValueName) as string;
            return !string.IsNullOrWhiteSpace(raw);
        }
        catch
        {
            return false;
        }
    }

    internal static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) return false;
            key.DeleteValue(LegacyValueName, throwOnMissingValue: false);
            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return true;
            }
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return false;
            // Avoid registering dotnet.exe host during `dotnet run`
            if (Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)) return false;
            key.SetValue(ValueName, $"\"{exe}\" {MinimizedArgument}", RegistryValueKind.String);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

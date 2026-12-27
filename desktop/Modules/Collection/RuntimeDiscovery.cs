using System.IO;
using Microsoft.Win32;
using QuotaLab.Core.Config;

namespace QuotaLab.Modules.Collection;

// A configured interpreter runs on the host even if Codex needs a different, readable one.
// Enumerate drives and the registry only when the preferred paths are insufficient.
internal sealed class RuntimeDiscovery(string envKey, string? manual, string? managed, IEnumerable<string?> installed)
{
    private readonly string? envOverride = ResolveEnvFile($"QUOTALAB_{envKey}_BIN", $"AIUSAGE_{envKey}_BIN");
    private readonly string? manualPath = ValidExistingExe(manual);
    private readonly string? managedPath = ValidExistingExe(managed);

    internal bool HasManualOverride => manualPath is not null;
    internal string? First => Candidates().FirstOrDefault();

    private IEnumerable<string> Candidates() =>
        new[] { envOverride, manualPath, managedPath }
            .Concat(installed.Select(ValidExistingExe))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase);

    internal (string? Preferred, string? SandboxReady) SelectInterpreter(Func<string, bool> readable)
    {
        string? first = null;
        foreach (var path in Candidates())
        {
            first ??= path;
            if (readable(path)) return (envOverride ?? manualPath ?? path, path);
        }
        return (first, null);
    }

    internal static RuntimeDiscovery Python(string? manual) =>
        new("PYTHON", manual, AppConfig.ManagedPythonPath(), PythonPaths());

    internal static RuntimeDiscovery Node(string? manual) =>
        new("NODE", manual, AppConfig.ManagedNodePath(), NodePaths());

    internal static RuntimeDiscovery Uv(string? manual) =>
        new("UVX", manual, AppConfig.ManagedUvxPath(), UvPaths());

    internal static RuntimeDiscovery Docker(string? manual) =>
        new("DOCKER", manual, null, DockerPaths());

    private static string? ResolveInDirOrFile(string? raw, string fileName)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        if (File.Exists(clean) && !AppConfig.IsWindowsStoreStub(clean)) return clean;
        if (Directory.Exists(clean))
        {
            var probe = Path.Combine(clean, fileName);
            if (File.Exists(probe) && !AppConfig.IsWindowsStoreStub(probe)) return probe;
        }
        return null;
    }

    private static string? ResolveEnvFile(params string[] envVars)
    {
        foreach (var name in envVars)
        {
            var raw = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var expanded = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
            if (ValidExistingExe(expanded) is { } ok) return ok;
        }
        return null;
    }

    private static string? ValidExistingExe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
            if (!File.Exists(full) || AppConfig.IsWindowsStoreStub(full)) return null;
            return full;
        }
        catch { return null; }
    }

    internal string Source(string? chosen)
    {
        if (chosen is null) return "No encontrado";
        if (envOverride is not null && chosen.Equals(envOverride, StringComparison.OrdinalIgnoreCase)) return "Variable de entorno";
        if (manualPath is not null && chosen.Equals(manualPath, StringComparison.OrdinalIgnoreCase)) return "Ruta manual";
        if (managedPath is not null && chosen.Equals(managedPath, StringComparison.OrdinalIgnoreCase)) return "Portable QuotaLab";
        var sysDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var drive = Path.GetPathRoot(chosen) ?? "";
        if (!string.IsNullOrEmpty(drive) && !drive.Equals(sysDrive, StringComparison.OrdinalIgnoreCase))
            return $"Disco {drive.TrimEnd('\\')}";
        if (chosen.Contains(@"\scoop\", StringComparison.OrdinalIgnoreCase)) return "Scoop";
        if (chosen.Contains(@"\chocolatey\", StringComparison.OrdinalIgnoreCase)) return "Chocolatey";
        if (chosen.Contains(@"\.volta\", StringComparison.OrdinalIgnoreCase)) return "Volta";
        if (chosen.Contains(@"\uv\", StringComparison.OrdinalIgnoreCase)) return "uv";
        return "Sistema";
    }

    private static List<string?> RegisteredPythonPaths()
    {
        var entries = new List<string?>();
        // Windows Registry PythonCore (both HKLM all-users and HKCU per-user)
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            try
            {
                using var pyCore = hive.OpenSubKey(@"Software\Python\PythonCore");
                if (pyCore is null) continue;
                foreach (var ver in pyCore.GetSubKeyNames().OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase))
                {
                    if (!ver.StartsWith("3.", StringComparison.Ordinal)) continue;
                    using var install = pyCore.OpenSubKey($@"{ver}\InstallPath");
                    entries.Add(install?.GetValue("ExecutablePath") as string);
                    if (install?.GetValue(null) is string dir && !string.IsNullOrWhiteSpace(dir))
                        entries.Add(Path.Combine(dir.Trim(), "python.exe"));
                }
            }
            catch { }
        }
        return entries;
    }

    private static string[] PythonDirectories(string root, string pattern)
    {
        try { return Directory.GetDirectories(root, pattern); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    private static IEnumerable<string?> PythonPaths()
    {
        foreach (var path in RegisteredPythonPaths())
            yield return path;

        string[] standardFolders =
        [
            "Python313", "Python312", "Python311", "Python310",
            @"Program Files\Python313", @"Program Files\Python312", @"Program Files\Python311", @"Program Files\Python310",
            @"ProgramData\miniconda3", @"ProgramData\anaconda3", @"ProgramData\scoop\apps\python\current",
            @"scoop\apps\python\current", @"ProgramData\chocolatey\bin"
        ];
        foreach (var drive in WindowsDiscovery.GetFixedDriveRoots())
        {
            foreach (var dirName in standardFolders)
                yield return Path.Combine(drive, dirName, "python.exe");

            foreach (var parentRel in new[] { "Program Files", "Tools", "Dev" })
            {
                var parent = Path.Combine(drive, parentRel);
                foreach (var sub in PythonDirectories(parent, "Python3*"))
                    yield return Path.Combine(sub, "python.exe");
            }
        }

        // PATH (all valid python.exe entries, skipping WindowsApps stubs)
        foreach (var p in AppConfig.FindAllOnPath("python.exe"))
            yield return p;

        // Package-manager roots (Scoop, Pyenv, Conda, UV)
        foreach (var pmRoot in WindowsDiscovery.GetPackageManagerRoots())
        {
            yield return Path.Combine(pmRoot, "python.exe");
            yield return Path.Combine(pmRoot, @"apps\python\current\python.exe");
            yield return Path.Combine(pmRoot, @"shims\python.exe");
            yield return Path.Combine(pmRoot, @"bin\python.exe");
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localPyRoot = Path.Combine(local, "Programs", "Python");
        foreach (var sub in PythonDirectories(localPyRoot, "Python3*").OrderDescending(StringComparer.OrdinalIgnoreCase))
            yield return Path.Combine(sub, "python.exe");

        foreach (var extra in new[]
        {
            Path.Combine(profile, "scoop", "apps", "python", "current", "python.exe"),
            Path.Combine(profile, "miniconda3", "python.exe"),
            Path.Combine(profile, "anaconda3", "python.exe"),
            Path.Combine(local, "miniconda3", "python.exe"),
            Path.Combine(local, "anaconda3", "python.exe"),
        })
            yield return extra;

        var uvPyRoot = Environment.GetEnvironmentVariable("UV_PYTHON_INSTALL_DIR") is { Length: > 0 } uvDir
            ? Environment.ExpandEnvironmentVariables(uvDir.Trim())
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "uv", "python");
        foreach (var sub in PythonDirectories(uvPyRoot, "cpython-3.*").OrderDescending(StringComparer.OrdinalIgnoreCase))
            yield return Path.Combine(sub, "python.exe");

        if (WindowsDiscovery.FindFromRegistry("python.exe", "Python 3", p => ResolveInDirOrFile(p, "python.exe")) is { } regPy)
            yield return regPy;
    }

    private static IEnumerable<string?> NodePaths()
    {
        if (PortableRuntime.Root is { } portableRoot)
            yield return Path.Combine(portableRoot, "runtime", "node.exe");

        foreach (var path in WindowsDiscovery.ExpandAcrossDrives(
            @"Program Files\nodejs\node.exe",
            @"Program Files (x86)\nodejs\node.exe",
            @"nodejs\node.exe",
            @"Tools\nodejs\node.exe",
            @"Dev\nodejs\node.exe",
            @"scoop\apps\nodejs\current\node.exe",
            @"scoop\apps\nodejs-lts\current\node.exe",
            @"ProgramData\scoop\apps\nodejs\current\node.exe",
            @"ProgramData\scoop\apps\nodejs-lts\current\node.exe",
            @"ProgramData\chocolatey\bin\node.exe"))
            yield return path;

        foreach (var p in AppConfig.FindAllOnPath("node.exe"))
            yield return p;

        foreach (var pmRoot in WindowsDiscovery.GetPackageManagerRoots())
        {
            yield return Path.Combine(pmRoot, "node.exe");
            yield return Path.Combine(pmRoot, @"bin\node.exe");
            yield return Path.Combine(pmRoot, @"shims\node.exe");
            yield return Path.Combine(pmRoot, @"apps\nodejs\current\node.exe");
            yield return Path.Combine(pmRoot, @"apps\nodejs-lts\current\node.exe");
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(profile, "scoop", "apps", "nodejs", "current", "node.exe");
        yield return Path.Combine(profile, "scoop", "apps", "nodejs-lts", "current", "node.exe");
        yield return Path.Combine(profile, ".volta", "bin", "node.exe");
        yield return Path.Combine(local, "Programs", "nodejs", "node.exe");

        if (WindowsDiscovery.FindFromRegistry("node.exe", "Node.js", p => ResolveInDirOrFile(p, "node.exe")) is { } regNode)
            yield return regNode;
    }

    private static IEnumerable<string?> UvPaths()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(profile, ".local", "bin", "uvx.exe");
        yield return Path.Combine(profile, ".cargo", "bin", "uvx.exe");
        yield return Path.Combine(profile, "scoop", "shims", "uvx.exe");
        yield return Path.Combine(local, "Microsoft", "WinGet", "Links", "uvx.exe");

        foreach (var p in AppConfig.FindAllOnPath("uvx.exe"))
            yield return p;

        foreach (var path in WindowsDiscovery.ExpandAcrossDrives(
            @"Program Files\uv\uvx.exe",
            @"Tools\uv\uvx.exe",
            @"scoop\shims\uvx.exe",
            @"ProgramData\scoop\shims\uvx.exe",
            @"ProgramData\chocolatey\bin\uvx.exe"))
            yield return path;
    }

    private static IEnumerable<string?> DockerPaths()
    {
        foreach (var path in WindowsDiscovery.ExpandAcrossDrives(
            @"Program Files\Docker\Docker\resources\bin\docker.exe",
            @"ProgramData\chocolatey\bin\docker.exe",
            @"scoop\shims\docker.exe"))
            yield return path;

        foreach (var p in AppConfig.FindAllOnPath("docker.exe"))
            yield return p;

        if (WindowsDiscovery.FindFromRegistry("docker.exe", "Docker Desktop", p => ResolveInDirOrFile(p, @"resources\bin\docker.exe") ?? ResolveInDirOrFile(p, "docker.exe")) is { } regDocker)
            yield return regDocker;
    }
}

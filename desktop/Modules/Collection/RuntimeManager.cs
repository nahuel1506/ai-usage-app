using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using QuotaLab.Core.Config;

namespace QuotaLab.Modules.Collection;

internal sealed record RuntimeDiagnostic(
    string Id,
    string Name,
    bool Detected,
    string? ExecutablePath,
    string? Version,
    string Source,
    bool CodexSandboxReadable,
    string? SandboxReadyPath,
    bool HasManualOverride,
    bool CanInstallPortable,
    bool IsOptional,
    string StatusSummary)
{
    internal bool ReadyForCodexSandbox => !string.IsNullOrWhiteSpace(SandboxReadyPath);
    internal bool NeedsCodexPortableFix => Detected && !ReadyForCodexSandbox && CanInstallPortable;
}

/// <summary>
/// Multi-drive, multi-source runtime discovery (Python, Node.js, uv/uvx, Docker Desktop),
/// Codex Windows sandbox ACL verification, cached version probing, and delegation to
/// <see cref="PortableRuntimeInstaller"/> for 1-click portable runtime setup.
/// </summary>
internal static class RuntimeManager
{
    private static readonly object CacheLock = new();
    private static RuntimeDiagnostic[]? cachedDiagnostics;
    private static DateTimeOffset cachedAtUtc;
    private static readonly ConcurrentDictionary<string, (DateTime WriteUtc, string? Version)> VersionCache = new(StringComparer.OrdinalIgnoreCase);

    internal static void InvalidateCache()
    {
        lock (CacheLock)
        {
            cachedDiagnostics = null;
            cachedAtUtc = default;
        }
        VersionCache.Clear();
    }

    internal static Task<RuntimeDiagnostic[]> InspectAllAsync(bool forceRefresh = false) =>
        Task.Run(() => InspectAll(forceRefresh));

    internal static RuntimeDiagnostic[] InspectAll(bool forceRefresh = false)
    {
        var ttl = TimeSpan.FromSeconds(Math.Clamp(AppConfig.Current.Runtimes.CacheTtlSeconds, 5, 600));
        lock (CacheLock)
        {
            if (!forceRefresh && cachedDiagnostics is not null && DateTimeOffset.UtcNow - cachedAtUtc < ttl)
                return cachedDiagnostics;
        }

        var list = new[]
        {
            InspectPython(),
            InspectNode(),
            InspectUv(),
            InspectDocker(),
        };

        lock (CacheLock)
        {
            cachedDiagnostics = list;
            cachedAtUtc = DateTimeOffset.UtcNow;
        }
        return list;
    }

    internal static RuntimeDiagnostic InspectById(string id, bool forceRefresh = false) =>
        InspectAll(forceRefresh).First(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    internal static RuntimeDiagnostic InspectPython()
    {
        var settings = AppSettings.Load();
        var envOverride = ResolveEnvFile("QUOTALAB_PYTHON_BIN", "AIUSAGE_PYTHON_BIN");
        var manualPath = ValidExistingExe(settings.PythonExecutablePath);
        var managedPath = ValidExistingExe(AppConfig.ManagedPythonPath());

        var candidates = CollectPythonCandidates(envOverride, manualPath, managedPath);
        var hasManual = manualPath is not null;

        string? preferred = null;
        string? sandboxReady = null;

        // First find the highest-priority sandbox-readable Python (portable or system/drive with Users/CodexSandboxUsers RX).
        foreach (var cand in candidates)
        {
            if (WindowsDiscovery.IsCodexSandboxReadable(cand))
            {
                sandboxReady = cand;
                break;
            }
        }

        // Honor explicit env/manual override first; otherwise prefer sandbox-ready Python so Codex never hits EACCES.
        if (envOverride is not null) preferred = envOverride;
        else if (manualPath is not null) preferred = manualPath;
        else if (sandboxReady is not null) preferred = sandboxReady;
        else preferred = candidates.FirstOrDefault();

        var version = preferred is not null ? ProbeVersion(preferred, "--version") : null;
        var sandboxOk = preferred is not null && WindowsDiscovery.IsCodexSandboxReadable(preferred);
        if (sandboxOk && sandboxReady is null) sandboxReady = preferred;

        var source = DescribeSource(preferred, envOverride, manualPath, managedPath);
        var status = preferred is null
            ? "No encontrado · necesario para benchmarks nativos de Python"
            : sandboxReady is not null
                ? $"{version ?? "Python 3"} · listo ({source})"
                : $"{version ?? "Python 3"} · restringido en el sandbox de Codex ({source})";

        return new RuntimeDiagnostic(
            Id: "python",
            Name: "Python 3",
            Detected: preferred is not null,
            ExecutablePath: preferred,
            Version: version,
            Source: source,
            CodexSandboxReadable: sandboxOk || sandboxReady is not null,
            SandboxReadyPath: sandboxReady,
            HasManualOverride: hasManual,
            CanInstallPortable: true,
            IsOptional: false,
            StatusSummary: status);
    }

    internal static RuntimeDiagnostic InspectNode()
    {
        var settings = AppSettings.Load();
        var envOverride = ResolveEnvFile("QUOTALAB_NODE_BIN", "AIUSAGE_NODE_BIN");
        var manualPath = ValidExistingExe(settings.NodeExecutablePath);
        var managedPath = ValidExistingExe(AppConfig.ManagedNodePath());

        var candidates = CollectNodeCandidates(envOverride, manualPath, managedPath);
        var hasManual = manualPath is not null;

        string? sandboxReady = null;
        foreach (var cand in candidates)
        {
            if (WindowsDiscovery.IsCodexSandboxReadable(cand))
            {
                sandboxReady = cand;
                break;
            }
        }

        var preferred = envOverride ?? manualPath ?? sandboxReady ?? candidates.FirstOrDefault();
        var version = preferred is not null ? ProbeVersion(preferred, "--version") : null;
        var sandboxOk = preferred is not null && WindowsDiscovery.IsCodexSandboxReadable(preferred);
        if (sandboxOk && sandboxReady is null) sandboxReady = preferred;

        var source = DescribeSource(preferred, envOverride, manualPath, managedPath);
        var status = preferred is null
            ? "No encontrado · necesario para recolectores y benchmarks de Node.js"
            : sandboxReady is not null
                ? $"{version ?? "Node.js"} · listo ({source})"
                : $"{version ?? "Node.js"} · restringido en el sandbox de Codex ({source})";

        return new RuntimeDiagnostic(
            Id: "node",
            Name: "Node.js",
            Detected: preferred is not null,
            ExecutablePath: preferred,
            Version: version,
            Source: source,
            CodexSandboxReadable: sandboxOk || sandboxReady is not null,
            SandboxReadyPath: sandboxReady,
            HasManualOverride: hasManual,
            CanInstallPortable: true,
            IsOptional: false,
            StatusSummary: status);
    }

    internal static RuntimeDiagnostic InspectUv()
    {
        var settings = AppSettings.Load();
        var envOverride = ResolveEnvFile("QUOTALAB_UVX_BIN", "AIUSAGE_UVX_BIN");
        var manualPath = ValidExistingExe(settings.UvxExecutablePath);
        var managedPath = ValidExistingExe(AppConfig.ManagedUvxPath());

        var candidates = CollectUvCandidates(envOverride, manualPath, managedPath);
        var preferred = envOverride ?? manualPath ?? candidates.FirstOrDefault();
        var version = preferred is not null ? ProbeVersion(preferred, "--version") : null;
        var sandboxOk = preferred is not null && WindowsDiscovery.IsCodexSandboxReadable(preferred);
        var source = DescribeSource(preferred, envOverride, manualPath, managedPath);

        var status = preferred is null
            ? "No encontrado · opcional (usado por tareas Harbor/Docker)"
            : $"{version ?? "uv"} · listo ({source})";

        return new RuntimeDiagnostic(
            Id: "uv",
            Name: "uv / uvx",
            Detected: preferred is not null,
            ExecutablePath: preferred,
            Version: version,
            Source: source,
            CodexSandboxReadable: sandboxOk,
            SandboxReadyPath: sandboxOk ? preferred : null,
            HasManualOverride: manualPath is not null,
            CanInstallPortable: true,
            IsOptional: true,
            StatusSummary: status);
    }

    internal static RuntimeDiagnostic InspectDocker()
    {
        var settings = AppSettings.Load();
        var envOverride = ResolveEnvFile("QUOTALAB_DOCKER_BIN", "AIUSAGE_DOCKER_BIN");
        var manualPath = ValidExistingExe(settings.DockerExecutablePath);

        var candidates = CollectDockerCandidates(envOverride, manualPath);
        var preferred = envOverride ?? manualPath ?? candidates.FirstOrDefault();
        var version = preferred is not null ? ProbeVersion(preferred, "--version") : null;
        var source = DescribeSource(preferred, envOverride, manualPath, managedPath: null);

        var status = preferred is null
            ? "No encontrado · necesario para Laboratorio y las tareas de Terminal-Bench con Docker"
            : $"{version ?? "Docker"} · detectado ({source})";

        return new RuntimeDiagnostic(
            Id: "docker",
            Name: "Docker Desktop",
            Detected: preferred is not null,
            ExecutablePath: preferred,
            Version: version,
            Source: source,
            CodexSandboxReadable: true,
            SandboxReadyPath: preferred,
            HasManualOverride: manualPath is not null,
            CanInstallPortable: false,
            IsOptional: true,
            StatusSummary: status);
    }

    /// <summary>
    /// Validates a user-chosen executable file from any drive before persisting it as a manual override.
    /// </summary>
    internal static (bool Valid, string? Version, string Message) ValidateAndSaveManualPath(string runtimeId, string selectedPath)
    {
        var clean = selectedPath.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(clean) || !File.Exists(clean))
            return (false, null, "El archivo seleccionado no existe.");
        if (AppConfig.IsWindowsStoreStub(clean))
            return (false, null, "Ese archivo es un acceso vacío de Microsoft Store, no un ejecutable real.");

        var version = ProbeVersion(clean, "--version");
        if (string.IsNullOrWhiteSpace(version))
            return (false, null, "El archivo seleccionado no respondió a --version.");

        var ok = runtimeId.ToLowerInvariant() switch
        {
            "python" => version.Contains("Python 3", StringComparison.OrdinalIgnoreCase),
            "node" => Regex.IsMatch(version, @"^v?\d+\.\d+", RegexOptions.IgnoreCase),
            "uv" => version.Contains("uv", StringComparison.OrdinalIgnoreCase),
            "docker" => version.Contains("Docker", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
        if (!ok)
            return (false, version, $"El ejecutable devolvió «{version}», que no coincide con {runtimeId}.");

        switch (runtimeId.ToLowerInvariant())
        {
            case "python": AppSettings.SavePythonExecutablePath(clean); break;
            case "node": AppSettings.SaveNodeExecutablePath(clean); break;
            case "uv": AppSettings.SaveUvxExecutablePath(clean); break;
            case "docker": AppSettings.SaveDockerExecutablePath(clean); break;
        }
        InvalidateCache();

        var sandboxNote = runtimeId is "python" or "node" && !WindowsDiscovery.IsCodexSandboxReadable(clean)
            ? " (aviso: carpeta restringida para el sandbox de Codex)"
            : "";
        return (true, version, $"{version} guardado{sandboxNote}.");
    }

    internal static void ClearManualOverride(string runtimeId)
    {
        switch (runtimeId.ToLowerInvariant())
        {
            case "python": AppSettings.SavePythonExecutablePath(null); break;
            case "node": AppSettings.SaveNodeExecutablePath(null); break;
            case "uv": AppSettings.SaveUvxExecutablePath(null); break;
            case "docker": AppSettings.SaveDockerExecutablePath(null); break;
        }
        InvalidateCache();
    }

    /// <summary>
    /// Downloads, SHA-256 verifies, extracts, smoke-tests, and atomically installs an official
    /// portable runtime ("python", "node", or "uv") into %LOCALAPPDATA%\QuotaLab-Runtimes.
    /// Zero UAC required and never modifies existing host installations.
    /// </summary>
    internal static async Task<RuntimeDiagnostic> InstallPortableAsync(
        string runtimeId,
        IProgress<string>? progress,
        CancellationToken cancellation)
    {
        switch (runtimeId.ToLowerInvariant())
        {
            case "python":
                await PortableRuntimeInstaller.InstallPythonAsync(progress, cancellation).ConfigureAwait(false);
                AppSettings.SavePythonExecutablePath(null);
                break;
            case "node":
                await PortableRuntimeInstaller.InstallNodeAsync(progress, cancellation).ConfigureAwait(false);
                AppSettings.SaveNodeExecutablePath(null);
                break;
            case "uv":
                await PortableRuntimeInstaller.InstallUvAsync(progress, cancellation).ConfigureAwait(false);
                AppSettings.SaveUvxExecutablePath(null);
                break;
            default:
                throw new InvalidOperationException($"No hay instalador portable automático para «{runtimeId}».");
        }
        InvalidateCache();
        return InspectById(runtimeId, forceRefresh: true);
    }

    private static List<string> CollectPythonCandidates(string? envOverride, string? manualPath, string? managedPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        void Add(string? path)
        {
            if (ValidExistingExe(path) is { } ok && seen.Add(ok))
                list.Add(ok);
        }

        Add(envOverride);
        Add(manualPath);
        Add(managedPath);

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
                    Add(install?.GetValue("ExecutablePath") as string);
                    if (install?.GetValue(null) is string dir && !string.IsNullOrWhiteSpace(dir))
                        Add(Path.Combine(dir.Trim(), "python.exe"));
                }
            }
            catch { }
        }

        // Fixed drives (C:, D:, E:, …): Program Files, root Python3xx, Tools, Dev, Scoop, Choco, Conda
        foreach (var drive in WindowsDiscovery.GetFixedDriveRoots())
        {
            foreach (var dirName in new[] { "Python313", "Python312", "Python311", "Python310", @"Program Files\Python313", @"Program Files\Python312", @"Program Files\Python311", @"Program Files\Python310", @"ProgramData\miniconda3", @"ProgramData\anaconda3", @"ProgramData\scoop\apps\python\current", @"scoop\apps\python\current", @"ProgramData\chocolatey\bin" })
                Add(Path.Combine(drive, dirName, "python.exe"));

            foreach (var parentRel in new[] { "Program Files", "Tools", "Dev" })
            {
                var parent = Path.Combine(drive, parentRel);
                if (!Directory.Exists(parent)) continue;
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(parent, "Python3*"))
                        Add(Path.Combine(sub, "python.exe"));
                }
                catch { }
            }
        }

        // PATH (all valid python.exe entries, skipping WindowsApps stubs)
        foreach (var p in AppConfig.FindAllOnPath("python.exe"))
            Add(p);

        // Package-manager roots (Scoop, Pyenv, Conda, UV)
        foreach (var pmRoot in WindowsDiscovery.GetPackageManagerRoots())
        {
            Add(Path.Combine(pmRoot, "python.exe"));
            Add(Path.Combine(pmRoot, @"apps\python\current\python.exe"));
            Add(Path.Combine(pmRoot, @"shims\python.exe"));
            Add(Path.Combine(pmRoot, @"bin\python.exe"));
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localPyRoot = Path.Combine(local, "Programs", "Python");
        if (Directory.Exists(localPyRoot))
        {
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(localPyRoot, "Python3*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                    Add(Path.Combine(sub, "python.exe"));
            }
            catch { }
        }

        foreach (var extra in new[]
        {
            Path.Combine(profile, "scoop", "apps", "python", "current", "python.exe"),
            Path.Combine(profile, "miniconda3", "python.exe"),
            Path.Combine(profile, "anaconda3", "python.exe"),
            Path.Combine(local, "miniconda3", "python.exe"),
            Path.Combine(local, "anaconda3", "python.exe"),
        })
            Add(extra);

        var uvPyRoot = Environment.GetEnvironmentVariable("UV_PYTHON_INSTALL_DIR") is { Length: > 0 } uvDir
            ? Environment.ExpandEnvironmentVariables(uvDir.Trim())
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "uv", "python");
        if (Directory.Exists(uvPyRoot))
        {
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(uvPyRoot, "cpython-3.*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                    Add(Path.Combine(sub, "python.exe"));
            }
            catch { }
        }

        if (WindowsDiscovery.FindFromRegistry("python.exe", "Python 3", p => ResolveInDirOrFile(p, "python.exe")) is { } regPy)
            Add(regPy);

        return list;
    }

    private static List<string> CollectNodeCandidates(string? envOverride, string? manualPath, string? managedPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        void Add(string? path)
        {
            if (ValidExistingExe(path) is { } ok && seen.Add(ok))
                list.Add(ok);
        }

        Add(envOverride);
        Add(manualPath);
        Add(managedPath);
        if (PortableRuntime.Root is { } portableRoot)
            Add(Path.Combine(portableRoot, "runtime", "node.exe"));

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
            Add(path);

        foreach (var p in AppConfig.FindAllOnPath("node.exe"))
            Add(p);

        foreach (var pmRoot in WindowsDiscovery.GetPackageManagerRoots())
        {
            Add(Path.Combine(pmRoot, "node.exe"));
            Add(Path.Combine(pmRoot, @"bin\node.exe"));
            Add(Path.Combine(pmRoot, @"shims\node.exe"));
            Add(Path.Combine(pmRoot, @"apps\nodejs\current\node.exe"));
            Add(Path.Combine(pmRoot, @"apps\nodejs-lts\current\node.exe"));
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(Path.Combine(profile, "scoop", "apps", "nodejs", "current", "node.exe"));
        Add(Path.Combine(profile, "scoop", "apps", "nodejs-lts", "current", "node.exe"));
        Add(Path.Combine(profile, ".volta", "bin", "node.exe"));
        Add(Path.Combine(local, "Programs", "nodejs", "node.exe"));

        if (WindowsDiscovery.FindFromRegistry("node.exe", "Node.js", p => ResolveInDirOrFile(p, "node.exe")) is { } regNode)
            Add(regNode);

        return list;
    }

    private static List<string> CollectUvCandidates(string? envOverride, string? manualPath, string? managedPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        void Add(string? path)
        {
            if (ValidExistingExe(path) is { } ok && seen.Add(ok))
                list.Add(ok);
        }

        Add(envOverride);
        Add(manualPath);
        Add(managedPath);

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(Path.Combine(profile, ".local", "bin", "uvx.exe"));
        Add(Path.Combine(profile, ".cargo", "bin", "uvx.exe"));
        Add(Path.Combine(profile, "scoop", "shims", "uvx.exe"));
        Add(Path.Combine(local, "Microsoft", "WinGet", "Links", "uvx.exe"));

        foreach (var p in AppConfig.FindAllOnPath("uvx.exe"))
            Add(p);

        foreach (var path in WindowsDiscovery.ExpandAcrossDrives(
            @"Program Files\uv\uvx.exe",
            @"Tools\uv\uvx.exe",
            @"scoop\shims\uvx.exe",
            @"ProgramData\scoop\shims\uvx.exe",
            @"ProgramData\chocolatey\bin\uvx.exe"))
            Add(path);

        return list;
    }

    private static List<string> CollectDockerCandidates(string? envOverride, string? manualPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        void Add(string? path)
        {
            if (ValidExistingExe(path) is { } ok && seen.Add(ok))
                list.Add(ok);
        }

        Add(envOverride);
        Add(manualPath);

        foreach (var path in WindowsDiscovery.ExpandAcrossDrives(
            @"Program Files\Docker\Docker\resources\bin\docker.exe",
            @"ProgramData\chocolatey\bin\docker.exe",
            @"scoop\shims\docker.exe"))
            Add(path);

        foreach (var p in AppConfig.FindAllOnPath("docker.exe"))
            Add(p);

        if (WindowsDiscovery.FindFromRegistry("docker.exe", "Docker Desktop", p => ResolveInDirOrFile(p, @"resources\bin\docker.exe") ?? ResolveInDirOrFile(p, "docker.exe")) is { } regDocker)
            Add(regDocker);

        return list;
    }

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

    private static string DescribeSource(string? chosen, string? envOverride, string? manualPath, string? managedPath)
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

    internal static string? ProbeVersion(string exePath, params string[] args)
    {
        var timeoutMs = Math.Clamp(AppConfig.Current.Runtimes.ProbeTimeoutMs, 1000, 30000);
        string? cacheKey = null;
        DateTime writeUtc = default;
        try
        {
            if (File.Exists(exePath))
            {
                writeUtc = File.GetLastWriteTimeUtc(exePath);
                cacheKey = exePath + "\0" + string.Join("\0", args);
                if (VersionCache.TryGetValue(cacheKey, out var cached) && cached.WriteUtc == writeUtc)
                    return cached.Version;
            }
        }
        catch { /* fall through to live probe */ }

        try
        {
            var start = new ProcessStartInfo(exePath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var proc = Process.Start(start);
            if (proc is null) return null;
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            var text = (outTask.GetAwaiter().GetResult() + "\n" + errTask.GetAwaiter().GetResult()).Trim();
            var version = proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(text)
                ? text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim()
                : null;
            if (cacheKey is not null)
                VersionCache[cacheKey] = (writeUtc, version);
            return version;
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

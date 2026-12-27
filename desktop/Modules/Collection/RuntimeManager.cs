using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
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
    private static long inspectionId;
    private static readonly ConcurrentDictionary<string, (DateTime WriteUtc, string? Version)> VersionCache = new(StringComparer.OrdinalIgnoreCase);

    internal static void InvalidateCache()
    {
        lock (CacheLock)
        {
            inspectionId++;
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
        long request;
        lock (CacheLock)
        {
            if (!forceRefresh && cachedDiagnostics is not null && DateTimeOffset.UtcNow - cachedAtUtc < ttl)
                return cachedDiagnostics;
            request = ++inspectionId;
        }

        var settings = AppSettings.Load();
        var list = new[]
        {
            InspectInterpreter("python", "Python 3", RuntimeDiscovery.Python(settings.PythonExecutablePath),
                "No encontrado · necesario para benchmarks nativos de Python"),
            InspectInterpreter("node", "Node.js", RuntimeDiscovery.Node(settings.NodeExecutablePath),
                "No encontrado · necesario para recolectores y benchmarks de Node.js"),
            InspectUv(RuntimeDiscovery.Uv(settings.UvxExecutablePath)),
            InspectDocker(RuntimeDiscovery.Docker(settings.DockerExecutablePath)),
        };

        lock (CacheLock)
        {
            // A later scan or a settings change takes precedence over this result.
            if (request == inspectionId)
            {
                cachedDiagnostics = list;
                cachedAtUtc = DateTimeOffset.UtcNow;
            }
        }
        return list;
    }

    internal static RuntimeDiagnostic InspectById(string id) =>
        InspectAll().First(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private static RuntimeDiagnostic InspectInterpreter(string id, string name, RuntimeDiscovery paths, string missing)
    {
        var (preferred, sandboxReady) = paths.SelectInterpreter(WindowsDiscovery.IsCodexSandboxReadable);
        var version = preferred is null ? null : ProbeVersion(preferred, "--version");
        var source = paths.Source(preferred);
        var status = preferred is null ? missing
            : sandboxReady is not null
                ? $"{version ?? name} · listo ({source})"
                : $"{version ?? name} · restringido en el sandbox de Codex ({source})";

        return new RuntimeDiagnostic(
            Id: id,
            Name: name,
            Detected: preferred is not null,
            ExecutablePath: preferred,
            Version: version,
            Source: source,
            CodexSandboxReadable: sandboxReady is not null,
            SandboxReadyPath: sandboxReady,
            HasManualOverride: paths.HasManualOverride,
            CanInstallPortable: true,
            IsOptional: false,
            StatusSummary: status);
    }

    private static RuntimeDiagnostic InspectUv(RuntimeDiscovery paths)
    {
        var preferred = paths.First;
        var version = preferred is null ? null : ProbeVersion(preferred, "--version");
        var sandboxOk = preferred is not null && WindowsDiscovery.IsCodexSandboxReadable(preferred);
        var source = paths.Source(preferred);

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
            HasManualOverride: paths.HasManualOverride,
            CanInstallPortable: true,
            IsOptional: true,
            StatusSummary: status);
    }

    private static RuntimeDiagnostic InspectDocker(RuntimeDiscovery paths)
    {
        var preferred = paths.First;
        var version = preferred is null ? null : ProbeVersion(preferred, "--version");
        var source = paths.Source(preferred);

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
            HasManualOverride: paths.HasManualOverride,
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

        SaveOverride(runtimeId, clean);

        var sandboxNote = runtimeId is "python" or "node" && !WindowsDiscovery.IsCodexSandboxReadable(clean)
            ? " (aviso: carpeta restringida para el sandbox de Codex)"
            : "";
        return (true, version, $"{version} guardado{sandboxNote}.");
    }

    internal static void ClearManualOverride(string runtimeId) => SaveOverride(runtimeId, null);

    private static void SaveOverride(string runtimeId, string? path)
    {
        switch (runtimeId.ToLowerInvariant())
        {
            case "python": AppSettings.SavePythonExecutablePath(path); break;
            case "node": AppSettings.SaveNodeExecutablePath(path); break;
            case "uv": AppSettings.SaveUvxExecutablePath(path); break;
            case "docker": AppSettings.SaveDockerExecutablePath(path); break;
        }
        InvalidateCache();
    }

    /// <summary>
    /// Downloads, SHA-256 verifies, extracts, smoke-tests, and atomically installs an official
    /// portable runtime ("python", "node", or "uv") into %LOCALAPPDATA%\QuotaLab-Runtimes.
    /// Zero UAC required and never modifies existing host installations.
    /// </summary>
    internal static async Task<RuntimeDiagnostic[]> InstallPortableAsync(
        string runtimeId,
        IProgress<string>? progress,
        CancellationToken cancellation)
    {
        switch (runtimeId.ToLowerInvariant())
        {
            case "python":
                await PortableRuntimeInstaller.InstallPythonAsync(progress, cancellation).ConfigureAwait(false);
                break;
            case "node":
                await PortableRuntimeInstaller.InstallNodeAsync(progress, cancellation).ConfigureAwait(false);
                break;
            case "uv":
                await PortableRuntimeInstaller.InstallUvAsync(progress, cancellation).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"No hay instalador portable automático para «{runtimeId}».");
        }
        ClearManualOverride(runtimeId);
        return await InspectAllAsync(forceRefresh: true).ConfigureAwait(false);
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

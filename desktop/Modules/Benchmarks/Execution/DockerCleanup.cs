using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Collection;

namespace QuotaLab.Modules.Benchmarks.Execution;

// A killed Python process cannot run its finally block. Never rely on the active
// Docker context or remove containers belonging to a different kind of run.
internal static class DockerCleanup
{
    internal static bool IsLabContainer(string id) => Regex.IsMatch(id, @"\Aql-lab-[a-f0-9]{32}\z");

    internal static bool IsLocalEngine(string? host) => host is { Length: > 0 and <= 4096 } &&
        Regex.IsMatch(host, @"\A(?:npipe:////\./pipe/|unix:///)[^/\\?#\x00-\x1f\x7f]+(?:/[^/\\?#\x00-\x1f\x7f]+)*\z");

    internal static ProcessStartInfo Command(string executable, string host, IReadOnlyList<string> names, bool hard51 = false)
    {
        var verified = hard51
            ? names.Count == 1 && Regex.IsMatch(names[0], @"\Aql-hard-[a-f0-9]{32}\z")
            : names.Count > 0 && names.All(IsLabContainer);
        if (!IsLocalEngine(host) || !verified)
            throw new InvalidDataException("No se pudo verificar el motor o los contenedores de la prueba.");
        var start = new ProcessStartInfo(executable) { CreateNoWindow = true, UseShellExecute = false };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("DOCKER_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["DOCKER_HOST"] = host;
        start.ArgumentList.Add("rm");
        start.ArgumentList.Add("-f");
        foreach (var id in names) start.ArgumentList.Add(id);
        return start;
    }

    internal static async Task FinishHard51Async(string stage)
    {
        var marker = Path.Combine(stage, ".active-container");
        try
        {
            if (!File.Exists(marker) || new FileInfo(marker).Length > 8192 ||
                File.ReadAllLines(marker) is not [var host, var container]) return;
            var docker = RuntimeManager.InspectById("docker").ExecutablePath ?? AppConfig.Current.ResolveDocker();
            if (string.IsNullOrWhiteSpace(docker)) return;
            using var process = Process.Start(Command(docker, host, [container], hard51: true));
            if (process is null) return;
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false); }
            catch (TimeoutException) { process.Kill(entireProcessTree: true); }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or Win32Exception) { /* The offline container also has a bounded lifetime. */ }
    }
}

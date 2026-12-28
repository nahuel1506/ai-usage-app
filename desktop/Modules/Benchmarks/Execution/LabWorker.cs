using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Collection;

namespace QuotaLab.Modules.Benchmarks.Execution;

// One short-lived worker per operation. Only a preview holds a live worker after a reply.
internal sealed class LabWorker : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Process process;
    private readonly Task<string> errors;
    private readonly string? docker;
    private readonly List<string> containers = [];
    private string? dockerHost;
    private int closed;

    internal LabWorker(bool legacyPreview = false)
    {
        var python = RuntimeManager.InspectById("python").ExecutablePath ?? AppConfig.Current.ResolvePython();
        var script = Collector.FindScript("laboratory.py");
        if (legacyPreview)
            docker = RuntimeManager.InspectById("docker").ExecutablePath ?? AppConfig.Current.ResolveDocker();
        var start = new ProcessStartInfo(python)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(script)!
        };
        foreach (var arg in new[] { "-I", "-B", "-X", "utf8", script }) start.ArgumentList.Add(arg);
        start.Environment.Remove("QUOTALAB_LAB_DOCKER");
        if (!string.IsNullOrEmpty(docker)) start.Environment["QUOTALAB_LAB_DOCKER"] = docker;
        start.Environment["QUOTALAB_DATA_DIR"] = AppConfig.Current.DataDir;
        start.Environment["CODEX_HOME"] = AppConfig.Current.ResolveCodexHome();
        process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar Python.");
        errors = process.StandardError.ReadToEndAsync();
    }

    internal async Task<JsonElement> SendAsync(object request, CancellationToken token,
        Action<LabMessage>? conversation = null, Func<bool, Task>? measure = null, bool preview = false,
        Action<LabUsage>? usage = null)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, Json).AsMemory(), token).ConfigureAwait(false);
        while (await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var msg = document.RootElement;
            if (msg.TryGetProperty("container", out var name))
            {
                var host = msg.GetProperty("dockerHost").GetString();
                if (name.GetString() is not { } id || !IsContainer(id) || !IsLocalEngine(host) ||
                    dockerHost is not null && dockerHost != host)
                    throw new InvalidDataException("El entorno cambió de motor o no confirmó un contenedor local.");
                dockerHost = host;
                containers.Add(id);
            }
            if (usage is not null && msg.TryGetProperty("usage", out var sample))
                usage(sample.Deserialize<LabUsage>(Json) ?? throw new InvalidDataException("Medición ilegible."));
            if (conversation is not null && msg.TryGetProperty("conversation", out var entry))
            {
                var kind = entry.GetProperty("kind").GetString();
                if (kind is "assistant" or "tool" or "warning" && entry.GetProperty("text").GetString() is { Length: > 0 } text)
                    conversation(new(kind, text, DateTimeOffset.Now));
            }
            if (msg.TryGetProperty("quota", out var phase) && measure is not null)
            {
                await measure(phase.GetString() == "before").ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                await process.StandardInput.WriteLineAsync("ok").ConfigureAwait(false);
            }
            if (msg.TryGetProperty("error", out var error)) throw new InvalidOperationException(error.GetString());
            if (!msg.TryGetProperty("value", out var value)) continue;
            if (!preview) await process.WaitForExitAsync(token).ConfigureAwait(false);
            return value.Clone();
        }
        var detail = (await errors.WaitAsync(token).ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        throw new InvalidOperationException("El entorno se cerró sin entregar un resultado. " + detail);
    }

    internal void ClosePreview()
    {
        try { process.StandardInput.Close(); } catch (IOException) { }
        _ = Task.Run(async () =>
        {
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (Exception) { }
            finally { Dispose(); }
        });
    }

    private static bool IsContainer(string id) => Regex.IsMatch(id, @"\Aql-lab-[a-f0-9]{32}\z");

    private static bool IsLocalEngine(string? host) => host is { Length: > 0 and <= 4096 } &&
        Regex.IsMatch(host, @"\A(?:npipe:////\./pipe/|unix:///)[^/\\?#\x00-\x1f\x7f]+(?:/[^/\\?#\x00-\x1f\x7f]+)*\z");

    internal static ProcessStartInfo CleanupCommand(string executable, string host, IReadOnlyList<string> names)
    {
        if (!IsLocalEngine(host) || names.Count == 0 || !names.All(IsContainer))
            throw new InvalidDataException("No se pudo verificar el motor o los contenedores del Laboratorio.");
        var start = new ProcessStartInfo(executable) { CreateNoWindow = true, UseShellExecute = false };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("DOCKER_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        // The active Docker context may have changed while the worker was running.
        start.Environment["DOCKER_HOST"] = host;
        start.ArgumentList.Add("rm");
        start.ArgumentList.Add("-f");
        foreach (var id in names) start.ArgumentList.Add(id);
        return start;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        try
        {
            if (process.HasExited && process.ExitCode == 0) return;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
                }
            }
            catch (InvalidOperationException) { } // Worker exited between the check and Kill.
            if (containers.Count == 0 || docker is null || dockerHost is null) return;
            using var cleanup = Process.Start(CleanupCommand(docker, dockerHost, containers));
            if (cleanup is not null && !cleanup.WaitForExit(8000)) cleanup.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { process.Dispose(); }
    }
}

internal sealed class LabPreview(LabWorker worker, Uri url) : IDisposable
{
    private LabWorker? active = worker;
    internal Uri Url { get; } = url;
    public void Dispose() => Interlocked.Exchange(ref active, null)?.ClosePreview();
}

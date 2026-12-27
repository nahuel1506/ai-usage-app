using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Storage;

namespace QuotaLab.Modules.Benchmarks.Execution;

internal sealed record BenchmarkCommand(
    string Executable, string[] Arguments, TimeSpan? Timeout, string? AdapterDirectory = null)
{
    // Probes need the complete response. Long runs forward each line without retaining the transcript.
    internal Task<(int ExitCode, string Output)> CaptureAsync(CancellationToken token) =>
        ExecuteAsync(token, null, null, null);

    internal async Task<int> StreamAsync(
        CancellationToken token, Action<string> onLine, Action<Process> onStarted, string? logPath)
    {
        var result = await ExecuteAsync(token, onLine, onStarted, logPath).ConfigureAwait(false);
        return result.ExitCode;
    }

    private async Task<(int ExitCode, string Output)> ExecuteAsync(
        CancellationToken externalCancellation, Action<string>? onLine, Action<Process>? onStarted, string? logPath)
    {
        externalCancellation.ThrowIfCancellationRequested();
        var bmCfg = AppConfig.Current.Benchmarks;
        var start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = BenchmarkStore.BenchmarkJobs,
        };
        Directory.CreateDirectory(start.WorkingDirectory);
        foreach (var argument in Arguments) start.ArgumentList.Add(argument);
        foreach (var name in bmCfg.StrippedEnvVars) start.Environment.Remove(name);
        start.Environment["DOCKER_CONTEXT"] = bmCfg.DockerContext;
        start.Environment["PYTHONUTF8"] = "1";
        if (AdapterDirectory is not null)
        {
            start.Environment["PYTHONPATH"] = AdapterDirectory;
            start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            if (PortableRuntime.Root is { } root)
                start.Environment["PATH"] = Path.Combine(root, "runtime") + Path.PathSeparator + start.Environment["PATH"];
        }
        if (logPath is not null) Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        using var localLog = logPath is null ? null : TextWriter.Synchronized(new StreamWriter(logPath, append: true) { AutoFlush = true });
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new InvalidOperationException("No se pudo iniciar el ejecutor del benchmark.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(externalCancellation);
        if (Timeout.HasValue) linked.CancelAfter(Timeout.Value);
        var token = linked.Token;
        var output = onLine is null ? new StringBuilder() : null;

        async Task ReadAsync(StreamReader reader, bool stderr)
        {
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (!stderr) output?.AppendLine(line);
                if (onLine is null) continue;
                var message = stderr ? "[stderr] " + line : line;
                onLine(message);
                localLog?.WriteLine($"[{DateTime.Now:HH:mm:ss}] {message}");
            }
        }

        var stdout = Task.Run(() => ReadAsync(process.StandardOutput, false), token);
        var stderr = Task.Run(() => ReadAsync(process.StandardError, true), token);
        try
        {
            onStarted?.Invoke(process);
            // A failed reader can leave the child blocked on a full pipe, even when the run has no timeout.
            var exit = process.WaitForExitAsync(token);
            await foreach (var completed in Task.WhenEach(exit, stdout, stderr).WithCancellation(token).ConfigureAwait(false))
                await completed.ConfigureAwait(false);
            return (process.ExitCode, output?.ToString() ?? "");
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            linked.Cancel();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
            try { await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
            throw;
        }
    }
}

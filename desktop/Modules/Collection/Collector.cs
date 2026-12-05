using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AIUsage.Core.Config;
using AIUsage.Core.Models;

namespace AIUsage.Modules.Collection;

internal sealed class Collector
{
    internal static int IntervalSeconds => AppConfig.Current.Collector.IntervalSeconds;
    private static string? cachedCodexPath;
    private static readonly SemaphoreSlim CodexPathLock = new(1, 1);

    private readonly ProviderKind provider;
    private readonly string script;

    internal static string Recordings => Path.Combine(AppConfig.Current.DataDir, "poc");

    internal Collector(ProviderKind provider)
    {
        this.provider = provider;
        script = FindScript(provider == ProviderKind.Codex ? "codex-poc.mjs" : "antigravity-poc.mjs");
    }

    internal static string FindScript(string fileName) =>
        AppConfig.FindBundledFile("poc", fileName)
        ?? throw new FileNotFoundException($"No se encontró la sonda {fileName} en la carpeta del proyecto.");

    internal async Task<Process> StartAsync(bool watch, bool quotaOnly = false, bool benchmarkModels = false)
    {
        var start = new ProcessStartInfo(AppConfig.Current.ResolveNode())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(script)!,
        };
        start.ArgumentList.Add(script);
        start.ArgumentList.Add("--json");
        if (benchmarkModels) start.ArgumentList.Add("--benchmark-models");
        else if (quotaOnly) start.ArgumentList.Add("--quota-only");
        else
        {
            start.ArgumentList.Add("--details");
            start.ArgumentList.Add("--question-previews");
            start.ArgumentList.Add("--session-view");
            start.ArgumentList.Add("--desktop-stream");
        }
        if (watch)
        {
            start.ArgumentList.Add("--watch");
            start.ArgumentList.Add("--interval");
            start.ArgumentList.Add(IntervalSeconds.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--stop-on-stdin-close");
        }
        if (provider == ProviderKind.Codex)
        {
            var codexPath = await GetCodexPathAsync().ConfigureAwait(false);
            if (codexPath is not null)
            {
                start.ArgumentList.Add("--codex");
                start.ArgumentList.Add(codexPath);
            }
        }
        return Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el colector.");
    }

    internal static async Task<string?> GetCodexPathAsync()
    {
        if (File.Exists(cachedCodexPath)) return cachedCodexPath;
        await CodexPathLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!File.Exists(cachedCodexPath))
                cachedCodexPath = await FindCodexAsync().ConfigureAwait(false);
            return cachedCodexPath;
        }
        finally
        {
            CodexPathLock.Release();
        }
    }

    private static async Task<string?> FindCodexAsync()
    {
        if (AppConfig.Current.ResolveCodexOverride() is { } envOverride)
            return envOverride;

        var appxName = AppConfig.Current.Tools.CodexAppxPackageName;
        foreach (var process in Process.GetProcessesByName("codex"))
        {
            using (process)
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (path is not null && Path.GetFileName(path).Equals("codex.exe", StringComparison.OrdinalIgnoreCase)
                        && path.Contains($@"\WindowsApps\{appxName}_", StringComparison.OrdinalIgnoreCase))
                        return path;
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }

        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        try
        {
            var query = new ProcessStartInfo(powershell)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            };
            query.ArgumentList.Add("-NoProfile");
            query.ArgumentList.Add("-NonInteractive");
            query.ArgumentList.Add("-Command");
            var safePkg = appxName.Replace("'", "''");
            query.ArgumentList.Add($"$package = Get-AppxPackage -Name '{safePkg}' -ErrorAction SilentlyContinue | Sort-Object Version -Descending | Select-Object -First 1; if ($package) {{ Join-Path $package.InstallLocation 'app/resources/codex.exe' }}");
            using var process = Process.Start(query);
            if (process is null) return FindStandaloneCodex();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                var path = (await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false)).Trim();
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (Win32Exception) { }
        catch (InvalidOperationException) { }
        return FindStandaloneCodex();
    }

    private static string? FindStandaloneCodex()
    {
        if (AppConfig.FindOnPath("codex.exe") is { } onPath) return onPath;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var standalone = Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe");
        if (File.Exists(standalone)) return standalone;

        var shim = AppConfig.FindOnPath("codex.cmd");
        var npm = shim is null ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm")
            : Path.GetDirectoryName(shim)!;
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var target = arch == "arm64" ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";
        var modules = Path.Combine(npm, "node_modules");
        foreach (var root in new[] { Path.Combine(modules, "@openai", "codex", "node_modules"), modules })
        {
            var bundled = Path.Combine(root, "@openai", "codex-win32-" + arch, "vendor", target, "bin", "codex.exe");
            if (File.Exists(bundled)) return bundled;
        }
        var legacy = Path.Combine(modules, "@openai", "codex", "vendor", target, "codex", "codex.exe");
        return File.Exists(legacy) ? legacy : null;
    }

    internal static async Task StopAsync(Process process)
    {
        if (process.HasExited) return;
        try { process.StandardInput.Close(); } catch (IOException) { }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(AppConfig.Current.Collector.StopTimeoutSeconds));
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
    }

    internal static JsonElement? Decode(string line)
    {
        if (string.IsNullOrEmpty(line) || line.Length > AppConfig.Current.Collector.MaxJsonLineBytes) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    internal static Task<List<QuotaSample>> LoadSavedAsync(ProviderKind provider, string accountScope) => Task.Run(async () =>
    {
        var result = new List<QuotaSample>();
        if (!Directory.Exists(Recordings)) return result;
        var colCfg = AppConfig.Current.Collector;
        var pattern = provider == ProviderKind.Codex ? "codex-*.jsonl" : "antigravity-*.jsonl";
        var files = new DirectoryInfo(Recordings).EnumerateFiles(pattern)
            .OrderByDescending(file => file.LastWriteTimeUtc).Take(colCfg.MaxSavedFiles);
        foreach (var file in files)
        {
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
                if (stream.Length > colCfg.MaxTailBytes) stream.Seek(-colCfg.MaxTailBytes, SeekOrigin.End);
                using var reader = new StreamReader(stream);
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                    if (Decode(line) is { } root && QuotaSample.From(root, true, provider) is { } sample &&
                        (sample.AccountScope == accountScope ||
                         (provider == ProviderKind.Antigravity && sample.AccountScope is null)))
                        result.Add(sample);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result.OrderBy(sample => sample.At).TakeLast(500).ToList();
    });
}

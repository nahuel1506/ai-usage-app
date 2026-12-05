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
        if (IsUsableCodexPath(cachedCodexPath)) return cachedCodexPath;
        await CodexPathLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsUsableCodexPath(cachedCodexPath))
                cachedCodexPath = await FindCodexAsync().ConfigureAwait(false);
            return cachedCodexPath;
        }
        finally
        {
            CodexPathLock.Release();
        }
    }

    private static bool IsUsableCodexPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (File.Exists(path)) return true;
        // Restricted WindowsApps ACLs can make File.Exists return false even for an executable Appx binary.
        var appxName = AppConfig.Current.Tools.CodexAppxPackageName;
        return path.Contains($@"\WindowsApps\{appxName}_", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string?> FindCodexAsync()
    {
        if (AppConfig.Current.ResolveCodexOverride() is { } envOverride)
            return envOverride;

        var appxName = AppConfig.Current.Tools.CodexAppxPackageName;
        string? runningFallback = null;
        foreach (var process in Process.GetProcessesByName("codex"))
        {
            using (process)
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (path is null || !Path.GetFileName(path).Equals("codex.exe", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (path.Contains($@"\WindowsApps\{appxName}_", StringComparison.OrdinalIgnoreCase))
                        return path;
                    if (runningFallback is null && File.Exists(path))
                        runningFallback = path;
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
        if (runningFallback is not null) return runningFallback;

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
            query.ArgumentList.Add("-ExecutionPolicy");
            query.ArgumentList.Add("Bypass");
            query.ArgumentList.Add("-Command");
            var safePkg = appxName.Replace("'", "''");
            query.ArgumentList.Add(
                $"$package = Get-AppxPackage -Name '{safePkg}' -ErrorAction SilentlyContinue | Sort-Object Version -Descending | Select-Object -First 1; " +
                "if ($package) { " +
                "  $c1 = Join-Path $package.InstallLocation 'app\\resources\\codex.exe'; " +
                "  $c2 = Join-Path $package.InstallLocation 'resources\\codex.exe'; " +
                "  if (Test-Path -LiteralPath $c1) { $c1 } elseif (Test-Path -LiteralPath $c2) { $c2 } else { $c1 } " +
                "}");
            using var process = Process.Start(query);
            if (process is not null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try
                {
                    var path = (await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false)).Trim();
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                    if (Path.IsPathFullyQualified(path) && IsUsableCodexPath(path)) return path;
                }
                catch (OperationCanceledException)
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (Win32Exception) { }
        catch (InvalidOperationException) { }
        return FindStandaloneCodex();
    }

    private static string? FindStandaloneCodex()
    {
        if (AppConfig.FindOnPath("codex.exe") is { } onPath) return onPath;

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var target = arch == "arm64" ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";

        foreach (var candidate in new[]
        {
            Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe"),
            Path.Combine(local, "Programs", "OpenAI", "Codex", "resources", "codex.exe"),
            Path.Combine(userProfile, ".local", "bin", "codex.exe"),
            Path.Combine(userProfile, ".cargo", "bin", "codex.exe"),
            Path.Combine(userProfile, ".bun", "bin", "codex.exe"),
            Path.Combine(userProfile, ".volta", "bin", "codex.exe"),
            Path.Combine(userProfile, "scoop", "shims", "codex.exe"),
            Path.Combine(userProfile, "scoop", "apps", "codex", "current", "codex.exe"),
        })
        {
            if (File.Exists(candidate)) return candidate;
        }

        // Check VS Code / Cursor / Windsurf / Antigravity official OpenAI Codex extensions
        var extBinFolders = arch == "arm64"
            ? new[] { "windows-aarch64", "windows-arm64", "windows-x86_64" }
            : new[] { "windows-x86_64", "windows-x64" };
        foreach (var ideFolder in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf", ".antigravity" })
        {
            var extRoot = Path.Combine(userProfile, ideFolder, "extensions");
            if (!Directory.Exists(extRoot)) continue;
            try
            {
                foreach (var extDir in Directory.EnumerateDirectories(extRoot, "openai.chatgpt-*")
                    .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    foreach (var binArch in extBinFolders)
                    {
                        var extCodex = Path.Combine(extDir, "bin", binArch, "codex.exe");
                        if (File.Exists(extCodex)) return extCodex;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Check npm / pnpm / nvm / global package installs
        var npmRoots = new List<string>();
        if (AppConfig.FindOnPath("codex.cmd") is { } shim && Path.GetDirectoryName(shim) is { } shimDir)
            npmRoots.Add(shimDir);
        npmRoots.Add(Path.Combine(appData, "npm"));
        npmRoots.Add(Path.Combine(local, "pnpm"));

        foreach (var npmDir in npmRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var modules = Path.Combine(npmDir, "node_modules");
            foreach (var root in new[] { Path.Combine(modules, "@openai", "codex", "node_modules"), modules })
            {
                var bundled = Path.Combine(root, "@openai", "codex-win32-" + arch, "vendor", target, "bin", "codex.exe");
                if (File.Exists(bundled)) return bundled;
            }
            var legacy = Path.Combine(modules, "@openai", "codex", "vendor", target, "codex", "codex.exe");
            if (File.Exists(legacy)) return legacy;

            var openaiDir = Path.Combine(modules, "@openai");
            if (Directory.Exists(openaiDir))
            {
                try
                {
                    var found = Directory.EnumerateFiles(openaiDir, "codex.exe", new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        MaxRecursionDepth = 6,
                        IgnoreInaccessible = true,
                    }).FirstOrDefault();
                    if (found is not null) return found;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return null;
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

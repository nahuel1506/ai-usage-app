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

    internal static void SetCodexPath(string? path)
    {
        CodexPathLock.Wait();
        try { cachedCodexPath = string.IsNullOrWhiteSpace(path) ? null : path.Trim(); }
        finally { CodexPathLock.Release(); }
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

    /// <summary>
    /// Resolves a candidate file (CLI binary, Electron Desktop Codex.exe, or npm/pnpm codex.cmd shim)
    /// to the real CLI `codex.exe` that speaks `app-server`.
    /// </summary>
    internal static string? ResolveCodexCliFromCandidate(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        var path = candidate.Trim();
        var dir = Path.GetDirectoryName(path);
        var name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return null;

        // If the candidate is an executable (including Electron Desktop Codex.exe), prefer its bundled CLI (`resources\codex.exe`).
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var nested in new[]
            {
                Path.Combine(dir, "resources", "codex.exe"),
                Path.Combine(dir, "app", "resources", "codex.exe"),
                Path.Combine(dir, "bin", "codex.exe"),
            })
            {
                if (!nested.Equals(path, StringComparison.OrdinalIgnoreCase) && IsUsableCodexPath(nested))
                    return nested;
            }
            // Guard against returning WindowsApps\OpenAI.Codex_*\app\Codex.exe (the Electron GUI) when resources\codex.exe is next to it.
            if (path.EndsWith(@"\app\Codex.exe", StringComparison.OrdinalIgnoreCase))
            {
                var appxCli = Path.Combine(dir, "resources", "codex.exe");
                if (IsUsableCodexPath(appxCli)) return appxCli;
            }
            return IsUsableCodexPath(path) ? path : null;
        }

        // If the candidate is an npm / pnpm / volta / yarn `.cmd` or `.ps1` shim, locate the native `codex.exe`.
        if (name.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            var target = arch == "arm64" ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";
            if (FindCodexInNpmRoot(dir, arch, target) is { } direct) return direct;

            // Parse referenced node_modules path inside the shim (handles pnpm/volta/custom prefixes).
            try
            {
                if (File.Exists(path))
                {
                    var text = File.ReadAllText(path);
                    foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                        text, @"[""']([^""']*node_modules[^""']*)[""']", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    {
                        var raw = match.Groups[1].Value
                            .Replace("%dp0%", dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                            .Replace("%~dp0", dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                            .Replace("$basedir", dir, StringComparison.OrdinalIgnoreCase)
                            .Replace('/', Path.DirectorySeparatorChar);
                        raw = Environment.ExpandEnvironmentVariables(raw);
                        var resolved = Path.IsPathRooted(raw) ? raw : Path.GetFullPath(Path.Combine(dir, raw));
                        var idx = resolved.IndexOf("node_modules", StringComparison.OrdinalIgnoreCase);
                        if (idx >= 0)
                        {
                            var parentOfNodeModules = resolved[..idx].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                            if (FindCodexInNpmRoot(parentOfNodeModules, arch, target) is { } fromShim)
                                return fromShim;
                        }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
        }

        return null;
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
        if (ResolveCodexCliFromCandidate(AppConfig.Current.ResolveCodexOverride()) is { } envOverride)
            return envOverride;

        if (ResolveCodexCliFromCandidate(AppSettings.Load().CodexExecutablePath) is { } savedPath)
            return savedPath;

        var appxName = AppConfig.Current.Tools.CodexAppxPackageName;
        string? runningFallback = null;
        foreach (var process in Process.GetProcessesByName("codex"))
        {
            using (process)
            {
                try
                {
                    var rawPath = process.MainModule?.FileName;
                    var resolved = ResolveCodexCliFromCandidate(rawPath);
                    if (resolved is null) continue;
                    if (resolved.Contains($@"\WindowsApps\{appxName}_", StringComparison.OrdinalIgnoreCase))
                        return resolved;
                    runningFallback ??= resolved;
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
                $"$pkgs = @(); " +
                $"$pkgs += @(Get-AppxPackage -Name '{safePkg}' -ErrorAction SilentlyContinue | Sort-Object Version -Descending); " +
                "$pkgs += @(Get-AppxPackage -Name '*Codex*' -ErrorAction SilentlyContinue | Where-Object { ($_.Name -like '*OpenAI*' -or $_.Publisher -like '*OpenAI*') -and $_.Name -notlike '*Runtime*' } | Sort-Object Version -Descending); " +
                "$seen = @{}; $found = $null; $fallback = $null; " +
                "foreach ($p in $pkgs) { " +
                "  if (-not $p -or -not $p.InstallLocation -or $seen[$p.InstallLocation]) { continue }; $seen[$p.InstallLocation] = $true; " +
                "  $c1 = Join-Path $p.InstallLocation 'app\\resources\\codex.exe'; " +
                "  $c2 = Join-Path $p.InstallLocation 'resources\\codex.exe'; " +
                "  if (Test-Path -LiteralPath $c1) { $found = $c1; break }; " +
                "  if (Test-Path -LiteralPath $c2) { $found = $c2; break }; " +
                $"  if (-not $fallback -and $p.Name -eq '{safePkg}') {{ $fallback = $c1 }} " +
                "}; " +
                "if ($found) { $found } elseif ($fallback) { $fallback }");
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
        if (ResolveCodexCliFromCandidate(AppConfig.FindOnPath("codex.exe")) is { } onPath) return onPath;
        if (ResolveCodexCliFromCandidate(AppConfig.FindOnPath("codex.cmd")) is { } onCmd) return onCmd;

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var target = arch == "arm64" ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";

        foreach (var candidate in new[]
        {
            Path.Combine(local, "Microsoft", "WindowsApps", "codex.exe"),
            Path.Combine(local, "Microsoft", "WinGet", "Links", "codex.exe"),
            Path.Combine(local, "Programs", "OpenAI", "Codex", "app", "resources", "codex.exe"),
            Path.Combine(local, "Programs", "OpenAI", "Codex", "resources", "codex.exe"),
            Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe"),
            Path.Combine(local, "Programs", "Codex", "app", "resources", "codex.exe"),
            Path.Combine(local, "Programs", "Codex", "resources", "codex.exe"),
            Path.Combine(local, "Programs", "Codex", "bin", "codex.exe"),
            Path.Combine(programFiles, "OpenAI", "Codex", "app", "resources", "codex.exe"),
            Path.Combine(programFiles, "OpenAI", "Codex", "resources", "codex.exe"),
            Path.Combine(programFiles, "OpenAI", "Codex", "bin", "codex.exe"),
            Path.Combine(programFiles, "Codex", "resources", "codex.exe"),
            Path.Combine(userProfile, ".local", "bin", "codex.exe"),
            Path.Combine(userProfile, ".cargo", "bin", "codex.exe"),
            Path.Combine(userProfile, ".bun", "bin", "codex.exe"),
            Path.Combine(userProfile, ".volta", "bin", "codex.exe"),
            Path.Combine(userProfile, "scoop", "shims", "codex.exe"),
            Path.Combine(userProfile, "scoop", "apps", "codex", "current", "codex.exe"),
        })
        {
            if (ResolveCodexCliFromCandidate(candidate) is { } found) return found;
        }

        // Check WinGet packages folder and Squirrel-style %LOCALAPPDATA%\Codex\app-* folders
        foreach (var (rootDir, pattern, depth) in new[]
        {
            (Path.Combine(local, "Microsoft", "WinGet", "Packages"), "*Codex*", 5),
            (Path.Combine(local, "Codex"), "app-*", 4),
        })
        {
            if (FindCodexInSubfolders(rootDir, pattern, depth) is { } found) return found;
        }

        // Check VS Code / Cursor / Windsurf / Antigravity / Trae / Kiro / JetBrains extensions
        foreach (var ideFolder in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf", ".antigravity", ".trae", ".kiro" })
        {
            var extRoot = Path.Combine(userProfile, ideFolder, "extensions");
            if (FindCodexInSubfolders(extRoot, "openai.chatgpt-*", 5) is { } extFound) return extFound;
            if (FindCodexInSubfolders(extRoot, "*codex*", 5) is { } codexExtFound) return codexExtFound;
        }
        foreach (var jbRoot in new[] { Path.Combine(appData, "JetBrains"), Path.Combine(local, "JetBrains") })
        {
            if (!Directory.Exists(jbRoot)) continue;
            try
            {
                foreach (var ideDir in Directory.EnumerateDirectories(jbRoot))
                {
                    var pluginsDir = Path.Combine(ideDir, "plugins");
                    if (FindCodexInSubfolders(pluginsDir, "*codex*", 5) is { } jbCodex) return jbCodex;
                    if (FindCodexInSubfolders(pluginsDir, "*openai*", 5) is { } jbOpenAi) return jbOpenAi;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Check npm / pnpm / volta / yarn / nvm global package installs
        var npmRoots = new List<string>
        {
            Path.Combine(appData, "npm"),
            Path.Combine(local, "pnpm"),
            Path.Combine(local, "pnpm", "global", "5"),
            Path.Combine(local, "Yarn", "Data", "global"),
            Path.Combine(local, "Volta", "tools", "image", "packages", "@openai", "codex"),
        };
        foreach (var envVar in new[] { "NPM_CONFIG_PREFIX", "PNPM_HOME", "NVM_SYMLINK" })
        {
            if (Environment.GetEnvironmentVariable(envVar) is { Length: > 0 } dir)
                npmRoots.Add(dir);
        }
        if (Environment.GetEnvironmentVariable("NVM_HOME") is { Length: > 0 } nvmHome && Directory.Exists(nvmHome))
        {
            try { npmRoots.AddRange(Directory.EnumerateDirectories(nvmHome, "v*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).Take(6)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        foreach (var npmDir in npmRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (FindCodexInNpmRoot(npmDir, arch, target) is { } found) return found;
        }
        return null;
    }

    private static string? FindCodexInSubfolders(string rootDir, string folderPattern, int maxDepth)
    {
        if (!Directory.Exists(rootDir)) return null;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(rootDir, folderPattern)
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var found = Directory.EnumerateFiles(dir, "codex.exe", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = maxDepth,
                    IgnoreInaccessible = true,
                }).Select(ResolveCodexCliFromCandidate).FirstOrDefault(p => p is not null);
                if (found is not null) return found;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private static string? FindCodexInNpmRoot(string npmDir, string arch, string target)
    {
        if (string.IsNullOrWhiteSpace(npmDir) || !Directory.Exists(npmDir)) return null;
        var modules = Path.Combine(npmDir, "node_modules");
        foreach (var root in new[] { Path.Combine(modules, "@openai", "codex", "node_modules"), modules })
        {
            var bundled = Path.Combine(root, "@openai", "codex-win32-" + arch, "vendor", target, "bin", "codex.exe");
            if (File.Exists(bundled)) return bundled;
        }
        var legacy = Path.Combine(modules, "@openai", "codex", "vendor", target, "codex", "codex.exe");
        if (File.Exists(legacy)) return legacy;

        var directExe = Path.Combine(npmDir, "codex.exe");
        if (File.Exists(directExe)) return directExe;

        var openAiDir = Path.Combine(modules, "@openai");
        if (Directory.Exists(openAiDir))
        {
            try
            {
                var found = Directory.EnumerateFiles(openAiDir, "codex.exe", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = 6,
                    IgnoreInaccessible = true,
                }).Select(ResolveCodexCliFromCandidate).FirstOrDefault(p => p is not null);
                if (found is not null) return found;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        var pnpmDir = Path.Combine(modules, ".pnpm");
        if (FindCodexInSubfolders(pnpmDir, "*openai*codex*", 6) is { } pnpmFound)
            return pnpmFound;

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

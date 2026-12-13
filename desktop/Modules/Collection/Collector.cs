using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Collection;

internal sealed class Collector
{
    internal static int IntervalSeconds => AppConfig.Current.Collector.IntervalSeconds;
    private static string? cachedCodexPath;
    private static string? cachedAgyPath;
    private static string? cachedClaudePath;
    private static readonly SemaphoreSlim CodexPathLock = new(1, 1);
    private static readonly SemaphoreSlim AgyPathLock = new(1, 1);
    private static readonly SemaphoreSlim ClaudePathLock = new(1, 1);

    private readonly ProviderKind provider;
    private readonly string script;

    internal static string Recordings => Path.Combine(AppConfig.Current.DataDir, "poc");

    internal Collector(ProviderKind provider)
    {
        this.provider = provider;
        script = FindScript(provider switch
        {
            ProviderKind.Codex => "codex-poc.mjs",
            ProviderKind.Antigravity => "antigravity-poc.mjs",
            ProviderKind.ClaudeCode => "claude-poc.mjs",
            _ => throw new ArgumentOutOfRangeException(nameof(provider)),
        });
    }

    internal static string FindScript(string fileName) =>
        AppConfig.FindBundledFile("poc", fileName)
        ?? throw new FileNotFoundException($"No se encontró la sonda {fileName} en la carpeta del proyecto.");

    internal async Task<Process> StartAsync(bool watch, bool quotaOnly = false, bool benchmarkModels = false)
    {
        // Collectors run locally. The benchmark sandbox may prefer an older system Node.
        var nodeBin = AppConfig.Current.ResolveNode();
        if (!File.Exists(nodeBin))
            nodeBin = RuntimeManager.InspectById("node").ExecutablePath ?? nodeBin;
        var start = new ProcessStartInfo(nodeBin)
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
        start.Environment["QUOTALAB_DATA_DIR"] = AppConfig.Current.DataDir;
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
            var codexHome = CodexLocator.FindCodexHome();
            if (codexHome is not null)
            {
                start.ArgumentList.Add("--home");
                start.ArgumentList.Add(codexHome);
            }
        }
        else if (provider == ProviderKind.Antigravity)
        {
            var agyPath = await GetAgyPathAsync().ConfigureAwait(false);
            if (agyPath is not null)
            {
                start.ArgumentList.Add("--agy");
                start.ArgumentList.Add(agyPath);
            }
            var agHome = AntigravityLocator.FindAntigravityHome();
            if (agHome is not null)
            {
                start.ArgumentList.Add("--home");
                start.ArgumentList.Add(agHome);
            }
        }
        else if (provider == ProviderKind.ClaudeCode)
        {
            var claudePath = await GetClaudePathAsync().ConfigureAwait(false);
            if (claudePath is not null)
            {
                start.ArgumentList.Add("--claude");
                start.ArgumentList.Add(claudePath);
            }
            var claudeHome = ClaudeLocator.FindClaudeHome();
            if (claudeHome is not null)
            {
                start.ArgumentList.Add("--home");
                start.ArgumentList.Add(claudeHome);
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

    internal static void InvalidateCodexPath() => SetCodexPath(null);

    internal static void SetAgyPath(string? path)
    {
        AgyPathLock.Wait();
        try { cachedAgyPath = string.IsNullOrWhiteSpace(path) ? null : path.Trim(); }
        finally { AgyPathLock.Release(); }
    }

    internal static void InvalidateAgyPath() => SetAgyPath(null);

    internal static void SetClaudePath(string? path)
    {
        ClaudePathLock.Wait();
        try { cachedClaudePath = string.IsNullOrWhiteSpace(path) ? null : path.Trim(); }
        finally { ClaudePathLock.Release(); }
    }

    internal static void InvalidateClaudePath() => SetClaudePath(null);

    internal static string? ResolveCodexCliFromCandidate(string? candidate) =>
        CodexLocator.ResolveCodexCliFromCandidate(candidate);

    internal static string? ResolveAgyCliFromCandidate(string? candidate) =>
        AntigravityLocator.ResolveAgyCliFromCandidate(candidate);

    internal static string? ResolveClaudeCliFromCandidate(string? candidate) =>
        ClaudeLocator.ResolveClaudeCliFromCandidate(candidate);

    internal static async Task<string?> GetCodexPathAsync()
    {
        if (CodexLocator.IsUsableCodexPath(cachedCodexPath)) return cachedCodexPath;
        await CodexPathLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!CodexLocator.IsUsableCodexPath(cachedCodexPath))
                cachedCodexPath = await Task.Run(CodexLocator.FindCodexAsync).ConfigureAwait(false);
            return cachedCodexPath;
        }
        finally { CodexPathLock.Release(); }
    }

    internal static async Task<string?> GetAgyPathAsync()
    {
        if (AntigravityLocator.IsUsableAgyPath(cachedAgyPath)) return cachedAgyPath;
        await AgyPathLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!AntigravityLocator.IsUsableAgyPath(cachedAgyPath))
                cachedAgyPath = await Task.Run(AntigravityLocator.FindAgyCliAsync).ConfigureAwait(false);
            return cachedAgyPath;
        }
        finally { AgyPathLock.Release(); }
    }

    internal static async Task<string?> GetClaudePathAsync()
    {
        if (ClaudeLocator.IsUsableClaudePath(cachedClaudePath)) return cachedClaudePath;
        await ClaudePathLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!ClaudeLocator.IsUsableClaudePath(cachedClaudePath))
                cachedClaudePath = await Task.Run(ClaudeLocator.FindClaudeCliAsync).ConfigureAwait(false);
            return cachedClaudePath;
        }
        finally { ClaudePathLock.Release(); }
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
        using var document = OpenFrame(line);
        return document?.RootElement.Clone();
    }

    internal static JsonDocument? OpenFrame(string line)
    {
        if (string.IsNullOrEmpty(line) || line.Length > AppConfig.Current.Collector.MaxJsonLineBytes) return null;
        try
        {
            var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
            document.Dispose();
            return null;
        }
        catch (JsonException) { return null; }
    }

    internal static Task<BalanceHistory> ReadBalanceWeekAsync(ProviderKind provider, string scope, DateTimeOffset before,
        string? directory = null) => Task.Run(() =>
    {
        var history = new BalanceHistory();
        var start = before.AddDays(-7);
        var folder = new DirectoryInfo(directory ?? Recordings);
        if (!folder.Exists) return history;
        foreach (var file in folder.EnumerateFiles(provider.Tag() + "-*.jsonl")
                     .Where(f => f.LastWriteTimeUtc >= start.UtcDateTime ||
                         f.Name.EndsWith(before.ToString("yyyy-MM") + ".jsonl", StringComparison.OrdinalIgnoreCase) ||
                         f.Name.EndsWith(start.ToString("yyyy-MM") + ".jsonl", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    using var doc = OpenFrame(line);
                    if (doc is null || doc.RootElement.Text("accountScope") != scope ||
                        QuotaSample.From(doc.RootElement, true, provider) is not { } sample ||
                        sample.At < start || sample.At >= before) continue;
                    history.Record(BalanceFrame.From(sample));
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return history;
    });

    internal static Task<List<QuotaSample>> LoadSavedAsync(ProviderKind provider, string accountScope) => Task.Run(async () =>
    {
        var result = new List<QuotaSample>();
        if (!Directory.Exists(Recordings)) return result;
        var colCfg = AppConfig.Current.Collector;
        var pattern = provider switch
        {
            ProviderKind.Codex => "codex-*.jsonl",
            ProviderKind.Antigravity => "antigravity-*.jsonl",
            ProviderKind.ClaudeCode => "claude-*.jsonl",
            _ => "codex-*.jsonl",
        };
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
                         (provider != ProviderKind.Codex && sample.AccountScope is null)))
                        result.Add(sample);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result.OrderBy(sample => sample.At).TakeLast(500).ToList();
    });
}

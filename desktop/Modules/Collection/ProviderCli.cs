using QuotaLab.Core.Config;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Collection;

// One binding per executable. Discovery and manual selection use the same validator and cache.
internal sealed class ProviderCli(
    string argument, Func<Task<string?>> discover, Func<string?, bool> isUsable,
    Func<string?, string?> resolveCandidate, Action<string?> savePath,
    Func<string?> findHome, Func<string?, bool> hasInstallation)
{
    private static readonly Dictionary<ProviderKind, ProviderCli> Tools = new()
    {
        [ProviderKind.Codex] = new("--codex",
            discover: () => Task.Run(CodexLocator.FindCodexAsync),
            isUsable: CodexLocator.IsUsableCodexPath,
            resolveCandidate: CodexLocator.ResolveCodexCliFromCandidate,
            savePath: AppSettings.SaveCodexExecutablePath,
            findHome: CodexLocator.FindCodexHome,
            hasInstallation: CodexLocator.HasCodexData),
        [ProviderKind.Antigravity] = new("--agy",
            discover: () => Task.Run(AntigravityLocator.FindAgyCli),
            isUsable: WindowsDiscovery.IsUsableCliPath,
            resolveCandidate: AntigravityLocator.ResolveAgyCliFromCandidate,
            savePath: AppSettings.SaveAgyExecutablePath,
            findHome: AntigravityLocator.FindAntigravityHome,
            hasInstallation: home => AntigravityLocator.HasAntigravityData(home) || AntigravityLocator.FindDesktop() is not null),
        [ProviderKind.ClaudeCode] = new("--claude",
            discover: () => Task.Run(ClaudeLocator.FindClaudeCli),
            isUsable: WindowsDiscovery.IsUsableCliPath,
            resolveCandidate: ClaudeLocator.ResolveClaudeCliFromCandidate,
            savePath: AppSettings.SaveClaudeExecutablePath,
            findHome: ClaudeLocator.FindClaudeHome,
            hasInstallation: ClaudeLocator.HasInstallation),
    };

    internal static ProviderCli For(ProviderKind kind) => Tools[kind];
    private readonly CliPathCache paths = new(discover, isUsable);
    internal string Argument { get; } = argument;
    internal string? FindHome() => findHome();
    internal string MissingReason { get; } = argument[2..] + "-missing";

    internal static async Task<ProviderInstallation> DetectAsync(ProviderKind kind)
    {
        var cli = For(kind);
        var path = await cli.GetPathAsync().ConfigureAwait(false);
        // A desktop installation or local history may exist without a quota reader.
        var detected = path is not null || await Task.Run(cli.HasLocalInstall).ConfigureAwait(false);
        return new(kind, path, detected);
    }

    private bool HasLocalInstall() => hasInstallation(findHome());

    internal Task<string?> GetPathAsync() => paths.GetAsync();
    internal void Invalidate() => paths.Set(null);

    internal bool TrySetExecutable(string candidate)
    {
        var path = resolveCandidate(candidate);
        if (path is null) return false;
        savePath(path);
        paths.Set(path);
        return true;
    }
}

internal sealed record ProviderInstallation(ProviderKind Kind, string? CliPath, bool Detected);

// Manual configuration must not wait for an installation scan on the UI thread.
// Replacing the pending task also prevents its result from undoing the user's choice.
internal sealed class CliPathCache(Func<Task<string?>> find, Func<string?, bool> usable)
{
    private readonly object gate = new();
    private string? cached;
    private Task<string?>? pending;

    internal void Set(string? path)
    {
        lock (gate)
        {
            cached = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
            pending = null;
        }
    }

    internal async Task<string?> GetAsync()
    {
        Task<string?> search;
        lock (gate)
        {
            if (usable(cached)) return cached;
            search = pending ??= find();
        }
        try
        {
            var result = await search.ConfigureAwait(false);
            lock (gate)
            {
                if (search == pending)
                {
                    cached = result;
                    pending = null;
                }
                return cached;
            }
        }
        catch
        {
            lock (gate)
            {
                if (search == pending) pending = null;
                else if (usable(cached)) return cached;
            }
            throw;
        }
    }
}

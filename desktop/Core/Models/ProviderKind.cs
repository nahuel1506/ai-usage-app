namespace QuotaLab.Core.Models;

internal enum ProviderKind
{
    Codex,
    Antigravity,
    ClaudeCode,
}

internal static class ProviderKindExtensions
{
    // The tag is persisted in captures. The CLI name is part of the Python protocol.
    private readonly record struct Identity(string Tag, string Display, string Cli, string DefaultPool);

    private static Identity Describe(ProviderKind kind) => kind switch
    {
        ProviderKind.Codex => new("codex", "Codex", "Codex", "codex"),
        ProviderKind.Antigravity => new("antigravity", "Antigravity", "Antigravity", "gemini"),
        ProviderKind.ClaudeCode => new("claude", "Claude Code", "Claude", "claude"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static readonly Dictionary<string, ProviderKind> Names = BuildNames();

    private static Dictionary<string, ProviderKind> BuildNames()
    {
        var names = new Dictionary<string, ProviderKind>(StringComparer.OrdinalIgnoreCase)
        {
            ["claude-code"] = ProviderKind.ClaudeCode,
        };
        foreach (var kind in Enum.GetValues<ProviderKind>())
        {
            var id = Describe(kind);
            names[id.Tag] = names[id.Display] = names[id.Cli] = names[kind.ToString()] = kind;
        }
        return names;
    }

    internal static string DisplayName(this ProviderKind kind) => Describe(kind).Display;
    internal static string CliName(this ProviderKind kind) => Describe(kind).Cli;
    internal static string Tag(this ProviderKind kind) => Describe(kind).Tag;
    internal static string DefaultPool(this ProviderKind kind) => Describe(kind).DefaultPool;

    internal static bool TryParseName(string? name, out ProviderKind kind) =>
        Names.TryGetValue(name?.Trim() ?? "", out kind);

    // A provider's default display group is not evidence that a particular model used it.
    internal const string UnknownPool = "unknown";
    internal static string? ModelPool(this ProviderKind kind, string? model, string? reported = null)
    {
        if (kind != ProviderKind.Antigravity) return kind.DefaultPool();
        if (!string.IsNullOrWhiteSpace(reported))
        {
            var pool = reported.Trim().ToLowerInvariant();
            return pool == UnknownPool ? null : pool;
        }
        return ModelFamilies.Identify(model) switch
        {
            ModelFamily.Gemini => "gemini",
            ModelFamily.Claude or ModelFamily.OpenAI => "claude_gpt",
            _ => null,
        };
    }
}

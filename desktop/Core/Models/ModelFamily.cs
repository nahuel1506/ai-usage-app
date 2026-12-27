namespace QuotaLab.Core.Models;

internal enum ModelFamily { Unknown, OpenAI, Claude, Gemini, Orchestrator }

internal static class ModelFamilies
{
    // A model can run through several providers. Its name alone never identifies the account.
    internal static ModelFamily Identify(string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName)) return ModelFamily.Unknown;
        var name = modelName.Trim();
        const StringComparison match = StringComparison.OrdinalIgnoreCase;
        if (name.Contains("orchestrator", match)) return ModelFamily.Orchestrator;
        if (name.Contains("gemini", match)) return ModelFamily.Gemini;
        if (name.Contains("claude", match) || name.Contains("opus", match) ||
            name.Contains("sonnet", match) || name.Contains("haiku", match)) return ModelFamily.Claude;
        if (name.Contains("gpt", match) || name.Contains("codex", match) ||
            name.StartsWith("o1", match) || name.StartsWith("o3", match) || name.StartsWith("o4", match))
            return ModelFamily.OpenAI;
        return ModelFamily.Unknown;
    }
}

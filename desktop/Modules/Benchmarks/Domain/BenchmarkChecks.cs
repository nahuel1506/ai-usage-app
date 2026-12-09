using System.Text.RegularExpressions;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Benchmarks.Domain;

// Shared by the leaderboard, comparison and history, including older evaluations
// that only recorded failed tests in the detail text.
internal static class BenchmarkChecks
{
    internal static string HumanizeTestName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var name = raw.Trim();
        if (name.Contains("::", StringComparison.Ordinal))
            name = name.Split("::").Last();
        var numMatch = Regex.Match(name, @"^test_(\d+)_(.+)$", RegexOptions.IgnoreCase);
        if (numMatch.Success)
        {
            var body = numMatch.Groups[2].Value.Replace('_', ' ').Trim();
            if (body.Length > 0) body = char.ToUpper(body[0], Locale) + body[1..];
            return $"#{numMatch.Groups[1].Value} · {body}";
        }
        if (name.StartsWith("test_", StringComparison.OrdinalIgnoreCase))
            name = name[5..];
        var clean = name.Replace('_', ' ').Trim();
        return clean.Length > 0 ? char.ToUpper(clean[0], Locale) + clean[1..] : raw;
    }

    internal static string[] ExtractFailedTests(BenchmarkEvaluation? eval)
    {
        if (eval is null) return [];
        if (eval.FailedTests is { Length: > 0 } explicitList) return explicitList;
        if (string.IsNullOrWhiteSpace(eval.Detail)) return [];
        var marker = "Fallaron:";
        var idx = eval.Detail.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return [];
        var rest = eval.Detail[(idx + marker.Length)..].Trim();
        return rest.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

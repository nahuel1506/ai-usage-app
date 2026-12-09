using System.Text.RegularExpressions;

namespace QuotaLab.Presentation.Views.Benchmarks;

// The saved unified diff contains excerpts, not a copy of either file.
internal sealed record LabDiffLine(string Before, string After, bool Changed = false)
{
    internal static IReadOnlyList<LabDiffLine> Parse(string patch)
    {
        var rows = new List<LabDiffLine>();
        var removed = new List<string>();
        var added = new List<string>();
        bool inHunk = false;
        int before = 0, after = 0;

        void Flush()
        {
            for (int i = 0; i < Math.Max(removed.Count, added.Count); i++)
                rows.Add(new(removed.ElementAtOrDefault(i) ?? "", added.ElementAtOrDefault(i) ?? "", true));
            removed.Clear();
            added.Clear();
        }

        foreach (var line in patch.Split('\n'))
        {
            var header = Regex.Match(line, @"^@@ -([0-9]+)(?:,[0-9]+)? \+([0-9]+)(?:,[0-9]+)? @@");
            if (header.Success && int.TryParse(header.Groups[1].Value, out before)
                && int.TryParse(header.Groups[2].Value, out after))
            {
                Flush();
                if (inHunk) rows.Add(new("…", "…"));
                inHunk = true;
            }
            else if (inHunk && line.StartsWith('-')) removed.Add($"{before++,-4} − {line[1..]}");
            else if (inHunk && line.StartsWith('+')) added.Add($"{after++,-4} + {line[1..]}");
            else
            {
                Flush();
                if (inHunk && line.StartsWith(' '))
                    rows.Add(new($"{before++,-4}   {line[1..]}", $"{after++,-4}   {line[1..]}"));
                else if (!line.StartsWith("--- a/", StringComparison.Ordinal) && !line.StartsWith("+++ b/", StringComparison.Ordinal))
                    rows.Add(new("", line)); // Binary, permission-only changes and truncation notices.
            }
        }
        Flush();
        return rows;
    }
}

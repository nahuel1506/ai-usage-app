using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Charts;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private sealed record DistributionRow(ActivityDirectoryEntry Entry, int Index, Brush Color, double?[] Bars);

    // The table and the chronological strip are independent views of the same window.
    // Sorting and paging the table must never move the current prompt or recolor the arcs.
    private sealed class ActivityFeed
    {
        internal readonly ChatBlockSelection Period;
        internal readonly bool Chats;
        internal readonly DistributionRow[] Rows;
        internal readonly ActivityMoment[] Prompts;
        internal readonly double Maximum;
        internal readonly ActivityRing Ring = new() { Width = 168, Height = 168 };
        internal readonly Action<string> Open;
        internal readonly Action<string> OpenChat;
        internal readonly ActivityDirectoryState State;
        internal bool Weekly => Period.Minutes == 10080;
        internal bool CanInspect(ActivityMoment? prompt) => inspect is not null && prompt is { Key.Length: > 0 };
        private readonly Action<ActivityPromptSelection>? inspect;
        private readonly double? cost;
        private readonly Dictionary<ActivityMoment, DistributionRow> origins = new(ReferenceEqualityComparer.Instance);

        internal ActivityFeed(ActivityDirectoryEntry[] entries, ChatBlockSelection period, DateTimeOffset? through, bool chats,
            ActivityDirectoryState state, Action<string> open, Action<string> openChat, Action<ActivityPromptSelection>? inspect)
        {
            (Period, Chats, State, Open, OpenChat, this.inspect) = (period, chats, state, open, openChat, inspect);
            var buckets = period.Start is { } start && period.End is { } end
                ? ActivityBuckets.Create(start, end, Weekly, through) : null;
            Rows = entries.OrderByDescending(e => e.Total).ThenByDescending(e => e.Last)
                .Select((entry, index) =>
                {
                    // A prompt can straddle a reset. Its value here already belongs to this slice.
                    var bars = buckets?.Sum(entry.Moments,
                        m => m.At < period.Start ? period.Start : m.At, m => m.Quota.Total) ?? [];
                    return new DistributionRow(entry, index, ActivityRing.ColorFor(index), bars);
                }).ToArray();
            Maximum = Rows.SelectMany(r => r.Bars).Max() ?? 0;
            foreach (var row in Rows)
                foreach (var prompt in row.Entry.Moments)
                    if (prompt.At.HasValue) origins.Add(prompt, row);
            // A stable sort preserves the same first prompt as the row for tied timestamps.
            Prompts = origins.Keys.OrderByDescending(m => m.At).ToArray();
            cost = entries.All(e => e.Usage.Cost.HasValue && !e.Usage.PartialCost) ? entries.Sum(e => e.Usage.Cost) : null;
        }

        internal DistributionRow Source(ActivityMoment prompt) => origins[prompt];

        internal void Inspect(ActivityMoment prompt)
        {
            if (!CanInspect(prompt)) return;
            var index = Array.IndexOf(Prompts, prompt);
            if (index >= 0) inspect!(new(Prompts, index, Period, cost));
        }

        internal IEnumerable<DistributionRow> Ordered()
        {
            double? Value(DistributionRow row) => State.Order switch
            {
                DirectoryOrder.LatestPrompt => row.Entry.Latest?.Quota.Total,
                DirectoryOrder.Recent => row.Entry.Last?.UtcTicks,
                DirectoryOrder.Api => row.Entry.Usage.Cost,
                _ => row.Entry.Total
            };
            return Rows.OrderBy(r => Value(r) is null)
                .ThenBy(r => State.Ascending ? Value(r) : -Value(r))
                .ThenByDescending(r => r.Entry.Last).ThenBy(r => r.Entry.Title, Core.Formatting.Formatters.TextOrder);
        }
    }
}

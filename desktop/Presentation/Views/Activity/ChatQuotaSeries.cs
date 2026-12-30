using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

// The period total is authoritative. A capped or incomplete subtotal cannot be
// distributed across prompts by assigning the difference to the previous ones.
internal sealed record ChatQuotaSeries(double? Last, double? Previous,
    ActivityBuckets? Buckets, double?[] Increments, string[] Labels)
{
    internal int? FirstEstimatedIndex { get; init; }
    internal double PartialPp { get; init; }
    internal MeasurementItem[] Segments { get; init; } = [];
    private readonly Dictionary<InteractionRow, int> promptIndices = new(ReferenceEqualityComparer.Instance);
    internal int[] PromptCounts { get; init; } = [];

    internal int? IndexOf(object? item) =>
        item is InteractionRow row && promptIndices.TryGetValue(row, out var index) ? index : null;

    internal static MeasurementItem? Overview(ActivityPeriod? period, ChatQuotaSeries? series)
    {
        if (period == null) return null;
        var partial = period.PartialPp ?? series?.PartialPp ?? 0;
        var parts = QuotaBreakdown.FromTotals(period.Value, partial, period.Estimated ?? 0);
        return new("Todo el chat", period.ValueLabel, period.DisplayValue.HasValue ? "en el chat" : "", parts);
    }

    internal string IntervalLabel(ActivityPeriod period, int index)
    {
        if (period.Start is not { } start || period.End is not { } end) return "";
        var daily = Buckets?.Daily ?? period.Weekly;
        var step = daily ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1);
        var from = start + index * step;
        var until = end - from > step ? from + step : end;
        var a = from.ToLocalTime();
        var b = until.ToLocalTime();
        if (!daily) return $"{a:HH:mm}–{b:HH:mm}";
        var day = a.ToString("d MMM", Locale).TrimEnd('.');
        if (a.TimeOfDay == TimeSpan.Zero && b.TimeOfDay == TimeSpan.Zero) return day;
        return $"{day}, {a:HH:mm} – {b.ToString("d MMM", Locale).TrimEnd('.')}, {b:HH:mm}";
    }

    internal static ChatQuotaSeries Create(ActivityPeriod? period, InteractionRow[] rows, DateTimeOffset? through = null)
    {
        if (period?.DisplayValue is not (>= 0 and var total)) return new(null, null, null, [], []);
        var latest = rows.MaxBy(r => r.At);
        var last = latest?.Quota.Attributed;
        double? previous = null;
        double estimated = 0, partial = 0;
        foreach (var row in rows)
        {
            if (row.Quota.Attributed is not { } value) continue;
            if (!ReferenceEquals(row, latest)) previous = previous.GetValueOrDefault() + value;
            if (row.Quota.Partial) partial += value;
            else if (!row.Quota.Complete) estimated += value;
        }
        if ((last is null && previous is null) ||
            Math.Abs(estimated - period.Estimated.GetValueOrDefault()) > .005 ||
            period.PartialPp is { } recorded && Math.Abs(partial - recorded) > .005 ||
            Math.Abs(total - last.GetValueOrDefault() - previous.GetValueOrDefault()) > .005)
            return new(null, null, null, [], []);

        var series = new ChatQuotaSeries(last, previous, null, [], [])
        {
            PartialPp = partial, Segments = new MeasurementItem[rows.Length]
        };
        // Use the same row identities after filtering, sorting or paging the journal.
        foreach (var prompt in rows.OrderByDescending(row => row.At))
        {
            var i = series.promptIndices.Count;
            series.promptIndices.Add(prompt, i);
            var split = QuotaBreakdown.FromPrompt(prompt.Quota);
            var amount = prompt.Quota.Attributed.HasValue
                ? ActivityPeriod.FormatTotal(split.Complete + split.Partial, split.Estimated) : prompt.Quota.Status;
            var name = i == 0 ? "Último prompt" : PromptPreview.ShortStamp(prompt.At);
            series.Segments[i] = new(prompt.Label, amount, "en el prompt", split, AccessibleName: $"{name} · {prompt.Label}");
        }
        if (period.Start is not { } start || period.End is not { } end) return series;
        var cutoff = period.Current ? through : null;
        var buckets = ActivityBuckets.Create(start, end, period.Weekly, cutoff);
        // Before a second day is available, show the hours since the actual reset.
        if (buckets.Daily && buckets.Labels.Length == 1)
            buckets = ActivityBuckets.Create(start, end, weekly: false, cutoff);
        int? firstEstimatedIndex = null;
        foreach (var row in rows)
        {
            var index = buckets.Index(row.At);
            if (index < 0) return series;
            if (row.Quota is { Value: null, Estimate.Pp: > 0 } && (firstEstimatedIndex is null || index < firstEstimatedIndex))
                firstEstimatedIndex = index;
        }
        var labels = buckets.Labels;
        var axis = "HORA";
        if (buckets.Daily)
        {
            var first = start.ToLocalTime();
            var spansMonths = first.Month != start.AddDays(labels.Length - 1).ToLocalTime().Month;
            axis = spansMonths ? "" : first.ToString("MMM", Locale).TrimEnd('.').ToUpper(Locale);
            if (spansMonths)
                labels = labels.Select((_, i) => start.AddDays(i).ToLocalTime().ToString("d MMM", Locale).TrimEnd('.')).ToArray();
        }
        var increments = buckets.Sum(rows, row => row.At, row => row.Quota.Attributed, out var counts);
        return series with
        {
            Buckets = buckets, Increments = increments, Labels = [axis, .. labels],
            PromptCounts = counts, FirstEstimatedIndex = firstEstimatedIndex
        };
    }
}

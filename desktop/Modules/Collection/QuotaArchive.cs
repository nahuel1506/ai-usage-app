using System.IO;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Collection;

// The chart needs the entire week. Initial display only needs the latest readings
// across all matching files, even when a machine recorded them out of order.
internal static class QuotaArchive
{
    private const int RecentCount = 500;

    private static IEnumerable<FileInfo> Files(ProviderKind provider, string? directory)
    {
        var folder = new DirectoryInfo(directory ?? Path.Combine(AppConfig.Current.DataDir, "poc"));
        return folder.Exists ? folder.EnumerateFiles(provider.Tag() + "-*.jsonl") : [];
    }

    internal static Task<BalanceHistory> ReadBalanceWeekAsync(ProviderKind provider, string scope,
        DateTimeOffset before, string? directory = null) => Task.Run(() =>
    {
        var history = new BalanceHistory();
        var start = before.AddDays(-7);
        var firstMonth = start.ToString("yyyy-MM") + ".jsonl";
        var lastMonth = before.ToString("yyyy-MM") + ".jsonl";
        var files = Files(provider, directory).Where(file =>
            file.LastWriteTimeUtc >= start.UtcDateTime ||
            file.Name.EndsWith(lastMonth, StringComparison.OrdinalIgnoreCase) ||
            file.Name.EndsWith(firstMonth, StringComparison.OrdinalIgnoreCase));
        Visit(files, provider, sample =>
        {
            if (sample.At >= start && sample.At < before && sample.AccountScope == scope)
                history.Record(BalanceFrame.From(sample));
        });
        return history;
    });

    internal static Task<List<QuotaSample>> LoadSavedAsync(ProviderKind provider, string accountScope,
        string? directory = null) => Task.Run(() =>
    {
        var config = AppConfig.Current.Collector;
        var files = Files(provider, directory).OrderByDescending(file => file.LastWriteTimeUtc).Take(config.MaxSavedFiles);
        // The read order breaks timestamp ties exactly as a stable sort followed by TakeLast.
        var recent = new PriorityQueue<QuotaSample, (DateTimeOffset At, long Order)>(RecentCount);
        long order = 0;
        Visit(files, provider, sample =>
        {
            var scope = sample.AccountScope;
            if (scope != accountScope && (provider == ProviderKind.Codex || scope is not null)) return;
            if (recent.Count == RecentCount)
            {
                if (sample.At < recent.Peek().At) return;
                recent.Dequeue();
            }
            recent.Enqueue(sample with { Root = sample.Root.Clone() }, (sample.At, order++));
        }, config.MaxTailBytes);
        var result = new List<QuotaSample>(recent.Count);
        while (recent.TryDequeue(out var sample, out _)) result.Add(sample);
        return result;
    });

    // A sample borrows its JSON document for the callback. Only retained samples need a clone.
    private static void Visit(IEnumerable<FileInfo> files, ProviderKind provider, Action<QuotaSample> accept,
        int? tailBytes = null)
    {
        foreach (var file in files)
        {
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
                if (tailBytes is { } limit && stream.Length > limit) stream.Seek(-limit, SeekOrigin.End);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    using var document = Collector.OpenFrame(line);
                    if (document is not null && QuotaSample.From(document.RootElement, true, provider) is { } sample)
                        accept(sample);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

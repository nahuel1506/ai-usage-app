using System.IO;
using System.Text;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Benchmarks.Storage;

internal sealed record PersistedQueueItem(
    string ItemId,
    string TaskId,
    string BatchId,
    int Slot,
    int Round,
    string Provider,
    string QuotaPool,
    string Model,
    string EffortRaw,
    string EffortLabel,
    string VariantId,
    bool WithSkills,
    bool SlotComparesSkills,
    string Status, // "pending" | "completed" | "failed"
    string[]? SkillPaths = null)
{
    internal ProviderKind Kind => ProviderKindExtensions.TryParseName(Provider, out var kind) ? kind
        : throw new InvalidDataException($"Proveedor desconocido en la cola de pruebas: {Provider}.");
}

internal sealed record PersistedBenchmarkQueue(
    string QueueId,
    DateTimeOffset CreatedAt,
    int Rounds,
    int NativeTimeoutSeconds,
    bool QuotaPauseEnabled,
    int QuotaPauseThresholdPct,
    bool Parallel,
    string[] SelectedSkillPaths,
    PersistedQueueItem[] Items)
{
    internal int PendingCount => Items.Count(i => string.Equals(i.Status, "pending", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Thread-safe, atomic JSON persistence for multi-provider benchmark queues (<c>benchmark-queue.json</c>).
/// Allows resuming unfinished benchmark suites across app restarts, pauses, or crashes.
/// </summary>
internal static class BenchmarkQueueStore
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly object SyncLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    internal static string QueueFilePath => Path.Combine(AppConfig.Current.DataDir, "benchmark-queue.json");

    internal static PersistedBenchmarkQueue? LoadPending()
    {
        lock (SyncLock)
        {
            var path = QueueFilePath;
            if (!File.Exists(path)) return null;
            try
            {
                var raw = File.ReadAllText(path, Encoding.UTF8);
                var queue = JsonSerializer.Deserialize<PersistedBenchmarkQueue>(raw, JsonOptions);
                if (queue is null || queue.Items is not { Length: > 0 } || queue.PendingCount == 0)
                    return null;
                return queue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
    }

    internal static void Save(PersistedBenchmarkQueue queue)
    {
        lock (SyncLock)
        {
            try
            {
                Directory.CreateDirectory(AppConfig.Current.DataDir);
                var path = QueueFilePath;
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(queue, JsonOptions), Utf8NoBom);
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void MarkItemStatus(string queueId, string itemId, string status)
    {
        lock (SyncLock)
        {
            var path = QueueFilePath;
            if (!File.Exists(path)) return;
            try
            {
                var raw = File.ReadAllText(path, Encoding.UTF8);
                var queue = JsonSerializer.Deserialize<PersistedBenchmarkQueue>(raw, JsonOptions);
                if (queue is null || !string.Equals(queue.QueueId, queueId, StringComparison.Ordinal)) return;
                var updated = queue.Items
                    .Select(item => string.Equals(item.ItemId, itemId, StringComparison.Ordinal)
                        ? item with { Status = status }
                        : item)
                    .ToArray();
                var next = queue with { Items = updated };
                if (next.PendingCount == 0)
                {
                    File.Delete(path);
                    return;
                }
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(next, JsonOptions), Utf8NoBom);
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }
    }

    internal static void Clear()
    {
        lock (SyncLock)
        {
            try
            {
                var path = QueueFilePath;
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}

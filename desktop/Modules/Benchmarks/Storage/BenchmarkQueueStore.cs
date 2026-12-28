using System.IO;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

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
    string[]? SkillPaths = null,
    string? SkillsDigest = null,
    string? AccountKey = null,
    string? Plan = null)
{
    internal ProviderKind Kind => ProviderKindExtensions.TryParseName(Provider, out var kind) ? kind
        : throw new InvalidDataException($"Proveedor desconocido en la cola de pruebas: {Provider}.");

    internal SkillOption[] ResolveSkills(IReadOnlyDictionary<string, SkillOption> catalog, string[] sharedPaths)
    {
        if (!WithSkills) return [];
        // Older queues only stored the selection for the entire batch.
        var paths = SkillPaths is { Length: > 0 } ? SkillPaths : sharedPaths;
        var selected = new List<SkillOption>();
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(path) || !catalog.TryGetValue(path, out var skill))
                throw new InvalidDataException("Falta una skill de la prueba. Revisá la carpeta de skills antes de reanudar.");
            selected.Add(skill);
        }
        if (selected.Count == 0)
            throw new InvalidDataException("La prueba requiere skills y no tiene ninguna seleccionada. Revisá la configuración.");
        return [.. selected];
    }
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
    PersistedQueueItem[] Items,
    int? Parallelism = null)
{
    // Legacy queues only authorized simultaneous runs in independent quota pools.
    internal bool RunsInParallel => Parallelism is null ? Parallel : Parallelism != 1;
    internal int PendingCount => Items.Count(i => string.Equals(i.Status, "pending", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Thread-safe, atomic JSON persistence for multi-provider benchmark queues (<c>benchmark-queue.json</c>).
/// Allows resuming unfinished benchmark suites across app restarts, pauses, or crashes.
/// </summary>
internal static class BenchmarkQueueStore
{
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
                using var input = File.OpenRead(path);
                var queue = JsonSerializer.Deserialize<PersistedBenchmarkQueue>(input, JsonOptions);
                if (queue is null || string.IsNullOrWhiteSpace(queue.QueueId) || queue.SelectedSkillPaths is null ||
                    queue.Parallelism < 0 ||
                    queue.Items is not { Length: > 0 } || queue.Items.Any(i => i == null ||
                        string.IsNullOrWhiteSpace(i.ItemId) || string.IsNullOrWhiteSpace(i.BatchId) ||
                        string.IsNullOrWhiteSpace(i.TaskId) || string.IsNullOrWhiteSpace(i.Model) ||
                        i.Status is not ("pending" or "completed" or "failed")) ||
                    queue.Items.DistinctBy(i => i.ItemId).Count() != queue.Items.Length || queue.PendingCount == 0)
                    return null;
                return queue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
    }

    // Una tanda nueva nunca puede reemplazar el archivo de otra que quedó pendiente.
    internal static void Create(PersistedBenchmarkQueue queue)
    {
        lock (SyncLock) Write(queue, replace: false);
    }

    private static void Write(PersistedBenchmarkQueue queue, bool replace)
    {
        Directory.CreateDirectory(AppConfig.Current.DataDir);
        var path = QueueFilePath;
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = File.Create(tmp)) JsonSerializer.Serialize(output, queue, JsonOptions);
            File.Move(tmp, path, overwrite: replace);
        }
        finally { File.Delete(tmp); }
    }

    internal static void MarkItemStatus(string queueId, string itemId, string status)
    {
        lock (SyncLock)
        {
            var queue = LoadPending();
            if (queue?.QueueId != queueId || !queue.Items.Any(i => i.ItemId == itemId))
                throw new InvalidDataException("La cola cambió. Revisá los resultados guardados antes de reanudar.");
            var updated = queue.Items.Select(i => i.ItemId == itemId ? i with { Status = status } : i).ToArray();
            Update(queue with { Items = updated });
        }
    }

    // La escritura del resultado precede a la de la cola. Recuperar el intervalo entre
    // ambas evita volver a pagar una corrida que ya finalizó, incluso si falló los tests.
    internal static PersistedBenchmarkQueue? Reconcile(IEnumerable<BenchmarkRun> local)
    {
        lock (SyncLock)
        {
            var queue = LoadPending();
            if (queue == null) return null;
            var batches = queue.Items.Select(i => i.BatchId).ToHashSet();
            var runs = local.Where(r => r.Origin == BenchmarkRun.Suite && r.BatchId != null && batches.Contains(r.BatchId) &&
                r.Trial != null && (r.Trial.SuiteId == null || r.Trial.SuiteId == queue.QueueId)).ToArray();
            if (runs.Any(r => r.RunStatus == BenchmarkRun.Running))
                throw new InvalidOperationException("Todavía hay una corrida activa. Esperá a que termine antes de reanudar.");
            var results = BenchmarkBatch.Latest(runs)
                .Where(r => r.RunStatus is not (BenchmarkRun.Interrupted or "Cancelado"))
                .ToDictionary(r => (r.Task, r.BatchId, r.Trial!.Slot, r.Trial.Round, r.Attempt.HasSkills));
            var updated = queue.Items.Select(i => i.Status == "pending" &&
                results.TryGetValue((i.TaskId, i.BatchId, i.Slot, i.Round, i.WithSkills), out var run)
                ? i with { Status = run.Passed == true ? "completed" : "failed" } : i).ToArray();
            var next = queue with { Items = updated };
            if (next.PendingCount != queue.PendingCount) Update(next);
            return next;
        }
    }

    private static void Update(PersistedBenchmarkQueue queue)
    {
        if (queue.PendingCount == 0) File.Delete(QueueFilePath);
        else Write(queue, replace: true);
    }

    internal static void Clear()
    {
        lock (SyncLock) File.Delete(QueueFilePath);
    }
}

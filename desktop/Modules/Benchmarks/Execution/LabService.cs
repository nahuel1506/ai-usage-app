using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Collection;

namespace QuotaLab.Modules.Benchmarks.Execution;

internal sealed partial class LabService(BenchmarkRunHooks hooks)
{
    private readonly string root = Path.GetFullPath(Path.Combine(AppConfig.Current.DataDir, "laboratory"));
    private static readonly JsonSerializerOptions Json = LabWorker.Json;
    // On Windows even a reader that shares delete access can block replacement of the destination.
    private static readonly Lock RecordAccess = new();
    private volatile string? running;

    private string Folder(string id) => Guid.TryParseExact(id, "N", out _)
        ? Path.Combine(root, id) : throw new ArgumentException("Experimento desconocido.");
    private string Record(string id) => Path.Combine(Folder(id), "experiment.json");
    private string TemplatesPath => Path.Combine(root, "templates.json");
    private string RubricsPath => Path.Combine(root, "rubrics.json");

    private static void Protect(string path, string source, bool allowSourceBelow = false)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new InvalidDataException("Elegí la carpeta del proyecto.");
        static string Prefix(string folder)
        {
            var full = Path.GetFullPath(folder);
            return Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
        }
        var project = Prefix(source);
        var storage = Prefix(path);
        if (storage.StartsWith(project, StringComparison.OrdinalIgnoreCase) ||
            !allowSourceBelow && project.StartsWith(storage, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El proyecto y los datos del laboratorio requieren carpetas separadas.");
        // Junctions and symlinks can alias an ancestor of the data directory. Files On-Demand aren't links.
        for (var d = new DirectoryInfo(Path.TrimEndingDirectorySeparator(project)); d is not null; d = d.Parent)
            if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0 && d.LinkTarget is not null)
                throw new InvalidOperationException("La carpeta de origen no puede atravesar un enlace.");
        CheckStoragePath(path);
    }

    private static void CheckStoragePath(string path)
    {
        for (var d = new DirectoryInfo(path); d is not null; d = d.Parent)
            if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("La ubicación del laboratorio no puede atravesar un enlace.");
    }

    internal string DefaultCopiesBaseDir => Path.Combine(Path.GetDirectoryName(root)!, "Copias de pruebas");

    internal void ValidateCopiesDirectory(string folder, string source, string hidden)
    {
        if (!Path.IsPathFullyQualified(folder) || File.Exists(folder))
            throw new InvalidOperationException("Elegí una carpeta válida para las copias.");
        Protect(root, folder);
        // Each run creates a fresh subdirectory. A previous export may itself be the next project.
        var isDefault = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))
            .Equals(DefaultCopiesBaseDir, StringComparison.OrdinalIgnoreCase);
        if (source.Length > 0) Protect(folder, source, allowSourceBelow: isDefault);
        if (hidden.Length > 0) Protect(folder, hidden, allowSourceBelow: isDefault);
    }

    private void Check(LabSpec spec)
    {
        Protect(root, spec.Source);
        if (spec.HiddenDir.Length > 0) Protect(root, spec.HiddenDir);
        if (!spec.ReviewOnly)
            ValidateCopiesDirectory(string.IsNullOrWhiteSpace(spec.CopiesDir) ? DefaultCopiesBaseDir : spec.CopiesDir,
                spec.Source, spec.HiddenDir);
    }

    private static T Load<T>(string file)
    {
        byte[] bytes;
        lock (RecordAccess) bytes = File.ReadAllBytes(file);
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("Registro ilegible.");
    }

    private static void Write<T>(string file, T data)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(stream, data, Json);
            lock (RecordAccess) File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    internal List<LabSpec> Templates() => File.Exists(TemplatesPath) ? Load<List<LabSpec>>(TemplatesPath) : [];

    internal List<LabRubric> Rubrics() => File.Exists(RubricsPath) ? Load<List<LabRubric>>(RubricsPath) : [];

    internal void SaveRubric(LabRubric rubric, string source, string hidden)
    {
        CheckStoragePath(root);
        if (source.Length > 0) Protect(root, source);
        if (hidden.Length > 0) Protect(root, hidden);
        var all = Rubrics();
        all.RemoveAll(x => x.Name.Equals(rubric.Name, StringComparison.OrdinalIgnoreCase));
        all.Insert(0, rubric);
        Directory.CreateDirectory(root);
        Write(RubricsPath, all);
    }

    internal void SaveTemplate(LabSpec spec, string? originalName = null)
    {
        CheckSchedule(spec, draft: true);
        Check(spec);
        var all = Templates();
        if (!string.IsNullOrWhiteSpace(originalName))
            all.RemoveAll(x => x.Name.Equals(originalName, StringComparison.OrdinalIgnoreCase) &&
                LabRules.FolderKey(x.Source).Equals(LabRules.FolderKey(spec.Source), StringComparison.OrdinalIgnoreCase));
        if (all.Any(x => x.Name.Equals(spec.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Ya hay un borrador con ese nombre. Elegí otro en Borradores → Guardar como…");
        all.Insert(0, spec with { ParentId = "", ParentSlot = "", InspectedHash = "" });
        Directory.CreateDirectory(root);
        Write(TemplatesPath, all);
    }

    internal List<LabExperiment> History()
    {
        if (!Directory.Exists(root)) return [];
        var list = new List<LabExperiment>();
        foreach (var path in Directory.EnumerateDirectories(root))
        {
            var id = Path.GetFileName(path);
            if (!Guid.TryParseExact(id, "N", out _) || !File.Exists(Record(id))) continue;
            if (FindExperiment(id) is { } experiment) list.Add(experiment);
        }
        return list.OrderByDescending(x => x.Created).ToList();
    }

    internal LabExperiment? FindExperiment(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        try
        {
            // The final record can replace an in-progress snapshot while it is being deserialized.
            var wasRunning = id == running;
            var e = Load<LabExperiment>(Record(id));
            if (e.Id != id) return null;
            return e.Status == "En curso" && !wasRunning && id != running ? e with { Status = "Interrumpido" } : e;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    internal void SaveReview(string id, LabReview review)
    {
        var e = Load<LabExperiment>(Record(id));
        Check(e.Spec);
        if (e.Id != id || running == id) throw new InvalidOperationException("Esperá a que termine la ejecución.");
        Write(Record(id), e with { Review = review });
    }

    internal void Discard(string id)
    {
        if (id == running) throw new InvalidOperationException("El experimento sigue en curso.");
        var e = Load<LabExperiment>(Record(id));
        Check(e.Spec);
        if (id != e.Id) throw new InvalidDataException("El identificador no coincide.");
        Protect(Folder(id), e.Spec.Source);
        Directory.Delete(Folder(id), true);
    }

    private void CleanInterrupted(string id, bool preparing)
    {
        try
        {
            if (!File.Exists(Record(id))) return;
            var e = Load<LabExperiment>(Record(id));
            if (e.Id != id) return;
            Protect(Folder(id), e.Spec.Source);
            if (preparing && e.Results.Length == 0)
            {
                Discard(id);
                return;
            }
            var completed = e.Results.Where(CopyAvailable).Select(r => r.Slot).ToHashSet();
            foreach (var path in Directory.EnumerateDirectories(Folder(id)))
            {
                var name = Path.GetFileName(path);
                var number = BenchmarkSlot.Number(name);
                if (name.StartsWith("delivery-", StringComparison.Ordinal) ||
                    number > 0 && number <= e.Spec.AttemptCount && !completed.Contains(name))
                {
                    Protect(path, e.Spec.Source);
                    Directory.Delete(path, true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            // Interrupted runs remain visible in history even if a file is still held by another process.
        }
    }

    internal Task ExportAsync(string id, string slot, string dest, bool patch, bool branch = false) => Task.Run(async () =>
    {
        using var worker = new LabWorker();
        await worker.SendAsync(new { action = "export", root, id, slot, dest, patch, branch }, CancellationToken.None);
    });

    private static string SafeFolderSlug(string raw)
    {
        var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(raw));
        if (string.IsNullOrWhiteSpace(leaf)) return "proyecto";
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(leaf.Select(c => invalid.Contains(c) ? '-' : c).ToArray()).Trim(' ', '.', '-');
        return string.IsNullOrWhiteSpace(cleaned) ? "proyecto" : cleaned[..Math.Min(cleaned.Length, 48)];
    }

    private string CopiesFolder(LabExperiment experiment)
    {
        if (!Guid.TryParseExact(experiment.Id, "N", out _)) throw new ArgumentException("Experimento desconocido.");
        if (!string.IsNullOrWhiteSpace(experiment.Spec.CopiesDir))
        {
            var baseDir = Path.GetFullPath(experiment.Spec.CopiesDir.Trim());
            var slug = SafeFolderSlug(experiment.Spec.Source);
            return Path.Combine(baseDir, $"{slug}-{experiment.Created.LocalDateTime:yyyyMMdd-HHmm}-{experiment.Id[..6]}");
        }
        return Path.Combine(DefaultCopiesBaseDir,
            $"{experiment.Created.LocalDateTime:yyyyMMdd-HHmm}-{experiment.Id}");
    }

    internal string? ExistingCopies(LabExperiment experiment)
    {
        if (!Guid.TryParseExact(experiment.Id, "N", out _)) return null;
        var path = CopiesFolder(experiment);
        if (!Directory.Exists(path)) return null;
        CheckCopyDestination(experiment, path);
        return path;
    }

    private void CheckCopyDestination(LabExperiment experiment, string path)
    {
        Protect(path, experiment.Spec.Source);
        if (!string.IsNullOrWhiteSpace(experiment.Spec.HiddenDir)) Protect(path, experiment.Spec.HiddenDir);
    }

    internal async Task<string> SaveOrFindCopiesAsync(LabExperiment experiment)
    {
        if (experiment.Status == "En curso" || experiment.Spec.ReviewOnly)
            throw new InvalidOperationException("Las carpetas estarán disponibles cuando haya entregas de código.");
        var slots = experiment.Results.Where(CopyAvailable).Select(r => r.Slot).ToArray();
        if (slots.Length == 0) throw new InvalidOperationException("No hay propuestas para guardar.");
        var path = CopiesFolder(experiment);
        CheckCopyDestination(experiment, path);
        if (Directory.Exists(path)) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await ExportCopiesAsync(experiment.Id, slots, path);
        return path;
    }

    private static bool CopyAvailable(LabResult result) =>
        BenchmarkSlot.IsValid(result.Slot) && string.IsNullOrWhiteSpace(result.Error);

    internal string CopyFolder(LabExperiment experiment, string slot)
    {
        if (experiment.Status == "En curso" || experiment.Spec.ReviewOnly ||
            !experiment.Results.Any(r => r.Slot == slot && CopyAvailable(r)))
            throw new InvalidOperationException("La propuesta no tiene una copia disponible.");
        var copies = ExistingCopies(experiment) ?? throw new DirectoryNotFoundException("Las copias ya no están en la carpeta.");
        var directory = Path.Combine(copies, slot);
        CheckStoragePath(directory);
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"No se encontró la carpeta de la propuesta {slot}.");
        return directory;
    }

    internal string PageInCopy(LabExperiment experiment, string slot, string file)
    {
        if (!BenchmarkSlot.IsValid(slot) || Path.IsPathRooted(file) || file.Contains(':') ||
            !string.Equals(Path.GetExtension(file), ".html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Elegí un archivo HTML de la propuesta.");
        var directory = CopyFolder(experiment, slot);
        var path = Path.GetFullPath(Path.Combine(directory, file));
        if (!path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El archivo está fuera de la propuesta.");
        CheckStoragePath(Path.GetDirectoryName(path)!);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new FileNotFoundException("El archivo de la propuesta no está disponible en la copia.");
        return path;
    }

    private Task ExportCopiesAsync(string id, string[] slots, string dest) => Task.Run(async () =>
    {
        using var worker = new LabWorker();
        await worker.SendAsync(new { action = "export-copies", root, id, slots, dest }, CancellationToken.None);
    });

    internal Task<LabInspection> InspectAsync(LabSpec spec, CancellationToken token) => Task.Run(async () =>
    {
        // Nothing from the prompt, model settings, selected skills or evaluation is needed here.
        var input = new { spec.Source, spec.Working, spec.ParentId, spec.ParentSlot, mode = "native" };
        Protect(root, spec.Source);
        var id = Guid.NewGuid().ToString("N");
        var scratch = Path.Combine(root, "inspect-" + id);
        if (Directory.Exists(scratch)) throw new IOException("La carpeta de inspección ya existe.");
        try
        {
            using var worker = new LabWorker();
            var response = await worker.SendAsync(new { action = "inspect", root, id, spec = input }, token);
            return response.Deserialize<LabInspection>(Json) ?? throw new InvalidDataException("No se pudo analizar la copia.");
        }
        finally
        {
            // On cancellation Python can be killed before it disposes its private snapshot.
            if (Directory.Exists(scratch))
            {
                Protect(scratch, spec.Source);
                Directory.Delete(scratch, true);
            }
        }
    }, token);

    internal Task<LabPreview> PreviewAsync(string id, string slot, CancellationToken token) => Task.Run(async () =>
    {
        var worker = new LabWorker(legacyPreview: true);
        try
        {
            var reply = await worker.SendAsync(new { action = "preview", root, id, slot }, token, preview: true);
            var url = new Uri(reply.GetString()!, UriKind.Absolute);
            if (url.Scheme != "http" || url.Host != "127.0.0.1") throw new InvalidDataException("Dirección local no válida.");
            return new LabPreview(worker, url);
        }
        catch { worker.Dispose(); throw; }
    }, token);

    internal Task<byte[]?> CaptureAsync(string id, string slot, int viewport, CancellationToken token) => Task.Run(async () =>
    {
        using var worker = new LabWorker(legacyPreview: true);
        var data = await worker.SendAsync(new { action = "capture", root, id, slot, viewport }, token);
        return data.ValueKind == JsonValueKind.Null ? null : data.GetBytesFromBase64();
    }, token);

    internal Task<LabExperiment> RunAsync(LabSpec spec, IProgress<LabRunUpdate> progress, CancellationToken token) =>
        Task.Run(() => RunCoreAsync(spec, progress, token), token);

    internal static object PrepareRequest(string root, string id, LabSpec spec, Dictionary<string, string?> binaries) =>
        new { action = "prepare", root, id, spec, message = spec.Message, binaries };

    private static void CheckSchedule(LabSpec spec, bool draft = false)
    {
        if (BenchmarkRounds.ProjectError(spec.Rounds, spec.AttemptCount) is { } error)
            throw new InvalidOperationException(error);
        if (spec.Parallelism < 0)
            throw new InvalidOperationException("Revisá la cantidad de ejecuciones simultáneas.");
        if (!draft && spec.Candidates.Length == 0)
            throw new InvalidOperationException("Elegí al menos un modelo.");
    }

    internal static IEnumerable<LabAttempt> PlanAttempts(LabSpec spec)
    {
        CheckSchedule(spec);
        return Enumerate();

        IEnumerable<LabAttempt> Enumerate()
        {
            var count = spec.Candidates.Length;
            var order = spec.Blind ? Enumerable.Range(0, count).ToArray() : null;
            var position = 0;
            for (var round = 0; round < spec.Rounds; round++)
            {
                if (order is not null) RandomNumberGenerator.Shuffle(order.AsSpan());
                var prefix = spec.Rounds > 1 ? $"Ronda {round + 1} de {spec.Rounds} · " : "";
                for (var offset = 0; offset < count; offset++)
                {
                    var slot = BenchmarkSlot.Label(position++);
                    yield return new(order?[offset] ?? offset, round + 1, slot,
                        $"{prefix}Copia {slot} · {position} de {spec.AttemptCount}");
                }
            }
        }
    }

    internal static async Task RunAttemptsAsync(LabSpec spec, Func<LabAttempt, Task> run, CancellationToken token)
    {
        foreach (var round in PlanAttempts(spec).Chunk(spec.Candidates.Length))
        {
            token.ThrowIfCancellationRequested();
            await BenchmarkParallelism.RunRoundAsync(round, spec.Parallelism, run, token);
        }
    }

    internal void ValidateRun(LabSpec spec)
    {
        if (spec.Mode != "native" || spec.ReviewOnly || spec.HasLegacyCommands)
            throw new InvalidOperationException("Abrí la prueba en Mi proyecto para crear copias locales con las opciones actuales.");
        CheckSchedule(spec);
        Check(spec);
    }

    private async Task<LabExperiment> RunCoreAsync(LabSpec spec, IProgress<LabRunUpdate> progress, CancellationToken token)
    {
        ValidateRun(spec);
        var id = Guid.NewGuid().ToString("N");
        var binaries = new Dictionary<string, string?>();
        foreach (var candidate in spec.Candidates)
        {
            if (binaries.ContainsKey(candidate.Provider)) continue;
            if (!ProviderKindExtensions.TryParseName(candidate.Provider, out var provider) || candidate.Provider != provider.CliName())
                throw new InvalidOperationException("Proveedor desconocido.");
            binaries[candidate.Provider] = await ProviderCli.For(provider).GetPathAsync();
        }
        token.ThrowIfCancellationRequested();
        progress.Report(new("Preparando la base común del proyecto…"));
        LabExperiment experiment;
        running = id;
        try
        {
            using var worker = new LabWorker();
            var prepared = await worker.SendAsync(PrepareRequest(root, id, spec, binaries), token);
            experiment = new LabExperiment
            {
                Id = id, Created = DateTimeOffset.Now, Spec = spec, Status = "En curso",
                Hash = prepared.GetProperty("hash").GetString()!, Revision = prepared.GetProperty("revision").GetString()!,
                Results = [prepared.GetProperty("original").Deserialize<LabResult>(Json)!]
            };
        }
        catch
        {
            running = null;
            CleanInterrupted(id, preparing: true);
            throw;
        }
        try
        {
            Write(Record(id), experiment);
            var session = spec.Parallelism != 1 && spec.Candidates.Length > 1 ? new ParallelQuotaSession() : null;
            var completed = new SortedDictionary<int, LabResult> { [0] = experiment.Results[0] };
            await RunAttemptsAsync(spec, async attempt =>
            {
                token.ThrowIfCancellationRequested();
                var (index, round, slot, label) = attempt;
                var candidate = spec.Candidates[index];
                var caption = $"Copia {BenchmarkSlot.RoundLabel(slot, round, spec.Rounds)}";
                if (!spec.Blind) caption += $" · {Formatters.ModelLabel(candidate.Model, candidate.Effort)}";
                var conversation = new List<LabMessage>();
                void Update(string status, LabMessage? message = null) =>
                    progress.Report(new($"{label} · {status}", slot, caption, spec.Blind ? null : message));
                Update("Preparando la copia…");
                using var quota = new LabQuota(candidate, hooks, token, session);
                LabUsage? usage = null;
                LabResult result;
                try
                {
                    using var worker = new LabWorker(nativeAttempt: true);
                    var request = new { action = "attempt", root, id, slot, index, binary = binaries[candidate.Provider] };
                    var data = await worker.SendAsync(request, token, message =>
                    {
                        conversation.Add(message);
                        Update(message.Kind == "warning" ? "Aviso durante la ejecución" : "En curso", message);
                    }, async start =>
                    {
                        Update(start ? "Iniciando la ejecución…" : "Revisando los archivos de la copia…");
                        await quota.Measure(start);
                    }, usage: sample => usage = sample);
                    result = data.Deserialize<LabResult>(Json) ?? throw new InvalidDataException("Falta la entrega.");
                }
                catch (Exception ex) when (!token.IsCancellationRequested || usage is not null || conversation.Count > 0)
                {
                    result = new LabResult
                    {
                        Slot = slot, Candidate = candidate, Error = token.IsCancellationRequested ? "Intento cancelado." : ex.Message,
                        Calls = usage?.Calls, MeasuredCalls = usage?.MeasuredCalls, MeasuredTokens = usage?.MeasuredTokens,
                        DurationMs = usage?.DurationMs ?? 0
                    };
                }
                result = result with { Round = round, Conversation = [.. conversation], Short = quota.Short, Week = quota.Week, Plan = quota.Plan,
                    ShortReading = quota.ShortReading, WeekReading = quota.WeekReading };
                // Persist every finished copy immediately, in the planned order even if it arrived first.
                lock (completed)
                {
                    completed.Add(BenchmarkSlot.Number(slot), result);
                    experiment = experiment with { Results = [.. completed.Values] };
                    Write(Record(id), experiment);
                }
                token.ThrowIfCancellationRequested();
                var status = string.IsNullOrWhiteSpace(result.Error) ? "Terminó" : "Falló la ejecución";
                progress.Report(new($"{label} · {status}", slot, caption, Finished: true));
            }, token);
            token.ThrowIfCancellationRequested();
            experiment = experiment with { Status = experiment.Results.Any(r => r.Error.Length > 0) ? "Con errores" : "Finalizado" };
            if (experiment.Results.Any(CopyAvailable))
            {
                try
                {
                    progress.Report(new("Guardando las copias separadas en la carpeta elegida…"));
                    var savedDir = await SaveOrFindCopiesAsync(experiment);
                    progress.Report(new($"Copias guardadas en {savedDir}"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    progress.Report(new($"No se pudieron exportar automáticamente las copias ({ex.Message}). Podés abrirlas desde Resultados."));
                }
            }
            return experiment;
        }
        finally
        {
            try
            {
                if (experiment.Status == "En curso")
                {
                    experiment = experiment with { Status = token.IsCancellationRequested ? "Cancelado" : "Interrumpido" };
                    CleanInterrupted(id, preparing: false);
                }
                Write(Record(id), experiment);
            }
            finally { running = null; }
        }
    }

    // Account readings bracket inference only. Offline build, evaluation and previews are outside this interval.
    private sealed class LabQuota(LabCandidate candidate, BenchmarkRunHooks hooks, CancellationToken token,
        ParallelQuotaSession? session = null) : IDisposable
    {
        private QuotaSample? before;
        private DateTimeOffset sent;
        private ParallelQuotaSession.Participant? member;
        private readonly (ProviderKind Provider, string Pool)? quota = candidate.QuotaGroup();
        internal string Short { get; private set; } = "";
        internal string Week { get; private set; } = "";
        internal string? Plan => before?.Quota.Text("plan");
        internal BenchmarkReading? ShortReading { get; private set; }
        internal BenchmarkReading? WeekReading { get; private set; }

        internal async Task Measure(bool start)
        {
            if (quota is not (var provider, var pool)) return;
            try
            {
                if (start)
                {
                    try { before = await BenchmarkExecutionService.ReadQuotaAsync(provider, hooks.GetCollector).WaitAsync(token); }
                    finally
                    {
                        member = session?.Enter(provider, pool, before);
                        // A cached quota report can predate the actual request by hours.
                        sent = DateTimeOffset.UtcNow;
                    }
                    return;
                }
                var ended = DateTimeOffset.UtcNow;
                var after = before is null ? null : await BenchmarkExecutionService.ReadAfterQuotaWithRetryAsync(provider, before, pool,
                    (long)(ended - sent).TotalMilliseconds, AppConfig.Current.Benchmarks.QuotaSettleNativeSeconds, hooks, token);
                var (shortReading, weekReading) = member is not null
                    ? member.Finish(after, hooks, sent, ended)
                    : BenchmarkExecutionService.MeasureQuota(before, after, pool, hooks, sent, ended);
                (string Text, BenchmarkReading? Reading) Display(int minutes, BenchmarkReading reading) =>
                    reading.Shared is not null || before?.Left(minutes, pool) is not null || after?.Left(minutes, pool) is not null
                        ? (LabResult.FormatQuota(reading), reading) : ("", null);
                (Short, ShortReading) = Display(300, shortReading);
                (Week, WeekReading) = Display(10080, weekReading);
            }
            catch (Exception) when (!token.IsCancellationRequested) { /* A missing measurement must never become zero. */ }
            finally { if (!start) Dispose(); }
        }

        public void Dispose()
        {
            member?.Dispose();
            member = null;
        }
    }
}

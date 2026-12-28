using System.IO;
using System.Text.Json;
using QuotaLab;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;

internal static class ProtocolChecks
{
    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("ql-protocol-");
        try
        {
            CheckBudgets(temp.FullName);
            var skill = Path.Combine(temp.FullName, "SKILL.md");
            File.WriteAllText(skill, "v1");
            var selected = new SkillOption("private-name", skill, "stale", "local", "group");
            CheckQueuedSkills(selected);
            var one = BenchmarkStore.StageSkillsBundle([selected], Path.Combine(temp.FullName, "one"));
            File.WriteAllText(skill, "v2");
            var two = BenchmarkStore.StageSkillsBundle([selected], Path.Combine(temp.FullName, "two"));
            Require(one.FullDigest.Length == 64 && one.FullDigest[..10] == one.SkillsHash &&
                one.FullDigest != two.FullDigest, "El digest identifica el contenido montado.");
            var merged = BenchmarkStore.StageSkillsBundle([selected, selected], Path.Combine(temp.FullName, "same"));
            Require(merged.FullDigest == two.FullDigest && merged.SkillsLabel == two.SkillsLabel,
                "Dos copias idénticas de la misma skill alteraron la comparación.");
            var otherFile = Path.Combine(temp.FullName, "other.md");
            File.WriteAllText(otherFile, "v3");
            try
            {
                BenchmarkStore.StageSkillsBundle([selected, selected with { Name = "PRIVATE-NAME", FilePath = otherFile }],
                    Path.Combine(temp.FullName, "conflict"));
                throw new InvalidOperationException("Una skill reemplazó a otra sin advertencia.");
            }
            catch (InvalidDataException) { }
            var now = DateTimeOffset.UtcNow;
            var attempt = new BenchmarkCandidate(now, now, "Codex", null, "pool", "label", "high", 0, null,
                BenchmarkReading.Unavailable, BenchmarkReading.Unavailable, "Suite");
            var legacy = new BenchmarkRun("native/test", null, attempt);
            CheckInterruption(legacy);
            CheckParallelArtifacts(legacy);
            Require(!JsonSerializer.Serialize(legacy).Contains("\"Protocol\""), "Historial compatible.");
            var protocol = new BenchmarkProtocol(new string('1', 64), "exact-variant", 0, one.FullDigest, false);
            var pending = legacy with { Protocol = protocol };
            var path = Path.Combine(temp.FullName, "result.json");
            var taskRef = "sha256:" + new string('a', 64);
            var result = new Dictionary<string, object> {
                ["status"] = "ok", ["passed"] = true, ["task_ref"] = taskRef,
                ["method"] = "Nativo · tests ocultos", ["protocol_version"] = new string('b', 64),
                ["audit_warnings"] = Array.Empty<string>(), ["unexpected_skills"] = Array.Empty<string>(),
                ["integrity_violations"] = Array.Empty<string>()
            };
            BenchmarkRun Read(BenchmarkRun row)
            {
                File.WriteAllText(path, JsonSerializer.Serialize(result));
                return BenchmarkStore.ReadNativeResult(row, path)!;
            }
            var clean = Read(pending);
            Require(clean.Protocol is { AuditClean: true, TimeoutSeconds: 0, Variant: "exact-variant", Version.Length: 64 }
                && clean.Protocol.Version != protocol.Version && clean.TaskVersion == taskRef &&
                !JsonSerializer.Serialize(clean.Protocol).Contains("private-name"), "Protocolo de corrida limpia.");
            Require(Read(legacy).Protocol is null, "No inventar procedencia histórica.");
            foreach (var field in new[] { "audit_warnings", "unexpected_skills", "integrity_violations" })
            {
                result[field] = new[] { "private" };
                Require(Read(pending).Protocol?.AuditClean == false, field);
                result[field] = Array.Empty<string>();
            }
            result["method"] = "Nativo · integridad";
            Require(Read(pending).Protocol?.AuditClean == false, "Integridad fallida.");
            result["method"] = "Nativo · tests ocultos";
            result.Remove("protocol_version");
            Require(Read(pending).Protocol?.AuditClean != true, "Sin verificador no hay auditoría acreditada.");
        }
        finally { temp.Delete(true); }
    }

    private static void CheckInterruption(BenchmarkRun sample)
    {
        CheckResumableQueue(sample);
        var sent = DateTimeOffset.UtcNow.AddMinutes(-2);
        var live = sample with { RunId = "quotalab-" + Guid.NewGuid().ToString("N"),
            RunStatus = BenchmarkRun.Running, Origin = BenchmarkRun.Suite,
            Attempt = sample.Attempt with { Sent = sent, Ended = sent } };
        var previous = live with { RunId = "quotalab-" + Guid.NewGuid().ToString("N"),
            Attempt = sample.Attempt with { Sent = sent.AddDays(-1), Ended = sent.AddDays(-1) } };
        try
        {
            var before = DateTimeOffset.UtcNow;
            BenchmarkExecutionService.FinishInterruptedAttempt(live, "Cancelado");
            var after = DateTimeOffset.UtcNow;
            var closed = BenchmarkStore.Read().Single(r => r.RunId == live.RunId);
            Require(closed.RunStatus == "Cancelado" && closed.Attempt.Sent == sent &&
                closed.Attempt.Ended >= before && closed.Attempt.Ended <= after && closed.Passed is null &&
                closed.Attempt.Short.ObservedDrop is null, "La cancelación debe conservar el intervalo sin atribuir consumo.");
            BenchmarkStore.Store(previous);
            BenchmarkStore.ReconcileAttempts(BenchmarkExecutionService.ReadSavedAttempt);
            var recovered = BenchmarkStore.Read().Single(r => r.RunId == previous.RunId);
            Require(recovered.RunStatus == BenchmarkRun.Interrupted && recovered.Attempt.Ended == previous.Attempt.Sent,
                "Reabrir no debe extender una corrida interrumpida hasta el presente.");
            var path = BenchmarkStore.AttemptFile(previous.RunId, ".json")!;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """{"status":"ok","duration_ms":9000000}""");
            var saved = BenchmarkExecutionService.ReadSavedAttempt(previous);
            Require(saved?.Attempt.Ended == previous.Attempt.Sent.AddMinutes(150),
                "La recuperación recortó una corrida nativa de dos horas y media al antiguo límite.");
            File.WriteAllText(path, """{"status":"ok","duration_ms":9223372036854775807}""");
            var oversized = BenchmarkExecutionService.ReadSavedAttempt(previous);
            Require(oversized?.Attempt.Ended <= DateTimeOffset.UtcNow, "El fin de una corrida no puede quedar en el futuro.");
        }
        finally
        {
            BenchmarkStore.Delete(live);
            BenchmarkStore.Delete(previous);
            BenchmarkStore.DeleteAttemptFiles(previous.RunId);
        }
    }

    private static void CheckResumableQueue(BenchmarkRun sample)
    {
        var item = new PersistedQueueItem("primera", sample.Task, "lote", 0, 1, "Codex", "codex", "model",
            "high", "Alto", "id", sample.Attempt.HasSkills, false, "pending");
        var queue = new PersistedBenchmarkQueue("serie", DateTimeOffset.UtcNow, 2, 60, false, 5, false, [],
            [item, item with { ItemId = "segunda", Round = 2 }]);
        Task.Run(() => CheckLibraryParallelism(queue)).GetAwaiter().GetResult();
        Require(!File.Exists(BenchmarkQueueStore.QueueFilePath), "Las pruebas requieren una cola aislada.");
        try
        {
            BenchmarkQueueStore.Create(queue with { Parallelism = 3 });
            try
            {
                BenchmarkQueueStore.Create(queue with { QueueId = "otra" });
                throw new InvalidOperationException("No se puede reemplazar una cola sin terminar.");
            }
            catch (IOException) { }
            Require(BenchmarkQueueStore.LoadPending()?.QueueId == queue.QueueId, "Se debe conservar la tanda previa.");
            var run = sample with { BatchId = "lote", Trial = new(0, 1, 2, false, queue.QueueId),
                Origin = BenchmarkRun.Suite, Passed = false, RunStatus = null };
            try
            {
                BenchmarkQueueStore.Reconcile([run with { RunStatus = BenchmarkRun.Running }]);
                throw new InvalidOperationException("Reanudar debe esperar a que termine la corrida activa.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Todavía")) { }
            Require(BenchmarkQueueStore.Reconcile([run with { RunStatus = "Cancelado" },
                run with { Origin = BenchmarkRun.Imported }])?.PendingCount == 2, "Una interrupción se puede reintentar.");
            Require(BenchmarkQueueStore.Reconcile([run])?.PendingCount == 1 &&
                BenchmarkQueueStore.LoadPending()?.Items[0].Status == "failed",
                "No hay que gastar cuota otra vez después de guardar un resultado.");
            Require(BenchmarkQueueStore.LoadPending()?.Parallelism == 3,
                "Reanudar debe mantener el límite de ejecuciones simultáneas de la cola aunque cambie la preferencia.");
            BenchmarkQueueStore.MarkItemStatus(queue.QueueId, "segunda", "completed");
            Require(!File.Exists(BenchmarkQueueStore.QueueFilePath), "La cola debe desaparecer cuando termina.");
        }
        finally { BenchmarkQueueStore.Clear(); }
    }

    private static async Task CheckLibraryParallelism(PersistedBenchmarkQueue original)
    {
        var native = new TaskTemplate("native/test", "Test", "", "", NativeTask: "test");
        var items = Enumerable.Range(0, 6).Select(i => original.Items[0] with
        {
            ItemId = $"claude-{i}", Slot = i % 3, Round = i / 3 + 1,
            Provider = "ClaudeCode", QuotaPool = "claude", AccountKey = "misma-cuenta"
        }).ToArray();
        var queue = original with { Items = items, Parallel = true, Parallelism = 2 };
        var started = items.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var release = items.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var running = MainWindow.RunLibraryTaskAsync(queue, native, items, i =>
        {
            started[i].SetResult();
            return release[i].Task;
        }, CancellationToken.None);
        Require(started[0].Task.IsCompleted && started[1].Task.IsCompleted && !started[2].Task.IsCompleted,
            "Dos configuraciones de Claude Code de la misma cuenta deben iniciar juntas y respetar el límite.");
        release[0].SetResult();
        await started[2].Task.WaitAsync(TimeSpan.FromSeconds(5));
        release[2].SetResult();
        Require(!started[3].Task.IsCompleted, "La próxima ronda debe esperar a todas las corridas de la anterior.");
        release[1].SetResult();
        foreach (var gate in release.Skip(3)) gate.SetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Require(started.All(s => s.Task.IsCompleted), "Se perdió una ejecución de la segunda ronda.");

        async Task CheckWidth(TaskTemplate task, int? parallelism, int expected)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int active = 0;
            var run = MainWindow.RunLibraryTaskAsync(queue with { Parallelism = parallelism }, task, items,
                _ => { Interlocked.Increment(ref active); return gate.Task; }, CancellationToken.None);
            Require(active == expected, $"Ancho incorrecto para {task.Id}, paralelo {parallelism}.");
            gate.SetResult();
            await run;
            Require(active == items.Length, "Todas las corridas deben ejecutarse una sola vez.");
        }
        await CheckWidth(native, 1, 1);
        await CheckWidth(native, 0, 3);
        await CheckWidth(native, int.MaxValue, 3);
        await CheckWidth(native, null, 1);
        items[2] = items[2] with { Provider = "Codex", QuotaPool = "codex" };
        await CheckWidth(native, null, 2);
        await CheckWidth(native with { NativeTask = "hard51-task" }, 0, 3);
        await CheckWidth(native with { NativeTask = null, HarborTask = "docker" }, 2, 2);

        using var cancel = new CancellationTokenSource();
        int attempts = 0, closed = 0;
        var cancelling = MainWindow.RunLibraryTaskAsync(queue, native, items, async _ =>
        {
            Interlocked.Increment(ref attempts);
            try { await Task.Delay(Timeout.Infinite, cancel.Token); }
            finally { Interlocked.Increment(ref closed); }
        }, cancel.Token);
        cancel.Cancel();
        try { await cancelling.WaitAsync(TimeSpan.FromSeconds(5)); throw new InvalidOperationException("No se canceló la tanda."); }
        catch (OperationCanceledException) { }
        Require(attempts == 2 && closed == attempts, "Cancelar debe cerrar todas las activas y dejar las pendientes sin iniciar.");
    }

    private static void CheckParallelArtifacts(BenchmarkRun sample)
    {
        var batch = $"bm-{Guid.NewGuid():N}";
        var ids = Enumerable.Range(0, 8).Select(_ => $"quotalab-{Guid.NewGuid():N}").ToArray();
        using var start = new Barrier(ids.Length);
        var writes = ids.Select((id, index) => Task.Factory.StartNew(() =>
        {
            if (!start.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            var folder = BenchmarkStore.BuildGroupedArtifactsDir(sample.Task, batch, id, "claude", "model", "high", false,
                timestamp: sample.Attempt.Sent.AddSeconds(index));
            Directory.CreateDirectory(folder);
            BenchmarkStore.WriteGroupedArtifactsMetadata(sample with { RunId = id, BatchId = batch,
                Evaluation = new("Nativo", 1, 1, null, null, ArtifactsDir: folder) });
            return folder;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        var folders = Task.WhenAll(writes).GetAwaiter().GetResult();
        var parents = folders.Select(Path.GetDirectoryName).Distinct().ToArray();
        Require(parents.Length == 1 && folders.Distinct().Count() == ids.Length,
            "El paralelo debe separar los artefactos de cada corrida dentro de una única carpeta de tanda.");
        using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(parents[0]!, "batch-summary.json")));
        var saved = summary.RootElement.GetProperty("runs").EnumerateArray().Select(r => r.GetProperty("runId").GetString()!);
        Require(ids.ToHashSet().SetEquals(saved), "El resumen de la tanda debe incluir todas las corridas simultáneas.");
    }

    private static void CheckQueuedSkills(SkillOption selected)
    {
        var catalog = new Dictionary<string, SkillOption>(StringComparer.OrdinalIgnoreCase) { [selected.FilePath] = selected };
        var item = new PersistedQueueItem("id", "task", "batch", 0, 1, "Codex", "codex", "model",
            "high", "Alto", "id", true, false, "pending");
        Require(item.ResolveSkills(catalog, [selected.FilePath]).Single() == selected, "Cola anterior con selección compartida.");
        var current = item with { SkillPaths = [selected.FilePath, selected.FilePath.ToUpperInvariant()] };
        Require(current.ResolveSkills(catalog, ["other"]).Single() == selected, "La selección de la corrida tiene prioridad.");
        Require((current with { WithSkills = false }).ResolveSkills(catalog, []).Length == 0,
            "La corrida de control debe quedar sin skills.");
        var staged = BenchmarkStore.StageQueueSkills(
            [item, current with { ItemId = "repeat" }, current with { ItemId = "control", WithSkills = false }],
            [selected.FilePath], catalog, Path.GetDirectoryName(selected.FilePath)!, CancellationToken.None);
        Require(staged.Count == 2 && ReferenceEquals(staged[item.ItemId], staged["repeat"]) && !staged.ContainsKey("control"),
            "Las rondas que usan las mismas skills deben compartir el paquete preparado.");
        try
        {
            BenchmarkStore.StageQueueSkills([current with { ItemId = "uno" }, current with { ItemId = "dos", SkillsDigest = "anterior" }],
                [], catalog, Path.GetDirectoryName(selected.FilePath)!, CancellationToken.None);
            throw new InvalidOperationException("Si cambió el contenido de una skill no se debe reanudar en silencio.");
        }
        catch (InvalidDataException) { }
        foreach (string[] paths in new string[][] { [], [selected.FilePath, "missing"] })
        {
            try
            {
                (item with { SkillPaths = paths }).ResolveSkills(catalog, []);
                throw new InvalidOperationException("Se iba a ejecutar una comparación con skills faltantes.");
            }
            catch (InvalidDataException) { }
        }
    }

    private static void CheckBudgets(string root)
    {
        var native = new TaskTemplate("native/t", "label", "", "", NativeTask: "t");
        var prereqs = new BenchmarkPrereqs(new Dictionary<ProviderKind, BenchmarkAgentCli>
        {
            [ProviderKind.Codex] = new("codex.exe", "codex-1", "auth.json", "host-cache.json"),
            [ProviderKind.Antigravity] = new("agy.exe", "agy-2"),
            [ProviderKind.ClaudeCode] = new("claude.cmd", "claude-3"),
        }, "python.exe", "node.exe");
        var ctx = new BenchmarkAttemptContext(ProviderKind.Codex, "pool", "label", "high", "High", "model-id",
            "Suite", native, prereqs, "nonce", "step", root, "batch", "", new(0, 1, 1, false), 0);
        CheckNativeCommands(ctx);
        var initial = ctx.CreateProtocol();
        Require(initial is { Variant: "model-id", TimeoutSeconds: 0, SkillsDigest: null, AuditClean: false },
            "Configuración nativa sin límite.");
        var other = (ctx with { VariantId = "other", AgentTimeoutSeconds = 5,
            Prereqs = prereqs with { NodeBinary = "private" }, CacheNonce = "other" }).CreateProtocol();
        Require(other?.Version == initial!.Version && other?.TimeoutSeconds == 30, "Mínimo del ejecutor sin identidad local.");
        BenchmarkProtocol? Agy(int seconds) =>
            (ctx with { Provider = ProviderKind.Antigravity, AgentTimeoutSeconds = seconds }).CreateProtocol();
        var uncapped = Agy(0);
        var minute = Agy(60);
        Require(uncapped?.TimeoutSeconds == 0 && Agy(600)?.TimeoutSeconds == 570 &&
            Agy(5)?.TimeoutSeconds == 30 && minute?.TimeoutSeconds == 60 && uncapped.Version != minute.Version,
            "Antigravity debe conservar el modo sin límite y respetar el tiempo efectivo con límite.");
        Require((ctx with { AgentTimeoutSeconds = -1 }).CreateProtocol()?.TimeoutSeconds == 0 &&
            new LabSpec().Timeout == 0, "Las pruebas nativas nuevas no tienen límite de tiempo por defecto.");
        Require((ctx with { Template = native with { IsCustom = true } }).CreateProtocol() is null,
            "Sin protocolo para tareas propias.");
        var docker = ctx with { Template = new("terminal-bench@4.1.0/t", "label", "", "", HarborTask: "t"),
            Prereqs = prereqs with { Harbor = new("uvx", root, "sha256:" + new string('c', 64)) } };
        CheckHarborCommands(docker);
        Require(docker.CreateProtocol() is null, "Sin manifiesto no se atribuye un presupuesto.");
        File.WriteAllText(Path.Combine(root, "agent-limits.json"), """{"agent":200,"one_shot":100}""");
        var agent = docker.CreateProtocol();
        var delivery = (docker with { Provider = ProviderKind.Antigravity }).CreateProtocol();
        Require(agent?.TimeoutSeconds == 200 && delivery?.TimeoutSeconds == 100 && agent.Version == delivery.Version,
            "El presupuesto depende del adaptador y la rúbrica de la tarea fijada.");
        Task.Run(() => CheckParallelStages(docker, ctx)).GetAwaiter().GetResult();
    }

    private static async Task CheckParallelStages(BenchmarkAttemptContext docker, BenchmarkAttemptContext native)
    {
        var root = docker.StagedRoot;
        var task = Directory.CreateDirectory(Path.Combine(root, "t"));
        File.WriteAllText(Path.Combine(task.FullName, "instruction.md"), "consigna");
        File.WriteAllText(Path.Combine(task.CreateSubdirectory("tests").FullName, "docker-compose.yaml"), "aislado");
        docker = docker with { Prereqs = docker.Prereqs with { Harbor = docker.Harbor with { TaskDirectory = task.FullName } } };
        var sent = DateTimeOffset.UtcNow;
        var sample = new BenchmarkCandidate(sent, sent, "Codex", null, "pool", "label", "high", 0, null,
            BenchmarkReading.Unavailable, BenchmarkReading.Unavailable, "Suite");

        async Task<string> SimulateHarbor(int reward)
        {
            var nonce = $"nonce-{reward}";
            await using var stage = await LibraryAttemptStage.PrepareAsync(docker with { CacheNonce = nonce }, true, CancellationToken.None);
            var attempt = stage.Context;
            var dir = attempt.Harbor.TaskDirectory;
            var runId = "quotalab-" + Guid.NewGuid().ToString("N");
            var args = attempt.HarborCommand(runId, "isolation.py").Arguments;
            string Argument(string flag) => args[Array.IndexOf(args, flag) + 1];
            Require(dir != task.FullName && Path.GetFileName(dir) == "t" && Argument("--path") == dir &&
                Argument("--extra-docker-compose") == Path.Combine(root, "sandbox-compose.json") &&
                Argument("--job-name") == runId && attempt.CreateProtocol() == docker.CreateProtocol() &&
                File.ReadAllText(Path.Combine(dir, "tests", "docker-compose.yaml")) == "aislado",
                "Harbor debe conservar tarea, compose, límites y protocolo con un directorio por intento.");
            var instruction = Path.Combine(dir, "instruction.md");
            File.WriteAllText(instruction, $"[benchmark-run: {attempt.CacheNonce}]\n\nconsigna");
            var result = Directory.CreateDirectory(Path.Combine(Argument("--jobs-dir"), runId, "trials", "t"));
            File.WriteAllText(Path.Combine(result.FullName, "result.json"), JsonSerializer.Serialize(new
            {
                task_name = "t", verifier_result = new { rewards = new { reward } }
            }));
            var read = BenchmarkExecutionService.ReadHarborAttempt(new(docker.Template.Id, null, sample, RunId: runId),
                "t", attempt.Harbor.TaskRef);
            Require(read?.Passed == (reward == 1) && File.ReadAllText(instruction).Contains(nonce),
                "Cada corrida debe conservar su propia consigna y su veredicto.");
            return dir;
        }
        var dirs = await Task.WhenAll(SimulateHarbor(0), SimulateHarbor(1));
        Require(dirs.Distinct().Count() == 2 && !dirs.Any(Directory.Exists) &&
            File.ReadAllText(Path.Combine(task.FullName, "instruction.md")) == "consigna",
            "Harbor no debe modificar la plantilla ni dejar copias privadas después de usarlas.");

        string[] files = ["SHA256SUMS", "instruction.md", "config.json", "test.sh", "parser.py", "run_script.sh", "test_patch.patch"];
        foreach (var file in files) File.WriteAllText(Path.Combine(root, file), file);
        var hard = native with { Template = native.Template with { NativeTask = "hard51-01" } };
        await using var first = await LibraryAttemptStage.PrepareAsync(hard, true, CancellationToken.None);
        await using var second = await LibraryAttemptStage.PrepareAsync(hard, true, CancellationToken.None);
        var one = first.Context.StagedRoot;
        var two = second.Context.StagedRoot;
        Require(one != root && two != root && one != two && files.ToHashSet().SetEquals(
            Directory.EnumerateFileSystemEntries(one).Select(path => Path.GetFileName(path)!)),
            "HARD-51 debe copiar solo el manifiesto, la consigna y los cinco archivos de verificación.");
        File.WriteAllText(Path.Combine(one, "config.json"), "cambio local");
        Require(File.ReadAllText(Path.Combine(two, "config.json")) == "config.json" &&
            File.ReadAllText(Path.Combine(root, "config.json")) == "config.json", "HARD-51 comparte archivos modificables.");
        File.Delete(Path.Combine(root, "test.sh"));
        var staged = Directory.GetDirectories(root).ToHashSet();
        try
        {
            await using var incomplete = await LibraryAttemptStage.PrepareAsync(hard, true, CancellationToken.None);
            throw new InvalidOperationException("Una copia incompleta de HARD-51 no debe iniciar el agente.");
        }
        catch (InvalidDataException) { }
        Require(staged.SetEquals(Directory.GetDirectories(root)), "Una preparación incompleta dejó una carpeta privada.");
        await using var serial = await LibraryAttemptStage.PrepareAsync(docker, false, CancellationToken.None);
        Require(serial.Context == docker, "La ejecución en serie no necesita clonar el directorio de Harbor.");
        await using var cacheB = await LibraryAttemptStage.PrepareAsync(native, true, CancellationToken.None);
        string cache;
        await using (var cacheA = await LibraryAttemptStage.PrepareAsync(native, true, CancellationToken.None))
        {
            cache = cacheA.Context.Agent.HostSkillsCache!;
            Require(cache != cacheB.Context.Agent.HostSkillsCache && native.Agent.HostSkillsCache == "host-cache.json",
                "La detección de skills de Codex no debe escribir en la misma caché.");
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllText(cache, "[]");
        }
        Require(!File.Exists(cache), "La caché temporal de Codex debe liberarse al terminar cada corrida.");
    }

    private static void CheckNativeCommands(BenchmarkAttemptContext ctx)
    {
        var now = DateTimeOffset.UtcNow;
        var attempt = new BenchmarkCandidate(now, now, "Codex", null, "pool", "label", "high", 0, null,
            BenchmarkReading.Unavailable, BenchmarkReading.Unavailable, "Suite");
        var pending = new BenchmarkRun("native/t", null, attempt, RunId: "quotalab-" + Guid.NewGuid().ToString("N"));
        BenchmarkCommand Run(BenchmarkAttemptContext context) => context.PrepareNative(pending, "result.json", "log.txt");
        foreach (var (provider, tag, binary, version) in new[]
        {
            (ProviderKind.Codex, "codex", "codex.exe", "codex-1"),
            (ProviderKind.Antigravity, "antigravity", "agy.exe", "agy-2"),
            (ProviderKind.ClaudeCode, "claude", "claude.cmd", "claude-3"),
        })
        {
            var command = Run(ctx with { Provider = provider });
            var args = command.Arguments;
            string? Value(string key)
            {
                var index = Array.IndexOf(args, key);
                return index < 0 ? null : args[index + 1];
            }
            Require(command.Executable == "python.exe" && command.Timeout is null && Value("--timeout") == "0"
                && Value("--provider") == tag && Value("--binary") == binary && Value("--cli-version") == version
                && Value("--task") == "t" && Value("--nonce") == "nonce" && Value("--skills-bundle") is null,
                $"Se mezclaron los datos de ejecución de {tag}.");
            var codex = provider == ProviderKind.Codex;
            Require(Value("--auth-json") == (codex ? "auth.json" : null)
                && Value("--codex-host-skills-cache") == (codex ? "host-cache.json" : null),
                "La autenticación y la caché de skills de Codex solo corresponden a su ejecutor.");
        }

        var delivery = ctx with { Template = ctx.Template with { NativeTask = "hard51-local" }, AgentTimeoutSeconds = 4200,
            Skills = new("Con skills", "hash", "bundle path", "digest", ["test-skill"]) };
        var hard = Run(delivery);
        Require(hard.Timeout == TimeSpan.FromMinutes(80) && hard.Arguments.Contains("--hard51-dir")
            && hard.Arguments.Contains("bundle path") && delivery.CreateProtocol() is { TimeoutSeconds: 3000, SkillsDigest: "digest" },
            "El verificador de HARD-51 tiene un presupuesto propio.");
        var custom = ctx with { Template = ctx.Template with { NativeTask = null, IsCustom = true },
            CustomSpec = new("t", "Mensaje privado", "auto", "proyecto local", "node test.js"),
            AgentTimeoutSeconds = 60, PauseFlagPath = "pause.flag" };
        var paused = Run(custom);
        var path = Path.Combine(ctx.StagedRoot, $"prompt-{pending.RunId}.txt");
        Require(paused.Timeout is null && paused.Arguments.Contains("pause.flag") && paused.Arguments.Contains(path)
            && !paused.Arguments.Contains("Mensaje privado") && File.ReadAllText(path) == "Mensaje privado"
            && paused.Arguments.Contains("node test.js") && !paused.Arguments.Contains("--task"),
            "Una tarea propia debe conservar pausas y enviar el mensaje por archivo.");
    }

    private static void CheckHarborCommands(BenchmarkAttemptContext docker)
    {
        var agy = (docker with { Provider = ProviderKind.Antigravity }).HarborCommand("job", "isolation.py");
        Require(agy.Arguments.Contains("benchmark_antigravity:IsolatedAntigravity")
            && agy.Arguments.Contains("agy_binary=agy.exe") && agy.Arguments.Contains("cache_nonce=nonce")
            && agy.Arguments.Contains(Path.Combine(docker.StagedRoot, "offline-compose.json"))
            && !agy.Arguments.Any(a => a.Contains("CODEX_AUTH_JSON_PATH")),
            "Antigravity requiere el adaptador sin conexión y su propia CLI.");
        foreach (var effort in new[] { "default", "unspecified", "high", "ultra", "none" })
        {
            var cmd = (docker with { EffortRaw = effort }).HarborCommand("job", "isolation.py");
            Require(cmd.Arguments.Contains("benchmark_isolation:IsolatedCodex")
                && cmd.Arguments.Contains("CODEX_AUTH_JSON_PATH=auth.json")
                && cmd.Arguments.Contains(Path.Combine(docker.StagedRoot, "sandbox-compose.json")),
                "El adaptador de Codex requiere el entorno aislado y su autenticación.");
            var payload = cmd.Arguments.Single(a => a.StartsWith("config=", StringComparison.Ordinal));
            using var config = JsonDocument.Parse(payload["config=".Length..]);
            var root = config.RootElement;
            var specified = root.TryGetProperty("model_reasoning_effort", out var value);
            Require(effort is "default" or "unspecified" ? !specified : specified && value.GetString() == effort,
                "La ejecución en Docker debe respetar el esfuerzo que informa el modelo.");
            Require(!root.GetProperty("sandbox_workspace_write").GetProperty("network_access").GetBoolean()
                && root.GetProperty("web_search").GetString() == "disabled"
                && !root.GetProperty("features").GetProperty("plugins").GetBoolean(),
                "El aislamiento de la prueba no depende del esfuerzo elegido.");
        }
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}

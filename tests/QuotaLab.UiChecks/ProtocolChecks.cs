using System.IO;
using System.Text.Json;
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
        }
        finally
        {
            BenchmarkStore.Delete(live);
            BenchmarkStore.Delete(previous);
        }
    }

    private static void CheckBudgets(string root)
    {
        var native = new TaskTemplate("native/t", "label", "", "", NativeTask: "t");
        var ctx = new BenchmarkAttemptContext(ProviderKind.Codex, "pool", "label", "high", "High", "model-id",
            "Suite", native, null, null, "Sin skills", null, "nonce", "step", root,
            null, null, null, null, null, null, null, null, "batch", "", new(0, 1, 1, false), 0);
        var initial = BenchmarkExecutionService.CreateProtocol(ctx);
        Require(initial is { Variant: "model-id", TimeoutSeconds: 0, SkillsDigest: null, AuditClean: false },
            "Configuración nativa sin límite.");
        var other = BenchmarkExecutionService.CreateProtocol(ctx with
            { VariantId = "other", AgentTimeoutSeconds = 5, NodeBinary = "private", CacheNonce = "other" });
        Require(other?.Version == initial!.Version && other?.TimeoutSeconds == 30, "Mínimo del ejecutor sin identidad local.");
        BenchmarkProtocol? Agy(int seconds) => BenchmarkExecutionService.CreateProtocol(ctx with
            { Provider = ProviderKind.Antigravity, AgentTimeoutSeconds = seconds });
        var uncapped = Agy(0);
        var minute = Agy(60);
        Require(uncapped?.TimeoutSeconds == 60 && Agy(600)?.TimeoutSeconds == 570 &&
            Agy(5)?.TimeoutSeconds == 30 && minute?.TimeoutSeconds == 60 && uncapped.Version != minute.Version,
            "Antigravity debe respetar ambos límites y distinguir presupuestos externos con igual límite efectivo.");
        Require(BenchmarkExecutionService.CreateProtocol(ctx with { Template = native with { IsCustom = true } }) is null,
            "Sin protocolo para tareas propias.");
        var docker = ctx with { Template = new("terminal-bench@4.1.0/t", "label", "", "", HarborTask: "t"),
            HarborTaskRef = "sha256:" + new string('c', 64) };
        Require(BenchmarkExecutionService.CreateProtocol(docker) is null, "Sin manifiesto no se atribuye un presupuesto.");
        File.WriteAllText(Path.Combine(root, "agent-limits.json"), """{"agent":200,"one_shot":100}""");
        var agent = BenchmarkExecutionService.CreateProtocol(docker);
        var delivery = BenchmarkExecutionService.CreateProtocol(docker with { Provider = ProviderKind.Antigravity });
        Require(agent?.TimeoutSeconds == 200 && delivery?.TimeoutSeconds == 100 && agent.Version == delivery.Version,
            "El presupuesto depende del adaptador y la rúbrica de la tarea fijada.");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}

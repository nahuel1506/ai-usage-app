using System.Text.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

internal static class CommunityRankingChecks
{
    internal static readonly string Source = new('f', 32);
    internal static readonly string Account = new('d', 64);
    internal static readonly Dictionary<ProviderKind, string?> Accounts = new() { [ProviderKind.Codex] = Account };
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    internal static BenchmarkRun RunAt(int i, double drop = 2, int completed = 10)
    {
        var at = Start.AddMinutes(2 * i);
        var shortRead = new BenchmarkReading("observed", drop, at, at.AddSeconds(30), Start.AddHours(5));
        return new("native/lossless-codec-frontier", completed == 10,
            new(at, at.AddSeconds(30), "Codex", "Plus", "codex", "GPT-6.2-Sol", "Medio", 30000, 4,
                shortRead, shortRead with { Drop = 0, Reset = Start.AddDays(7) }, Scope: "Suite",
                CliVersion: "codex-cli 0.101.0", ExecutionMode: "Agéntico", CacheNonce: "private_nonce"),
            new("Nativo · tests ocultos", completed, 10, "sha256:" + new string('a', 64), null,
                "private_log", "private_folder", "private_file", ["private_test"]), RunId: $"private_run_{i}",
            BatchId: "private_batch", Origin: BenchmarkRun.Suite, AccountKey: Account,
            Protocol: new(new string('b', 64), "gpt-6.2-sol", 600, null, true));
    }

    internal static void Run()
    {
        CommunitySelection Project(params BenchmarkRun[] runs) => CommunityProjection.Prepare(runs, Source, Accounts);
        var original = RunAt(0);
        var row = Project(original).Entries.Single();
        Require(CommunityRanking.IsValid(row) && row.Effort == "medium" && row.Context.Cli == "0.101.0"
            && row.Short.Drop == 2 && row.Week.Drop == 0, "La contribución perdió la versión o el cero observado.");
        var json = JsonSerializer.Serialize(row);
        Require(!json.Contains("private_") && !json.Contains(Account) && !json.Contains("2026-")
            && Project(original).Entries.Single() == row, "El aporte publicó datos locales o cambió de identidad.");

        CheckPublicIdentity(original, row);
        foreach (var invalid in new[]
        {
            original with { Origin = BenchmarkRun.Imported }, original with { Origin = BenchmarkRun.Capture },
            original with { AccountKey = new string('c', 64) }, original with { Protocol = null },
            original with { Task = "native/private_project" }, original with { RunStatus = BenchmarkRun.Running },
            original with { Protocol = original.Protocol! with { AuditClean = false } },
            original with { Protocol = original.Protocol! with { Variant = @"C:\example\local" } },
            original with { Attempt = original.Attempt with { SkillsLabel = "mis skills" } },
            original with { Evaluation = original.Evaluation! with { Completed = 11 } }
        })
            Require(Project(invalid).Entries.Length == 0, "Un registro ajeno, inválido o sin evidencia entró en Comunidad.");
        var reset = original with { Attempt = original.Attempt with {
            Short = original.Attempt.Short with { Status = "reset" } } };
        Require(Project(reset).Entries.Single() is { Short.Status: "reset", Short.Drop: null, Week.Drop: 0 },
            "Se mezclaron los límites al reiniciar.");
        var late = original with { Attempt = original.Attempt with {
            Short = original.Attempt.Short with { After = original.Attempt.Ended.AddMinutes(2) } } };
        var stale = original with { Attempt = original.Attempt with {
            Week = original.Attempt.Week with { Before = original.Attempt.Sent.AddMinutes(-2), Reset = Start.AddDays(6) } } };
        Require(Project(late).Entries.Single() is { Short.Status: "partial", Short.Drop: null, Week.Drop: 0 }
            && Project(stale).Entries.Single() is { Week.Status: "partial", Week.Drop: null, Short.Drop: 2 },
            "Una lectura alejada del intento contaminó la cuota del grupo.");
        var overlap = original with { RunId = "second" };
        Require(Project(original, overlap).Entries is [{ Short.Status: "shared" }, { Short.Status: "shared" }],
            "Se atribuyeron dos bajas simultáneas a modelos distintos.");
        var unknown = original with { Attempt = original.Attempt with { Plan = "Solo semanal" } };
        Require(Project(unknown).Entries.Single() is { Context.PlanKind: "unknown", Short.Drop: null, Week.Drop: null },
            "Se dedujo un plan a partir de los límites.");
        var timeout = original with { Passed = false, RunStatus = "Tiempo agotado",
            Evaluation = original.Evaluation! with { Method = "Nativo · tiempo agotado", Completed = 3 } };
        Require(Project(timeout).Entries.Single() is { Completed: 3, Passed: false },
            "La comparación perdió el puntaje parcial de un intento con límite de tiempo.");

        var three = Project(original, RunAt(1, 3), RunAt(2, 4)).Entries;
        var other = row with { Id = new string('e', 64), Source = new string('e', 32), Passed = false,
            Completed = 0, Short = new("observed", 9), Week = new("shared", null) };
        var ranking = CommunityRanking.Build([.. three, other]);
        var result = ranking.Single().Rows.Single();
        Require(result is { Sources: 2, Runs: 4, Score: 50, Short: { Typical: 6, Sources: 2, Count: 4 },
            Week: { Typical: 0, Sources: 1, Count: 3 } }, "Una instalación con más repeticiones pesó más que otra.");
        foreach (var distinct in new[] {
            row.Context with { Plan = "pro" }, row.Context with { PlanKind = "declared" },
            row.Context with { Cli = "0.101.1" }, row.Context with { Skills = new string('c',64) },
            row.Context with { TimeoutSeconds = 30 }, row.Context with { Version = "sha256:" + new string('8',64) },
            row.Context with { Protocol = new string('c',64) }, row.Context with { Total = 12 },
            row.Context with { Mode = "one-shot" }
        })
            Require(CommunityRanking.Build([row, other with { Context = distinct }]).Length == 2,
                "Se agregaron corridas bajo condiciones diferentes.");
        Require(CommunityRanking.Build([row, other with { Effort = "high" }]).Single().Rows.Length == 2 &&
            CommunityRanking.Build([row, other with { Variant = "gpt-6.2-sol-b" }]).Single().Rows.Length == 2,
            "Se fusionaron configuraciones de modelo diferentes.");
        foreach (var forged in new[] {
            row with { Model = "me@example.org" }, row with { Context = row.Context with { Pool = "gemini" } },
            row with { Context = row.Context with { Plan = "ruta/privada" } },
            row with { Short = new("observed", double.NaN) }, row with { Week = new("partial", 7) },
            row with { Short = new("observed", 101) }, row with { DurationMs = -1 },
            row with { Context = row.Context with { Version = "v2" } }
        }) Require(!CommunityRanking.IsValid(forged), "La importación aceptó un dato incoherente.");
        Console.WriteLine("OK · Aportes, privacidad, medición por límite y peso por instalación");
    }

    private static void CheckPublicIdentity(BenchmarkRun original, CommunityEntry row)
    {
        CommunityEntry? Project(string provider, string pool, string variant, string effort = "medium",
            string cli = "0.101.0", string label = "Claude Proyecto Privado")
        {
            var run = original with {
                Attempt = original.Attempt with { Provider = provider, Pool = pool, Model = label, Effort = effort, CliVersion = cli },
                Protocol = original.Protocol! with { Variant = variant }
            };
            var accounts = new Dictionary<ProviderKind, string?>(Accounts) {
                [ProviderKind.ClaudeCode] = Account, [ProviderKind.Antigravity] = Account
            };
            return CommunityProjection.Prepare([run], Source, accounts).Entries.SingleOrDefault();
        }
        Require(Project("Codex", "codex", "gpt-6.2-sol") == row &&
            Project("Codex", "codex", "gpt-6.2-sol", label: @"C:\example\local") == row,
            "Cambiar un rótulo privado alteró la identidad pública.");
        Require(Project("Codex", "codex", "gpt-6.2-astra")?.Model == "GPT-6.2-Astra" &&
            Project("ClaudeCode", "claude", "claude-opus-4-6", cli: "2.2.0 (Claude Code)")?.Model == "Claude Opus 4.6" &&
            Project("Antigravity", "gemini", "gemini-4-neon-high", "high", "agy 1.5.24-beta") is
                { Model: "Gemini 4 Neon", Variant: "gemini-4-neon-high", Context.Cli: "1.5.24-beta" } &&
            Project("Antigravity", "claude_gpt", "claude-sonnet-5-5-medium")?.Model == "Claude Sonnet 5.5" &&
            Project("Antigravity", "claude_gpt", "gpt-oss-120b-medium")?.Model == "GPT-OSS 120B",
            "No se reconoció una variante pública del ejecutor.");
        Require(Project("Codex", "codex", "gpt-6.2-sol-private") is null &&
            Project("ClaudeCode", "claude", "claude-opus-4-6-private") is null &&
            Project("ClaudeCode", "claude", "claude-proyecto-privado") is null &&
            Project("Antigravity", "gemini", "gemini-4-neon-private-high", "high") is null &&
            Project("Antigravity", "gemini", "gemini-4-neon-high") is null &&
            Project("Antigravity", "claude_gpt", "gemini-4-neon-high", "high") is null &&
            Project("Codex", "codex", "claude-opus-4-6") is null &&
            Project("Codex", "codex", "gpt-6.2-sol", cli: "codex-cli 0.101.0-empresa.privada") is null &&
            Project("Codex", "codex", "gpt-6.2-sol", cli: "codex-cli 0.101.0-beta_privado") is null &&
            Project("Codex", "codex", "gpt-6.2-sol", cli: "codex-cli 0.101.0+cliente") is null,
            "Se publicó una variante, grupo, esfuerzo o versión no verificable.");
        Require(!CommunityRanking.IsValid(row with { Model = "GPT Proyecto Privado" }) &&
            !CommunityRanking.IsValid(row with { Variant = "gpt-6.2-sol-equipo" }) &&
            !CommunityRanking.IsValid(row with { Context = row.Context with { Cli = "0.101.0-alpha.private" } }),
            "Se aceptó texto privado en un archivo entrante.");
        CommunityEntry Task(string key) => row with { Context = row.Context with { Task = key } };
        var retired = Task("native/retired-test");
        Require(!CommunityRanking.IsValid(retired) && CommunityRanking.IsValid(retired, requireCatalog: false),
            "Una tarea retirada debe poder leerse solo desde el almacenamiento.");
        foreach (var bad in new[] { "native/", "native/test/secret", "native/..", "native/Una tarea", "native/bad_",
                     "native/" + new string('x', 129), "private/slug", "native/foo--bar", "native/foo-" })
            Require(!CommunityRanking.IsValid(Task(bad), requireCatalog: false), "Identificador no canónico.");
        var harbor = row with { Context = row.Context with { Task = "terminal-bench@4.1.0/vf2-speedup-networkx",
            Method = "harbor-docker" } };
        var delivery = harbor with { Model = "Gemini 4 Neon", Variant = "gemini-4-neon-medium",
            Context = harbor.Context with { Provider = "Antigravity", Pool = "gemini", Method = "harbor-submission", Mode = "one-shot" } };
        Require(CommunityRanking.IsValid(delivery) && !CommunityRanking.IsValid(delivery with {
                Context = delivery.Context with { Mode = "agent" } }) &&
            !CommunityRanking.IsValid(harbor with { Context = harbor.Context with { Method = "harbor-submission", Mode = "one-shot" } }) &&
            !CommunityRanking.IsValid(row with { Context = row.Context with { Mode = "one-shot" } }) &&
            !CommunityRanking.IsValid(row with { Completed = 1, Passed = true }) &&
            CommunityRanking.IsValid(row with { Passed = false }),
            "El método, el modo o el veredicto contradicen al ejecutor.");
        Require(CommunityRanking.IsValid(harbor) && !CommunityRanking.IsValid(harbor with {
            Context = harbor.Context with { Task = "terminal-bench@4.1.0-private/slug" } }, requireCatalog: false),
            "La versión de Harbor debe ser numérica.");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}

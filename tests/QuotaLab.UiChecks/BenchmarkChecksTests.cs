using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Pricing;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchmarkChecksTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Current = "sha256:" + new string('a', 64);
    private static readonly string Old = "sha256:" + new string('b', 64);

    internal static void Run(string dataDir)
    {
        CheckRunnerManifest();
        CheckPersonalHistory();
        CheckPlanReadings(dataDir);
        CheckPlanApiCoverage();
        CheckEstimates();
        CheckQuotaGuard();
        CheckCompatibility();
        CheckWindowBoundaries();
        CheckComparisonClick();
        CheckStorage(dataDir);
    }

    private static void CheckRunnerStreams(string python)
    {
        var echo = new BenchmarkCommand(python, ["-I", "-B", "-c",
            "import sys; print('salida'); print('aviso', file=sys.stderr)"], TimeSpan.FromSeconds(10));
        var captured = echo.CaptureAsync(CancellationToken.None).GetAwaiter().GetResult();
        Require(captured.ExitCode == 0 && captured.Output.Trim() == "salida",
            "Las advertencias no deben contaminar los datos de la sonda.");
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var code = echo.StreamAsync(CancellationToken.None, lines.Enqueue, _ => { }, null).GetAwaiter().GetResult();
        Require(code == 0 && lines.Count == 2 && lines.Contains("salida") && lines.Contains("[stderr] aviso"),
            "Los procesos largos deben entregar ambas salidas en vivo.");

        var started = false;
        try
        {
            echo.StreamAsync(new CancellationToken(canceled: true), lines.Enqueue, _ => started = true, null)
                .GetAwaiter().GetResult();
            throw new InvalidOperationException("Una ejecución cancelada no puede finalizar con éxito.");
        }
        catch (OperationCanceledException) { }
        Require(!started, "No debe iniciarse un proceso cuando ya se canceló la tanda.");

        // If the log sink fails, the child may block while writing more than a pipe buffer.
        var large = new BenchmarkCommand(python, ["-I", "-B", "-c",
            "print('primera', flush=True); print('x' * 2000000, flush=True)"], TimeSpan.FromSeconds(5));
        var failure = new IOException("Error de escritura simulado.");
        try
        {
            large.StreamAsync(CancellationToken.None, _ => throw failure, _ => { }, null).GetAwaiter().GetResult();
            throw new InvalidOperationException("Faltó propagar el fallo del registro.");
        }
        catch (IOException error) when (ReferenceEquals(error, failure)) { }
    }

    private static void CheckRunnerManifest()
    {
        Require(BenchmarkExecutionService.ShouldRetryQuota(null, null, 53, 53)
            && BenchmarkExecutionService.ShouldRetryQuota(23, 23, null, null)
            && !BenchmarkExecutionService.ShouldRetryQuota(null, null, 53, 54)
            && !BenchmarkExecutionService.ShouldRetryQuota(23, 24, 53, 53)
            && !BenchmarkExecutionService.ShouldRetryQuota(null, null, null, null),
            "El reintento de cuota debe funcionar con una sola ventana disponible.");
        if (Environment.GetEnvironmentVariable("QUOTALAB_TEST_PYTHON") is not { Length: > 0 } python) return;
        CheckRunnerStreams(python);
        var actual = BenchmarkExecutionService.ReadTaskDigestsAsync(python, CancellationToken.None).GetAwaiter().GetResult();
        var runnable = BenchmarkCatalog.Tasks.Where(t => t.DigestKey is not null && t.CanRunIsolated).ToArray();
        Require(runnable.Length > 0 && runnable.All(t => actual.TryGetValue(t.DigestKey!, out var digest) && BenchmarkRun.IsTaskDigest(digest)),
            "Falta una huella para una tarea del catálogo.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static BenchmarkRun Measured(double drop, string? digest, string provider = "ClaudeCode")
    {
        var reading = new BenchmarkReading("observed", drop, Now.AddSeconds(-20), Now, Now.AddHours(2));
        return new BenchmarkRun("native/fixture", true,
            new BenchmarkCandidate(Now.AddSeconds(-20), Now, provider, "Pro", "claude", "sample", "Alto",
                20000, 2, reading, reading with { Drop = drop / 2, Reset = Now.AddDays(3) }, Scope: "Suite"),
            new BenchmarkEvaluation("Nativo", 5, 5, digest, null), Origin: BenchmarkRun.Suite, AccountKey: Account);
    }

    private static readonly string Account = new('c', 64);
    private static void CheckPersonalHistory()
    {
        var run = Measured(4, Current);
        BenchmarkRun FromFile(string? origin, string? account, string scope) =>
            JsonSerializer.Deserialize<BenchmarkRun>(JsonSerializer.Serialize(new {
                run.Task, run.Passed, Attempt = run.Attempt with { Scope = scope }, run.Evaluation,
                Origin = origin, AccountKey = account
            }))!;
        var original = FromFile("suite", Account, "Suite");
        var imported = BenchmarkStore.PrepareImport(original);
        Require(imported.Origin == BenchmarkRun.Imported && imported.AccountKey == null && !imported.BelongsTo(Account)
            && !original.BelongsTo(null) && !original.BelongsTo("unknown")
            && !JsonSerializer.Serialize(BenchmarkStore.AnonymizeForSharing(original)).Contains(Account),
            "La cuenta local se compartió o se confió en una cuenta importada.");
        var history = new[] { original, FromFile("imported", Account, "Suite"),
            FromFile("capture", Account, "Prompt"), FromFile("capture", Account, "Chat"),
            FromFile("suite", new string('b', 64), "Suite"), FromFile("suite", Account, "Chat"), FromFile(null, null, "Suite"), FromFile("suite", null, "Suite") };
        var lookup = new WindowBenchmarkLookup(history, Account);
        Require(lookup.Runs.Count == 1 && new WindowBenchmarkLookup(history, null).Runs.Count == 0 &&
            lookup.Match(ProviderKind.ClaudeCode, "claude", Now.AddHours(-3), Now.AddHours(2), Now.AddHours(2), false, "Pro").AttributedDropPp == 4 &&
            lookup.Match(ProviderKind.ClaudeCode, "claude", Now.AddHours(-3), Now.AddHours(2), Now.AddHours(2), false, "Other").Runs.Length == 0,
            "El caché conservó otra cuenta o mezcló planes de una ventana.");
        var window = BenchmarkWindowMatcher.MatchForWindow(history, ProviderKind.ClaudeCode, "claude",
            Now.AddHours(-3), Now.AddHours(2), Now.AddHours(2), false, Account);
        Require(window.AttributedDropPp == 4 && window.Runs.Length == 1,
            $"Se sumaron importaciones, capturas o corridas sin cuenta. Se esperaba 4 y se obtuvo {window.AttributedDropPp}.");
    }

    private static void CheckStorage(string dataDir)
    {
        Require(Path.GetFullPath(BenchmarkStore.BenchmarkFile) == Path.Combine(dataDir, "benchmarks.json")
            && !File.Exists(BenchmarkStore.BenchmarkFile), "La prueba requiere una carpeta temporal vacía.");
        var sample = Measured(4, Current);
        var local = sample with { RunId = "quotalab-test", Forecast = new(Current, sample.Attempt.Sent, 3, 1) };
        var prompt = sample with { Origin = BenchmarkRun.Capture, Attempt = sample.Attempt with { Scope = "Prompt" } };
        var other = prompt with { AccountKey = new string('e', 64) };
        BenchmarkStore.Store(local);
        BenchmarkStore.Store(prompt);
        BenchmarkStore.Store(other);
        BenchmarkStore.Store(prompt);
        Require(BenchmarkStore.Read().Count == 3 && BenchmarkStore.UpdateVerdict(prompt, false)
            && BenchmarkStore.Read().Single(r => r.SameEntry(other)).Passed == true
            && BenchmarkStore.Delete(prompt) && BenchmarkStore.Read().Any(r => r.SameEntry(other)),
            "Editar una captura afectó a otra cuenta.");
        var file = Path.Combine(dataDir, "share.json");
        BenchmarkStore.ExportAnonymizedJson([local], file);
        var json = File.ReadAllText(file);
        Require(!json.Contains(Account) && !json.Contains("AccountKey") && !json.Contains("Forecast")
            && BenchmarkStore.ImportAnonymizedJson(file) is { Duplicates: 1, Imported: 0 },
            "La exportación incluyó datos privados o se volvió a sumar al importar.");
        var spoof = local with { Task = "otra", RunId = "quotalab-external" };
        File.WriteAllText(file, JsonSerializer.Serialize(new[] { spoof }));
        Require(BenchmarkStore.ImportAnonymizedJson(file).Imported == 1 && BenchmarkStore.ImportAnonymizedJson(file).Duplicates == 1,
            "Reimportar el mismo archivo duplicó una corrida.");
        var restored = JsonSerializer.Deserialize<BenchmarkRun[]>(File.ReadAllText(BenchmarkStore.BenchmarkFile))!;
        Require(restored.Single(r => r.Task == "otra") is { Origin: BenchmarkRun.Imported, AccountKey: null, Forecast: null }
            && restored.Single(r => r.BelongsTo(Account)).Forecast == local.Forecast,
            "El archivo importado pudo hacerse pasar por una medición de esta cuenta.");
    }

    private static void CheckPlanReadings(string dataDir)
    {
        var end = DateTimeOffset.UtcNow.AddMinutes(-1);
        var start = end.AddSeconds(-20);
        var run = Measured(4, Current);
        var reading = new BenchmarkReading("observed", 4, start, end, null);
        var valid = run with { RunId = "valid", Attempt = run.Attempt with { Sent = start, Ended = end,
            Short = reading, Week = reading with { Drop = 0, Reset = DateTimeOffset.UnixEpoch } } };
        var incomplete = valid with { RunId = "early", Attempt = valid.Attempt with {
            Short = reading with { After = end.AddSeconds(-1) }, Week = reading with { Before = null } } };
        foreach (var outside in new[]
        {
            reading with { Before = null },
            reading with { Before = end.AddSeconds(10) },
            reading with { Before = start.AddMinutes(-2), After = start }
        })
        {
            var candidate = valid.Attempt with { Short = outside with { Status = "partial" } };
            Require(candidate.Measurement(false) is { Status: "partial", Drop: null },
                "Se mostró un porcentaje parcial que no solapa el intento.");
        }
        var plan = PlanValueEngine.ComputeCalibration(ProviderKind.ClaudeCode, default, [valid, incomplete],
            new Dictionary<string, BenchmarkApiCost> { ["valid"] = new(2, 4), ["early"] = new(8, 10) }, 2);
        Require(plan is { Short5h: { Samples: 1, Low: 0.5, High: 1 }, Week: null },
            "La valoración del plan contó una lectura incompleta o descartó una lectura sin fecha de reinicio.");
        var csv = Path.Combine(dataDir, "lecturas.csv");
        var partial = valid with { RunId = "mixed", Attempt = valid.Attempt with {
            Short = BenchmarkReading.Combine([reading, BenchmarkReading.Unavailable], false) } };
        BenchmarkStore.ExportCsv([valid, incomplete, partial], csv);
        var lines = File.ReadAllLines(csv);
        Require(lines[3].Contains(",partial,0,") && partial.Attempt.Measurement(false).ObservedDrop is null
            && QuotaLab.Presentation.Shared.Ui.FormatReading(partial.Attempt.Measurement(false)) == "Parcial",
            "Se perdió la lectura parcial sin importe al combinar turnos o se indicó una baja inexistente.");
        Require(lines[1].Contains(",4,0,") && lines[2].Contains(",partial,unavailable,") &&
            incomplete.Attempt.Short.Status == "observed" && incomplete.Attempt.Short.Drop == 4,
            "La exportación perdió el cero, presentó una lectura incompleta como válida o alteró el registro.");
    }

    private static void CheckPlanApiCoverage()
    {
        var missing = ApiUsage("""{"apiCost":{"pricedRequests":0,"totalRequests":3,"usd":null}}""");
        var partial = ApiUsage("""{"apiCost":{"pricedRequests":2,"totalRequests":3,"usd":4.75}}""");
        var zero = ApiUsage("""{"apiCost":{"pricedRequests":1,"totalRequests":1,"usd":0}}""");
        var empty = ApiUsage("""{"apiCost":{"pricedRequests":0,"totalRequests":0,"usd":null}}""");
        var legacy = ApiUsage("""{"observedRequests":3,"apiCost":{"usd":3.5}}""");
        Require(missing.Usd is null && missing.CoverageLabel == "0 de 3 llamadas tarifadas" &&
            !missing.IsComplete && partial is { Usd: 4.75, IsPartial: true } &&
            partial.CoverageLabel == "2 de 3 llamadas tarifadas" &&
            zero is { Usd: 0, IsComplete: true } && empty.CoverageLabel == "Sin llamadas registradas" &&
            legacy is { Usd: 3.5, IsComplete: false, PricedRequests: null, TotalRequests: 3 },
            "El valor de 30 días perdió el alcance o confundió cero, ausencia y cobertura parcial.");

        static ApiPriceCoverage ApiUsage(string period)
        {
            var analytics = JsonSerializer.Deserialize<JsonElement>(
                $$$"""{"periods":{"24h":{"apiCost":{"usd":42}},"30d":{{{period}}} } }""");
            return PlanValueEngine.ComputeCalibration(ProviderKind.Codex, analytics, [], new Dictionary<string, BenchmarkApiCost>(), 0)
                .Realized30d;
        }
    }

    private static void CheckEstimates()
    {
        var trial = new PlannedTrial(new VersusOption("key", ProviderKind.ClaudeCode, "claude", "Claude",
            "sample", "high", "Alto"), 0, 1, false);
        var one = Measured(2, Current);
        var two = Measured(4, Current);
        var three = Measured(6, Current);
        var stale = Measured(90, Old);
        var history = new[] { one, two, three, stale, Measured(99, null) };
        var estimate = BenchmarkUsageEstimate.ForTrial(history, one.Task, Current, trial, "Pro", null, Account, Now.AddMinutes(1));
        Require(BenchmarkUsageEstimate.ForTrial([one, two, BenchmarkStore.PrepareImport(one)], one.Task, Current, trial, "Pro", null, Account, Now.AddMinutes(1)) == default,
            "Una corrida importada completó la muestra para una predicción personal.");
        Require(estimate == new BenchmarkUsageEstimate(4, 2), "Se descartó la versión vigente por corridas ajenas.");
        Require(BenchmarkUsageEstimate.ForTrial(history, one.Task, null, trial, "Pro", null, Account, Now.AddMinutes(1)) == default,
            "Se tomó la versión histórica como versión vigente.");
        Require(BenchmarkUsageEstimate.ForTrial([stale, stale, stale], one.Task, Current, trial, "Pro", null, Account, Now.AddMinutes(1)) == default,
            "Se extrapoló una versión anterior al no tener registros de la vigente.");
        var checksum = three with { Evaluation = three.Evaluation! with { TaskRef = Old, TaskChecksum = Current[7..].ToUpperInvariant() } };
        Require(BenchmarkUsageEstimate.ForTrial([one, two, checksum], one.Task, Current, trial, "Pro", null, Account, Now.AddMinutes(1)) == estimate,
            "Se ignoró el checksum explícito de una tarea nativa.");
        var unrelated = new[]
        {
            stale, Measured(91, null), three with { AccountKey = new string('b', 64) },
            three with { Attempt = three.Attempt with { Ended = Now.AddMinutes(1) } },
            three with { Origin = BenchmarkRun.Capture }, three with { Origin = null }, one with { Passed = null, Evaluation = one.Evaluation! with { Completed = null } },
            one with { Attempt = one.Attempt with { Plan = "Max" } }, one with { Attempt = one.Attempt with { Pool = "other" } },
            one with { Attempt = one.Attempt with { Effort = "Medio" } }, one with { Attempt = one.Attempt with { SkillsHash = "abc" } },
            one with { Attempt = one.Attempt with { Provider = "unknown" } }, one with { Attempt = one.Attempt with { Model = "other" } },
            one with { Evaluation = one.Evaluation! with { Completed = 8 } }, one with { RunStatus = BenchmarkRun.Interrupted },
        };
        foreach (var excluded in unrelated)
            Require(BenchmarkUsageEstimate.ForTrial([one, two, excluded], one.Task, Current, trial, "Pro", null, Account, Now.AddMinutes(1)) == default,
                "Una corrida no comparable aportó la tercera muestra.");
        var early = three with { Attempt = three.Attempt with {
            Short = three.Attempt.Short with { After = Now.AddSeconds(-5) },
            Week = three.Attempt.Week with { Before = null }
        } };
        Require(BenchmarkUsageEstimate.ForTrial([one, two, early], one.Task, Current, trial, "Pro", null, Account, Now.AddMinutes(1)) == default,
            "El entrenamiento aceptó una lectura intermedia o sin inicio.");
        var zero = Measured(0, Current);
        var ranking = BenchmarkLeaderboardEngine.ComputeLeaderboard([zero, early], "week", 1).Single();
        Require(ranking is { TotalRuns: 2, Obs5hCount: 1, ObsWeekCount: 1, Median5h: 0, MedianWeek: 0 },
            "El ranking confundió un cero medido con una lectura sin cobertura completa.");
        var incomplete = BenchmarkLeaderboardEngine.ComputeLeaderboard([early], "5h", 1).Single();
        Require(incomplete is { Median5h: null, MedianWeek: null, Obs5hCount: 0, ObsWeekCount: 0 },
            "Una lectura incompleta aportó cuota al ranking.");
        var partial = RankingAmounts.Mean([early], null);
        Require(partial is { FiveHours: null, Weekly: null } &&
            early.Attempt.Measurement(false).Status == "partial" &&
            early.Attempt.Measurement(true).Status == "unavailable",
            "El detalle de la corrida perdió el estado de cada ventana al descartar lecturas incompletas.");
        var codex = Measured(20, Current, "Codex");
        var missing = codex with { Attempt = codex.Attempt with { Week = codex.Attempt.Week with { Before = null } } };
        Require(BenchmarkWeeklyCalibration.BuildMap([codex, codex, codex, missing]).Count == 0 &&
            BenchmarkWeeklyCalibration.BuildMap([codex, codex, codex, codex]).Count == 1,
            "La calibración necesita cuatro pares de lecturas completas.");
        var shortOnly = three with { Attempt = three.Attempt with { Week = three.Attempt.Week with { Status = "shared" } } };
        Require(BenchmarkUsageEstimate.ForTrial([one, two, shortOnly], one.Task, Current, trial, "Pro", null, Account, Now.AddMinutes(1)) == new BenchmarkUsageEstimate(4, null),
            "Las ventanas deben tener tres lecturas válidas por separado.");
        var skills = history.Select(r => r with { Attempt = r.Attempt with { SkillsLabel = "Pack", SkillsHash = "xyz" } }).ToArray();
        Require(BenchmarkUsageEstimate.ForTrial(skills, one.Task, Current, trial with { WithSkills = true }, "Pro", "xyz", Account, Now.AddMinutes(1)) == estimate
            && BenchmarkUsageEstimate.ForTrial(skills, one.Task, Current, trial with { WithSkills = true }, "Pro", "other", Account, Now.AddMinutes(1)) == default,
            "Se mezclaron versiones de skills.");
        var basis = new BenchmarkForecastBasis(history, Current, trial);
        var attempt = one.Attempt with { Sent = Now.AddMinutes(1), Ended = Now.AddMinutes(2),
            Short = one.Attempt.Short with { Drop = 0, After = Now.AddMinutes(2) },
            Week = one.Attempt.Week with { Status = "shared", After = Now.AddMinutes(2) } };
        var recorded = one with { Attempt = attempt, Forecast = basis.Issue(one.Task, attempt, Account) };
        var persisted = JsonSerializer.Deserialize<BenchmarkRun>(JsonSerializer.Serialize(recorded))!;
        Require(persisted.Forecast is { FiveHours: 4, Week: 2 } && BenchmarkStore.AnonymizeForSharing(persisted).Forecast is null
            && basis.Issue(one.Task, attempt, null) is null && basis.Issue(one.Task, attempt, new string('b', 64)) is null,
            "La previsión no quedó asociada solo a la cuenta que la generó.");
        BenchmarkRun WithDrop(double drop, string status = "observed") => persisted with {
            Attempt = attempt with { Short = attempt.Short with { Drop = drop, Status = status } } };
        BenchmarkRun[] validation = [persisted, WithDrop(6), WithDrop(20, "partial"), WithDrop(12, "reset"),
            persisted with { Attempt = attempt with { Short = attempt.Short with { After = Now.AddSeconds(70) } } },
            persisted with { Attempt = attempt with { Short = attempt.Short with { Before = null } } },
            persisted with { Evaluation = stale.Evaluation }, BenchmarkStore.PrepareImport(persisted),
            persisted with { Forecast = persisted.Forecast! with { IssuedAt = attempt.Ended } }, one];
        Require(BenchmarkForecast.Error(validation, false) is (2, 3) && BenchmarkForecast.Error(validation, true) is null,
            "El error debe incluir el cero observado y excluir lecturas parciales, compartidas o de otra versión.");
        var harbor = history.Select(r => r with { Task = "terminal-bench@4.1.0/fixture",
            Evaluation = r.Evaluation! with { TaskChecksum = $"workspace-{r.Attempt.Short.Drop}" } }).ToArray();
        Require(BenchmarkUsageEstimate.ForTrial(harbor, harbor[0].Task, Current, trial, "Pro", null, Account, Now.AddMinutes(1)) == estimate,
            "El checksum del workspace ocultó el digest del paquete de Harbor.");
    }

    private static void CheckQuotaGuard()
    {
        object Window(int minutes, double usedPercent, DateTimeOffset? resetsAt, string pool = "gemini") =>
            new { minutes, usedPercent, resetsAt, pool };
        QuotaSample Sample(params object[] windows) => new(Now,
            JsonSerializer.SerializeToElement(new { quota = new { windows } }), false, ProviderKind.Antigravity);
        BenchmarkQuotaGuard? Limit(QuotaSample sample) => BenchmarkQuotaGuard.Evaluate(sample, "gemini", 20, Now);
        var weekly = Sample(Window(10080, 50, Now.AddDays(2)));
        var mixed = Sample(Window(300, 20, Now.AddMinutes(45)), Window(10080, 91, Now.AddDays(2), "claude_gpt"));
        Require(Limit(mixed) is null && BenchmarkQuotaGuard.Evaluate(mixed, "unknown", 20, Now) is { Minutes: 10080 } &&
            BenchmarkQuotaGuard.Evaluate(weekly, "unknown", 20, Now) is null && mixed.Left(10080, "unknown") is null,
            "Al desconocer el grupo, la pausa debe cubrir los saldos informados sin asignar una medición al modelo.");
        Require(Limit(weekly) is null, "Se bloqueó un plan exclusivamente semanal con saldo.");
        Require(Limit(Sample(Window(300, 90, Now.AddMinutes(304)))) is { Reset: null },
            "Un reloj adelantado anuló la pausa de cuota.");
        Require(BenchmarkQuotaGuard.Evaluate(null, "gemini", 20, Now) is { Reset: null }
            && Limit(Sample(Window(300, 60, Now.AddMinutes(40), "claude_gpt"))) is { Reset: null },
            "Una lectura ausente o de otro grupo habilitó la ejecución.");
        Require(Limit(weekly with { At = Now.AddHours(1) }) is { Reset: null }
            && Limit(Sample(Window(10080, -1, Now.AddDays(2)))) is { Reset: null },
            "Se aceptó una lectura futura o fuera del rango de cuota.");
        Require(Limit(weekly with { At = Now.AddHours(-1) }) is not null, "Se aceptó una lectura caducada.");
        Require(Limit(Sample(Window(300, 99, null))) is not null, "Se ignoró un reinicio ausente.");
        Require(Limit(Sample(Window(300, 97, Now.AddHours(-1)))) is not null, "Se aceptó una ventana vencida.");
        Require(Limit(Sample(Window(300, 99, Now.AddHours(1)), Window(10080, 94, Now.AddDays(2)))) is
            { Minutes: 10080, Remaining: 6 } both && both.Reset == Now.AddDays(2), "No se esperó el último reinicio.");
        Require(Limit(Sample(Window(300, 80, Now.AddHours(1)), Window(300, 99, Now.AddHours(2), "claude_gpt"))) is null,
            "Se mezclaron grupos de cuota o se aplicó el límite en vez de por debajo del límite.");
    }

    private static void CheckCompatibility()
    {
        var rows = new[] { Measured(2, Current), Measured(4, Current, "claude"), Measured(6, Current, "CLAUDE-CODE") };
        var restored = JsonSerializer.Deserialize<BenchmarkCandidate>(
            """{"Provider":" Claude Code ","Model":"sample","Pool":"claude","Plan":"Claude"}""")!;
        Require(restored.IsProvider(ProviderKind.ClaudeCode) && restored.PlanForValue is null
            && restored.Short is { Status: "unavailable" } && restored.Week is { Status: "unavailable" },
            "Un registro antiguo sin lecturas no se interpretó como cuota desconocida.");
        var entries = BenchmarkLeaderboardEngine.ComputeLeaderboard(rows, "5h", 1);
        Require(entries is [{ TotalRuns: 3, Median5h: 4 }], "Los alias históricos de Claude fragmentan los resultados.");
        var windows = BenchmarkWindowMatcher.MatchForWindow(rows, ProviderKind.ClaudeCode, "claude", Now.AddHours(-3),
            Now.AddHours(2), Now.AddHours(2), false, Account);
        Require(windows.AttributedDropPp == 12, "Faltan corridas con alias antiguos en la ventana.");
        var unknown = Measured(3, null);
        var other = unknown with { Attempt = unknown.Attempt with { Model = "other" } };
        var manual = BenchmarkLeaderboardEngine.ComputeLeaderboard([unknown, other], "5h", 1);
        Require(BenchmarkLeaderboardEngine.CommonTaskRuns(manual).Length == 0, "Se compararon dos versiones desconocidas.");
        var alias = rows[1] with { Attempt = rows[1].Attempt with { Model = "other" } };
        var models = BenchmarkLeaderboardEngine.ComputeLeaderboard([rows[0], alias, unknown, other], "5h", 1);
        Require(BenchmarkLeaderboardEngine.CommonTaskRuns(models).Length == 2, "La muestra común incluyó versiones desconocidas.");
        var mismatched = alias with { Evaluation = alias.Evaluation! with { Total = 7 } };
        Require(BenchmarkLeaderboardEngine.CommonTaskRuns(BenchmarkLeaderboardEngine.ComputeLeaderboard([rows[0], mismatched], "5h", 1)).Length == 0,
            "Se compararon cantidades de pruebas distintas.");
        var unrecognized = Measured(3, Current, "not-codex");
        Require(VersusEngine.CollectOptions(new Dictionary<ProviderKind, JsonElement>(), [unrecognized]).Length == 0,
            "Se convirtió un proveedor desconocido en Codex.");
        var queued = JsonSerializer.Deserialize<PersistedQueueItem>("""{"Provider":" Claude "}""")!;
        Require(queued.Kind == ProviderKind.ClaudeCode, "No se recuperó el alias del proveedor en la cola.");
        try
        {
            _ = (queued with { Provider = "not-codex" }).Kind;
            throw new InvalidOperationException("La cola asignó un proveedor desconocido a un agente real.");
        }
        catch (System.IO.InvalidDataException) { }
        var invalid = Measured(300, Current);
        var result = BenchmarkLeaderboardEngine.ComputeLeaderboard([rows[0], invalid], "5h", 1).Single();
        Require(result is { Obs5hCount: 1, Median5h: 2, ObsWeekCount: 1, MedianWeek: 1 },
            "Una baja fuera de rango alteró las medianas observadas.");
        var calibration = JsonSerializer.SerializeToElement(new
        {
            quotaCalibration = new[]
            {
                new { isIntegerMeter = true, plan = "Pro", sum5h = 50, sumWeek = 5, weeklyPer5h = 0.1, maxRelativeErrorPct = 10, segments = 2 },
                new { isIntegerMeter = true, plan = "Plus", sum5h = 50, sumWeek = 10, weeklyPer5h = 0.2, maxRelativeErrorPct = 10, segments = 2 },
            },
        });
        var map = BenchmarkWeeklyCalibration.BuildMap([], new Dictionary<ProviderKind, JsonElement> { [ProviderKind.Codex] = calibration }, Account);
        var legacy = rows[1] with { Attempt = rows[1].Attempt with { Provider = "codex", Pool = "codex", Plan = null } };
        Require(!BenchmarkWeeklyCalibration.ResolveRun(legacy, map).IsEstimated, "Se adivinó el plan de una medición antigua.");
        var declared = legacy with { Attempt = legacy.Attempt with { DeclaredPlan = "Plus" } };
        Require(!BenchmarkWeeklyCalibration.ResolveRun(BenchmarkStore.PrepareImport(declared), map).IsEstimated
            && !BenchmarkWeeklyCalibration.ResolveRun(declared with { AccountKey = new string('d', 64) }, map).IsEstimated,
            "Se usó la calibración personal en una corrida de otra cuenta.");
        Require(BenchmarkWeeklyCalibration.ResolveRun(declared, map).EffectiveDrop == 0.8,
            "La calibración semanal no respetó el plan declarado.");
    }

    private static void CheckWindowBoundaries()
    {
        BenchmarkRun Fixture(int from, int to, bool weekly = false)
        {
            var source = Measured(4, Current, "Claude Code");
            var start = Now.AddSeconds(from);
            var end = Now.AddSeconds(to);
            var reading = new BenchmarkReading("observed", 4, start, end, null);
            return source with { Attempt = source.Attempt with { Sent = start, Ended = end,
                Short = weekly ? BenchmarkReading.Unavailable : reading, Week = weekly ? reading : BenchmarkReading.Unavailable } };
        }
        foreach (var weekly in new[] { false, true })
        {
            var duration = TimeSpan.FromMinutes(weekly ? 10080 : 300);
            WindowBenchmarkSummary Window(BenchmarkRun run, DateTimeOffset start) =>
                BenchmarkWindowMatcher.MatchForWindow([run], ProviderKind.ClaudeCode, "claude", start,
                    start + duration, start + duration, weekly, Account);
            var before = Fixture(-60, -10, weekly);
            var after = Fixture(0, 45, weekly);
            var cross = Fixture(-30, 30, weekly);
            var minutes = weekly ? 10080 : 300;
            QuotaSample Sample(int offset, double used, DateTimeOffset reset) => new(Now.AddSeconds(offset),
                JsonSerializer.SerializeToElement(new { accountScope = "test", quota = new {
                    plan = "Pro", windows = new[] { new { minutes, usedPercent = used, pool = "claude", resetsAt = reset } }
                } }), false, ProviderKind.ClaudeCode);
            BenchmarkReading Read(QuotaSample a, QuotaSample b, bool concurrentLocal = false,
                IReadOnlyList<QuotaSample>? samples = null, DateTimeOffset? sent = null, DateTimeOffset? ended = null)
            {
                var pair = BenchmarkQuota.Measure(a, b, "claude", concurrentLocal, samples, sent, ended);
                return weekly ? pair.Week : pair.Short;
            }
            var previous = Sample(-30, 70, Now);
            var next = Sample(30, 2, Now + duration);
            var peak = Sample(-5, 73, Now);
            var localOnly = peak with { Root = JsonSerializer.SerializeToElement(new {
                accountScope = "test", accountComparable = false, quota = peak.Quota
            }) };
            Require(Read(previous, localOnly).Status == "unverified", "Se midió una cuota de Claude sin una cuenta verificable.");
            var midway = Read(previous, peak,
                sent: Now.AddSeconds(-25), ended: Now.AddSeconds(-1));
            Require(midway.Status == "partial" && midway.ObservedDrop is null, "Se presentó una lectura intermedia como final.");
            BenchmarkRun WithReading(BenchmarkRun run, BenchmarkReading r) => run with {
                Attempt = weekly ? run.Attempt with { Week = r } : run.Attempt with { Short = r }
            };
            var isolated = Read(previous, peak);
            var isolatedRun = WithReading(cross, isolated);
            isolatedRun = isolatedRun with { Attempt = isolatedRun.Attempt with { WeekReadings = [isolated], ShortReadings = [isolated] } };
            var loaded = JsonSerializer.Deserialize<BenchmarkRun>(JsonSerializer.Serialize(isolatedRun))!;
            Require((weekly ? loaded.Attempt.Week : loaded.Attempt.Short).Available is { Before: 30, After: 27 },
                "Faltan los saldos observados en el historial local.");
            Require(!JsonSerializer.Serialize(BenchmarkStore.AnonymizeForSharing(loaded)).Contains("\"Available\":"),
                "Los saldos privados no pueden salir en el archivo compartido.");
            var concurrent = Read(previous, peak, concurrentLocal: true);
            Require(concurrent.Available is null, "No mostrar un saldo de la cuenta como propio de una corrida compartida.");
            var legacy = WithReading(cross, new("observed", 5, previous.At, next.At, Now + duration));
            Require(legacy.Attempt.Measurement(weekly) is { Status: "reset", Drop: null },
                "Se comparó una lectura histórica que sumaba dos ventanas.");
            Require(Window(legacy, Now).AttributedDropPp == 0, "El último reinicio absorbió el total histórico de dos ventanas.");
            var disjoint = WithReading(before, new("observed", 5, previous.At, Now.AddSeconds(-10), Now + duration));
            Require(Window(disjoint, Now).Runs.Length == 0, "Coincidir en la hora de reinicio no implica solapamiento.");
            var reading = Read(previous, next, false, [peak]);
            var unsorted = Read(previous, next, false, [Sample(-2, 72, Now), peak, Sample(-20, 71, Now)]);
            Require(unsorted.Rollover is { PreviousDrop: 3, NewDrop: 2 } && unsorted.Rollover.LastPreviousSample == Now.AddSeconds(-2),
                "El pico anterior y la última muestra antes del reinicio pueden llegar desordenados.");
            var split = JsonSerializer.Deserialize<BenchmarkRun>(JsonSerializer.Serialize(WithReading(cross, reading)))!;
            Require(Window(split, Now - duration).AttributedDropPp == 3 && Window(split, Now).AttributedDropPp == 2,
                "La corrida tiene evidencia de 3 % antes y 2 % después del reinicio.");
            var parallel = WithReading(cross, Read(previous, next, true, [peak]));
            Require(Window(parallel, Now - duration).AttributedDropPp == 0 && Window(parallel, Now).AttributedDropPp == 0,
                "Se atribuyó gasto compartido al benchmark.");
            var fresh = WithReading(cross, Read(Sample(-30, 0, Now), next));
            Require(fresh.Attempt.Measurement(weekly).ObservedDrop == 2,
                "La primera activación con saldo intacto se clasificó como reinicio.");
            VerifyQuotaArtifacts(split, weekly);
            Require(Window(fresh, Now).AttributedDropPp == 2, "Se perdió la primera lectura de una ventana recién activada.");
            Require(Window(before, Now - duration).AttributedDropPp == 4 && Window(before, Now).AttributedDropPp == 0,
                "Una lectura previa al límite se imputó también a la ventana siguiente.");
            Require(Window(after, Now - duration).AttributedDropPp == 0 && Window(after, Now).AttributedDropPp == 4,
                "Una lectura en el límite se imputó también a la ventana anterior.");
            foreach (var start in new[] { Now - duration, Now })
            {
                var activity = Window(cross, start);
                Require(activity.AttributedDropPp == 0 && activity.Runs is [{ DropPp: null }],
                    "Una lectura que cruza el reinicio se imputó por completo a una ventana.");
            }
        }
    }

    private static void VerifyQuotaArtifacts(BenchmarkRun run, bool weekly)
    {
        var id = weekly ? "weekly" : "short";
        var folder = BenchmarkStore.BuildGroupedArtifactsDir(run.Task, id, id, run.Attempt.Provider,
            run.Attempt.Model, run.Attempt.Effort, false);
        Directory.CreateDirectory(folder);
        BenchmarkStore.WriteGroupedArtifactsMetadata(run with { RunId = id, BatchId = id,
            Evaluation = run.Evaluation! with { ArtifactsDir = folder } });
        var meta = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(folder, "run-meta.json")));
        var quota = meta.GetProperty("quota").GetProperty(weekly ? "weekly" : "short5h");
        Require(quota.GetProperty("status").GetString() == "reset" && quota.GetProperty("dropPp").ValueKind == JsonValueKind.Null,
            "El archivo del intento suma los dos lados de un reinicio.");
        var batch = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(folder, "..", "batch-summary.json")));
        var item = batch.GetProperty("runs")[0];
        var key = weekly ? "quotaWeek" : "quota5h";
        Require(item.GetProperty(key + "Status").GetString() == "reset" && item.GetProperty(key + "DropPp").ValueKind == JsonValueKind.Null,
            "El resumen del lote publicó una baja que atraviesa un reinicio.");
    }

    private sealed class Choice
    {
        public string Model => "fixture";
        public bool Included { get; set; }
    }

    private static void CheckComparisonClick()
    {
        var view = new BenchmarkResultsTabView();
        var grid = (DataGrid)view.FindName("BenchmarkLeaderboardGrid");
        var template = ((DataGridTemplateColumn)grid.Columns[0]).CellTemplate;
        var box = (CheckBox)template.LoadContent();
        var row = new Choice();
        var previous = new Choice();
        grid.ItemsSource = new[] { previous, row };
        grid.SelectedItem = previous;
        box.DataContext = row;
        grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        var details = 0;
        var comparisons = 0;
        view.ComparisonRequested += (_, _) => comparisons++;
        view.SelectLeaderboardEntryRequested += (_, _) => details++;
        var mouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = box };
        grid.RaiseEvent(mouse);
        grid.SelectedItem = row;
        box.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Require(comparisons == 1 && row.Included, $"La casilla dejó de actualizar la comparación ({comparisons}, {row.Included}).");
        Require(details == 0 && grid.SelectedItem == previous, "Comparar cambió el detalle seleccionado.");
        grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        grid.SelectedItem = row;
        Require(details == 1, "Se bloqueó la selección normal después de comparar.");
    }
}

using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using static AIUsage.Formatters;

namespace AIUsage;

public partial class MainWindow
{
    private const string AtlasRevision = "1f28d51b6e191e9f2bfdc22b09d92eecdab6654e";
    private const string NativeMethodology =
        "Workspace temporal limpio sin red, nonce anti-caché único por corrida y tests ocultos inyectados recién al terminar el agente (imposible hacer trampa). Cuota oficial medida antes y después.";
    private const string DockerMethodology =
        "Contenedor Docker oficial de Terminal-Bench 4.1 (Harbor) sin acceso a red durante la ejecución, rúbrica automática post-corrida y medición oficial antes/después de cuota.";

    private static readonly TaskTemplate[] BenchmarkTasks =
    [
        // Nivel 1: Dificultad Media (Nativo · repos enfocados de 3-4 archivos)
        NativeTask("mini-api-bugfix", "[Media · Nativo] Debugging multi-archivo · API con caché LRU y router (Node.js)",
            "10 tests ocultos en 4 archivos: precedencia de rutas estáticas, TTL/LRU, invalidación de caché, decoding URI, filtros numéricos y mutación defensiva.",
            difficultyRank: 1, difficultyLabel: "Media (4 archivos · 10 tests ocultos)"),
        NativeTask("cron-dsl-compiler", "[Media · Nativo] Parser & TDD · compilador Cron y scheduler estricto (Python)",
            "11 suites ocultas en 3 archivos: macros, nombres de mes/día, unión DOM/DOW de Vixie-cron, años bisiestos (29 feb), fin de mes, tzinfo y 17 casos inválidos.",
            difficultyRank: 1, difficultyLabel: "Media (3 archivos · 11 suites ocultas)"),
        NativeTask("legacy-pipeline-refactor", "[Media · Nativo] Refactor · pipeline legado con bugs latentes (Python)",
            "12 tests ocultos en 3 archivos: atomicidad/rollback de stock, aislamiento mutable, precisión Decimal half-up, prioridad FIFO, idempotencia y validación.",
            difficultyRank: 1, difficultyLabel: "Media (3 archivos · 12 tests ocultos)"),

        // Nivel 2: Dificultad Alta (Nativo · lógica compleja, concurrencia u optimización)
        NativeTask("billing-proration-engine", "[Alta · Nativo] Feature · facturación, prorrateo y cupones (Node.js)",
            "14 tests ocultos en 4 archivos: centavos enteros half-up, stacking/topes de cupones, prorrateo upgrade/downgrade, notas de crédito e idempotencia.",
            difficultyRank: 2, difficultyLabel: "Alta (4 archivos · 14 tests ocultos)"),
        NativeTask("session-replay-engine", "[Alta · Nativo] Debugging · eventos tardíos, splits y watermarks (Python)",
            "15 tests ocultos en 3 archivos: deduplicación, eventos fuera de orden, merges/splits por logout, watermarks multi-fuente, heartbeats y snapshot JSON.",
            difficultyRank: 2, difficultyLabel: "Alta (3 archivos · 15 tests ocultos)"),
        NativeTask("graph-index-speedup", "[Alta · Nativo] Optimización · motor de grafos ≥30× en Python puro",
            "6 suites ocultas en 3 archivos: ciclos, cero-peso, multi-aristas, borrado dinámico, Tarjan/Kosaraju SCC y benchmark de 180 nodos (< 0,15 s).",
            difficultyRank: 2, difficultyLabel: "Alta (algoritmos + benchmark de velocidad)"),

        // Nivel 3: Dificultad Muy alta (Nativo · arquitectura multi-módulo 23-26 archivos)
        NativeTask("incident-ops-platform", "[Muy alta · Nativo] Plataforma multi-módulo · SLAs, DAG workflows y RBAC (23 archivos · Python)",
            "20 tests ocultos en 23 archivos (7 módulos): calendario laboral de SLAs (feriados, timezone, pausas/reaperturas), RBAC por equipo, bloqueo optimista, motor DAG topológico con dry-run y webhooks idempotentes fuera de orden.",
            difficultyRank: 3, difficultyLabel: "Muy alta (23 archivos · 7 capas · 20 tests ocultos)"),
        NativeTask("propflow-rbac-ledger", "[Muy alta · Nativo] Arquitectura SaaS · alquileres, RBAC y ledger (26 archivos · Node.js)",
            "28 tests ocultos en 26 archivos (7 capas): multi-tenancy, RBAC por propiedad, máquina de estados de contratos, rollback transaccional, prorrateo bisiesto, ledger doble partida inmutable, créditos, reversiones y mora idempotente.",
            difficultyRank: 3, difficultyLabel: "Muy alta (26 archivos · 7 capas · 28 tests ocultos)"),

        // Nivel 4: Personalizado (tu propio repo o consigna)
        new TaskTemplate(
            "custom/user-task",
            "[Personalizado] Tu prompt + tu repo + tests ocultos o revisión visual",
            "",
            "Corré tu propio escenario o una copia temporal de cualquiera de tus repositorios (sin modificar tus archivos reales) con tests ocultos automáticos o revisión visual.",
            IsCustom: true,
            DifficultyRank: 4,
            DifficultyLabel: "Personalizada",
            Methodology: "Copia tu carpeta base a un workspace temporal aislado, inyecta tus tests ocultos recién al finalizar (o guarda los artefactos para revisión visual) y mide cuota oficial antes/después."),

        // Nivel 5: Dificultad Extrema (Terminal-Bench 4.1 · Docker / Harbor)
        TerminalTask("session-window-debug", "[Extrema · Docker] Depuración · sesiones y eventos tardíos",
            "Terminal-Bench 4.1 oficial (Docker): corrige pérdida y fusión de sesiones, resultados tardíos y fuentes a ritmos distintos.",
            difficultyRank: 5, difficultyLabel: "Extrema · Terminal-Bench 4.1 (Docker)"),
        TerminalTask("risk-scorer-replay", "[Extrema · Docker] Integración · paridad de pipeline legado",
            "Terminal-Bench 4.1 oficial (Docker): paridad exacta con sistema legado y procesamiento determinista.",
            difficultyRank: 5, difficultyLabel: "Extrema · Terminal-Bench 4.1 (Docker)"),
        TerminalTask("mvcc-lsm-compaction", "[Extrema · Docker] Persistencia · recuperación MVCC y LSM",
            "Terminal-Bench 4.1 oficial (Docker): reproduce fallo de visibilidad tras caída y exige regresión determinista.",
            difficultyRank: 5, difficultyLabel: "Extrema · Terminal-Bench 4.1 (Docker)"),
        TerminalTask("vf2-speedup-networkx", "[Extrema · Docker] Rendimiento · grafos NetworkX (5000×)",
            "Terminal-Bench 4.1 oficial (Docker): correctitud de isomorfismo VF2++ y aceleración ≥5000× en C/C++/Rust/Cython.",
            difficultyRank: 5, difficultyLabel: "Extrema · Terminal-Bench 4.1 (Docker)"),

        // Nivel 6: Referencias solo manuales
        TerminalTask("distributed-dedup", "[Manual] Deduplicación distribuida en Spark",
            "Compara exactitud con una referencia y exige límites de latencia, memoria, filas de joins y shuffle.", needsLocalNetwork: true, difficultyRank: 6, difficultyLabel: "Manual · Infraestructura local"),
        TerminalTask("live-database-cutover", "[Manual] Migración MySQL a PostgreSQL",
            "Mantiene lecturas y escrituras activas, paridad de API, consistencia y latencia p95 durante el cambio.", needsLocalNetwork: true, difficultyRank: 6, difficultyLabel: "Manual · Infraestructura local"),
        TerminalTask("payments-pipeline-fix", "[Manual] Eventos durante reinicios de workers",
            "Verifica latencia y entrega de notificaciones durante reinicios y despliegues, con control de duplicados.", needsLocalNetwork: true, difficultyRank: 6, difficultyLabel: "Manual · Infraestructura local"),
        TerminalTask("kv-live-surgery", "[Manual] Servicio bajo carga",
            "Evalúa el aumento de throughput con conexiones activas, consistencia de datos y latencia de respuestas.", needsLocalNetwork: true, difficultyRank: 6, difficultyLabel: "Manual · Infraestructura local"),
        AtlasTask("6905333b74f22949d97baa1b", "[Manual] Diagnóstico · MinIO (SWE-Atlas)",
            "Evalúa observaciones de MinIO con el servicio en ejecución."),
        AtlasTask("6905333b74f22949d97ba99d", "[Manual] Análisis · WordPress Calypso (SWE-Atlas)",
            "Evalúa el rastreo de navegación en varios componentes."),
    ];

    private static TaskTemplate NativeTask(string key, string label, string checks, int difficultyRank = 2, string difficultyLabel = "Media") =>
        new($"native/{key}", label, "", checks, NativeTask: key, DifficultyRank: difficultyRank, DifficultyLabel: difficultyLabel, Methodology: NativeMethodology);

    private static TaskTemplate TerminalTask(string task, string label, string checks, bool needsLocalNetwork = false, int difficultyRank = 5, string difficultyLabel = "Extrema") =>
        new($"terminal-bench@4.1.0/{task}", label,
            $"https://github.com/harbor-framework/terminal-bench/tree/v4.1.0/tasks/{task}", checks, HarborTask: task,
            NeedsLocalNetwork: needsLocalNetwork, DifficultyRank: difficultyRank, DifficultyLabel: difficultyLabel,
            Methodology: needsLocalNetwork ? "Captura manual en entorno local (requiere servicios de red locales)." : DockerMethodology);

    private static TaskTemplate AtlasTask(string task, string label, string checks) =>
        new($"swe-atlas-qna-aa@{AtlasRevision}/{task}", label,
            $"https://huggingface.co/datasets/ArtificialAnalysis/SWE-Atlas-QnA-AA/tree/{AtlasRevision}",
            $"Buscá la fila {task} y usá su commit fijado. {checks} Rúbrica oficial de 9 criterios.", Criteria: 9,
            DifficultyRank: 6, DifficultyLabel: "Manual · SWE-Atlas",
            Methodology: "Evaluación manual contra la rúbrica oficial de 9 criterios de SWE-Atlas.");

    private static TaskTemplate[] GetEnrichedTasks(IEnumerable<BenchmarkRun> runs, Func<TaskTemplate, bool> predicate)
    {
        var byTask = runs
            .Where(r => r.Passed.HasValue)
            .GroupBy(r => r.Task, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

        return BenchmarkTasks
            .Where(predicate)
            .Select(task =>
            {
                if (!byTask.TryGetValue(task.Id, out var hist) || hist.Length < 2) return task;
                var passed = hist.Count(r => r.Passed == true);
                var rate = 100.0 * passed / hist.Length;
                var observed = rate switch
                {
                    >= 85 => "Fácil / Media",
                    >= 55 => "Alta",
                    >= 25 => "Muy alta",
                    _ => "Extrema",
                };
                var summary = $"Dificultad empírica observada: {observed} ({passed}/{hist.Length} aprobadas · {rate:0}% de éxito real).";
                return task with { EmpiricalSummary = summary };
            })
            .OrderBy(t => t.DifficultyRank)
            .ToArray();
    }

    private sealed record BenchmarkRunRow(
        string Date,
        string RunId,
        string Provider,
        string Task,
        string Setup,
        string Skills,
        string? SkillsHint,
        string Result,
        string? ResultHint,
        string Criteria,
        string Method,
        string Scope,
        string Short,
        string Week,
        string Calls,
        string Cache,
        string Duration,
        BenchmarkRun Raw);

    private BenchmarkCandidate? benchmarkCandidate;
    private ProviderKind? benchmarkPageProvider;
    private BenchmarkEvaluation? harborEvaluation;
    private bool updatingBenchmarkFilters;
    private bool bmDetailOpen;
    private bool suppressBmSelection;
    private string? lastOpenedBmRunId;
    private readonly PaginatorState bmRunsPager = new(15);
    private readonly PaginatorState bmDeltaPager = new(10);
    private readonly PaginatorState bmSummaryPager = new(15);
    private readonly PaginatorState bmDailyPager = new(15);

    private void SelectBenchmarkTask(object sender, SelectionChangedEventArgs e)
    {
        var template = BenchmarkTaskPicker.SelectedItem as TaskTemplate;
        BenchmarkTaskHint.Text = template?.Checks ?? "";
        if (BenchmarkCustomPanel is not null)
            BenchmarkCustomPanel.Visibility = template?.IsCustom == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateBenchmarkControls();
    }

    private void SelectCustomEvalMode(object sender, SelectionChangedEventArgs e)
    {
        if (CustomEvalAutoPanel is null) return;
        CustomEvalAutoPanel.Visibility = CustomEvalModePicker.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BrowseCustomBaseDir(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Elegí la carpeta base del proyecto (se copiará sin modificar tus archivos)" };
        if (dialog.ShowDialog(this) == true) CustomBaseDirBox.Text = dialog.FolderName;
    }

    private void BrowseCustomEvalDir(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Elegí la carpeta con los tests ocultos (se inyectan al terminar el agente)" };
        if (dialog.ShowDialog(this) == true) CustomEvalDirBox.Text = dialog.FolderName;
    }

    private CustomBenchmarkSpec ReadCustomBenchmarkSpec()
    {
        var rawId = (CustomTaskIdBox?.Text ?? "").Trim();
        var cleanId = System.Text.RegularExpressions.Regex.Replace(rawId.ToLowerInvariant(), @"[^a-z0-9._-]", "-").Trim('-');
        if (string.IsNullOrWhiteSpace(cleanId)) cleanId = $"custom-{DateTime.Now:MMdd-HHmm}";
        var prompt = (CustomPromptBox?.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(prompt))
            throw new InvalidOperationException("Escribí el prompt / consigna del benchmark personalizado en la pestaña Ejecutar.");
        var baseDir = (CustomBaseDirBox?.Text ?? "").Trim();
        var evalMode = CustomEvalModePicker?.SelectedIndex == 1 ? "visual" : "auto";
        var evalDir = (CustomEvalDirBox?.Text ?? "").Trim();
        var evalCmd = (CustomEvalCmdBox?.Text ?? "").Trim();
        return new CustomBenchmarkSpec(
            $"custom/{cleanId}",
            prompt,
            string.IsNullOrWhiteSpace(baseDir) ? null : baseDir,
            evalMode,
            string.IsNullOrWhiteSpace(evalDir) ? null : evalDir,
            string.IsNullOrWhiteSpace(evalCmd) ? null : evalCmd);
    }

    private void OpenBenchmarkArtifact(string? artifactsDir, string? entryFile)
    {
        if (string.IsNullOrWhiteSpace(artifactsDir) || !Directory.Exists(artifactsDir))
        {
            BenchmarkStatus.Text = "Este intento no tiene artefactos guardados en disco.";
            return;
        }
        try
        {
            var target = !string.IsNullOrWhiteSpace(entryFile) && File.Exists(Path.Combine(artifactsDir, entryFile))
                ? Path.Combine(artifactsDir, entryFile)
                : artifactsDir;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException)
        {
            BenchmarkStatus.Text = $"No se pudo abrir {artifactsDir}.";
        }
    }

    private void GradeSelectedBenchmark(bool passed)
    {
        if (BenchmarkRunsGrid.SelectedItem is not BenchmarkRunRow row)
        {
            BenchmarkStatus.Text = "Seleccioná un intento en la tabla para calificarlo.";
            return;
        }
        if (BenchmarkStore.UpdateVerdict(row.Raw, passed))
        {
            RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
            BenchmarkStatus.Text = passed ? "Intento marcado como Pasó." : "Intento marcado como Falló.";
        }
    }

    private void SelectManualBenchmarkTask(object sender, SelectionChangedEventArgs e)
    {
        var template = BenchmarkManualTaskPicker.SelectedItem as TaskTemplate;
        BenchmarkCopy.IsEnabled = template is not null;
        if (template is not null) BenchmarkTaskId.Text = template.Id;
        ResetBenchmarkEvaluation();
    }

    private void CopyBenchmarkTask(object sender, RoutedEventArgs e)
    {
        if (BenchmarkManualTaskPicker.SelectedItem is not TaskTemplate task) return;
        try
        {
            Clipboard.SetText(task.Source);
            BenchmarkStatus.Text = "Enlace copiado. La fuente incluye el entorno y la consigna original.";
        }
        catch (ExternalException)
        {
            BenchmarkStatus.Text = "El portapapeles está ocupado. Probá copiar de nuevo.";
        }
    }

    private void ResetBenchmarkEvaluation()
    {
        harborEvaluation = null;
        BenchmarkOutcome.IsEnabled = true;
        BenchmarkOutcome.SelectedIndex = -1;
        BenchmarkCriteriaPassed.Clear();
        BenchmarkCriteriaTotal.Clear();
        BenchmarkManualSkills?.Clear();
        BenchmarkAssessment.Text = "";
        BenchmarkImport.IsEnabled = benchmarkCandidate is not null &&
            BenchmarkManualTaskPicker.SelectedItem is TaskTemplate { HarborTask: not null };
    }

    private void ImportBenchmarkResult(object sender, RoutedEventArgs e)
    {
        if (benchmarkCandidate is null ||
            BenchmarkManualTaskPicker.SelectedItem is not TaskTemplate { HarborTask: { } task } template) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Resultado de un intento de Harbor",
            Filter = "Resultados de Harbor (result.json)|result.json|JSON (*.json)|*.json",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var file = File.OpenRead(dialog.FileName);
            if (file.Length > 4 * 1024 * 1024)
                throw new InvalidDataException("Elegí el result.json de un solo intento.");
            using var result = JsonDocument.Parse(file);
            var (evaluation, passed) = ReadHarborResult(result.RootElement, task);
            BenchmarkTaskId.Text = template.Id;
            harborEvaluation = evaluation;
            BenchmarkOutcome.SelectedIndex = passed ? 0 : 1;
            BenchmarkOutcome.IsEnabled = false;
            BenchmarkAssessment.Text = "Confirmá que el resultado de Harbor corresponde a esta ejecución y al entorno 4.1.";
        }
        catch (InvalidDataException error)
        {
            BenchmarkAssessment.Text = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            BenchmarkAssessment.Text = "No se pudo leer el resultado de Harbor.";
        }
    }

    private static (BenchmarkEvaluation Evaluation, bool Passed) ReadHarborResult(JsonElement result, string task)
    {
        var name = result.Text("task_name");
        if (name != task && name != $"terminal-bench/{task}")
            throw new InvalidDataException("La tarea del archivo no coincide con la seleccionada.");
        if (result.Get("exception_info").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ||
            result.Get("reward_valid").ValueKind == JsonValueKind.False)
            throw new InvalidDataException("El archivo reporta un error de ejecución o una evaluación inválida.");
        var taskRef = result.Get("task_id").Text("ref");
        var commit = result.Get("task_id").Text("git_commit_id");
        if ((taskRef is not null and not ("4.1.0" or "v4.1.0") && !taskRef.StartsWith("sha256:", StringComparison.Ordinal)) ||
            (commit is not null && commit != "4070d6cef56a7d20cb5dc98d5e10ada88a6b9440"))
            throw new InvalidDataException("El archivo identifica una versión distinta a Terminal-Bench 4.1.");
        var reward = result.Get("verifier_result").Get("rewards").Number("reward");
        if (reward is not (0 or 1))
            throw new InvalidDataException("El archivo no contiene el veredicto binario del verificador.");
        return (new BenchmarkEvaluation("Harbor importado", null, null, taskRef ?? commit, result.Text("task_checksum")), reward == 1);
    }

    private void UseBenchmarkPrompt(object sender, RoutedEventArgs e)
    {
        if (InteractionsGrid.SelectedItem is InteractionRow row && row.Raw.Text("kind") == "question")
            CaptureBenchmark([row.Raw], "Prompt");
    }

    private void UseBenchmarkChat(object sender, RoutedEventArgs e)
    {
        var detail = Current.CurrentInteractions;
        if (SessionPicker.SelectedItem is not SessionOption session || Current.PendingSession is not null ||
            session.Reference != detail.Text("selectedSession")) return;
        CaptureBenchmark(detail.Rows("turns").ToArray(), "Chat");
    }

    private void CaptureBenchmark(JsonElement[] turns, string scope)
    {
        if (turns.Length == 0 || !turns.Any(turn => turn.Text("kind") == "question") ||
            turns.Any(turn => turn.Date("endedAt") is null ||
                (turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("firstRequestAt")) is null))
        {
            benchmarkCandidate = null;
            SelectPage("benchmarks");
            BenchmarkStatus.Text = "El intento necesita un chat con al menos un prompt y todos los turnos cerrados.";
            return;
        }
        var sent = turns.Min(turn => (turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("firstRequestAt"))!.Value);
        var ended = turns.Max(turn => turn.Date("endedAt")!.Value);
        var provider = Current.Kind;
        var pool = SelectedChatQuotaPool();
        var impacts = turns.SelectMany(turn => turn.Rows("quota")).ToArray();
        if (!impacts.Any(impact => impact.Text("pool") == pool))
            pool = impacts.FirstOrDefault().Text("pool") ?? pool;
        var plans = impacts.Where(impact => impact.Text("pool") == pool)
            .Select(impact => impact.Text("plan")).Where(plan => plan is not null).Distinct().ToArray();
        var models = turns.Select(turn =>
        {
            var actor = turn.Rows("activity").FirstOrDefault(value => value.Text("kind") == "main");
            var served = Labels(actor, "models");
            return served == "—" ? Labels(turn, "configuredModels") : served;
        }).Distinct().ToArray();
        var efforts = turns.Select(turn => Labels(turn, "reasoningEfforts")).Distinct().ToArray();
        BenchmarkReading[] ReadWindow(int minutes) => turns.Select(turn => BenchmarkReading.From(Impact(turn, minutes, pool),
            (turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("firstRequestAt"))!.Value, turn.Date("endedAt")!.Value,
            scope == "Prompt" && (turn.Count("messageCount") ?? 0) > 1)).ToArray();
        var shortReadings = ReadWindow(300);
        var weekReadings = ReadWindow(10080);

        long totalTok = turns.Sum(t => t.Count("tokensObserved") ?? 0);
        long cachedTok = turns.Sum(t => t.Get("observedCounts").Count("cached_input_tokens") ?? 0);
        long inputTok = turns.Sum(t => t.Get("observedCounts").Count("input_tokens") ?? 0);
        long inputPool = provider == ProviderKind.Codex ? inputTok : (inputTok + cachedTok);
        double? cachePct = inputPool > 0 ? Math.Round(100.0 * cachedTok / inputPool, 2) : null;

        benchmarkCandidate = new BenchmarkCandidate(sent, ended, provider.ToString(), plans.Length == 1 ? plans[0] : null,
            pool ?? "codex", models.Length == 1 ? models[0] : $"Mixto ({string.Join(", ", models)})",
            efforts.Length == 1 ? EffortLabel(efforts[0]) : $"Mixto ({string.Join(", ", efforts)})",
            (long)Math.Max(0, (ended - sent).TotalMilliseconds), turns.Sum(turn => turn.Count("observedRequests") ?? 0),
            CombineReadings(shortReadings, plans.Length > 1), CombineReadings(weekReadings, plans.Length > 1), scope,
            shortReadings, weekReadings,
            TokensTotal: totalTok > 0 ? totalTok : null, CachedTokens: cachedTok > 0 ? cachedTok : null, CacheHitPct: cachePct);
        BenchmarkManualTaskPicker.SelectedIndex = -1;
        BenchmarkTaskId.Clear();
        ResetBenchmarkEvaluation();
        SelectPage("benchmarks");
        BenchmarksTabControl.SelectedIndex = 0;
    }

    private static BenchmarkReading CombineReadings(BenchmarkReading[] readings, bool planChanged)
    {
        if (readings.Length == 1) return readings[0];
        if (readings.All(reading => reading.Status == "unavailable"))
            return BenchmarkReading.Unavailable;
        var ordered = readings.OrderBy(reading => reading.Before).ToArray();
        var complete = ordered.All(reading => reading.Status == "observed" && reading.Reset.HasValue && reading.Drop.HasValue &&
            reading.Before.HasValue && reading.After.HasValue);
        if (!complete || planChanged || ordered.Zip(ordered.Skip(1)).Any(pair => pair.First.After > pair.Second.Before))
            return new BenchmarkReading("partial", null, null, null, null);
        if (ordered.Select(reading => reading.Reset).Distinct().Count() > 1)
            return new BenchmarkReading("split", null, null, null, null);
        return new BenchmarkReading("observed", ordered.Sum(reading => reading.Drop!.Value),
            ordered[0].Before, ordered[^1].After, ordered[0].Reset);
    }

    private void SaveBenchmark(object sender, RoutedEventArgs e)
    {
        if (benchmarkCandidate is not { } attempt || attempt.Provider != Current.Kind.ToString()) return;
        var task = BenchmarkTaskId.Text.Trim();
        if (task.Length == 0 || BenchmarkOutcome.SelectedIndex < 0)
        {
            BenchmarkStatus.Text = "Ingresá un ID de tarea con versión y elegí el resultado.";
            return;
        }
        bool? passed = BenchmarkOutcome.SelectedIndex switch { 0 => true, 1 => false, _ => null };
        var completedText = BenchmarkCriteriaPassed.Text.Trim();
        var totalText = BenchmarkCriteriaTotal.Text.Trim();
        var evaluation = harborEvaluation;
        if (evaluation is not null &&
            (BenchmarkManualTaskPicker.SelectedItem is not TaskTemplate template || template.Id != task))
        {
            BenchmarkStatus.Text = "El ID del intento debe coincidir con el resultado importado.";
            return;
        }
        if (completedText.Length > 0 || totalText.Length > 0)
        {
            if (!int.TryParse(completedText, out var completed) || !int.TryParse(totalText, out var total) ||
                total <= 0 || completed < 0 || completed > total)
            {
                BenchmarkStatus.Text = "Ingresá criterios cumplidos y total. El cumplido debe estar entre cero y el total.";
                return;
            }
            var officialCriteria = BenchmarkTasks.FirstOrDefault(candidate => candidate.Id == task)?.Criteria;
            if (officialCriteria.HasValue && total != officialCriteria)
            {
                BenchmarkStatus.Text = $"La rúbrica publicada para esta tarea tiene {officialCriteria} criterios.";
                return;
            }
            if (task.StartsWith("swe-atlas-qna-aa@", StringComparison.Ordinal) && passed == true && completed != total)
            {
                BenchmarkStatus.Text = "SWE-Atlas requiere cumplir todos los criterios para aprobar.";
                return;
            }
            evaluation = evaluation is null ? new BenchmarkEvaluation("Rúbrica manual", completed, total, null, null)
                : evaluation with { Completed = completed, Total = total };
        }
        var manualSkills = BenchmarkManualSkills?.Text.Trim();
        var taggedAttempt = attempt with
        {
            SkillsLabel = string.IsNullOrWhiteSpace(manualSkills) ? "Sin skills" : manualSkills,
        };
        try
        {
            BenchmarkStore.Store(new BenchmarkRun(task, passed, taggedAttempt, evaluation));
            benchmarkCandidate = null;
            RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
            BenchmarkStatus.Text = "Intento guardado. Podés volver a Prompts para registrar otra repetición.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            BenchmarkStatus.Text = "No se pudo guardar el registro local. El intento sigue seleccionado.";
        }
    }

    private void FilterBenchmarks(object sender, SelectionChangedEventArgs e)
    {
        if (updatingBenchmarkFilters || BenchmarkSummaryGrid is null) return;
        bmRunsPager.Reset();
        bmDeltaPager.Reset();
        bmSummaryPager.Reset();
        bmDailyPager.Reset();
        bmDetailOpen = false;
        RenderBenchmarks();
    }

    private void DeleteSelectedBenchmarkRun(object sender, RoutedEventArgs e)
    {
        if (BenchmarkRunsGrid.SelectedItem is not BenchmarkRunRow row)
        {
            BenchmarkStatus.Text = "Seleccioná un intento en la tabla para eliminarlo.";
            return;
        }
        var confirm = MessageBox.Show(this,
            $"¿Eliminar el intento '{row.Task}' ({row.Setup} · {row.Date}) del registro local?",
            "Eliminar intento de benchmark", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            if (BenchmarkStore.Delete(row.Raw))
            {
                RenderBenchmarks();
                BenchmarkStatus.Text = "Intento eliminado del registro local.";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            BenchmarkStatus.Text = "No se pudo eliminar el registro.";
        }
    }

    private void ClearAllBenchmarks(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(this,
            "¿Borrar todo el historial de benchmarks y artefactos locales para empezar de cero?",
            "Limpiar historial de benchmarks", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            BenchmarkStore.ClearAll();
            selectedVersusBatchId = null;
            RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
            BenchmarkStatus.Text = "Historial de benchmarks limpiado.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            BenchmarkStatus.Text = "No se pudo limpiar el historial.";
        }
    }

    private void ExportBenchmarksCsv(object sender, RoutedEventArgs e)
    {
        try
        {
            var rows = GetFilteredBenchmarkRuns(BenchmarkStore.Read());
            if (rows.Length == 0)
            {
                BenchmarkStatus.Text = "No hay intentos visibles para exportar.";
                return;
            }
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Exportar benchmarks a CSV",
                Filter = "CSV (*.csv)|*.csv",
                FileName = $"benchmarks-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            };
            if (dialog.ShowDialog(this) != true) return;
            BenchmarkStore.ExportCsv(rows, dialog.FileName);
            BenchmarkStatus.Text = $"Exportados {Number(rows.Length)} intentos a {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            BenchmarkStatus.Text = "No se pudo exportar el archivo CSV.";
        }
    }

    private BenchmarkRun[] GetFilteredBenchmarkRuns(IReadOnlyList<BenchmarkRun> all)
    {
        IEnumerable<BenchmarkRun> query = all;
        var providerFilter = BenchmarkFilterProvider?.SelectedIndex ?? 0;
        if (providerFilter == 1) query = query.Where(r => r.Attempt.Provider == "Codex");
        else if (providerFilter == 2) query = query.Where(r => r.Attempt.Provider == "Antigravity");

        if (BenchmarkFilterTask?.SelectedItem is string taskFilter && taskFilter != "Todas las tareas")
            query = query.Where(r => r.Task == taskFilter);

        var skillFilter = BenchmarkFilterSkill?.SelectedIndex ?? 0;
        if (skillFilter == 1) query = query.Where(r => !r.Attempt.HasSkills);
        else if (skillFilter == 2) query = query.Where(r => r.Attempt.HasSkills);

        return query.ToArray();
    }

    private void RenderBenchmarks()
    {
        var provider = Current.Kind;
        if (benchmarkPageProvider != provider)
        {
            benchmarkPageProvider = provider;
            BenchmarkRunnerTitle.Text = $"Ejecutar benchmark · {provider}";
            BenchmarkManualTaskPicker.ItemsSource = BenchmarkTasks;
            BenchmarkManualTaskPicker.SelectedIndex = -1;
            BenchmarkAvailability.Text = provider == ProviderKind.Codex
                ? "Harness nativo de Codex (perfil temporal limpio, sin red, tests ocultos inyectados al final). Terminal-Bench 4.1 opcional en Docker."
                : "Harness nativo de Antigravity (herramientas reales en sandbox temporal, sin acceso web/host, tests ocultos al final). Terminal-Bench 4.1 opcional en Docker.";
            var existingRuns = new List<BenchmarkRun>();
            try { existingRuns = BenchmarkStore.Read(); } catch { }
            var enriched = GetEnrichedTasks(existingRuns, task => task.CanRunWith(provider));
            BenchmarkTaskPicker.ItemsSource = enriched;
            BenchmarkTaskPicker.SelectedIndex = 0;
            BenchmarkRunStatus.Text = "";
            LoadBenchmarkSkills();
            _ = LoadBenchmarkModelsAsync();
        }

        var providerName = provider.ToString();
        BenchmarkCapture.Visibility = benchmarkCandidate?.Provider == providerName ? Visibility.Visible : Visibility.Collapsed;
        if (benchmarkCandidate is { } candidate)
        {
            BenchmarkCandidateText.Text = $"{candidate.Scope ?? "Prompt"} · {LocalTime(candidate.Sent)} · {candidate.Model} · {candidate.Effort}";
            BenchmarkCandidateQuota.Text = $"5 horas {ReadingLabel(candidate.Short)} · semanal {ReadingLabel(candidate.Week)}"
                + (candidate.CacheHitPct is { } cp ? $" · caché {Percent(cp)}" : "");
        }

        try
        {
            var allRows = BenchmarkStore.Read();

            // Refresh empirical difficulty tooltips on Ejecutar task picker preserving current selection
            var currentTaskId = (BenchmarkTaskPicker.SelectedItem as TaskTemplate)?.Id;
            var updatedTasks = GetEnrichedTasks(allRows, task => task.CanRunWith(provider));
            BenchmarkTaskPicker.ItemsSource = updatedTasks;
            BenchmarkTaskPicker.SelectedItem = updatedTasks.FirstOrDefault(t => t.Id == currentTaskId) ?? updatedTasks.FirstOrDefault();

            // Refresh dynamic task filter preserving selection
            updatingBenchmarkFilters = true;
            try
            {
                var prevTask = BenchmarkFilterTask.SelectedItem as string;
                var taskOptions = new[] { "Todas las tareas" }
                    .Concat(allRows.Select(r => r.Task).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, TextOrder))
                    .ToArray();
                if (BenchmarkFilterTask.ItemsSource is not string[] cur || !cur.SequenceEqual(taskOptions))
                    BenchmarkFilterTask.ItemsSource = taskOptions;
                BenchmarkFilterTask.SelectedItem = prevTask is not null && taskOptions.Contains(prevTask) ? prevTask : taskOptions[0];
            }
            finally { updatingBenchmarkFilters = false; }

            var rows = GetFilteredBenchmarkRuns(allRows);

            // Top KPI strip (4 clear, directly useful metrics)
            var evaluatedTotal = rows.Count(r => r.Passed.HasValue);
            var passedTotal = rows.Count(r => r.Passed == true);
            var deltas = BenchmarkStore.ComputeSkillDeltas(rows);
            var scoredRuns = rows.Where(r => r.Evaluation is { Completed: not null, Total: > 0 }).ToArray();
            var sumTestsPassed = scoredRuns.Sum(r => r.Evaluation!.Completed!.Value);
            var sumTestsTotal = scoredRuns.Sum(r => r.Evaluation!.Total!.Value);
            var med5h = BenchmarkStore.MedianObserved(rows.Select(r => r.Attempt.Short));
            var obs5hCount = rows.Count(r => r.Attempt.Short.Status == "observed" && r.Attempt.Short.Drop.HasValue);

            BmKpiRunsValue.Text = Number(rows.Length);
            BmKpiRunsSub.Text = evaluatedTotal == 0 ? "Sin intentos evaluados" : $"{Number(evaluatedTotal)} evaluadas · {rows.Select(r => r.Attempt.Provider).Distinct().Count()} prov.";
            BmKpiPassValue.Text = evaluatedTotal > 0 ? Percent(100.0 * passedTotal / evaluatedTotal) : "—";
            BmKpiPassSub.Text = evaluatedTotal > 0 ? $"{Number(passedTotal)} de {Number(evaluatedTotal)} aprobadas" : "Sin veredicto todavía";
            BmKpiPairsValue.Text = sumTestsTotal > 0 ? Percent(100.0 * sumTestsPassed / sumTestsTotal) : "—";
            BmKpiPairsSub.Text = sumTestsTotal > 0 ? $"{Number(sumTestsPassed)} de {Number(sumTestsTotal)} tests" : "Sin tests registrados";
            BmKpiCacheValue.Text = med5h.HasValue ? Percent(med5h) : "—";
            BmKpiCacheSub.Text = obs5hCount > 0 ? $"Mediana en {Number(obs5hCount)} corridas medidas" : "Sin lecturas de 5 h todavía";

            // Skill A/B Delta table (coherently paginated)
            BenchmarkSkillDeltaCard.Visibility = deltas.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var (deltaPage, _, _, _) = bmDeltaPager.Slice(deltas);
            BenchmarkSkillDeltaGrid.ItemsSource = deltaPage;
            Paginator.RenderBar(BmDeltaPagerBar, BmDeltaPager, BmDeltaPageInfo, deltas.Length, bmDeltaPager, Paginator.CompactTableSizes, RenderBenchmarks);

            BenchmarkStatus.Text = benchmarkCandidate?.Provider != providerName
                ? ""
                : "Usá el mismo ID y versión para todas las repeticiones de la tarea.";
            BenchmarkStatus.Visibility = string.IsNullOrEmpty(BenchmarkStatus.Text) ? Visibility.Collapsed : Visibility.Visible;

            var prevRunId = (BenchmarkRunsGrid.SelectedItem as BenchmarkRunRow)?.RunId ?? lastOpenedBmRunId;
            var allGridRows = rows.OrderByDescending(row => row.Attempt.Sent).Select(row =>
            {
                var skillsShort = !row.Attempt.HasSkills
                    ? "Sin skills"
                    : row.Attempt.SkillsActivated is { Length: > 0 } actShort
                        ? $"{actShort.Length} usadas"
                        : row.Attempt.NormalizedSkills.Length > 22
                            ? row.Attempt.NormalizedSkills[..20] + "…"
                            : row.Attempt.NormalizedSkills;
                var skillsHint = row.Attempt.SkillsActivated is { Length: > 0 } act
                    ? $"Disponibles: {row.Attempt.NormalizedSkills}\nActivadas por el modelo: {string.Join(", ", act)}"
                    : row.Attempt.HasSkills
                        ? $"Disponibles: {row.Attempt.NormalizedSkills}" + (row.Attempt.SkillsHash is { } h ? $" (#{h})" : "")
                        : "Sin skills (baseline)";
                var scoreSuffix = row.Evaluation is { Completed: { } c, Total: > 0 } ? $" ({c}/{row.Evaluation.Total})" : "";
                var resultText = row.Passed switch
                {
                    true => "✓ Pasó" + scoreSuffix,
                    false => "✗ Falló" + scoreSuffix,
                    _ => row.Evaluation?.ArtifactsDir is not null ? "Revisar visual" : (row.RunStatus ?? "Sin evaluar"),
                };
                var failedList = BenchmarkStore.ExtractFailedTests(row.Evaluation);
                var resultHint = failedList.Length > 0
                    ? $"{row.Evaluation?.Completed}/{row.Evaluation?.Total} tests aprobados\nFallaron:\n" + string.Join("\n", failedList.Take(8).Select(t => "• " + BenchmarkStore.HumanizeTestName(t)))
                    : row.Evaluation?.Detail
                        ?? (row.Evaluation?.ArtifactsDir is not null
                            ? $"Artefactos guardados en {row.Evaluation.ArtifactsDir}\nUsá 'Abrir resultado' y luego '✓ Pasó' o '✗ Falló'."
                            : row.RunStatus);
                return new BenchmarkRunRow(
                    LocalTime(row.Attempt.Sent),
                    row.RunId ?? "—",
                    row.Attempt.Provider,
                    VersusEngine.ShortTaskName(row.Task),
                    $"{row.Attempt.Model} · {row.Attempt.Effort}",
                    skillsShort,
                    skillsHint,
                    resultText,
                    resultHint,
                    CriteriaLabel(row.Evaluation),
                    row.Evaluation?.Method ?? "Registro manual",
                    row.Attempt.ExecutionMode ?? row.Attempt.Scope ?? "Prompt",
                    ReadingLabel(row.Attempt.Short),
                    ReadingLabel(row.Attempt.Week),
                    row.Attempt.Calls.HasValue ? Number(row.Attempt.Calls) : "—",
                    row.Attempt.CacheHitPct.HasValue ? Percent(row.Attempt.CacheHitPct) : "—",
                    DurationLabel(row.Attempt.DurationMs),
                    row);
            }).ToArray();

            var (runsPage, _, _, _) = bmRunsPager.Slice(allGridRows);
            suppressBmSelection = true;
            try
            {
                BenchmarkRunsGrid.ItemsSource = runsPage;
                if (bmDetailOpen && prevRunId is not null && runsPage.FirstOrDefault(r => r.RunId == prevRunId) is { } matchRun)
                    BenchmarkRunsGrid.SelectedItem = matchRun;
                else
                {
                    BenchmarkRunsGrid.SelectedItem = null;
                    if (bmDetailOpen && prevRunId is not null && !runsPage.Any(r => r.RunId == prevRunId))
                        bmDetailOpen = false;
                }
            }
            finally { suppressBmSelection = false; }
            Paginator.RenderBar(BmRunsPagerBar, BmRunsPager, BmRunsPageInfo, allGridRows.Length, bmRunsPager, Paginator.TableSizes,
                () => { bmDetailOpen = false; RenderBenchmarks(); },
                allGridRows.Length > 0 ? "Hacé clic en una fila para desplegar u ocultar su detalle." : null);
            RenderSelectedBenchmarkRunDetail();

            var allDailyRows = rows.SelectMany(row =>
                    (row.Attempt.ShortReadings ?? [row.Attempt.Short]).Select(reading => (Run: row, Window: "5 horas", Reading: reading))
                    .Concat((row.Attempt.WeekReadings ?? [row.Attempt.Week]).Select(reading => (Run: row, Window: "Semanal", Reading: reading))))
                .Where(entry => entry.Reading.Status == "observed" && entry.Reading.Reset.HasValue)
                .GroupBy(entry => new
                {
                    Day = (entry.Reading.After ?? entry.Run.Attempt.Sent).ToLocalTime().Date,
                    entry.Window,
                    entry.Reading.Reset,
                    entry.Run.Attempt.Provider,
                    entry.Run.Attempt.Plan,
                    entry.Run.Attempt.Pool,
                })
                .OrderByDescending(group => group.Key.Day).ThenByDescending(group => group.Key.Reset)
                .Select(group =>
                {
                    var readings = group.Select(entry => entry.Reading).ToArray();
                    var independent = readings.Where(reading => !readings.Any(other =>
                        !ReferenceEquals(other, reading) && other.Before < reading.After && reading.Before < other.After)).ToArray();
                    return (object)new
                    {
                        Date = group.Key.Day.ToString("dd/MM/yyyy", Locale),
                        group.Key.Window,
                        Reset = LocalTime(group.Key.Reset!.Value),
                        Scope = $"{group.Key.Provider} · {group.Key.Plan ?? "plan sin registrar"} · {group.Key.Pool}",
                        Usage = independent.Length == 0 ? "—" : Percent(independent.Sum(reading => reading.Drop ?? 0)),
                        Coverage = $"{independent.Length}/{readings.Length}",
                    };
                }).ToArray();
            var (dailyPage, _, _, _) = bmDailyPager.Slice(allDailyRows);
            BenchmarkDailyGrid.ItemsSource = dailyPage;
            Paginator.RenderBar(BmDailyPagerBar, BmDailyPager, BmDailyPageInfo, allDailyRows.Length, bmDailyPager, Paginator.TableSizes, RenderBenchmarks);

            var allSummaryRows = rows
                .GroupBy(row => new
                {
                    row.Task,
                    row.Attempt.Provider,
                    row.Attempt.Plan,
                    row.Attempt.Pool,
                    row.Attempt.Model,
                    row.Attempt.Effort,
                    Skills = row.Attempt.NormalizedSkills,
                    SkillsHash = row.Attempt.SkillsHash ?? "",
                    Method = row.Evaluation?.Method ?? "Registro manual",
                    CriteriaTotal = row.Evaluation?.Total,
                    Capture = row.Attempt.ExecutionMode ?? row.Attempt.Scope ?? "Prompt",
                })
                .OrderBy(group => group.Key.Task, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(group => group.Key.Model, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(group => group.Key.Skills, StringComparer.CurrentCultureIgnoreCase)
                .Select(group =>
                {
                    var evaluated = group.Count(run => run.Passed.HasValue);
                    var medCalls = BenchmarkStore.MedianNullable(group.Select(r => r.Attempt.Calls.HasValue ? (double?)r.Attempt.Calls.Value : null));
                    var caches = group.Where(r => r.Attempt.CacheHitPct.HasValue).Select(r => r.Attempt.CacheHitPct!.Value).ToArray();
                    var skillDisplay = string.IsNullOrEmpty(group.Key.SkillsHash)
                        ? group.Key.Skills
                        : $"{group.Key.Skills} (#{group.Key.SkillsHash[..Math.Min(6, group.Key.SkillsHash.Length)]})";
                    return (object)new
                    {
                        group.Key.Task,
                        Method = $"{group.Key.Method} · {group.Key.Capture}",
                        Criteria = CriteriaSummary(group.Select(run => run.Evaluation)),
                        Setup = $"{group.Key.Model} · {group.Key.Effort}",
                        Skills = skillDisplay,
                        Scope = $"{group.Key.Provider} · {group.Key.Plan ?? "sin plan"} · {group.Key.Pool}",
                        Passed = evaluated == 0 ? "—" : $"{group.Count(run => run.Passed == true)}/{evaluated} ({group.Count()} int.)",
                        Calls = medCalls.HasValue ? medCalls.Value.ToString("0.#", Locale) : "—",
                        Cache = caches.Length == 0 ? "—" : Percent(caches.Average()),
                        Short = MedianQuota(group.Select(run => run.Attempt.Short)),
                        Week = MedianQuota(group.Select(run => run.Attempt.Week)),
                        Time = DurationLabel(BenchmarkStore.Median(group.Select(run => (double)run.Attempt.DurationMs))),
                    };
                }).ToArray();
            var (summaryPage, _, _, _) = bmSummaryPager.Slice(allSummaryRows);
            BenchmarkSummaryGrid.ItemsSource = summaryPage;
            Paginator.RenderBar(BmSummaryPagerBar, BmSummaryPager, BmSummaryPageInfo, allSummaryRows.Length, bmSummaryPager, Paginator.TableSizes, RenderBenchmarks);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            BenchmarkStatus.Text = "No se pudo leer el registro local de benchmarks.";
        }
    }

    private void SelectBenchmarkRun(object sender, SelectionChangedEventArgs e)
    {
        if (suppressBmSelection) return;
        if (BenchmarkRunsGrid.SelectedItem is BenchmarkRunRow row)
        {
            bmDetailOpen = true;
            lastOpenedBmRunId = row.RunId;
        }
        RenderSelectedBenchmarkRunDetail();
    }

    private void ClickBenchmarkRunRow(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var dep = e.OriginalSource as DependencyObject;
        while (dep is not null and not DataGridRow) dep = System.Windows.Media.VisualTreeHelper.GetParent(dep);
        if (dep is DataGridRow { Item: BenchmarkRunRow clicked } && bmDetailOpen && clicked.RunId == lastOpenedBmRunId)
        {
            CloseBenchmarkRunDetail();
            e.Handled = true;
        }
    }

    private void CloseBenchmarkRunDetail()
    {
        bmDetailOpen = false;
        lastOpenedBmRunId = null;
        suppressBmSelection = true;
        try { BenchmarkRunsGrid.SelectedItem = null; }
        finally { suppressBmSelection = false; }
        if (BenchmarkRunDetailCard is not null) BenchmarkRunDetailCard.Visibility = Visibility.Collapsed;
    }

    private void RenderSelectedBenchmarkRunDetail()
    {
        if (BenchmarkRunDetailCard is null || BenchmarkRunDetailPanel is null) return;
        BenchmarkRunDetailPanel.Children.Clear();
        if (!bmDetailOpen || BenchmarkRunsGrid.SelectedItem is not BenchmarkRunRow row)
        {
            BenchmarkRunDetailCard.Visibility = Visibility.Collapsed;
            return;
        }
        BenchmarkRunDetailCard.Visibility = Visibility.Visible;
        var run = row.Raw;
        var att = run.Attempt;

        var surfaceAlt = (System.Windows.Media.Brush)Application.Current.Resources["BgSurfaceAlt"];
        var border = (System.Windows.Media.Brush)Application.Current.Resources["BorderSubtle"];
        var muted = (System.Windows.Media.Brush)Application.Current.Resources["TextMuted"];
        var primary = (System.Windows.Media.Brush)Application.Current.Resources["TextPrimary"];
        var success = (System.Windows.Media.Brush)Application.Current.Resources["AccentSuccess"];
        var danger = (System.Windows.Media.Brush)Application.Current.Resources["AccentDanger"];
        var amber = (System.Windows.Media.Brush)Application.Current.Resources["AccentAmber"];

        // Header + contextual action buttons
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (run.Evaluation?.ArtifactsDir is { } artDir && Directory.Exists(artDir))
        {
            var openBtn = new Button { Content = "Abrir resultado", Padding = new Thickness(9, 4, 9, 4), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
            openBtn.Click += (_, _) => OpenBenchmarkArtifact(artDir, run.Evaluation?.EntryFile);
            actions.Children.Add(openBtn);
        }
        if (run.Evaluation?.ArtifactsDir is not null || run.Passed is null)
        {
            var passBtn = new Button { Content = "✓ Pasó", Padding = new Thickness(8, 4, 8, 4), FontSize = 11.5, Margin = new Thickness(0, 0, 5, 0) };
            passBtn.Click += (_, _) => GradeSelectedBenchmark(true);
            var failBtn = new Button { Content = "✗ Falló", Padding = new Thickness(8, 4, 8, 4), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
            failBtn.Click += (_, _) => GradeSelectedBenchmark(false);
            actions.Children.Add(passBtn);
            actions.Children.Add(failBtn);
        }
        var delBtn = new Button { Content = "Eliminar intento", Style = (Style)Resources["DangerButton"], Padding = new Thickness(9, 4, 9, 4), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
        delBtn.Click += DeleteSelectedBenchmarkRun;
        actions.Children.Add(delBtn);
        var closeBtn = new Button { Content = "Ocultar detalle ✕", Padding = new Thickness(9, 4, 9, 4), FontSize = 11.5 };
        closeBtn.Click += (_, _) => CloseBenchmarkRunDetail();
        actions.Children.Add(closeBtn);
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);

        var titleCol = new StackPanel();
        titleCol.Children.Add(new TextBlock
        {
            Text = $"{VersusEngine.ShortTaskName(run.Task)}  ·  {att.Model} ({att.Effort})  ·  {att.Provider}",
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Foreground = primary,
        });
        titleCol.Children.Add(new TextBlock
        {
            Text = $"{LocalTime(att.Sent)} · {run.Evaluation?.Method ?? "Manual"} · {att.ExecutionMode ?? "Agéntico"}" + (att.CliVersion is { } cv ? $" · CLI {cv}" : ""),
            Foreground = muted,
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0),
        });
        header.Children.Add(titleCol);
        BenchmarkRunDetailPanel.Children.Add(header);

        // 5 clean metric tiles
        var tiles = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5, Margin = new Thickness(-3, 0, -3, 10) };
        AddMiniMetricTile(tiles, "Cuota 5 h", ReadingLabel(att.Short), surfaceAlt, border, muted, primary);
        AddMiniMetricTile(tiles, "Cuota semanal", ReadingLabel(att.Week), surfaceAlt, border, muted, primary);
        AddMiniMetricTile(tiles, "Tiempo", DurationLabel(att.DurationMs), surfaceAlt, border, muted, primary);
        AddMiniMetricTile(tiles, "Pasos · tokens",
            (att.Calls.HasValue ? $"{Number(att.Calls)} p." : "—") + (att.TokensTotal.HasValue ? $" · {VersusEngine.CompactTokens(att.TokensTotal.Value)}" : ""),
            surfaceAlt, border, muted, primary);
        AddMiniMetricTile(tiles, "Caché intra-corrida",
            att.CacheHitPct.HasValue ? Percent(att.CacheHitPct) : "—",
            surfaceAlt, border, muted, primary);
        BenchmarkRunDetailPanel.Children.Add(tiles);

        // Skills line
        var skillLine = !att.HasSkills
            ? "Skills: Sin skills (baseline)"
            : att.SkillsActivated is { Length: > 0 } act
                ? $"Skills activadas: {string.Join(", ", act)}  (de {att.NormalizedSkills})"
                : $"Skills disponibles: {att.NormalizedSkills} (sin activación registrada)";
        BenchmarkRunDetailPanel.Children.Add(new TextBlock
        {
            Text = skillLine,
            Foreground = muted,
            FontSize = 11.5,
            Margin = new Thickness(2, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap,
        });

        // Readable test breakdown
        var failed = BenchmarkStore.ExtractFailedTests(run.Evaluation);
        var passed = run.Evaluation?.PassedTests ?? [];
        if (failed.Length > 0)
        {
            BenchmarkRunDetailPanel.Children.Add(new TextBlock
            {
                Text = $"TESTS FALLIDOS ({failed.Length})",
                Foreground = danger,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(2, 2, 0, 4),
            });
            foreach (var t in failed)
            {
                BenchmarkRunDetailPanel.Children.Add(new TextBlock
                {
                    Text = "✗  " + BenchmarkStore.HumanizeTestName(t),
                    Foreground = primary,
                    FontSize = 11.5,
                    Margin = new Thickness(4, 0, 0, 2),
                    ToolTip = t,
                });
            }
        }
        else if (run.Passed == true)
        {
            BenchmarkRunDetailPanel.Children.Add(new TextBlock
            {
                Text = run.Evaluation is { Completed: { } c, Total: > 0 }
                    ? $"✓  Todos los tests aprobados ({c}/{run.Evaluation.Total})"
                    : "✓  Intento aprobado",
                Foreground = success,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(2, 2, 0, 4),
            });
        }
        else if (!string.IsNullOrWhiteSpace(run.RunStatus))
        {
            BenchmarkRunDetailPanel.Children.Add(new TextBlock
            {
                Text = "⚠  " + run.RunStatus,
                Foreground = amber,
                FontSize = 11.5,
                Margin = new Thickness(2, 2, 0, 4),
            });
        }

        if (passed.Length > 0)
        {
            var exp = new Expander { Header = $"Ver {passed.Length} tests aprobados", Foreground = muted, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
            var sp = new StackPanel { Margin = new Thickness(8, 4, 0, 0) };
            foreach (var t in passed)
                sp.Children.Add(new TextBlock { Text = "✓  " + BenchmarkStore.HumanizeTestName(t), Foreground = muted, FontSize = 11, Margin = new Thickness(0, 0, 0, 2), ToolTip = t });
            exp.Content = sp;
            BenchmarkRunDetailPanel.Children.Add(exp);
        }
    }

    private static string CriteriaLabel(BenchmarkEvaluation? evaluation) =>
        evaluation is { Completed: { } completed, Total: > 0 }
            ? $"{completed}/{evaluation.Total} · {Percent(100d * completed / evaluation.Total)}" : "—";

    private static string CriteriaSummary(IEnumerable<BenchmarkEvaluation?> evaluations)
    {
        var ratios = evaluations.OfType<BenchmarkEvaluation>()
            .Where(row => row is { Completed: not null, Total: > 0 })
            .Select(row => 100d * row.Completed!.Value / row.Total!.Value).ToArray();
        return ratios.Length == 0 ? "—" : $"{Percent(ratios.Average())} ({ratios.Length})";
    }

    private static string ReadingLabel(BenchmarkReading reading) => reading.Status switch
    {
        "observed" when reading.Drop == 0 => "0 % observado",
        "observed" => Percent(reading.Drop),
        "combined" => "Varios envíos",
        "shared" => "Compartida",
        "partial" => "Parcial",
        "unverified" => "Cuenta sin verificar",
        "discontinuity" => "Reinicio o cambio",
        "split" => "Varios reinicios",
        _ => "Sin lectura",
    };

    private static string MedianQuota(IEnumerable<BenchmarkReading> readings)
    {
        var items = readings.ToArray();
        var values = items.Where(item => item.Status == "observed" && item.Drop.HasValue).Select(item => item.Drop!.Value).ToArray();
        return values.Length == 0 ? "—" : $"{Percent(BenchmarkStore.Median(values))} ({values.Length}/{items.Length})";
    }

    private static string DurationLabel(double milliseconds) =>
        TimeSpan.FromMilliseconds(Math.Max(0, milliseconds)).ToString(@"h\:mm\:ss");
}

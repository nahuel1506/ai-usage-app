using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using static AIUsage.Formatters;

namespace AIUsage;

public partial class MainWindow
{
    private sealed record TaskTemplate(string Id, string Label, string Source, string Checks, string? HarborTask = null,
        int? Criteria = null, bool NeedsLocalNetwork = false)
    {
        internal bool CanRunIsolated => HarborTask is not null && !NeedsLocalNetwork;
        internal bool CanRunWith(ProviderKind provider) => CanRunIsolated &&
            (provider == ProviderKind.Codex || HarborTask is "session-window-debug" or "vf2-speedup-networkx");
    }
    private const string AtlasRevision = "1f28d51b6e191e9f2bfdc22b09d92eecdab6654e";
    private static readonly TaskTemplate[] BenchmarkTasks =
    [
        TerminalTask("session-window-debug", "Depuración · sesiones y eventos tardíos",
            "Corrige pérdida y fusión de sesiones, resultados tardíos y fuentes que progresan a ritmos distintos."),
        TerminalTask("distributed-dedup", "Implementación · deduplicación distribuida en Spark",
            "Compara exactitud con una referencia y exige límites de latencia, memoria, filas de joins y shuffle.", needsLocalNetwork: true),
        TerminalTask("live-database-cutover", "Base de datos · migración MySQL a PostgreSQL",
            "Mantiene lecturas y escrituras activas, paridad de API, consistencia y latencia p95 durante el cambio.", needsLocalNetwork: true),
        TerminalTask("payments-pipeline-fix", "Servicios · eventos durante reinicios de workers",
            "Verifica latencia y entrega de notificaciones durante reinicios y despliegues, con control de duplicados.", needsLocalNetwork: true),
        TerminalTask("vf2-speedup-networkx", "Rendimiento · grafos compatibles con NetworkX",
            "Comprueba correctitud del isomorfismo y aceleración en conjuntos de grafos del evaluador."),
        TerminalTask("kv-live-surgery", "Rendimiento · servicio bajo carga",
            "Evalúa el aumento de throughput con conexiones activas, consistencia de datos y latencia de respuestas.", needsLocalNetwork: true),
        TerminalTask("mvcc-lsm-compaction", "Persistencia · recuperación y compactación",
            "Reproduce un fallo de visibilidad después de una caída y exige una regresión determinista."),
        TerminalTask("risk-scorer-replay", "Integración · reconstrucción de un pipeline de datos",
            "Comprueba paridad con un sistema legado en varias salidas y procesamiento determinista de paquetes distintos."),
        AtlasTask("6905333b74f22949d97baa1b", "Diagnóstico · disponibilidad y tolerancia a fallas en MinIO",
            "Evalúa observaciones de MinIO con el servicio en ejecución."),
        AtlasTask("6905333b74f22949d97ba99d", "Análisis de código · navegación en WordPress Calypso",
            "Evalúa el rastreo de navegación en varios componentes."),
    ];

    private static TaskTemplate TerminalTask(string task, string label, string checks, bool needsLocalNetwork = false) =>
        new($"terminal-bench@4.1.0/{task}", label,
            $"https://github.com/harbor-framework/terminal-bench/tree/v4.1.0/tasks/{task}", checks, task,
            NeedsLocalNetwork: needsLocalNetwork);

    private static TaskTemplate AtlasTask(string task, string label, string checks) =>
        new($"swe-atlas-qna-aa@{AtlasRevision}/{task}", label,
            $"https://huggingface.co/datasets/ArtificialAnalysis/SWE-Atlas-QnA-AA/tree/{AtlasRevision}",
            $"Buscá la fila {task} y usá su commit fijado. {checks} Rúbrica oficial de 9 criterios.", Criteria: 9);

    private static readonly string BenchmarkFile = Path.Combine(Path.GetDirectoryName(Collector.Recordings)!, "benchmarks.json");
    private BenchmarkCandidate? benchmarkCandidate;
    private ProviderKind? benchmarkPageProvider;
    private BenchmarkEvaluation? harborEvaluation;

    private void SelectBenchmarkTask(object sender, SelectionChangedEventArgs e)
    {
        var template = BenchmarkTaskPicker.SelectedItem as TaskTemplate;
        BenchmarkTaskHint.Text = template?.Checks ?? "";
        UpdateBenchmarkControls();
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
        var (pool, _) = SelectedQuotaBucket();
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
        benchmarkCandidate = new BenchmarkCandidate(sent, ended, provider.ToString(), plans.Length == 1 ? plans[0] : null,
            pool ?? "codex", models.Length == 1 ? models[0] : $"Mixto ({string.Join(", ", models)})",
            efforts.Length == 1 ? EffortLabel(efforts[0]) : $"Mixto ({string.Join(", ", efforts)})",
            (long)Math.Max(0, (ended - sent).TotalMilliseconds), turns.Sum(turn => turn.Count("observedRequests") ?? 0),
            CombineReadings(shortReadings, plans.Length > 1), CombineReadings(weekReadings, plans.Length > 1), scope,
            shortReadings, weekReadings);
        BenchmarkManualTaskPicker.SelectedIndex = -1;
        BenchmarkTaskId.Clear();
        ResetBenchmarkEvaluation();
        SelectPage("benchmarks");
    }

    private static BenchmarkReading CombineReadings(BenchmarkReading[] readings, bool planChanged)
    {
        if (readings.Length == 1) return readings[0];
        if (readings.All(reading => reading.Status == "unavailable"))
            return new BenchmarkReading("unavailable", null, null, null, null);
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
        try
        {
            StoreBenchmarkRun(new BenchmarkRun(task, passed, attempt, evaluation));
            benchmarkCandidate = null;
            RenderBenchmarks();
            BenchmarkStatus.Text = "Intento guardado. Podés volver a Prompts para registrar otra repetición.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            BenchmarkStatus.Text = "No se pudo guardar el registro local. El intento sigue seleccionado.";
        }
    }

    private static void StoreBenchmarkRun(BenchmarkRun run)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BenchmarkFile)!);
        using var updateLock = new FileStream(BenchmarkFile + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var rows = ReadBenchmarks();
        var attempt = run.Attempt;
        rows.RemoveAll(row => run.RunId is not null ? row.RunId == run.RunId
            : row.RunId is null && row.Attempt.Provider == attempt.Provider && row.Attempt.Sent == attempt.Sent &&
              (row.Attempt.Scope ?? "Prompt") == attempt.Scope && row.Attempt.Pool == attempt.Pool);
        rows.Add(run);
        var temp = BenchmarkFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(rows));
        File.Move(temp, BenchmarkFile, overwrite: true);
    }

    private static List<BenchmarkRun> ReadBenchmarks() => File.Exists(BenchmarkFile)
        ? JsonSerializer.Deserialize<List<BenchmarkRun>>(File.ReadAllText(BenchmarkFile)) ?? []
        : [];

    private void RenderBenchmarks()
    {
        var provider = Current.Kind;
        if (benchmarkPageProvider != provider)
        {
            benchmarkPageProvider = provider;
            BenchmarkRunnerTitle.Text = $"Benchmarks de {provider}";
            BenchmarkManualTaskPicker.ItemsSource = BenchmarkTasks;
            BenchmarkManualTaskPicker.SelectedIndex = -1;
            BenchmarkAvailability.Text = provider == ProviderKind.Codex
                ? "Cada intento abre un entorno nuevo y guarda la cuota de 5 horas y semanal."
                : "Antigravity entrega código en una sola respuesta, sin terminal ni acceso a archivos. Harbor lo evalúa sin red.";
            BenchmarkTaskPicker.ItemsSource = BenchmarkTasks.Where(task => task.CanRunWith(provider)).ToArray();
            BenchmarkTaskPicker.SelectedIndex = 0;
            BenchmarkRunStatus.Text = "";
            _ = LoadBenchmarkModelsAsync();
        }
        var providerName = provider.ToString();
        BenchmarkCapture.Visibility = benchmarkCandidate?.Provider == providerName ? Visibility.Visible : Visibility.Collapsed;
        if (benchmarkCandidate is { } candidate)
        {
            BenchmarkCandidateText.Text = $"{candidate.Scope ?? "Prompt"} · {LocalTime(candidate.Sent)} · {candidate.Model} · {candidate.Effort}";
            BenchmarkCandidateQuota.Text = $"5 horas {ReadingLabel(candidate.Short)} · semanal {ReadingLabel(candidate.Week)}";
        }
        try
        {
            var rows = ReadBenchmarks().Where(row => row.Attempt.Provider == providerName).ToArray();
            BenchmarkStatus.Text = benchmarkCandidate?.Provider != providerName
                ? "Para registrar una prueba por fuera de la suite, abrí el detalle en Prompts."
                : "Usá el mismo ID y versión para todas las repeticiones de la tarea.";
            BenchmarkRunsGrid.ItemsSource = rows.OrderByDescending(row => row.Attempt.Sent).Select(row => new
            {
                Date = LocalTime(row.Attempt.Sent),
                RunId = row.RunId ?? "—",
                row.Task,
                Setup = $"{row.Attempt.Model} · {row.Attempt.Effort}",
                Result = row.Passed switch { true => "Pasó", false => "Falló", _ => row.RunStatus ?? "Sin evaluar" },
                Criteria = CriteriaLabel(row.Evaluation),
                Method = row.Evaluation?.Method ?? "Registro manual",
                Scope = row.Attempt.Scope ?? "Prompt",
                Short = ReadingLabel(row.Attempt.Short),
                Week = ReadingLabel(row.Attempt.Week),
                row.Attempt.Calls,
            }).ToArray();
            BenchmarkDailyGrid.ItemsSource = rows.SelectMany(row =>
                    (row.Attempt.ShortReadings ?? [row.Attempt.Short]).Select(reading => (Run: row, Window: "5 horas", Reading: reading))
                    .Concat((row.Attempt.WeekReadings ?? [row.Attempt.Week]).Select(reading => (Run: row, Window: "Semanal", Reading: reading))))
                .Where(entry => entry.Reading.Status == "observed" && entry.Reading.Reset.HasValue)
                .GroupBy(entry => new { Day = (entry.Reading.After ?? entry.Run.Attempt.Sent).ToLocalTime().Date, entry.Window, entry.Reading.Reset,
                    entry.Run.Attempt.Provider, entry.Run.Attempt.Plan, entry.Run.Attempt.Pool })
                .OrderByDescending(group => group.Key.Day).ThenByDescending(group => group.Key.Reset)
                .Select(group =>
                {
                    var readings = group.Select(entry => entry.Reading).ToArray();
                    var independent = readings.Where(reading => !readings.Any(other =>
                        !ReferenceEquals(other, reading) && other.Before < reading.After && reading.Before < other.After)).ToArray();
                    return new
                    {
                        Date = group.Key.Day.ToString("dd/MM/yyyy", Locale),
                        group.Key.Window,
                        Reset = LocalTime(group.Key.Reset!.Value),
                        Scope = $"{group.Key.Provider} · {group.Key.Plan ?? "plan sin registrar"} · {group.Key.Pool}",
                        Usage = independent.Length == 0 ? "—" : Percent(independent.Sum(reading => reading.Drop ?? 0)),
                        Coverage = $"{independent.Length}/{readings.Length}",
                    };
                }).ToArray();
            BenchmarkSummaryGrid.ItemsSource = rows
                .GroupBy(row => new { row.Task, row.Attempt.Provider, row.Attempt.Plan, row.Attempt.Pool, row.Attempt.Model, row.Attempt.Effort,
                    Method = row.Evaluation?.Method ?? "Registro manual", CriteriaTotal = row.Evaluation?.Total,
                    Capture = row.Attempt.Scope ?? "Prompt" })
                .OrderBy(group => group.Key.Task, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(group => group.Key.Model, StringComparer.CurrentCultureIgnoreCase)
                .Select(group =>
                {
                    var evaluated = group.Count(run => run.Passed.HasValue);
                    return new
                    {
                        group.Key.Task,
                        Method = $"{group.Key.Method} · {group.Key.Capture}",
                        Criteria = CriteriaSummary(group.Select(run => run.Evaluation)),
                        Setup = $"{group.Key.Model} · {group.Key.Effort}",
                        Scope = $"{group.Key.Provider} · {group.Key.Plan ?? "plan sin registrar"} · {group.Key.Pool}",
                        Passed = evaluated == 0 ? "—" : $"{group.Count(run => run.Passed == true)}/{evaluated} ({group.Count()} intentos)",
                        Short = MedianQuota(group.Select(run => run.Attempt.Short)),
                        Week = MedianQuota(group.Select(run => run.Attempt.Week)),
                        Time = DurationLabel(Median(group.Select(run => (double)run.Attempt.DurationMs))),
                    };
                }).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            BenchmarkStatus.Text = "No se pudo leer el registro local de benchmarks.";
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
        "discontinuity" => "Reinicio o cambio",
        "split" => "Varios reinicios",
        _ => "Sin lectura",
    };

    private static string MedianQuota(IEnumerable<BenchmarkReading> readings)
    {
        var items = readings.ToArray();
        var values = items.Where(item => item.Status == "observed" && item.Drop.HasValue).Select(item => item.Drop!.Value).ToArray();
        return values.Length == 0 ? "—" : $"{Percent(Median(values))} ({values.Length}/{items.Length})";
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    private static string DurationLabel(double milliseconds) =>
        TimeSpan.FromMilliseconds(Math.Max(0, milliseconds)).ToString(@"h\:mm\:ss");

    private sealed record BenchmarkRun(string Task, bool? Passed, BenchmarkCandidate Attempt, BenchmarkEvaluation? Evaluation = null,
        string? RunId = null, string? RunStatus = null);
    private sealed record BenchmarkEvaluation(string Method, int? Completed, int? Total, string? TaskRef, string? TaskChecksum);
    private sealed record BenchmarkCandidate(DateTimeOffset Sent, DateTimeOffset Ended, string Provider, string? Plan,
        string Pool, string Model, string Effort, long DurationMs, long? Calls, BenchmarkReading Short, BenchmarkReading Week,
        string? Scope = null, BenchmarkReading[]? ShortReadings = null, BenchmarkReading[]? WeekReadings = null);
    private sealed record BenchmarkReading(string Status, double? Drop, DateTimeOffset? Before, DateTimeOffset? After, DateTimeOffset? Reset)
    {
        public static BenchmarkReading From(JsonElement impact, DateTimeOffset sent, DateTimeOffset ended, bool combined)
        {
            var before = impact.Get("before").Date("at");
            var after = impact.Get("after").Date("at");
            var drop = impact.Number("deltaPp");
            var status = impact.Text("status") ?? "unavailable";
            if (combined) status = "combined";
            else if (impact.Count("otherTurns") is > 0) status = "shared";
            else if (status == "observed" && (before is null || after is null ||
                before > sent || after < ended || sent - before > TimeSpan.FromMinutes(1) || after - ended > TimeSpan.FromMinutes(1) ||
                impact.Get("fluctuated").ValueKind == JsonValueKind.True))
                status = "partial";
            return new BenchmarkReading(status, drop, before, after, impact.Date("resetsAt"));
        }
    }
}

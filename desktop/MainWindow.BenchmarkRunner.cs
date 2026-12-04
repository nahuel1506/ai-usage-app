using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using static AIUsage.Formatters;

namespace AIUsage;

public partial class MainWindow
{
    private const string HarborPackage = "harbor==0.27.0";
    private const string DefaultCodexContainerVersion = "0.170.0";
    private static readonly TimeSpan BenchmarkAttemptTimeout = TimeSpan.FromMinutes(25);

    private bool benchmarkSuiteRunning;
    private bool stopBenchmarkSuite;
    private CancellationTokenSource? benchmarkCancelCts;
    private int benchmarkCatalogRequest;
    private string? benchmarkSkillsFolder;
    private SkillCheckItem[] benchmarkSkillItems = [];
    private bool updatingSkillGroupPicker;
    private readonly Queue<string> benchmarkLogLines = new();

    private async void ReloadBenchmarkModels(object sender, RoutedEventArgs e) => await LoadBenchmarkModelsAsync();
    private void SelectBenchmarkEffort(object sender, SelectionChangedEventArgs e) => UpdateBenchmarkControls();

    private SkillOption[] GetSelectedBenchmarkSkills() =>
        benchmarkSkillItems.Where(item => item.IsSelected).Select(item => item.Skill).ToArray();

    private void SelectBenchmarkSkillMode(object sender, SelectionChangedEventArgs e)
    {
        if (BenchmarkSkillPickerPanel is null) return;
        var needsSkill = BenchmarkSkillMode.SelectedIndex is 1 or 2;
        BenchmarkSkillPickerPanel.Visibility = needsSkill ? Visibility.Visible : Visibility.Collapsed;
        if (needsSkill && benchmarkSkillItems.Length == 0)
            LoadBenchmarkSkills();
        UpdateBenchmarkControls();
    }

    private void ToggleBenchmarkSkillCheck(object sender, RoutedEventArgs e)
    {
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void SelectAllBenchmarkSkills(object sender, RoutedEventArgs e)
    {
        foreach (var item in benchmarkSkillItems) item.IsSelected = true;
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void ClearBenchmarkSkills(object sender, RoutedEventArgs e)
    {
        foreach (var item in benchmarkSkillItems) item.IsSelected = false;
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void SelectBenchmarkSkillGroup(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSkillGroupPicker || BenchmarkSkillGroupPicker.SelectedItem is not string chosen) return;
        if (chosen == "Elegir grupo…") return;
        var groupName = chosen.Split(" (")[0];
        foreach (var item in benchmarkSkillItems)
            item.IsSelected = string.Equals(item.Group, groupName, StringComparison.OrdinalIgnoreCase);
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void ReloadBenchmarkSkills(object sender, RoutedEventArgs e) => LoadBenchmarkSkills();

    private void SelectBenchmarkSkillsFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Elegí la carpeta raíz donde están tus skills (archivos SKILL.md)",
        };
        if (dialog.ShowDialog(this) == true && Directory.Exists(dialog.FolderName))
        {
            benchmarkSkillsFolder = dialog.FolderName;
            LoadBenchmarkSkills();
        }
    }

    private void LoadBenchmarkSkills()
    {
        if (BenchmarkSkillsList is null) return;
        var prevSelected = new HashSet<string>(
            benchmarkSkillItems.Where(i => i.IsSelected).Select(i => i.Skill.FilePath),
            StringComparer.OrdinalIgnoreCase);
        var skills = BenchmarkStore.DiscoverSkills(benchmarkSkillsFolder);
        // On first load, default to selecting the "ingenieria" group if present, otherwise all discovered skills
        var hasPrev = prevSelected.Count > 0;
        var hasIngenieria = skills.Any(s => string.Equals(s.Group, "ingenieria", StringComparison.OrdinalIgnoreCase));
        benchmarkSkillItems = skills.Select(s => new SkillCheckItem(
            s,
            hasPrev ? prevSelected.Contains(s.FilePath)
                : hasIngenieria ? string.Equals(s.Group, "ingenieria", StringComparison.OrdinalIgnoreCase) : true
        )).ToArray();

        BenchmarkSkillsList.ItemsSource = benchmarkSkillItems;

        updatingSkillGroupPicker = true;
        try
        {
            var groups = new List<string> { "Elegir grupo…" };
            groups.AddRange(skills
                .GroupBy(s => s.Group, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, TextOrder)
                .Select(g => $"{g.Key} ({g.Count()})"));
            BenchmarkSkillGroupPicker.ItemsSource = groups.ToArray();
            BenchmarkSkillGroupPicker.SelectedIndex = 0;
        }
        finally { updatingSkillGroupPicker = false; }

        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void UpdateBenchmarkSkillSummary()
    {
        if (BenchmarkSkillStatus is null) return;
        var all = benchmarkSkillItems.Select(i => i.Skill).ToArray();
        var chosen = GetSelectedBenchmarkSkills();
        if (all.Length == 0)
        {
            BenchmarkSkillStatus.Text = "No se encontraron archivos SKILL.md. Elegí una carpeta con skills.";
            return;
        }
        if (chosen.Length == 0)
        {
            BenchmarkSkillStatus.Text = $"0 de {all.Length} seleccionadas · marcá al menos una skill o un grupo.";
            return;
        }
        var label = BenchmarkStore.FormatSkillsLabel(chosen, all);
        BenchmarkSkillStatus.Text = $"Seleccionadas ({chosen.Length}/{all.Length}): {label} — el modelo activa solo las relevantes para la tarea.";
    }

    private void SelectBenchmarkModel(object sender, SelectionChangedEventArgs e)
    {
        if (BenchmarkEffort is null) return;
        var model = BenchmarkModel.SelectedItem as BenchmarkModelOption;
        BenchmarkEffort.ItemsSource = model?.Efforts;
        BenchmarkEffort.SelectedItem = model?.Efforts.FirstOrDefault(effort => effort.Id == model.DefaultEffort)
            ?? model?.Efforts.FirstOrDefault(effort => effort.Id == "medium") ?? model?.Efforts.FirstOrDefault();
        UpdateBenchmarkControls();
    }

    private async Task LoadBenchmarkModelsAsync()
    {
        if (BenchmarkModelStatus is null || benchmarkSuiteRunning) return;
        var request = ++benchmarkCatalogRequest;
        var provider = Current.Kind;
        var previous = (BenchmarkModel.SelectedItem as BenchmarkModelOption)?.Id;
        BenchmarkModel.ItemsSource = null;
        BenchmarkModelStatus.Text = $"Buscando modelos de {provider}…";
        UpdateBenchmarkControls();
        var root = await ReadBenchmarkProviderAsync(provider, models: true);
        if (request != benchmarkCatalogRequest || Current.Kind != provider) return;
        var options = root.Rows("models").Select(model =>
        {
            var id = model.Text("id") ?? "";
            var efforts = model.Rows("efforts").Where(effort => IsModelId(effort.Text("variant")))
                .Select(effort => new BenchmarkEffortOption(effort.Text("id") ?? "default",
                    effort.Text("id") is { } level && level != "default" ? EffortLabel(level) : "Predeterminado", effort.Text("variant")!))
                .ToArray();
            return new BenchmarkModelOption(id, model.Text("label") ?? id, model.Text("pool"),
                model.Text("defaultEffort"), efforts);
        }).Where(option => IsModelId(option.Id) && option.Efforts.Length > 0).ToArray();
        BenchmarkModel.ItemsSource = options;
        BenchmarkModel.SelectedItem = options.FirstOrDefault(model => model.Id == previous) ?? options.FirstOrDefault();
        BenchmarkModelStatus.Text = options.Length == 0
            ? $"No se pudo obtener el catálogo de {provider}. Revisá tu sesión y actualizá los modelos."
            : $"{options.Length} modelos disponibles en {provider}.";
        UpdateBenchmarkControls();
    }

    private static bool IsModelId(string? id) =>
        id is not null && Regex.IsMatch(id, @"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,79}$");

    private void UpdateBenchmarkControls()
    {
        if (BenchmarkRunButton is null) return;
        var task = BenchmarkTaskPicker.SelectedItem as TaskTemplate;
        var needsSkill = BenchmarkSkillMode?.SelectedIndex is 1 or 2;
        var hasSkill = !needsSkill || GetSelectedBenchmarkSkills().Length > 0;
        BenchmarkRunButton.IsEnabled = !benchmarkSuiteRunning
            && task?.CanRunWith(Current.Kind) == true
            && BenchmarkModel.SelectedItem is BenchmarkModelOption
            && BenchmarkEffort.SelectedItem is BenchmarkEffortOption
            && hasSkill;
    }

    private void AppendBenchmarkLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var stamped = $"[{DateTime.Now:HH:mm:ss}] {line.TrimEnd()}";
        Dispatcher.InvokeAsync(() =>
        {
            benchmarkLogLines.Enqueue(stamped);
            while (benchmarkLogLines.Count > 120) benchmarkLogLines.Dequeue();
            if (BenchmarkLogBox is not null)
            {
                BenchmarkLogBox.Text = string.Join("\n", benchmarkLogLines);
                BenchmarkLogBox.ScrollToEnd();
            }
        });
    }

    private void ClearBenchmarkLog()
    {
        benchmarkLogLines.Clear();
        if (BenchmarkLogBox is not null) BenchmarkLogBox.Text = "";
    }

    private async void RunBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        var provider = Current.Kind;
        if (benchmarkSuiteRunning ||
            BenchmarkTaskPicker.SelectedItem is not TaskTemplate { HarborTask: { } task } template ||
            !template.CanRunWith(provider) ||
            BenchmarkModel.SelectedItem is not BenchmarkModelOption model ||
            BenchmarkEffort.SelectedItem is not BenchmarkEffortOption variant) return;

        var skillMode = BenchmarkSkillMode.SelectedIndex; // 0 = baseline, 1 = with skills, 2 = A/B interleaved
        var selectedSkills = skillMode is 1 or 2 ? GetSelectedBenchmarkSkills() : [];
        if (skillMode is 1 or 2 && selectedSkills.Length == 0)
        {
            BenchmarkRunStatus.Text = "Marcá al menos una skill (o un grupo) antes de ejecutar en modo con skills o A/B.";
            return;
        }

        var home = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var authPath = Path.GetFullPath(Path.Combine(home, "auth.json"));
        var codex = provider == ProviderKind.Codex;
        if (codex && !File.Exists(authPath))
        {
            BenchmarkRunStatus.Text = "Harbor necesita el inicio de sesión de Codex guardado en auth.json.";
            return;
        }

        var agyPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", "agy.exe");
        var pool = codex ? "codex" : model.Pool ?? "desconocido";
        var repetitions = BenchmarkRepetitions.SelectedIndex + 1;

        // Build execution schedule: baseline only, with skill only, or interleaved A/B pairs (Sin -> Con -> Sin -> Con)
        var schedule = new List<(int Rep, bool UseSkill)>();
        for (var rep = 1; rep <= repetitions; rep++)
        {
            if (skillMode == 0) schedule.Add((rep, false));
            else if (skillMode == 1) schedule.Add((rep, true));
            else
            {
                schedule.Add((rep, false));
                schedule.Add((rep, true));
            }
        }

        stopBenchmarkSuite = false;
        benchmarkCancelCts?.Dispose();
        benchmarkCancelCts = new CancellationTokenSource();
        var suiteToken = benchmarkCancelCts.Token;

        ClearBenchmarkLog();
        SetBenchmarkRunnerState(true);
        var stagedRoot = Path.Combine(Path.GetTempPath(), "aiusage-benchmark-" + Guid.NewGuid().ToString("N"));
        var stagedTask = Path.Combine(stagedRoot, task);
        try
        {
            AppendBenchmarkLog($"Iniciando suite · {provider} · {task} · {model.Label} ({variant.Label}) · {schedule.Count} corridas");

            BenchmarkRunStatus.Text = "Verificando Docker Desktop en modo Linux…";
            var docker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker",
                "resources", "bin", "docker.exe");
            if (!File.Exists(docker))
                throw new InvalidOperationException("Se necesita Docker Desktop para crear los entornos de prueba.");
            var dockerInfo = await RunBenchmarkProcessAsync(docker,
                ["--context", "desktop-linux", "info", "--format", "{{.OSType}}"], captureOutput: true,
                TimeSpan.FromSeconds(15), suiteToken);
            if (dockerInfo.ExitCode != 0 || dockerInfo.Output.Trim() != "linux")
                throw new InvalidOperationException("Abrí Docker Desktop en modo Linux y volvé a ejecutar.");

            BenchmarkRunStatus.Text = "Preparando Harbor 0.27.0…";
            var uvx = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "uvx.exe");
            if (!File.Exists(uvx)) uvx = "uvx.exe";
            var harborInfo = await RunBenchmarkProcessAsync(uvx, ["--from", HarborPackage, "harbor", "--version"],
                captureOutput: true, TimeSpan.FromMinutes(3), suiteToken);
            if (harborInfo.ExitCode != 0)
                throw new InvalidOperationException("No se pudo preparar Harbor 0.27.0 con uvx.");

            string detectedCliVersion = DefaultCodexContainerVersion;
            if (!codex)
            {
                if (!File.Exists(agyPath))
                    throw new InvalidOperationException("No se encontró la instalación local de Antigravity CLI.");
                var version = await RunBenchmarkProcessAsync(agyPath, ["--version"], captureOutput: true, TimeSpan.FromSeconds(15), suiteToken);
                detectedCliVersion = version.Output.Trim();
                if (version.ExitCode != 0 || !BenchmarkStore.IsSupportedAgyVersion(detectedCliVersion))
                    throw new InvalidOperationException($"Esta suite requiere Antigravity CLI >= 1.5.19 (detectado: {detectedCliVersion}).");
                AppendBenchmarkLog($"Antigravity CLI detectado: {detectedCliVersion}");
            }

            BenchmarkRunStatus.Text = "Preparando la tarea oficial y sus restricciones de aislamiento…";
            var isolationScript = Collector.FindScript("benchmark_isolation.py");
            var adapterDirectory = Path.GetDirectoryName(isolationScript)!;
            var prepared = await RunBenchmarkProcessAsync(uvx,
                ["--from", HarborPackage, "python", "-B", isolationScript, task, stagedTask],
                captureOutput: true, TimeSpan.FromMinutes(3), suiteToken);
            if (prepared.ExitCode != 0 || !Regex.IsMatch(prepared.Output.Trim(), "^sha256:[a-f0-9]{64}$"))
                throw new InvalidOperationException("La tarea no se pudo preparar con el aislamiento requerido.");
            var taskRef = prepared.Output.Trim();
            AppendBenchmarkLog($"Tarea preparada: {taskRef[..Math.Min(24, taskRef.Length)]}…");

            // Pre-stage isolated skills bundle once if needed
            string? stagedSkillsDir = null;
            string? stagedSkillsLabel = null;
            string? stagedSkillsHash = null;
            if (selectedSkills.Length > 0)
            {
                var allDiscovered = benchmarkSkillItems.Select(i => i.Skill).ToArray();
                var staged = BenchmarkStore.StageSkillsBundle(selectedSkills, Path.Combine(stagedRoot, "skills-bundle"), allDiscovered);
                stagedSkillsLabel = staged.SkillsLabel;
                stagedSkillsHash = staged.SkillsHash;
                stagedSkillsDir = staged.BundleDir;
                AppendBenchmarkLog($"Pack de skills aislado ({selectedSkills.Length}): {stagedSkillsLabel} (#{stagedSkillsHash})");
            }

            var codexConfig = JsonSerializer.Serialize(new
            {
                model_reasoning_effort = variant.Id,
                approval_policy = "never",
                sandbox_workspace_write = new { network_access = false },
                web_search = "disabled",
                features = new Dictionary<string, bool>
                {
                    ["apps"] = false, ["in_app_browser"] = false, ["plugins"] = false,
                    ["multi_agent"] = false, ["multi_agent_v2"] = false, ["memories"] = false,
                },
            });

            var completed = 0;
            for (var step = 0; step < schedule.Count && !stopBenchmarkSuite && !suiteToken.IsCancellationRequested; step++)
            {
                var (rep, useSkill) = schedule[step];
                var stepLabel = $"{step + 1}/{schedule.Count}" + (skillMode == 2 ? (useSkill ? " · Con skill" : " · Sin skills") : "");
                var armSkillsLabel = useSkill ? stagedSkillsLabel : "Sin skills";
                var armSkillsHash = useSkill ? stagedSkillsHash : null;

                // Fresh anti-cache nonce per attempt to invalidate server-side prefix prompt caching
                var cacheNonce = $"bm-{Guid.NewGuid().ToString("N")[..12]}-r{rep}";
                var nonceApplied = await RunBenchmarkProcessAsync(uvx,
                    ["--from", HarborPackage, "python", "-B", isolationScript, "--nonce", stagedTask, cacheNonce],
                    captureOutput: true, TimeSpan.FromSeconds(30), suiteToken);
                if (nonceApplied.ExitCode != 0)
                    throw new InvalidOperationException("No se pudo aplicar el nonce anti-caché a la consigna.");

                BenchmarkRunStatus.Text = $"Intento {stepLabel} · midiendo cuota inicial…";
                var before = await ReadBenchmarkQuotaAsync(provider);
                if (before is null)
                    throw new InvalidOperationException($"{provider} no devolvió la cuota de tu sesión. Revisá el inicio de sesión.");
                if (stopBenchmarkSuite || suiteToken.IsCancellationRequested) break;

                var runId = "aiusage-" + Guid.NewGuid().ToString("N");
                var start = DateTimeOffset.UtcNow;
                var execMode = codex ? "Agéntico" : "One-shot";
                var initial = new BenchmarkCandidate(
                    start, start, provider.ToString(), before.Quota.Text("plan"), pool,
                    model.Label, variant.Label, 0, null,
                    BenchmarkReading.Unavailable, BenchmarkReading.Unavailable, "Suite",
                    SkillsLabel: armSkillsLabel, SkillsHash: armSkillsHash,
                    CliVersion: detectedCliVersion, CacheNonce: cacheNonce, ExecutionMode: execMode);
                BenchmarkStore.Store(new BenchmarkRun(template.Id, null, initial, null, runId, "En ejecución"));
                if (activePage == "benchmarks") RenderBenchmarks();

                AppendBenchmarkLog($"--- Intento {stepLabel} ({runId}) · nonce {cacheNonce} · {armSkillsLabel} ---");
                BenchmarkRunStatus.Text = $"Intento {stepLabel} · ejecutando y evaluando en entorno aislado…";

                var sharedArgs = new[]
                {
                    "--from", HarborPackage, "harbor", "run", "--path", stagedTask,
                    "--env", "docker", "--job-name", runId,
                    "--extra-docker-compose", Path.Combine(stagedRoot, codex ? "sandbox-compose.json" : "offline-compose.json"),
                    "--jobs-dir", BenchmarkStore.BenchmarkJobs, "--n-attempts", "1", "--n-concurrent", "1", "--max-retries", "0", "--quiet",
                };
                var agentArgsList = codex
                    ? new List<string>
                    {
                        "--agent", "benchmark_isolation:IsolatedCodex", "--model", "openai/" + variant.Variant,
                        "--ak", "version=" + DefaultCodexContainerVersion,
                        "--ak", "config=" + codexConfig, "--ak", "web_search=disabled",
                        "--ae", "CODEX_AUTH_JSON_PATH=" + authPath,
                    }
                    : new List<string>
                    {
                        "--agent", "benchmark_antigravity:IsolatedAntigravity", "--model", variant.Variant,
                        "--skip-model-parsing-and-provider-mapping",
                        "--ak", "benchmark_task=" + task,
                        "--ak", "agy_binary=" + agyPath,
                        "--ak", "cache_nonce=" + cacheNonce,
                    };
                if (useSkill && stagedSkillsDir is not null)
                {
                    agentArgsList.Add("--ak");
                    agentArgsList.Add("skills_bundle=" + stagedSkillsDir);
                }

                var execution = await RunBenchmarkProcessAsync(uvx, [.. sharedArgs, .. agentArgsList],
                    captureOutput: false, BenchmarkAttemptTimeout, suiteToken, adapterDirectory, streamToLog: true);

                var ended = DateTimeOffset.UtcNow;
                BenchmarkRunStatus.Text = $"Intento {stepLabel} · guardando evaluación, telemetría y cuota final…";
                await Task.Delay(TimeSpan.FromSeconds(8), suiteToken);
                var after = await ReadBenchmarkQuotaAsync(provider);
                var concurrentLocal = HasConcurrentLocalActivity(provider, before.At, after?.At ?? ended);

                var measured = initial with
                {
                    Ended = ended,
                    DurationMs = (long)Math.Max(0, (ended - start).TotalMilliseconds),
                    Short = SuiteReading(before, after, 300, pool, concurrentLocal),
                    Week = SuiteReading(before, after, 10080, pool, concurrentLocal),
                };

                var grade = ReadSuiteGrade(runId, task);
                if (grade is not null)
                {
                    var u = grade.Usage;
                    measured = measured with
                    {
                        DurationMs = grade.DurationMs ?? measured.DurationMs,
                        Calls = u?.Calls ?? measured.Calls,
                        TokensTotal = u?.TokensTotal,
                        CachedTokens = u?.CachedTokens,
                        CacheHitPct = u?.CacheHitPct,
                        CliVersion = u?.CliVersion ?? measured.CliVersion,
                        ExecutionMode = u?.ExecutionMode ?? measured.ExecutionMode,
                        SkillsActivated = u?.SkillsActivated,
                    };
                    var methodLabel = codex ? "Harbor · aislado" : "Harbor · entrega de código";
                    BenchmarkStore.Store(new BenchmarkRun(template.Id, grade.Passed, measured,
                        grade.Evaluation with { Method = methodLabel, TaskRef = taskRef }, runId));
                    completed++;
                    var activatedNote = u?.SkillsActivated is { Length: > 0 } act ? $" · activadas: {string.Join(", ", act)}" : "";
                    AppendBenchmarkLog($"Resultado intento {stepLabel}: {(grade.Passed ? "PASÓ" : "FALLÓ")} · 5 h {ReadingLabel(measured.Short)} · sem {ReadingLabel(measured.Week)}"
                        + (u?.CacheHitPct is { } ch ? $" · caché {Percent(ch)}" : "") + activatedNote);
                }
                else
                {
                    var failStatus = execution.ExitCode == 0 ? "Evaluación no disponible" : $"Error de Harbor ({execution.ExitCode})";
                    BenchmarkStore.Store(new BenchmarkRun(template.Id, null, measured, null, runId, failStatus));
                    AppendBenchmarkLog($"Intento {stepLabel} sin evaluación: {failStatus}");
                    BenchmarkRunStatus.Text = $"El intento quedó registrado sin evaluación ({failStatus}). Revisá el log abajo.";
                    if (activePage == "benchmarks") RenderBenchmarks();
                    return;
                }
                if (activePage == "benchmarks") RenderBenchmarks();
            }

            BenchmarkRunStatus.Text = stopBenchmarkSuite
                ? $"Serie detenida. {completed} de {schedule.Count} corridas guardadas."
                : $"{completed} {(completed == 1 ? "corrida evaluada y guardada" : "corridas evaluadas y guardadas")}.";
        }
        catch (OperationCanceledException)
        {
            AppendBenchmarkLog("Ejecución cancelada por el usuario o por tiempo límite.");
            BenchmarkRunStatus.Text = "Intento cancelado. Los intentos previos ya quedaron guardados.";
        }
        catch (InvalidOperationException error)
        {
            AppendBenchmarkLog("Error: " + error.Message);
            BenchmarkRunStatus.Text = error.Message;
        }
        catch (Win32Exception)
        {
            BenchmarkRunStatus.Text = "No se pudo iniciar Docker o uvx. Verificá que ambas herramientas estén instaladas.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            AppendBenchmarkLog("Error de E/S: " + error.Message);
            BenchmarkRunStatus.Text = "La serie se interrumpió. Revisá Docker, el log y el registro local antes de reintentar.";
        }
        finally
        {
            try { if (Directory.Exists(stagedRoot)) Directory.Delete(stagedRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            benchmarkCancelCts?.Dispose();
            benchmarkCancelCts = null;
            SetBenchmarkRunnerState(false);
            if (activePage == "benchmarks") RenderBenchmarks();
        }
    }

    private bool HasConcurrentLocalActivity(ProviderKind provider, DateTimeOffset from, DateTimeOffset to)
    {
        var state = providers[provider];
        if (state.CurrentInteractions.ValueKind != JsonValueKind.Object) return false;
        foreach (var turn in state.CurrentInteractions.Rows("turns"))
        {
            var start = turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("firstRequestAt");
            var end = turn.Date("endedAt") ?? turn.Date("lastRequestAt") ?? DateTimeOffset.UtcNow;
            if (start is null) continue;
            if (start.Value < to && end > from) return true;
        }
        return false;
    }

    private void SetBenchmarkRunnerState(bool running)
    {
        benchmarkSuiteRunning = running;
        BenchmarkTaskPicker.IsEnabled = BenchmarkModel.IsEnabled = BenchmarkEffort.IsEnabled = BenchmarkRepetitions.IsEnabled = !running;
        BenchmarkSkillMode.IsEnabled = BenchmarkSkillsList.IsEnabled = BenchmarkSkillGroupPicker.IsEnabled
            = BenchmarkSkillsBrowseBtn.IsEnabled = BenchmarkSkillsAllBtn.IsEnabled = BenchmarkSkillsNoneBtn.IsEnabled = !running;
        CodexProviderButton.IsEnabled = AntigravityProviderButton.IsEnabled = BenchmarkReload.IsEnabled = !running;
        BenchmarkRunButton.IsEnabled = false;
        UpdateBenchmarkControls();
        BenchmarkStopButton.IsEnabled = BenchmarkCancelButton.IsEnabled = running;
        BenchmarkStopButton.Visibility = BenchmarkCancelButton.Visibility = BenchmarkRunProgress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (BenchmarkNavBadge is not null)
            BenchmarkNavBadge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StopBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        BenchmarkStopButton.IsEnabled = false;
        BenchmarkRunStatus.Text = "La serie se detendrá al terminar y guardar el intento actual.";
    }

    private void CancelBenchmarkAttempt(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        BenchmarkStopButton.IsEnabled = BenchmarkCancelButton.IsEnabled = false;
        BenchmarkRunStatus.Text = "Cancelando intento en curso y cerrando subprocesos…";
        try { benchmarkCancelCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task<(int ExitCode, string Output)> RunBenchmarkProcessAsync(
        string executable,
        string[] arguments,
        bool captureOutput,
        TimeSpan? timeout,
        CancellationToken externalCancellation,
        string? adapterDirectory = null,
        bool streamToLog = false)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = BenchmarkStore.BenchmarkJobs,
        };
        Directory.CreateDirectory(BenchmarkStore.BenchmarkJobs);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var name in new[] { "OPENAI_API_KEY", "CODEX_API_KEY", "OPENAI_BASE_URL", "CODEX_AUTH_JSON_PATH",
            "CODEX_FORCE_AUTH_JSON", "DOCKER_HOST", "DOCKER_CONTEXT" })
            start.Environment.Remove(name);
        start.Environment["DOCKER_CONTEXT"] = "desktop-linux";
        start.Environment["PYTHONUTF8"] = "1";
        if (adapterDirectory is not null)
        {
            start.Environment["PYTHONPATH"] = adapterDirectory;
            start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        }
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new InvalidOperationException("No se pudo iniciar el ejecutor del benchmark.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(externalCancellation);
        if (timeout.HasValue) linked.CancelAfter(timeout.Value);
        var token = linked.Token;

        var stdoutBuilder = new StringBuilder();
        var stdoutTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (captureOutput) stdoutBuilder.AppendLine(line);
                if (streamToLog) AppendBenchmarkLog(line);
            }
        }, token);
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (streamToLog || !captureOutput) AppendBenchmarkLog("[stderr] " + line);
            }
        }, token);

        try
        {
            await process.WaitForExitAsync(token);
            await Task.WhenAll(stdoutTask, stderrTask);
            return (process.ExitCode, stdoutBuilder.ToString());
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            try { await process.WaitForExitAsync(); } catch { }
            try { await Task.WhenAll(stdoutTask, stderrTask); } catch { }
            throw;
        }
    }

    private async Task<QuotaSample?> ReadBenchmarkQuotaAsync(ProviderKind provider)
    {
        var root = await ReadBenchmarkProviderAsync(provider, models: false);
        if (provider == ProviderKind.Codex && string.IsNullOrWhiteSpace(root.Text("accountScope"))) return null;
        if (!root.Get("quota").Rows("windows").Any()) return null;
        return QuotaSample.From(root, saved: false, provider);
    }

    private async Task<JsonElement> ReadBenchmarkProviderAsync(ProviderKind provider, bool models)
    {
        try
        {
            var collector = providers[provider].Collector ?? new Collector(provider);
            using var process = await collector.StartAsync(watch: false, quotaOnly: !models, benchmarkModels: models);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            try
            {
                var payload = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                await errors;
                if (process.ExitCode != 0) return default;
                using var doc = JsonDocument.Parse(payload);
                return doc.RootElement.Clone();
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                try { await errors; } catch (OperationCanceledException) { }
                return default;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or Win32Exception or InvalidOperationException)
        {
            return default;
        }
    }

    private static BenchmarkReading SuiteReading(QuotaSample before, QuotaSample? after, int minutes, string pool, bool concurrentLocal = false)
    {
        if (after is null || before.Provider != after.Provider || before.Quota.Text("source") != after.Quota.Text("source") ||
            before.Root.Text("accountScope") != after.Root.Text("accountScope") || before.At >= after.At)
            return BenchmarkReading.Unavailable;
        var oldWindow = before.Window(minutes, pool);
        var newWindow = after.Window(minutes, pool);
        if (oldWindow.Number("usedPercent") is not { } oldUsed || newWindow.Number("usedPercent") is not { } newUsed)
            return BenchmarkReading.Unavailable;
        var reset = oldWindow.Date("resetsAt");
        var nextReset = newWindow.Date("resetsAt");
        var oldPlan = before.Quota.Text("plan");
        var newPlan = after.Quota.Text("plan");
        if (reset is null || nextReset is null || reset <= after.At || (reset.Value - nextReset.Value).Duration() > TimeSpan.FromSeconds(2) ||
            newUsed < oldUsed || oldPlan != newPlan)
            return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
        var status = concurrentLocal ? "shared" : "observed";
        return new BenchmarkReading(status, newUsed - oldUsed, before.At, after.At, reset);
    }

    private sealed record SuiteGrade(BenchmarkEvaluation Evaluation, bool Passed, long? DurationMs, BenchmarkUsageTelemetry? Usage);

    private static SuiteGrade? ReadSuiteGrade(string runId, string task)
    {
        var job = Path.Combine(BenchmarkStore.BenchmarkJobs, runId);
        if (!Directory.Exists(job)) return null;
        var trials = Path.Combine(job, "trials");
        foreach (var directory in Directory.EnumerateDirectories(Directory.Exists(trials) ? trials : job))
        {
            var path = Path.Combine(directory, "result.json");
            if (!File.Exists(path)) continue;
            try
            {
                using var file = File.OpenRead(path);
                if (file.Length > 4 * 1024 * 1024) continue;
                using var doc = JsonDocument.Parse(file);
                var (evaluation, passed) = ReadHarborResult(doc.RootElement, task);
                var execution = doc.RootElement.Get("agent_execution");
                var start = execution.Date("started_at");
                var end = execution.Date("finished_at");
                var duration = start.HasValue && end.HasValue && end >= start
                    ? (long?)(end.Value - start.Value).TotalMilliseconds : null;
                var usage = BenchmarkStore.ReadSuiteUsage(directory);
                return new SuiteGrade(evaluation, passed, duration, usage);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or IOException)
            {
                continue;
            }
        }
        return null;
    }
}

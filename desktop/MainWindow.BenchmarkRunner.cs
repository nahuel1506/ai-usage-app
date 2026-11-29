using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using static AIUsage.Formatters;

namespace AIUsage;

public partial class MainWindow
{
    private const string HarborPackage = "harbor==0.27.0";
    private static readonly string BenchmarkJobs = Path.Combine(Path.GetDirectoryName(Collector.Recordings)!, "benchmark-jobs");
    private bool benchmarkSuiteRunning;
    private bool stopBenchmarkSuite;
    private int benchmarkCatalogRequest;
    private sealed record BenchmarkModelOption(string Id, string Label, string? Pool, string? DefaultEffort, BenchmarkEffortOption[] Efforts);
    private sealed record BenchmarkEffortOption(string Id, string Label, string Variant);

    private async void ReloadBenchmarkModels(object sender, RoutedEventArgs e) => await LoadBenchmarkModelsAsync();
    private void SelectBenchmarkEffort(object sender, SelectionChangedEventArgs e) => UpdateBenchmarkControls();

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
        BenchmarkRunButton.IsEnabled = !benchmarkSuiteRunning && task?.CanRunWith(Current.Kind) == true &&
            BenchmarkModel.SelectedItem is BenchmarkModelOption && BenchmarkEffort.SelectedItem is BenchmarkEffortOption;
    }

    private async void RunBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        var provider = Current.Kind;
        if (benchmarkSuiteRunning ||
            BenchmarkTaskPicker.SelectedItem is not TaskTemplate { HarborTask: { } task } template ||
            !template.CanRunWith(provider) ||
            BenchmarkModel.SelectedItem is not BenchmarkModelOption model ||
            BenchmarkEffort.SelectedItem is not BenchmarkEffortOption variant) return;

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
        stopBenchmarkSuite = false;
        SetBenchmarkRunnerState(true);
        var stagedRoot = Path.Combine(Path.GetTempPath(), "aiusage-benchmark-" + Guid.NewGuid().ToString("N"));
        var stagedTask = Path.Combine(stagedRoot, task);
        try
        {
            BenchmarkRunStatus.Text = "Verificando Docker Desktop en modo Linux…";
            var docker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker",
                "resources", "bin", "docker.exe");
            if (!File.Exists(docker))
                throw new InvalidOperationException("Se necesita Docker Desktop para crear los entornos de prueba.");
            var dockerInfo = await RunBenchmarkProcessAsync(docker,
                ["--context", "desktop-linux", "info", "--format", "{{.OSType}}"], captureOutput: true,
                TimeSpan.FromSeconds(15));
            if (dockerInfo.ExitCode != 0 || dockerInfo.Output.Trim() != "linux")
                throw new InvalidOperationException("Abrí Docker Desktop en modo Linux y volvé a ejecutar.");

            BenchmarkRunStatus.Text = "Preparando la versión de Harbor…";
            var uvx = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "uvx.exe");
            if (!File.Exists(uvx)) uvx = "uvx.exe";
            var harborInfo = await RunBenchmarkProcessAsync(uvx, ["--from", HarborPackage, "harbor", "--version"],
                captureOutput: true, TimeSpan.FromMinutes(3));
            if (harborInfo.ExitCode != 0)
                throw new InvalidOperationException("No se pudo preparar Harbor 0.27.0 con uvx.");
            if (!codex)
            {
                if (!File.Exists(agyPath))
                    throw new InvalidOperationException("No se encontró la instalación local de Antigravity CLI.");
                var version = await RunBenchmarkProcessAsync(agyPath, ["--version"], captureOutput: true, TimeSpan.FromSeconds(15));
                if (version.ExitCode != 0 || version.Output.Trim() != "1.5.19")
                    throw new InvalidOperationException("Esta suite requiere Antigravity CLI 1.5.19 para verificar el aislamiento.");
            }

            BenchmarkRunStatus.Text = "Preparando la tarea oficial y sus restricciones…";
            var isolationScript = Collector.FindScript("benchmark_isolation.py");
            var adapterDirectory = Path.GetDirectoryName(isolationScript)!;
            var prepared = await RunBenchmarkProcessAsync(uvx,
                ["--from", HarborPackage, "python", "-B", isolationScript, task, stagedTask],
                captureOutput: true, TimeSpan.FromMinutes(3));
            if (prepared.ExitCode != 0 || !Regex.IsMatch(prepared.Output.Trim(), "^sha256:[a-f0-9]{64}$"))
                throw new InvalidOperationException("La tarea no se pudo preparar con el aislamiento requerido.");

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
            for (var index = 1; index <= repetitions && !stopBenchmarkSuite; index++)
            {
                BenchmarkRunStatus.Text = $"Intento {index}/{repetitions} · midiendo cuota inicial…";
                var before = await ReadBenchmarkQuotaAsync(provider);
                if (before is null)
                    throw new InvalidOperationException($"{provider} no devolvió la cuota de tu sesión. Revisá el inicio de sesión.");
                if (stopBenchmarkSuite) break;
                var runId = "aiusage-" + Guid.NewGuid().ToString("N");
                var start = DateTimeOffset.UtcNow;
                var initial = new BenchmarkCandidate(start, start, provider.ToString(), before.Quota.Text("plan"), pool,
                    model.Label, variant.Label, 0, null, UnavailableBenchmarkReading(), UnavailableBenchmarkReading(), "Suite");
                StoreBenchmarkRun(new BenchmarkRun(template.Id, null, initial, null, runId, "Sin resultado aún"));
                BenchmarkRunStatus.Text = $"Intento {index}/{repetitions} · Harbor está ejecutando y evaluando la tarea…";
                var sharedArgs = new[] { "--from", HarborPackage, "harbor", "run", "--path", stagedTask,
                    "--env", "docker", "--job-name", runId,
                    "--extra-docker-compose", Path.Combine(stagedRoot, codex ? "sandbox-compose.json" : "offline-compose.json"),
                    "--jobs-dir", BenchmarkJobs, "--n-attempts", "1", "--n-concurrent", "1", "--max-retries", "0", "--quiet" };
                var agentArgs = codex ? new[] { "--agent", "benchmark_isolation:IsolatedCodex", "--model", "openai/" + variant.Variant,
                    "--ak", "version=0.170.0",
                    "--ak", "config=" + codexConfig, "--ak", "web_search=disabled",
                    "--ae", "CODEX_AUTH_JSON_PATH=" + authPath } :
                    ["--agent", "benchmark_antigravity:IsolatedAntigravity", "--model", variant.Variant,
                     "--skip-model-parsing-and-provider-mapping", "--ak", "benchmark_task=" + task,
                     "--ak", "agy_binary=" + agyPath];
                var execution = await RunBenchmarkProcessAsync(uvx, [.. sharedArgs, .. agentArgs],
                    captureOutput: false, timeout: null, adapterDirectory);

                var ended = DateTimeOffset.UtcNow;
                BenchmarkRunStatus.Text = $"Intento {index}/{repetitions} · guardando evaluación y cuota final…";
                await Task.Delay(TimeSpan.FromSeconds(8));
                var after = await ReadBenchmarkQuotaAsync(provider);
                var measured = initial with
                {
                    Ended = ended,
                    DurationMs = (long)Math.Max(0, (ended - start).TotalMilliseconds),
                    Short = SuiteReading(before, after, 300, pool),
                    Week = SuiteReading(before, after, 10080, pool),
                };
                var grade = ReadSuiteGrade(runId, task);
                if (grade is not null)
                {
                    measured = measured with { DurationMs = grade.DurationMs ?? measured.DurationMs };
                    StoreBenchmarkRun(new BenchmarkRun(template.Id, grade.Passed, measured,
                        grade.Evaluation with { Method = codex ? "Harbor · aislado" : "Harbor · entrega de código",
                            TaskRef = prepared.Output.Trim() }, runId));
                    completed++;
                }
                else
                {
                    StoreBenchmarkRun(new BenchmarkRun(template.Id, null, measured, null, runId,
                        execution.ExitCode == 0 ? "Evaluación no disponible" : $"Error de Harbor ({execution.ExitCode})"));
                    BenchmarkRunStatus.Text = $"El intento quedó registrado sin evaluación. ID de corrida {runId}.";
                    if (activePage == "benchmarks") RenderBenchmarks();
                    return;
                }
                if (activePage == "benchmarks") RenderBenchmarks();
            }
            BenchmarkRunStatus.Text = stopBenchmarkSuite
                ? $"Serie detenida. {completed} intentos guardados."
                : $"{completed} intentos evaluados y guardados.";
        }
        catch (InvalidOperationException error)
        {
            BenchmarkRunStatus.Text = error.Message;
        }
        catch (Win32Exception)
        {
            BenchmarkRunStatus.Text = "No se pudo iniciar Docker o uvx. Verificá que ambas herramientas estén instaladas.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or OperationCanceledException)
        {
            BenchmarkRunStatus.Text = "La serie se interrumpió. Revisá Docker y el registro local antes de reintentar.";
        }
        finally
        {
            try { if (Directory.Exists(stagedRoot)) Directory.Delete(stagedRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            SetBenchmarkRunnerState(false);
            if (activePage == "benchmarks") RenderBenchmarks();
        }
    }

    private void SetBenchmarkRunnerState(bool running)
    {
        benchmarkSuiteRunning = running;
        BenchmarkTaskPicker.IsEnabled = BenchmarkModel.IsEnabled = BenchmarkEffort.IsEnabled = BenchmarkRepetitions.IsEnabled = !running;
        CodexProviderButton.IsEnabled = AntigravityProviderButton.IsEnabled = BenchmarkReload.IsEnabled = !running;
        BenchmarkRunButton.IsEnabled = false;
        UpdateBenchmarkControls();
        BenchmarkStopButton.IsEnabled = running;
        BenchmarkStopButton.Visibility = BenchmarkRunProgress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StopBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        BenchmarkStopButton.IsEnabled = false;
        BenchmarkRunStatus.Text = "La serie se detendrá al terminar y guardar el intento actual.";
    }

    private static async Task<(int ExitCode, string Output)> RunBenchmarkProcessAsync(
        string executable, string[] arguments, bool captureOutput, TimeSpan? timeout, string? adapterDirectory = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = BenchmarkJobs,
        };
        Directory.CreateDirectory(BenchmarkJobs);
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
        using var timer = timeout.HasValue ? new CancellationTokenSource(timeout.Value) : new CancellationTokenSource();
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timer.Token);
        var stdout = captureOutput ? process.StandardOutput.ReadToEndAsync(timer.Token)
            : DrainBenchmarkOutputAsync(process.StandardOutput.BaseStream, timer.Token);
        try
        {
            await process.WaitForExitAsync(timer.Token);
            await stderr;
            return (process.ExitCode, await stdout);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            try { await Task.WhenAll(stderr, stdout); }
            catch (OperationCanceledException) { }
            throw;
        }
    }

    private static async Task<string> DrainBenchmarkOutputAsync(Stream stream, CancellationToken cancellation)
    {
        await stream.CopyToAsync(Stream.Null, cancellation);
        return "";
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

    private static BenchmarkReading UnavailableBenchmarkReading() => new("unavailable", null, null, null, null);

    private static BenchmarkReading SuiteReading(QuotaSample before, QuotaSample? after, int minutes, string pool)
    {
        if (after is null || before.Provider != after.Provider || before.Quota.Text("source") != after.Quota.Text("source") ||
            before.Root.Text("accountScope") != after.Root.Text("accountScope") || before.At >= after.At)
            return UnavailableBenchmarkReading();
        var oldWindow = before.Window(minutes, pool);
        var newWindow = after.Window(minutes, pool);
        if (oldWindow.Number("usedPercent") is not { } oldUsed || newWindow.Number("usedPercent") is not { } newUsed)
            return UnavailableBenchmarkReading();
        var reset = oldWindow.Date("resetsAt");
        var nextReset = newWindow.Date("resetsAt");
        var oldPlan = before.Quota.Text("plan");
        var newPlan = after.Quota.Text("plan");
        if (reset is null || nextReset is null || reset <= after.At || (reset.Value - nextReset.Value).Duration() > TimeSpan.FromSeconds(2) ||
            newUsed < oldUsed || oldPlan != newPlan)
            return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
        return new BenchmarkReading("observed", newUsed - oldUsed, before.At, after.At, reset);
    }

    private sealed record SuiteGrade(BenchmarkEvaluation Evaluation, bool Passed, long? DurationMs);

    private static SuiteGrade? ReadSuiteGrade(string runId, string task)
    {
        var job = Path.Combine(BenchmarkJobs, runId);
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
                return new SuiteGrade(evaluation, passed, duration);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or IOException)
            {
                continue;
            }
        }
        return null;
    }
}

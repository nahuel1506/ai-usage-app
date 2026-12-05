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
    private static readonly TimeSpan BenchmarkAttemptTimeout = TimeSpan.FromMinutes(30);

    private bool benchmarkSuiteRunning;
    private bool stopBenchmarkSuite;
    private CancellationTokenSource? benchmarkCancelCts;
    private int benchmarkCatalogRequest;
    private string? benchmarkSkillsFolder;
    private SkillCheckItem[] benchmarkSkillItems = [];
    private bool updatingSkillGroupPicker;
    private readonly Queue<string> benchmarkLogLines = new();
    private System.Windows.Threading.DispatcherTimer? benchmarkElapsedTimer;
    private DateTimeOffset benchmarkRunStartedAt;
    private string benchmarkLivePhase = "";
    private bool benchmarkActiveInVersus;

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
        var all = benchmarkSkillItems.Select(i => i.Skill).ToArray();
        var chosen = GetSelectedBenchmarkSkills();
        var label = chosen.Length > 0 ? BenchmarkStore.FormatSkillsLabel(chosen, all) : "Ninguna";
        if (BenchmarkSkillStatus is not null)
        {
            BenchmarkSkillStatus.Text = all.Length == 0
                ? "No se encontraron archivos SKILL.md. Elegí una carpeta con skills."
                : chosen.Length == 0
                    ? $"0 de {all.Length} seleccionadas · marcá al menos una skill o un grupo."
                    : $"Seleccionadas ({chosen.Length}/{all.Length}): {label} — el modelo activa solo las relevantes para la tarea.";
        }
        UpdateVersusSkillsUi();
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
        }).Where(option => IsModelId(option.Id) && option.Efforts.Length > 0)
            .OrderBy(option => VersusEngine.ModelFamilyOrder(option.Label))
            .ThenBy(option => option.Label, TextOrder)
            .ToArray();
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

    private void StartBenchmarkClock(bool inVersus, string initialPhase)
    {
        benchmarkActiveInVersus = inVersus;
        benchmarkRunStartedAt = DateTimeOffset.UtcNow;
        benchmarkLivePhase = initialPhase;
        benchmarkElapsedTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        benchmarkElapsedTimer.Tick -= UpdateBenchmarkClockTick;
        benchmarkElapsedTimer.Tick += UpdateBenchmarkClockTick;
        benchmarkElapsedTimer.Start();
        UpdateBenchmarkClockTick(null, EventArgs.Empty);
    }

    private void StopBenchmarkClock()
    {
        benchmarkElapsedTimer?.Stop();
    }

    private void SetBenchmarkLivePhase(string phase)
    {
        benchmarkLivePhase = phase;
        Dispatcher.InvokeAsync(() => UpdateBenchmarkClockTick(null, EventArgs.Empty));
    }

    private void UpdateBenchmarkClockTick(object? sender, EventArgs e)
    {
        if (!benchmarkSuiteRunning) return;
        var elapsed = DateTimeOffset.UtcNow - benchmarkRunStartedAt;
        var text = $"[{elapsed:mm\\:ss}] {benchmarkLivePhase}";
        if (benchmarkActiveInVersus)
        {
            if (VersusRunStatus is not null) VersusRunStatus.Text = text;
        }
        else if (BenchmarkRunStatus is not null)
        {
            BenchmarkRunStatus.Text = text;
        }
    }

    private void AppendBenchmarkLog(string line, string? prefix = null, Action<string>? onPhase = null)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var trimmed = line.TrimEnd();
        var isPhase = trimmed.StartsWith("[FASE]", StringComparison.Ordinal)
            || trimmed.StartsWith("[PASO", StringComparison.Ordinal)
            || trimmed.StartsWith("[TURNO", StringComparison.Ordinal)
            || trimmed.StartsWith("[EVAL]", StringComparison.Ordinal)
            || trimmed.StartsWith("[SKILL]", StringComparison.Ordinal);
        var display = string.IsNullOrEmpty(prefix) ? trimmed : $"{prefix} {trimmed}";
        if (isPhase)
        {
            benchmarkLivePhase = display;
            onPhase?.Invoke(trimmed);
        }
        var stamped = $"[{DateTime.Now:HH:mm:ss}] {display}";
        Dispatcher.InvokeAsync(() =>
        {
            benchmarkLogLines.Enqueue(stamped);
            while (benchmarkLogLines.Count > 180) benchmarkLogLines.Dequeue();
            var joined = string.Join("\n", benchmarkLogLines);
            if (BenchmarkLogBox is not null)
            {
                BenchmarkLogBox.Text = joined;
                BenchmarkLogBox.ScrollToEnd();
            }
            if (VersusLogBox is not null)
            {
                VersusLogBox.Text = joined;
                VersusLogBox.ScrollToEnd();
            }
            UpdateBenchmarkClockTick(null, EventArgs.Empty);
        });
    }

    private void ClearBenchmarkLog()
    {
        benchmarkLogLines.Clear();
        if (BenchmarkLogBox is not null) BenchmarkLogBox.Text = "";
        if (VersusLogBox is not null) VersusLogBox.Text = "";
    }

    private sealed record BenchmarkAttemptContext(
        ProviderKind Provider,
        string Pool,
        string ModelLabel,
        string EffortRaw,
        string EffortLabel,
        string VariantId,
        string ScopeLabel,
        TaskTemplate Template,
        CustomBenchmarkSpec? CustomSpec,
        string? SkillsDir,
        string SkillsLabel,
        string? SkillsHash,
        string CacheNonce,
        string StepTag,
        string StagedRoot,
        string? HarborTaskDir,
        string? HarborTaskRef,
        string? UvxPath,
        string? CodexBinary,
        string? CodexAuthPath,
        string? AgyBinary,
        string? AgyVersion,
        string? BatchId = null,
        string? LogPrefix = null,
        Action<string>? OnLivePhase = null);

    private async Task<QuotaSample?> ReadAfterQuotaWithRetryAsync(
        ProviderKind provider, QuotaSample before, string pool, long durationMs, int initialDelaySec, CancellationToken token)
    {
        await Task.Delay(TimeSpan.FromSeconds(initialDelaySec), token);
        var after = await ReadBenchmarkQuotaAsync(provider);
        // If quota backend hasn't settled yet (0 pp delta after a real multi-second run), wait 5s and retry once
        if (after is not null && durationMs >= 3000)
        {
            var old5 = before.Window(300, pool).Number("usedPercent");
            var new5 = after.Window(300, pool).Number("usedPercent");
            var oldW = before.Window(10080, pool).Number("usedPercent");
            var newW = after.Window(10080, pool).Number("usedPercent");
            if (old5.HasValue && new5.HasValue && Math.Abs(new5.Value - old5.Value) < 0.0001
                && (!oldW.HasValue || !newW.HasValue || Math.Abs(newW.Value - oldW.Value) < 0.0001))
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                var retried = await ReadBenchmarkQuotaAsync(provider);
                if (retried is not null) after = retried;
            }
        }
        if (after is not null)
            ApplyFreshQuotaAfterBenchmark(provider, after);
        return after;
    }

    private void ApplyFreshQuotaAfterBenchmark(ProviderKind provider, QuotaSample sample)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!providers.TryGetValue(provider, out var state)) return;
            UpdateProviderLiveBadges(state, sample);
            RenderOverviewProvider(state, sample);
            if (state.Recording && state.Active is { } proc && !state.Stopping && !state.ManualRefreshPending)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await proc.StandardInput.WriteLineAsync("sample");
                        await proc.StandardInput.FlushAsync();
                    }
                    catch { }
                });
            }
        });
    }

    private async Task<BenchmarkRun> ExecuteSingleAttemptAsync(BenchmarkAttemptContext ctx, CancellationToken token)
    {
        var isCodex = ctx.Provider == ProviderKind.Codex;
        var taskId = ctx.CustomSpec?.TaskId ?? ctx.Template.Id;
        var runId = "aiusage-" + Guid.NewGuid().ToString("N");

        ctx.OnLivePhase?.Invoke("Midiendo cuota inicial…");
        SetBenchmarkLivePhase($"{ctx.StepTag} · midiendo cuota inicial…");
        var before = await ReadBenchmarkQuotaAsync(ctx.Provider);
        if (before is null)
            throw new InvalidOperationException($"{ctx.Provider} no devolvió la cuota de tu sesión. Revisá el inicio de sesión.");

        var start = DateTimeOffset.UtcNow;
        var execMode = ctx.Template.UsesDocker && !isCodex ? "One-shot" : "Agéntico";
        var initial = new BenchmarkCandidate(
            start, start, ctx.Provider.ToString(), before.Quota.Text("plan"), ctx.Pool,
            ctx.ModelLabel, ctx.EffortLabel, 0, null,
            BenchmarkReading.Unavailable, BenchmarkReading.Unavailable, ctx.ScopeLabel,
            SkillsLabel: ctx.SkillsLabel, SkillsHash: ctx.SkillsHash,
            CliVersion: isCodex ? null : ctx.AgyVersion, CacheNonce: ctx.CacheNonce, ExecutionMode: execMode);
        BenchmarkStore.Store(new BenchmarkRun(taskId, null, initial, null, runId, "En ejecución", ctx.BatchId));
        await Dispatcher.InvokeAsync(() =>
        {
            if (activePage == "benchmarks") RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
        });

        AppendBenchmarkLog($"--- {ctx.StepTag} ({runId}) · {ctx.SkillsLabel} ---", ctx.LogPrefix);
        ctx.OnLivePhase?.Invoke("Ejecutando en harness real…");
        SetBenchmarkLivePhase($"{ctx.StepTag} · ejecutando en harness real…");

        if (ctx.Template.UsesDocker && ctx.Template.HarborTask is { } harborTask)
        {
            var isolationScript = Collector.FindScript("benchmark_isolation.py");
            var adapterDir = Path.GetDirectoryName(isolationScript)!;
            var nonceRes = await RunBenchmarkProcessAsync(ctx.UvxPath!,
                ["--from", HarborPackage, "python", "-B", isolationScript, "--nonce", ctx.HarborTaskDir!, ctx.CacheNonce],
                captureOutput: true, TimeSpan.FromSeconds(30), token);
            if (nonceRes.ExitCode != 0)
                throw new InvalidOperationException("No se pudo aplicar el nonce anti-caché a la consigna.");

            var sharedArgs = new[]
            {
                "--from", HarborPackage, "harbor", "run", "--path", ctx.HarborTaskDir!,
                "--env", "docker", "--job-name", runId,
                "--extra-docker-compose", Path.Combine(ctx.StagedRoot, isCodex ? "sandbox-compose.json" : "offline-compose.json"),
                "--jobs-dir", BenchmarkStore.BenchmarkJobs, "--n-attempts", "1", "--n-concurrent", "1", "--max-retries", "0",
            };
            var agentArgs = isCodex
                ? new List<string>
                {
                    "--agent", "benchmark_isolation:IsolatedCodex", "--model", "openai/" + ctx.VariantId,
                    "--ak", "config=" + JsonSerializer.Serialize(new
                    {
                        model_reasoning_effort = ctx.EffortRaw is "default" or "unspecified" ? "medium" : ctx.EffortRaw,
                        approval_policy = "never",
                        sandbox_workspace_write = new { network_access = false },
                        web_search = "disabled",
                        features = new Dictionary<string, bool> { ["apps"] = false, ["in_app_browser"] = false, ["plugins"] = false, ["multi_agent"] = false, ["multi_agent_v2"] = false, ["memories"] = false },
                    }),
                    "--ak", "web_search=disabled",
                    "--ae", "CODEX_AUTH_JSON_PATH=" + ctx.CodexAuthPath!,
                }
                : new List<string>
                {
                    "--agent", "benchmark_antigravity:IsolatedAntigravity", "--model", ctx.VariantId,
                    "--skip-model-parsing-and-provider-mapping",
                    "--ak", "benchmark_task=" + harborTask,
                    "--ak", "agy_binary=" + ctx.AgyBinary!,
                    "--ak", "cache_nonce=" + ctx.CacheNonce,
                };
            if (ctx.SkillsDir is not null) { agentArgs.Add("--ak"); agentArgs.Add("skills_bundle=" + ctx.SkillsDir); }

            var exec = await RunBenchmarkProcessAsync(ctx.UvxPath!, [.. sharedArgs, .. agentArgs],
                captureOutput: false, BenchmarkAttemptTimeout, token, adapterDir, streamToLog: true,
                logPrefix: ctx.LogPrefix, onLivePhase: ctx.OnLivePhase);
            var ended = DateTimeOffset.UtcNow;
            var elapsedMs = (long)Math.Max(0, (ended - start).TotalMilliseconds);
            ctx.OnLivePhase?.Invoke("Midiendo cuota final…");
            SetBenchmarkLivePhase($"{ctx.StepTag} · midiendo cuota final…");
            var after = await ReadAfterQuotaWithRetryAsync(ctx.Provider, before, ctx.Pool, elapsedMs, 8, token);
            var concurrent = HasConcurrentLocalActivity(ctx.Provider, before.At, after?.At ?? ended);

            var measured = initial with
            {
                Ended = ended,
                DurationMs = elapsedMs,
                Short = SuiteReading(before, after, 300, ctx.Pool, concurrent),
                Week = SuiteReading(before, after, 10080, ctx.Pool, concurrent),
            };
            var grade = ReadSuiteGrade(runId, harborTask);
            BenchmarkRun finalRun;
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
                var methodLabel = isCodex ? "Terminal-Bench · Docker" : "Terminal-Bench · entrega";
                finalRun = new BenchmarkRun(taskId, grade.Passed, measured,
                    grade.Evaluation with { Method = methodLabel, TaskRef = ctx.HarborTaskRef }, runId, null, ctx.BatchId);
            }
            else
            {
                var failStatus = exec.ExitCode == 0 ? "Evaluación no disponible" : $"Error de Harbor ({exec.ExitCode})";
                finalRun = new BenchmarkRun(taskId, null, measured, null, runId, failStatus, ctx.BatchId);
            }
            BenchmarkStore.Store(finalRun);
            return finalRun;
        }
        else
        {
            // Native Harness Runner (Tier 1 built-in engineering tasks + Tier 2 Custom / Visual tasks)
            var runnerScript = Collector.FindScript("native_benchmark_runner.py");
            var adapterDir = Path.GetDirectoryName(runnerScript)!;
            var resultOut = Path.Combine(ctx.StagedRoot, $"result-{runId}.json");
            var args = new List<string>
            {
                "-B", runnerScript,
                "--provider", isCodex ? "codex" : "antigravity",
                "--binary", isCodex ? ctx.CodexBinary! : ctx.AgyBinary!,
                "--model", ctx.VariantId,
                "--effort", ctx.EffortRaw,
                "--nonce", ctx.CacheNonce,
                "--timeout", "1500",
                "--result-out", resultOut,
            };
            if (isCodex && ctx.CodexAuthPath is not null) { args.Add("--auth-json"); args.Add(ctx.CodexAuthPath); }
            if (ctx.SkillsDir is not null) { args.Add("--skills-bundle"); args.Add(ctx.SkillsDir); }
            if (ctx.Template.NativeTask is { } nativeKey)
            {
                args.Add("--task");
                args.Add(nativeKey);
            }
            else if (ctx.CustomSpec is { } custom)
            {
                var promptFile = Path.Combine(ctx.StagedRoot, $"prompt-{runId}.txt");
                File.WriteAllText(promptFile, custom.Prompt, Encoding.UTF8);
                args.Add("--custom-prompt-file");
                args.Add(promptFile);
                args.Add("--eval-mode");
                args.Add(custom.EvalMode);
                if (!string.IsNullOrWhiteSpace(custom.BaseDir)) { args.Add("--base-dir"); args.Add(custom.BaseDir); }
                if (!string.IsNullOrWhiteSpace(custom.EvalDir)) { args.Add("--eval-dir"); args.Add(custom.EvalDir); }
                if (!string.IsNullOrWhiteSpace(custom.EvalCmd)) { args.Add("--eval-cmd"); args.Add(custom.EvalCmd); }
                var artifactsDir = Path.Combine(BenchmarkStore.BenchmarkArtifacts, runId);
                args.Add("--artifacts-dir");
                args.Add(artifactsDir);
            }

            var exec = await RunBenchmarkProcessAsync("python", [.. args],
                captureOutput: false, BenchmarkAttemptTimeout, token, adapterDir, streamToLog: true,
                logPrefix: ctx.LogPrefix, onLivePhase: ctx.OnLivePhase);
            var ended = DateTimeOffset.UtcNow;
            var elapsedMs = (long)Math.Max(0, (ended - start).TotalMilliseconds);
            ctx.OnLivePhase?.Invoke("Midiendo cuota final…");
            SetBenchmarkLivePhase($"{ctx.StepTag} · midiendo cuota final…");
            var after = await ReadAfterQuotaWithRetryAsync(ctx.Provider, before, ctx.Pool, elapsedMs, 6, token);
            var concurrent = HasConcurrentLocalActivity(ctx.Provider, before.At, after?.At ?? ended);

            var measured = initial with
            {
                Ended = ended,
                DurationMs = elapsedMs,
                Short = SuiteReading(before, after, 300, ctx.Pool, concurrent),
                Week = SuiteReading(before, after, 10080, ctx.Pool, concurrent),
            };

            BenchmarkRun finalRun;
            if (File.Exists(resultOut))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(resultOut));
                var r = doc.RootElement;
                var u = r.Get("usage");
                if (u.ValueKind == JsonValueKind.Object)
                {
                    var activated = u.Rows("skills_activated").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();
                    measured = measured with
                    {
                        DurationMs = r.Count("duration_ms") ?? measured.DurationMs,
                        Calls = u.Count("calls"),
                        TokensTotal = u.Count("total_tokens"),
                        CachedTokens = u.Count("cached_input_tokens"),
                        CacheHitPct = u.Number("cache_hit_rate_pct"),
                        CliVersion = u.Text("cli_version") ?? measured.CliVersion,
                        ExecutionMode = u.Text("mode") ?? "Agéntico",
                        SkillsActivated = activated.Length > 0 ? activated : null,
                    };
                }
                var statusOk = r.Text("status") == "ok";
                bool? passed = r.Get("passed").ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
                var tPass = (int?)r.Count("tests_passed");
                var tTotal = (int?)r.Count("tests_total");
                var passedList = r.Rows("passed_tests").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();
                var failedList = r.Rows("failed_tests").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();
                var evalDetail = failedList.Length > 0
                    ? $"{r.Text("eval_summary")}\nFallaron: {string.Join(", ", failedList)}"
                    : r.Text("eval_summary") ?? r.Text("error");
                var eval = new BenchmarkEvaluation(
                    r.Text("method") ?? "Nativo",
                    tPass,
                    tTotal,
                    r.Text("task_ref"),
                    null,
                    evalDetail,
                    r.Text("artifacts_dir"),
                    r.Text("entry_file"),
                    passedList.Length > 0 ? passedList : null,
                    failedList.Length > 0 ? failedList : null);
                var runStatus = statusOk ? (passed is null ? "Revisar visual" : null) : (r.Text("error") ?? $"Error ({exec.ExitCode})");
                finalRun = new BenchmarkRun(taskId, passed, measured, eval, runId, runStatus, ctx.BatchId);
            }
            else
            {
                finalRun = new BenchmarkRun(taskId, null, measured, null, runId, $"Error de ejecución ({exec.ExitCode})", ctx.BatchId);
            }
            BenchmarkStore.Store(finalRun);
            return finalRun;
        }
    }

    private async Task<(string? CodexBinary, string? CodexAuthPath, string? AgyBinary, string? AgyVersion, string? UvxPath, string? HarborTaskDir, string? HarborTaskRef)>
        PrepareBenchmarkPrereqsAsync(bool needsCodex, bool needsAgy, TaskTemplate template, string stagedRoot, CancellationToken token)
    {
        string? codexBin = null, codexAuth = null, agyBin = null, agyVer = null, uvx = null, harborDir = null, harborRef = null;

        if (needsCodex)
        {
            var home = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (string.IsNullOrWhiteSpace(home))
                home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            codexAuth = Path.GetFullPath(Path.Combine(home, "auth.json"));
            if (!File.Exists(codexAuth))
                throw new InvalidOperationException("Falta el inicio de sesión de Codex en ~/.codex/auth.json.");
            if (!template.UsesDocker)
            {
                codexBin = await Collector.GetCodexPathAsync();
                if (string.IsNullOrWhiteSpace(codexBin) || !File.Exists(codexBin))
                    throw new InvalidOperationException("No se encontró codex.exe instalado en el sistema.");
            }
        }

        if (needsAgy)
        {
            agyBin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", "agy.exe");
            if (!File.Exists(agyBin))
                throw new InvalidOperationException("No se encontró la instalación local de Antigravity CLI (agy.exe).");
            var ver = await RunBenchmarkProcessAsync(agyBin, ["--version"], captureOutput: true, TimeSpan.FromSeconds(15), token);
            agyVer = ver.Output.Trim();
            if (ver.ExitCode != 0 || !BenchmarkStore.IsSupportedAgyVersion(agyVer))
                throw new InvalidOperationException($"Se requiere Antigravity CLI >= 1.5.19 (detectado: {agyVer}).");
        }

        if (template.UsesDocker && template.HarborTask is { } harborTask)
        {
            SetBenchmarkLivePhase("Verificando Docker Desktop y Harbor 0.27.0…");
            var docker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "resources", "bin", "docker.exe");
            if (!File.Exists(docker))
                throw new InvalidOperationException("Las tareas Terminal-Bench 4.1 requieren Docker Desktop. Usá una tarea [Nativo] o [Personalizado] para correr sin Docker.");
            var dockerInfo = await RunBenchmarkProcessAsync(docker, ["--context", "desktop-linux", "info", "--format", "{{.OSType}}"],
                captureOutput: true, TimeSpan.FromSeconds(15), token);
            if (dockerInfo.ExitCode != 0 || dockerInfo.Output.Trim() != "linux")
                throw new InvalidOperationException("Abrí Docker Desktop en modo Linux para tareas Terminal-Bench (o elegí una tarea [Nativo] sin Docker).");

            uvx = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "uvx.exe");
            if (!File.Exists(uvx)) uvx = "uvx.exe";
            var isolationScript = Collector.FindScript("benchmark_isolation.py");
            harborDir = Path.Combine(stagedRoot, harborTask);
            SetBenchmarkLivePhase("Preparando tarea oficial de Terminal-Bench 4.1…");
            var prepared = await RunBenchmarkProcessAsync(uvx, ["--from", HarborPackage, "python", "-B", isolationScript, harborTask, harborDir],
                captureOutput: true, TimeSpan.FromMinutes(3), token);
            if (prepared.ExitCode != 0 || !Regex.IsMatch(prepared.Output.Trim(), "^sha256:[a-f0-9]{64}$"))
                throw new InvalidOperationException("No se pudo preparar la tarea oficial de Terminal-Bench.");
            harborRef = prepared.Output.Trim();
        }

        return (codexBin, codexAuth, agyBin, agyVer, uvx, harborDir, harborRef);
    }

    private async void RunBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        var provider = Current.Kind;
        if (benchmarkSuiteRunning ||
            BenchmarkTaskPicker.SelectedItem is not TaskTemplate template ||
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

        CustomBenchmarkSpec? customSpec = null;
        if (template.IsCustom)
        {
            try { customSpec = ReadCustomBenchmarkSpec(); }
            catch (InvalidOperationException ex) { BenchmarkRunStatus.Text = ex.Message; return; }
        }

        var codex = provider == ProviderKind.Codex;
        var pool = codex ? "codex" : model.Pool ?? "gemini";
        var repetitions = BenchmarkRepetitions.SelectedIndex + 1;

        var schedule = new List<(int Rep, bool UseSkill)>();
        for (var rep = 1; rep <= repetitions; rep++)
        {
            if (skillMode == 0) schedule.Add((rep, false));
            else if (skillMode == 1) schedule.Add((rep, true));
            else { schedule.Add((rep, false)); schedule.Add((rep, true)); }
        }

        stopBenchmarkSuite = false;
        benchmarkCancelCts?.Dispose();
        benchmarkCancelCts = new CancellationTokenSource();
        var suiteToken = benchmarkCancelCts.Token;

        ClearBenchmarkLog();
        SetBenchmarkRunnerState(true);
        StartBenchmarkClock(inVersus: false, $"Preparando {provider} · {model.Label}…");
        var stagedRoot = Path.Combine(Path.GetTempPath(), "aiusage-benchmark-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagedRoot);
        try
        {
            AppendBenchmarkLog($"Iniciando suite · {provider} · {customSpec?.TaskId ?? template.Id} · {model.Label} ({variant.Label}) · {schedule.Count} corridas");
            var prereqs = await PrepareBenchmarkPrereqsAsync(codex, !codex, template, stagedRoot, suiteToken);

            string? stagedSkillsDir = null, stagedSkillsLabel = null, stagedSkillsHash = null;
            if (selectedSkills.Length > 0)
            {
                var staged = BenchmarkStore.StageSkillsBundle(selectedSkills, Path.Combine(stagedRoot, "skills-bundle"), benchmarkSkillItems.Select(i => i.Skill).ToArray());
                stagedSkillsLabel = staged.SkillsLabel;
                stagedSkillsHash = staged.SkillsHash;
                stagedSkillsDir = staged.BundleDir;
                AppendBenchmarkLog($"Pack de skills ({selectedSkills.Length}): {stagedSkillsLabel} (#{stagedSkillsHash})");
            }

            var completed = 0;
            for (var step = 0; step < schedule.Count && !stopBenchmarkSuite && !suiteToken.IsCancellationRequested; step++)
            {
                var (rep, useSkill) = schedule[step];
                var stepTag = $"Intento {step + 1}/{schedule.Count}" + (skillMode == 2 ? (useSkill ? " · Con skills" : " · Sin skills") : "");
                var nonce = $"bm-{Guid.NewGuid().ToString("N")[..12]}-r{rep}";
                var ctx = new BenchmarkAttemptContext(
                    provider, pool, model.Label, variant.Id, variant.Label, variant.Variant, "Suite",
                    template, customSpec,
                    useSkill ? stagedSkillsDir : null,
                    useSkill ? stagedSkillsLabel ?? "Con skills" : "Sin skills",
                    useSkill ? stagedSkillsHash : null,
                    nonce, stepTag, stagedRoot,
                    prereqs.HarborTaskDir, prereqs.HarborTaskRef, prereqs.UvxPath,
                    prereqs.CodexBinary, prereqs.CodexAuthPath, prereqs.AgyBinary, prereqs.AgyVersion);

                var finalRun = await ExecuteSingleAttemptAsync(ctx, suiteToken);
                if (finalRun.Passed.HasValue || finalRun.Evaluation?.ArtifactsDir is not null) completed++;
                var outcomeText = finalRun.Passed switch { true => "PASÓ", false => "FALLÓ", _ => finalRun.RunStatus ?? "VISUAL" };
                var scoreText = finalRun.Evaluation is { Completed: { } c, Total: > 0 } ? $" ({c}/{finalRun.Evaluation.Total})" : "";
                AppendBenchmarkLog($"Resultado {stepTag}: {outcomeText}{scoreText} · 5 h {ReadingLabel(finalRun.Attempt.Short)} · sem {ReadingLabel(finalRun.Attempt.Week)}");
                if (activePage == "benchmarks") RenderBenchmarks();
            }

            StopBenchmarkClock();
            BenchmarkRunStatus.Text = stopBenchmarkSuite
                ? $"Serie detenida. {completed} de {schedule.Count} corridas guardadas."
                : $"{completed} de {schedule.Count} {(completed == 1 ? "corrida completada y guardada" : "corridas completadas y guardadas")}.";
        }
        catch (OperationCanceledException)
        {
            StopBenchmarkClock();
            AppendBenchmarkLog("Ejecución cancelada por el usuario o por tiempo límite.");
            BenchmarkRunStatus.Text = "Intento cancelado. Los intentos previos ya quedaron guardados.";
        }
        catch (InvalidOperationException error)
        {
            StopBenchmarkClock();
            AppendBenchmarkLog("Error: " + error.Message);
            BenchmarkRunStatus.Text = error.Message;
        }
        catch (Win32Exception error)
        {
            StopBenchmarkClock();
            AppendBenchmarkLog("Error al iniciar subproceso: " + error.Message);
            BenchmarkRunStatus.Text = $"No se pudo iniciar el subproceso ({error.Message}). Verificá Python / CLI instalado.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            StopBenchmarkClock();
            AppendBenchmarkLog("Error de E/S: " + error.Message);
            BenchmarkRunStatus.Text = $"La serie se interrumpió: {error.Message}";
        }
        finally
        {
            StopBenchmarkClock();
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
        ActProvCodexBtn.IsEnabled = ActProvAgBtn.IsEnabled = BmProvCodexBtn.IsEnabled = BmProvAgBtn.IsEnabled = BenchmarkReload.IsEnabled = !running;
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
        bool streamToLog = false,
        string? logPrefix = null,
        Action<string>? onLivePhase = null)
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
                if (streamToLog) AppendBenchmarkLog(line, logPrefix, onLivePhase);
            }
        }, token);
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (streamToLog || !captureOutput) AppendBenchmarkLog("[stderr] " + line, logPrefix);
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
            before.AccountScope != after.AccountScope || before.At >= after.At)
            return BenchmarkReading.Unavailable;
        if (before.AccountScope is null)
            return new BenchmarkReading("unverified", null, before.At, after.At, null);
        var oldWindow = before.Window(minutes, pool);
        var newWindow = after.Window(minutes, pool);
        if (oldWindow.Number("usedPercent") is not { } oldUsed || newWindow.Number("usedPercent") is not { } newUsed)
            return BenchmarkReading.Unavailable;
        var reset = oldWindow.Date("resetsAt");
        var nextReset = newWindow.Date("resetsAt");
        var oldPlan = before.Quota.Text("plan");
        var newPlan = after.Quota.Text("plan");
        if (reset is null || nextReset is null || oldPlan != newPlan || newUsed < oldUsed)
            return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
        var resetDrift = nextReset.Value - reset.Value;
        var freshWindowStart = oldUsed == 0
            && nextReset > after.At
            && (reset.Value.Year <= 1971
                || (resetDrift >= TimeSpan.Zero && resetDrift <= (after.At - before.At) + TimeSpan.FromMinutes(2)));
        if (!freshWindowStart && (reset <= after.At || resetDrift.Duration() > TimeSpan.FromSeconds(2)))
            return new BenchmarkReading("discontinuity", null, before.At, after.At, reset);
        var status = concurrentLocal ? "shared" : "observed";
        return new BenchmarkReading(status, newUsed - oldUsed, before.At, after.At, freshWindowStart ? nextReset : reset);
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
                var (ctrfPassed, ctrfTotal, ctrfDetail) = BenchmarkStore.ReadHarborCtrfSummary(directory);
                if (ctrfTotal is > 0 || ctrfDetail is not null)
                {
                    evaluation = evaluation with
                    {
                        Completed = ctrfPassed ?? evaluation.Completed,
                        Total = ctrfTotal ?? evaluation.Total,
                        Detail = ctrfDetail ?? evaluation.Detail,
                    };
                }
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

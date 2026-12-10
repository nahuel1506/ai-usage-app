using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private sealed record BenchmarkRunRow(
        string Date,
        string Provider,
        string Source,
        string Task,
        string Setup,
        string Skills,
        string? SkillsHint,
        string Result,
        string? ResultHint,
        string Short,
        string Week,
        string ApiCost,
        string Duration,
        BenchmarkRun Raw);

    private BenchmarkCandidate? benchmarkCandidate;
    private (string? Account, string? Plan) captureScope;

    private string? CurrentBenchmarkPlan(ProviderKind provider, string pool)
    {
        var state = providers[provider];
        if (state.LatestSample is not { } sample || sample.AccountScope != state.AccountScope) return null;
        return BenchmarkCandidate.ObservedPlan(sample, provider, pool);
    }

    private bool IsCurrentBenchmark(BenchmarkRun run) =>
        ProviderKindExtensions.TryParseName(run.Attempt.Provider, out var provider)
        && run.BelongsTo(providers[provider].AccountScope)
        && run.MatchesPlan(CurrentBenchmarkPlan(provider, run.Attempt.Pool));

    private string BenchmarkSource(BenchmarkRun run) => run.Origin switch
    {
        BenchmarkRun.Imported => "Importada",
        BenchmarkRun.Capture => run.Attempt.Scope == "Chat" ? "Chat guardado" : "Prompt guardado",
        BenchmarkRun.Suite when !run.BelongsTo(run.AccountKey) => "Sin verificar",
        BenchmarkRun.Suite when ProviderKindExtensions.TryParseName(run.Attempt.Provider, out var kind)
            && providers[kind].AccountScope is { } scope => run.BelongsTo(scope) ? "Local" : "Otra cuenta",
        _ => "Sin verificar"
    };
    private ProviderKind? benchmarkPageProvider;
    private BenchmarkEvaluation? harborEvaluation;
    private bool updatingBenchmarkFilters;
    private bool bmDetailOpen;
    private bool suppressBmSelection;
    private BenchmarkRun? lastOpenedBmRun;
    private string recentRunsScope = "all"; // "all" | "task"
    private readonly PaginatorState bmRunsPager = new(15);
    private readonly PaginatorState bmDeltaPager = new(10);

    private void SelectBenchmarkTask(object sender, SelectionChangedEventArgs e)
    {
        if (updatingBenchmarkFilters) return;
        UpdateBenchmarkTaskDetails();
        SaveBenchmarkPreferences();
        if (IsLoaded && recentRunsScope == "task")
            RenderBenchmarks();
    }

    private void UpdateBenchmarkTaskDetails()
    {
        if (RunUi.BenchmarkTaskHint is null || RunUi.BenchmarkSourceButton is null || RunUi.BenchmarkCustomPanel is null) return;
        var task = RunUi.BenchmarkTaskPicker.SelectedItem as TaskTemplate;
        RunUi.BenchmarkTaskHint.Text = task?.Checks ?? "";
        RunUi.BenchmarkTaskHistory.Text = task?.EmpiricalSummary ?? "";
        RunUi.BenchmarkTaskHistory.Visibility = VisibleWhen(!string.IsNullOrWhiteSpace(task?.EmpiricalSummary));
        RunUi.BenchmarkCustomPanel.Visibility = task?.IsCustom == true ? Visibility.Visible : Visibility.Collapsed;
        RunUi.BenchmarkSourceButton.Visibility = !string.IsNullOrWhiteSpace(task?.Source) ? Visibility.Visible : Visibility.Collapsed;
        UpdateBenchmarkControls();
    }

    private void OpenBenchmarkTaskSource(object sender, RoutedEventArgs e)
    {
        if (RunUi.BenchmarkTaskPicker.SelectedItem is not TaskTemplate task
            || !Uri.TryCreate(task.Source, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            RunUi.BenchmarkSetupError.Visibility = Visibility.Visible;
            RunUi.BenchmarkSetupError.Text = "No se pudo abrir la fuente en el navegador.";
        }
    }

    private void SelectCustomEvalMode(object sender, SelectionChangedEventArgs e)
    {
        if (RunUi.CustomEvalAutoPanel is null) return;
        RunUi.CustomEvalAutoPanel.Visibility = RunUi.CustomEvalModePicker.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BrowseCustomBaseDir(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Elegí un proyecto para el Laboratorio" };
        if (dialog.ShowDialog(this) != true || benchmarkSuiteRunning) return;
        var slotEntries = ConfiguredVersusSlotEntries();
        var schedule = VersusEngine.BuildSchedule(slotEntries.Select(e => (e.Option, e.Slot.SkillMode)).ToArray(), 1);
        var eval = RunUi.CustomEvalModePicker.SelectedIndex == 0;
        var hidden = eval ? RunUi.CustomEvalDirBox.Text.Trim() : "";
        var command = eval ? RunUi.CustomEvalCmdBox.Text.Trim() : "";
        var spec = new LabSpec
        {
            Name = RunUi.CustomTaskIdBox.Text.Trim(),
            Source = dialog.FolderName,
            Prompt = RunUi.CustomPromptBox.Text.Trim(),
            Tests = hidden.Length == 0 ? command : "",
            HiddenDir = hidden,
            HiddenTests = hidden.Length > 0 ? command : "",
            Candidates = schedule.Select(t => new LabCandidate(
                t.Option.Provider == ProviderKind.ClaudeCode ? "Claude" : t.Option.Provider.ToString(),
                t.Option.VariantId!, t.Option.EffortRaw, t.Option.QuotaPool,
                t.WithSkills && t.Slot >= 0 && t.Slot < slotEntries.Length ? slotEntries[t.Slot].Slot.SkillPaths.ToArray() : [])).ToArray(),
        };
        labEditor.ImportProject(spec);
        BenchmarksUi.BenchmarksTabControl.SelectedItem = BenchmarksUi.BmLabTab;
    }

    private void BrowseCustomEvalDir(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Elegí la carpeta con los tests ocultos (se inyectan al terminar el agente)" };
        if (dialog.ShowDialog(this) == true) RunUi.CustomEvalDirBox.Text = dialog.FolderName;
    }

    private CustomBenchmarkSpec ReadCustomBenchmarkSpec()
    {
        var rawId = (RunUi.CustomTaskIdBox?.Text ?? "").Trim();
        var cleanId = System.Text.RegularExpressions.Regex.Replace(rawId.ToLowerInvariant(), @"[^a-z0-9._-]", "-").Trim('-');
        if (string.IsNullOrWhiteSpace(cleanId)) cleanId = $"custom-{DateTime.Now:MMdd-HHmm}";
        var prompt = (RunUi.CustomPromptBox?.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(prompt))
            throw new InvalidOperationException("Escribí la consigna de la prueba personalizada.");
        var evalMode = RunUi.CustomEvalModePicker?.SelectedIndex == 1 ? "visual" : "auto";
        var evalDir = (RunUi.CustomEvalDirBox?.Text ?? "").Trim();
        var evalCmd = (RunUi.CustomEvalCmdBox?.Text ?? "").Trim();
        return new CustomBenchmarkSpec(
            $"custom/{cleanId}",
            prompt,
            evalMode,
            string.IsNullOrWhiteSpace(evalDir) ? null : evalDir,
            string.IsNullOrWhiteSpace(evalCmd) ? null : evalCmd);
    }

    private void ReportArtifactError(string message)
    {
        var status = BenchmarksUi.BmJournalTab.IsSelected ? BenchmarksUi.Journal.ErrorNotice : ResultsUi.BenchmarkStatus;
        status.Text = message;
        status.Visibility = Visibility.Visible;
    }

    private void OpenBenchmarkArtifact(string? artifactsDir, string? entryFile)
    {
        if (string.IsNullOrWhiteSpace(artifactsDir) || !Directory.Exists(artifactsDir))
        {
            ReportArtifactError("Este intento no tiene artefactos guardados en disco.");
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
            ReportArtifactError($"No se pudo abrir {artifactsDir}.");
        }
    }

    private void GradeBenchmarkRun(BenchmarkRun run, bool passed)
    {
        if (BenchmarkStore.UpdateVerdict(run, passed))
        {
            RenderBenchmarkWorkspace();
            ResultsUi.BenchmarkStatus.Text = passed ? "Intento marcado como Pasó." : "Intento marcado como Falló.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
    }

    private void SelectManualBenchmarkTask(object sender, SelectionChangedEventArgs e)
    {
        var template = RunUi.BenchmarkManualTaskPicker.SelectedItem as TaskTemplate;
        RunUi.BenchmarkCopy.IsEnabled = template is not null;
        if (template is not null) RunUi.BenchmarkTaskId.Text = template.Id;
        ResetBenchmarkEvaluation();
    }

    private void CopyBenchmarkTask(object sender, RoutedEventArgs e)
    {
        if (RunUi.BenchmarkManualTaskPicker.SelectedItem is not TaskTemplate task) return;
        try
        {
            Clipboard.SetText(task.Source);
            RunUi.BenchmarkAssessment.Text = "Enlace copiado. La fuente incluye el entorno y la consigna original.";
        }
        catch (ExternalException)
        {
            RunUi.BenchmarkAssessment.Text = "El portapapeles está ocupado. Probá copiar de nuevo.";
        }
    }

    private void ResetBenchmarkEvaluation()
    {
        harborEvaluation = null;
        RunUi.BenchmarkOutcome.IsEnabled = true;
        RunUi.BenchmarkOutcome.SelectedIndex = -1;
        RunUi.BenchmarkCriteriaPassed.Clear();
        RunUi.BenchmarkCriteriaTotal.Clear();
        RunUi.BenchmarkManualSkills?.Clear();
        RunUi.BenchmarkAssessment.Text = "";
        RunUi.BenchmarkImport.IsEnabled = benchmarkCandidate is not null &&
            RunUi.BenchmarkManualTaskPicker.SelectedItem is TaskTemplate { HarborTask: not null };
    }

    private void ImportBenchmarkResult(object sender, RoutedEventArgs e)
    {
        if (benchmarkCandidate is null ||
            RunUi.BenchmarkManualTaskPicker.SelectedItem is not TaskTemplate { HarborTask: { } task } template) return;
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
            var (evaluation, passed) = BenchmarkExecutionService.ReadHarborResult(result.RootElement, task);
            RunUi.BenchmarkTaskId.Text = template.Id;
            harborEvaluation = evaluation;
            RunUi.BenchmarkOutcome.SelectedIndex = passed ? 0 : 1;
            RunUi.BenchmarkOutcome.IsEnabled = false;
            RunUi.BenchmarkAssessment.Text = $"Confirmá que el resultado de Harbor corresponde a esta ejecución y al entorno {AppConfig.Current.Benchmarks.HarborTerminalBenchVersion}.";
        }
        catch (InvalidDataException error)
        {
            RunUi.BenchmarkAssessment.Text = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            RunUi.BenchmarkAssessment.Text = "No se pudo leer el resultado de Harbor.";
        }
    }

    private void UseBenchmarkPrompt(object sender, RoutedEventArgs e)
    {
        if (ActiveModalTurnForBenchmark() is { } turn && turn.Text("kind") == "question")
        {
            var pool = activeModalPrompt?.Pool ?? SelectedChatQuotaPool();
            CloseInteractionDetail(sender, e);
            CaptureBenchmark([turn], "Prompt", pool);
        }
    }

    private void UseBenchmarkChat(object sender, RoutedEventArgs e)
    {
        CloseInteractionDetail(sender, e);
        var detail = Current.CurrentInteractions;
        if (ActiveSessionOption(Current) is not { } session || Current.PendingSession is not null ||
            session.Reference != detail.Text("selectedSession")) return;
        CaptureBenchmark(detail.Rows("turns").ToArray(), "Chat", SelectedChatQuotaPool());
    }

    private void CaptureBenchmark(JsonElement[] turns, string scope, string? pool)
    {
        var candidate = BenchmarkExecutionService.BuildCapturedCandidate(turns, scope, Current.Kind, pool);
        if (candidate is null)
        {
            benchmarkCandidate = null;
            SelectPage("benchmarks");
            ShowBenchmarkReceipt(Current.Kind == ProviderKind.Antigravity
                ? "Para guardar el intento, elegí un grupo de cuota con al menos un prompt y todos sus turnos cerrados."
                : "Para guardar el intento, el chat necesita al menos un prompt y todos los turnos cerrados.");
            return;
        }
        benchmarkCandidate = candidate;
        captureScope = (BenchmarkRun.LocalKey(Current.AccountScope), CurrentBenchmarkPlan(Current.Kind, candidate.Pool));
        RunUi.BenchmarkManualTaskPicker.SelectedIndex = -1;
        RunUi.BenchmarkTaskId.Clear();
        ResetBenchmarkEvaluation();
        SelectPage("benchmarks");
        BenchmarksUi.BenchmarksTabControl.SelectedItem = BenchmarksUi.BmRunTab;
        RunUi.ShowPreparation();
        _ = Dispatcher.InvokeAsync(RunUi.BenchmarkCapture.BringIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ShowBenchmarkReceipt(string message)
    {
        ResetResultFilters(imported: false);
        ResultsUi.AnalysisTabs.SelectedItem = ResultsUi.BenchmarkRunsTab;
        BenchmarksUi.BenchmarksTabControl.SelectedItem = BenchmarksUi.BmResultsTab;
        ResultsUi.BenchmarkStatus.Text = message;
        ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        _ = Dispatcher.InvokeAsync(ResultsUi.BenchmarkStatus.BringIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SaveBenchmark(object sender, RoutedEventArgs e)
    {
        if (benchmarkCandidate is not { } attempt || attempt.Provider != Current.Kind.ToString()) return;
        if (captureScope != (BenchmarkRun.LocalKey(Current.AccountScope), CurrentBenchmarkPlan(Current.Kind, attempt.Pool)))
        {
            RunUi.BenchmarkAssessment.Text = "Cambió la cuenta o el plan. Volvé a elegir el chat o prompt.";
            return;
        }
        var task = RunUi.BenchmarkTaskId.Text.Trim();
        if (task.Length == 0 || RunUi.BenchmarkOutcome.SelectedIndex < 0)
        {
            RunUi.BenchmarkAssessment.Text = "Ingresá un ID de tarea con versión y elegí el resultado.";
            return;
        }
        bool? passed = RunUi.BenchmarkOutcome.SelectedIndex switch { 0 => true, 1 => false, _ => null };
        var completedText = RunUi.BenchmarkCriteriaPassed.Text.Trim();
        var totalText = RunUi.BenchmarkCriteriaTotal.Text.Trim();
        var evaluation = harborEvaluation;
        if (evaluation is not null &&
            (RunUi.BenchmarkManualTaskPicker.SelectedItem is not TaskTemplate template || template.Id != task))
        {
            RunUi.BenchmarkAssessment.Text = "El ID del intento debe coincidir con el resultado importado.";
            return;
        }
        if (completedText.Length > 0 || totalText.Length > 0)
        {
            if (!int.TryParse(completedText, out var completed) || !int.TryParse(totalText, out var total) ||
                total <= 0 || completed < 0 || completed > total)
            {
                RunUi.BenchmarkAssessment.Text = "Ingresá criterios cumplidos y total. El cumplido debe estar entre cero y el total.";
                return;
            }
            var officialCriteria = BenchmarkCatalog.Tasks.FirstOrDefault(candidate => candidate.Id == task)?.Criteria;
            if (officialCriteria.HasValue && total != officialCriteria)
            {
                RunUi.BenchmarkAssessment.Text = $"La rúbrica publicada para esta tarea tiene {officialCriteria} criterios.";
                return;
            }
            if (task.StartsWith("swe-atlas-qna-aa@", StringComparison.Ordinal) && passed == true && completed != total)
            {
                RunUi.BenchmarkAssessment.Text = "SWE-Atlas requiere cumplir todos los criterios para aprobar.";
                return;
            }
            evaluation = evaluation is null ? new BenchmarkEvaluation("Rúbrica manual", completed, total, null, null)
                : evaluation with { Completed = completed, Total = total };
        }
        var manualSkills = RunUi.BenchmarkManualSkills?.Text.Trim();
        var taggedAttempt = attempt with
        {
            SkillsLabel = string.IsNullOrWhiteSpace(manualSkills) ? "Sin skills" : manualSkills,
        };
        try
        {
            BenchmarkStore.Store(new BenchmarkRun(task, passed, taggedAttempt, evaluation,
                Origin: BenchmarkRun.Capture, AccountKey: captureScope.Account));
            benchmarkCandidate = null;
            RenderBenchmarkWorkspace();
            ShowBenchmarkReceipt($"Intento guardado · {task}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            RunUi.BenchmarkAssessment.Text = "No se pudo guardar el registro local. El intento sigue seleccionado.";
        }
    }
}

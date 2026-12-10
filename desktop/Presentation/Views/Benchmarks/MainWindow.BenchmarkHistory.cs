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
using QuotaLab.Presentation.Views.Benchmarks;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private bool ShowingImportedResults => ResultsUi.BmResultSource.SelectedIndex == 1;
    private string? localResultAxis;
    private IReadOnlyDictionary<string, BenchmarkApiCost>? ResultApiCosts => ShowingImportedResults ? null : benchmarkApiCosts;

    private QuotaAvailability ResultWindows(BenchmarkRun run) => run.Origin == BenchmarkRun.Imported
        ? new(HasReading(run.Attempt.Short), HasReading(run.Attempt.Week))
        : BenchmarkWindows(run.Attempt);

    private QuotaAvailability ResultWindows(BenchmarkRun[] runs) => ShowingImportedResults
        ? CombineWindows(runs.Select(ResultWindows))
        : BenchmarkWindows(runs);

    private void ResetResultFilters(bool imported)
    {
        resultBatchIds = [];
        comparisonKeys.Clear();
        EndBenchmarkComparison();
        lbDetailOpen = bmDetailOpen = false;
        selectedLeaderboardKey = highlightedLeaderboardSeries = null;
        excludedLeaderboardModels.Clear();
        excludedLeaderboardEfforts.Clear();
        bmLeaderboardPager.Reset();
        bmRunsPager.Reset();
        bmDeltaPager.Reset();
        recentRunsScope = "all";
        if (imported)
        {
            localResultAxis ??= benchmarkAxisMode;
            benchmarkAxisMode = lastBenchmarkQuotaWindow;
        }
        else if (localResultAxis is { } savedAxis)
        {
            benchmarkAxisMode = savedAxis;
            localResultAxis = null;
        }
        updatingBenchmarkFilters = true;
        try
        {
            ResultsUi.BmResultSource.SelectedIndex = imported ? 1 : 0;
            ResultsUi.BenchmarkFilterSkill.SelectedIndex = 0;
            ResultsUi.BenchmarkFilterMinRuns.SelectedIndex = 0;
            ResultsUi.BenchmarkFilterTask.SelectedIndex = 0;
        }
        finally { updatingBenchmarkFilters = false; }
    }

    private void FilterBenchmarks(object sender, SelectionChangedEventArgs e)
    {
        if (updatingBenchmarkFilters || ResultsUi.BenchmarkLeaderboardGrid is null) return;
        if (ReferenceEquals(sender, ResultsUi.BmResultSource))
        {
            ResetResultFilters(ShowingImportedResults);
            RenderBenchmarks();
            return;
        }
        if (ReferenceEquals(sender, ResultsUi.BenchmarkFilterTask)) resultBatchIds = [];
        bmLeaderboardPager.Reset();
        bmRunsPager.Reset();
        bmDeltaPager.Reset();
        lbDetailOpen = false;
        bmDetailOpen = false;
        if (!ShowingImportedResults) SaveBenchmarkPreferences();
        RenderBenchmarks();
    }

    private void JumpToBenchmarkRunTab(object sender, RoutedEventArgs e)
    {
        OpenBenchmarkLibrary();
    }

    private void SelectRecentRunsScope(object sender, RoutedEventArgs e)
    {
        var next = (string)((Button)sender).Tag;
        if (next == recentRunsScope) return;
        recentRunsScope = next;
        bmRunsPager.Reset();
        bmDetailOpen = false;
        UpdateRecentScopeButtons();
        RenderBenchmarks();
    }

    private void UpdateRecentScopeButtons()
    {
        if (ResultsUi.BmRecentScopeTaskBtn is null || ResultsUi.BmRecentScopeAllBtn is null) return;
        Ui.ApplySegmentedSelection(recentRunsScope, ResultsUi.BmRecentScopeTaskBtn, ResultsUi.BmRecentScopeAllBtn);
    }

    private void DeleteSelectedBenchmarkRun(object sender, RoutedEventArgs e)
    {
        if (ResultsUi.BenchmarkRunsGrid.SelectedItem is not BenchmarkRunRow row)
        {
            ResultsUi.BenchmarkStatus.Text = "Seleccioná un intento en la tabla para eliminarlo.";
            return;
        }
        DeleteBenchmarkRun(row.Raw, row.Task, row.Setup, row.Date);
    }

    private void DeleteBenchmarkRun(BenchmarkRun target, string taskLabel, string setupLabel, string dateLabel)
    {
        if (target.RunStatus == BenchmarkRun.Running)
        {
            ResultsUi.BenchmarkStatus.Text = "Esperá a que termine el intento para eliminarlo.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
            return;
        }
        var confirm = MessageBox.Show(this,
            $"¿Eliminar el intento '{taskLabel}' ({setupLabel} · {dateLabel}) del registro local?",
            "Eliminar intento de benchmark", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            if (BenchmarkStore.Delete(target))
            {
                RenderBenchmarkWorkspace();
                ResultsUi.BenchmarkStatus.Text = "Intento eliminado del registro local.";
                ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ResultsUi.BenchmarkStatus.Text = "No se pudo eliminar el registro.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
    }

    // The complete ranking already applies source, batch, task and comparison filters, before pagination.
    internal BenchmarkRun[] VisibleResultRuns() => lastLeaderboardEntries.SelectMany(entry => entry.Runs).ToArray();

    private void ExportBenchmarksCsv(object sender, RoutedEventArgs e)
    {
        try
        {
            var rows = VisibleResultRuns();
            if (rows.Length == 0)
            {
                ResultsUi.BenchmarkStatus.Text = "No hay intentos visibles para exportar.";
                ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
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
            ResultsUi.BenchmarkStatus.Text = $"Exportados {Number(rows.Length)} intentos a {Path.GetFileName(dialog.FileName)}.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            ResultsUi.BenchmarkStatus.Text = error is InvalidDataException ? error.Message : "No se pudo exportar el archivo CSV.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
    }

    private void ExportBenchmarksJson(object sender, RoutedEventArgs e)
    {
        try
        {
            var rows = VisibleResultRuns().Where(run => run.RunStatus != BenchmarkRun.Running).ToArray();
            if (rows.Length == 0)
            {
                ResultsUi.BenchmarkStatus.Text = "No hay corridas terminadas para exportar con estos filtros.";
                ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
                return;
            }
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Exportar JSON detallado · Puede incluir nombres y texto privado",
                Filter = "JSON detallado de benchmarks (*.json)|*.json",
                FileName = $"benchmarks-detallado-{DateTime.Now:yyyyMMdd-HHmm}.json",
            };
            if (dialog.ShowDialog(this) != true) return;
            BenchmarkStore.ExportAnonymizedJson(rows, dialog.FileName);
            ResultsUi.BenchmarkStatus.Text = $"Se guardaron {Number(rows.Length)} corridas en {Path.GetFileName(dialog.FileName)}. Para compartir, usá Comunidad.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            ResultsUi.BenchmarkStatus.Text = error is InvalidDataException ? error.Message : "No se pudo exportar el archivo JSON detallado.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
    }

    private void ImportBenchmarksJson(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning)
        {
            ResultsUi.BenchmarkStatus.Text = "Esperá a que termine el benchmark actual antes de importar corridas.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
            return;
        }
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Importar JSON detallado de benchmarks",
            Filter = "JSON detallado de benchmarks (*.json)|*.json",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var summary = BenchmarkStore.ImportAnonymizedJson(dialog.FileName);
            if (summary.Imported > 0) ResetResultFilters(imported: true);
            RenderBenchmarkWorkspace();
            var parts = new List<string> { $"Se importaron {Number(summary.Imported)} corridas nuevas" };
            if (summary.Duplicates > 0) parts.Add($"{Number(summary.Duplicates)} duplicadas omitidas");
            if (summary.Invalid > 0) parts.Add($"{Number(summary.Invalid)} inválidas ignoradas");
            ResultsUi.BenchmarkStatus.Text = string.Join(" · ", parts) + ".";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
        catch (InvalidDataException error)
        {
            ResultsUi.BenchmarkStatus.Text = error.Message;
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ResultsUi.BenchmarkStatus.Text = "No se pudo importar el archivo JSON de benchmarks.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
    }

    private void ResetClearedBenchmarkResults()
    {
        resultBatchIds = lastSuiteBatchIds = [];
        selectedVersusBatchId = null;
        comparisonKeys.Clear();
        lbDetailOpen = bmDetailOpen = false;
        EndBenchmarkComparison();
        benchmarkDoneCount = benchmarkFailedCount = benchmarkPassedCount = benchmarkTotalPlanned = 0;
        RunUi.BenchmarkFinishedButton.Visibility = Visibility.Collapsed;
        RunUi.BenchmarkRunStatus.Text = "";
        RunUi.BenchmarkLiveLog.IsExpanded = false;
        ResultsUi.BenchmarkStatus.Visibility = Visibility.Collapsed;
        ClearBenchmarkLog();
    }

    private BenchmarkRun[] ResultBatchScope(BenchmarkRun[] all)
    {
        if (resultBatchIds.Length == 0) return all;
        return VersusEngine.CollectRaces(all).Where(batch => resultBatchIds.Contains(batch.BatchId))
            .SelectMany(batch => batch.Runs).ToArray();
    }

    private BenchmarkRun[] GetFilteredBenchmarkRuns(IReadOnlyList<BenchmarkRun> all) =>
        BenchmarkExecutionService.FilterRuns(
            all,
            ResultsUi.BenchmarkFilterTask?.SelectedItem as string,
            ResultsUi.BenchmarkFilterSkill?.SelectedIndex ?? 0);

    private void RenderBenchmarks()
    {
        if (BenchmarksPanel.Visibility != Visibility.Visible) return;
        var provider = Current.Kind;
        BenchmarkRun[] local, imported;
        try { (local, imported) = BenchmarkStore.ReadResultScopes(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            estimateHistory = [];
            estimateByTask = null;
            lastLeaderboardEntries = [];
            if (BenchmarksUi.BmLibraryTab.IsSelected) BenchmarksUi.Library.ShowNotice("No se pudo leer el historial local de benchmarks.");
            if (BenchmarksUi.BmJournalTab.IsSelected) RenderExperimentJournal([], "No se pudo leer el historial de pruebas.");
            ResultsUi.BenchmarkStatus.Text = "No se pudo leer el registro local de benchmarks.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
            return;
        }

        if (!ReferenceEquals(estimateHistory, local))
        {
            estimateHistory = local;
            estimateByTask = null;
        }
        var isResultsTab = ReferenceEquals(BenchmarksUi.BenchmarksTabControl?.SelectedItem, BenchmarksUi.BmResultsTab);
        if (ShowingImportedResults && (!isResultsTab || imported.Length == 0))
            ResetResultFilters(imported: false);
        ResultsUi.BmResultSource.Visibility = VisibleWhen(imported.Length > 0);
        var resultRows = ShowingImportedResults ? imported : local;
        var providerChanged = benchmarkPageProvider != provider;
        if (providerChanged)
        {
            benchmarkPageProvider = provider;
            RunUi.BenchmarkManualTaskPicker.ItemsSource = BenchmarkCatalog.Tasks;
            RunUi.BenchmarkManualTaskPicker.SelectedIndex = -1;
        }

        var providerName = provider.ToString();
        RunUi.BenchmarkCapture.Visibility = !benchmarkSuiteRunning && benchmarkCandidate?.Provider == providerName ? Visibility.Visible : Visibility.Collapsed;
        if (benchmarkCandidate is { } candidate)
        {
            RunUi.BenchmarkCandidateText.Text = $"{candidate.Scope ?? "Prompt"} · {LocalTime(candidate.Sent)} · {candidate.Model} · {candidate.Effort}";
            RenderBenchmarkCandidateQuota(candidate);
        }

        // Refresh runner task picker & dynamic task filter cleanly under updatingBenchmarkFilters guard (prevents re-entrancy)
        updatingBenchmarkFilters = true;
        try
        {
            RestoreBenchmarkPreferences();
            var savedBm = AppSettings.Load().Benchmarks;
            var currentTaskId = (RunUi.BenchmarkTaskPicker.SelectedItem as TaskTemplate)?.Id ?? savedBm.LastTaskId;
            var updatedTasks = BenchmarkCatalog.GetEnriched(local.Where(IsCurrentBenchmark), task => task.CanRunIsolated && !task.IsCustom &&
                (providers[ProviderKind.Codex].Detected || providers[ProviderKind.ClaudeCode].Detected && !task.UsesDocker || task.SupportsAntigravity));
            if (RunUi.BenchmarkTaskPicker.ItemsSource is not TaskTemplate[] existingTasks || !existingTasks.SequenceEqual(updatedTasks))
            {
                RunUi.BenchmarkTaskPicker.ItemsSource = updatedTasks;
                RunUi.BenchmarkTaskPicker.SelectedItem = updatedTasks.FirstOrDefault(t => t.Id == currentTaskId) ?? updatedTasks.FirstOrDefault();
                BenchmarksUi.Library.SetTasks(updatedTasks.Select(task => new LibraryTask(task)).ToArray());
            }
            else if (providerChanged && RunUi.BenchmarkTaskPicker.SelectedIndex < 0 && updatedTasks.Length > 0)
            {
                RunUi.BenchmarkTaskPicker.SelectedIndex = 0;
            }
            SyncBenchmarkQueueList(updatedTasks);
            if (isResultsTab)
            {
                var prevTask = resultBatchIds.Length > 0 ? "Todas las tareas"
                    : (ResultsUi.BenchmarkFilterTask.SelectedItem as string) ?? savedBm.LeaderboardTask;
                var taskOptions = new[] { "Todas las tareas" }
                    .Concat(resultRows.Select(r => r.Task).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, TextOrder))
                    .ToArray();
                if (ResultsUi.BenchmarkFilterTask.ItemsSource is not string[] cur || !cur.SequenceEqual(taskOptions))
                    ResultsUi.BenchmarkFilterTask.ItemsSource = taskOptions;
                ResultsUi.BenchmarkFilterTask.SelectedItem = prevTask is not null && taskOptions.Contains(prevTask) ? prevTask : taskOptions[0];
                if (ResultsUi.ClaudeLeaderboardFilter is not null)
                    ResultsUi.ClaudeLeaderboardFilter.Visibility = VisibleWhen(
                        providers[ProviderKind.ClaudeCode].Detected ||
                        resultRows.Any(r => r.Attempt.Provider.Equals("ClaudeCode", StringComparison.OrdinalIgnoreCase)));
            }
        }
        finally { updatingBenchmarkFilters = false; }

        UpdateBenchmarkTaskDetails();
        RefreshPendingQueueBanner();
        if (BenchmarksUi.BmJournalTab.IsSelected)
        {
            RenderExperimentJournal(local);
            return;
        }
        if (BenchmarksUi.BmLibraryTab.IsSelected) return;
        _ = EnsureBenchmarkApiCostsAsync(local);
        if (isResultsTab)
        {
            UpdateRecentScopeButtons();
            var rows = ResultBatchScope(resultRows);
            ResultsUi.BmBatchFilter.Visibility = VisibleWhen(resultBatchIds.Length > 0);
            ResultsUi.BmBatchFilter.Content = rows.Length == 0 ? "Lote sin corridas  ×"
                : $"Lote del {rows.Min(r => r.Attempt.Sent).ToLocalTime():dd/MM HH:mm}  ×";
            ResultsUi.BenchmarkFilterTask.Visibility = VisibleWhen(resultBatchIds.Length == 0);
            RenderBenchmarkLeaderboard(rows, local);
            RenderBenchmarkRunsAndDeltas(rows, providerName);
            ResultsUi.EnsureVisibleAnalysis();
        }
        if (IsValueTabVisible) RenderBenchmarkValueTab();
    }

    private void RenderBenchmarkRunsAndDeltas(BenchmarkRun[] allRows, string providerName)
    {
        var windows = ResultWindows(allRows);
        var show5h = benchmarkAxisMode != "api" && windows.HasFiveHours;
        var showWeek = benchmarkAxisMode != "api" && windows.HasWeekly;
        var showApi = benchmarkAxisMode == "api";
        ResultsUi.DeltaShortCol.Visibility = ResultsUi.RecentShortCol.Visibility = ResultsUi.DriftShortCol.Visibility = VisibleWhen(show5h);
        ResultsUi.DeltaWeekCol.Visibility = ResultsUi.RecentWeekCol.Visibility = ResultsUi.DriftWeekCol.Visibility = VisibleWhen(showWeek);
        ResultsUi.DeltaApiCol.Visibility = ResultsUi.RecentApiCol.Visibility = ResultsUi.DriftApiCol.Visibility = VisibleWhen(showApi);

        // Los pares A/B necesitan ambas condiciones, incluso si la tabla filtra por una de ellas.
        var taskFilter = ResultsUi.BenchmarkFilterTask.SelectedItem as string;
        var analysisRuns = FilterLeaderboardModelEffort(BenchmarkExecutionService.FilterRuns(allRows, taskFilter, 0));
        var deltas = BenchmarkLeaderboardEngine.ComputeSkillDeltas(analysisRuns, ResultApiCosts, lastWeeklyCalibration);
        ResultsUi.BenchmarkSkillDeltaHistory.Visibility = deltas.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ResultsUi.BenchmarkSkillDeltaHeaderText is not null)
            ResultsUi.BenchmarkSkillDeltaHeaderText.Text = $"Impacto de skills · {deltas.Length} {(deltas.Length == 1 ? "par A/B" : "pares A/B")}";
        var (deltaPage, _) = bmDeltaPager.Slice(deltas);
        ResultsUi.BenchmarkSkillDeltaGrid.ItemsSource = deltaPage;
        Paginator.RenderBar(ResultsUi.BmDeltaPagerBar, ResultsUi.BmDeltaPager, ResultsUi.BmDeltaPageInfo, deltas.Length, bmDeltaPager, Paginator.CompactTableSizes, RenderBenchmarks);

        var driftRows = BenchmarkLeaderboardEngine.ComputeVersionDrift(analysisRuns, ResultApiCosts, lastWeeklyCalibration);
        ResultsUi.BenchmarkDriftCard.Visibility = driftRows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ResultsUi.BenchmarkDriftHeaderText is not null)
            ResultsUi.BenchmarkDriftHeaderText.Text = $"Evolución por fecha y versión · {driftRows.Length} {(driftRows.Length == 1 ? "serie" : "series")}";
        ResultsUi.BenchmarkDriftGrid.ItemsSource = driftRows;

        ResultsUi.BenchmarkStatus.Text = ShowingImportedResults || benchmarkCandidate?.Provider != providerName
            ? ""
            : "Usá el mismo ID y versión para todas las repeticiones de la tarea.";
        ResultsUi.BenchmarkStatus.Visibility = string.IsNullOrEmpty(ResultsUi.BenchmarkStatus.Text) ? Visibility.Collapsed : Visibility.Visible;

        var useRunner = taskFilter is null or "Todas las tareas";
        string[] activeIds = useRunner
            ? ShowingImportedResults ? [] : SelectedExecutionTasks().Select(t => t.Id).ToArray()
            : [taskFilter!];
        ResultsUi.BmRecentScope.Visibility = VisibleWhen(resultBatchIds.Length == 0 && activeIds.Length > 0);
        ResultsUi.BmRecentScopeTaskBtn.Content = !useRunner ? "Tarea seleccionada"
            : activeIds.Length > 1 ? "Tareas seleccionadas" : "Tarea seleccionada";
        ResultsUi.BmRecentScopeTaskBtn.ToolTip = string.Join(", ", activeIds);
        var filterRecent = resultBatchIds.Length == 0 && recentRunsScope == "task" && activeIds.Length > 0;
        var recentSource = allRows.Where(r => !filterRecent || activeIds.Contains(r.Task, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Attempt.Sent).ToArray();
        if (ResultsUi.BenchmarkRunsHeaderText is not null)
            ResultsUi.BenchmarkRunsHeaderText.Text = recentSource.Length > 0
                ? $"Historial de corridas · {recentSource.Length}"
                : "Historial de corridas";

        var errors = new List<string>();
        foreach (var group in recentSource.Where(r => r.Forecast is not null && IsCurrentBenchmark(r))
                     .GroupBy(r => (r.Attempt.Provider, r.Attempt.Pool)))
        {
            var limits = new List<string>();
            foreach (var weekly in new[] { false, true })
                if ((weekly ? showWeek : show5h) && BenchmarkForecast.Error(group, weekly) is { } score)
                    limits.Add($"{(weekly ? "semanal" : "5 h")} {Percent(score.MeanAbsoluteError)} ({Number(score.Count)})");
            if (limits.Count > 0)
            {
                var label = group.Key.Provider == "Antigravity" ? Ui.PoolLabel(group.Key.Pool) : group.Key.Provider;
                errors.Add($"{label} · {string.Join(" · ", limits)}");
            }
        }
        ResultsUi.ForecastErrors.Text = "Error medio de cuota por corrida · " + string.Join("   /   ", errors);
        ResultsUi.ForecastErrors.Visibility = VisibleWhen(errors.Count > 0);

        var previous = (ResultsUi.BenchmarkRunsGrid.SelectedItem as BenchmarkRunRow)?.Raw ?? lastOpenedBmRun;
        var (runsSlice, _) = bmRunsPager.Slice(recentSource);
        var runsPage = runsSlice.Select(row =>
        {
            var skillsShort = !row.Attempt.HasSkills
                ? "—"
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
            var (resultText, _) = Ui.FormatVerdict(row);
            var failedList = BenchmarkChecks.ExtractFailedTests(row.Evaluation);
            var resultHint = failedList.Length > 0
                ? $"{row.Evaluation?.Completed}/{row.Evaluation?.Total} tests aprobados\nFallaron:\n" + string.Join("\n", failedList.Take(8).Select(t => "• " + BenchmarkChecks.HumanizeTestName(t)))
                : row.Evaluation?.Detail
                    ?? (row.Evaluation?.ArtifactsDir is not null
                        ? $"Artefactos guardados en {row.Evaluation.ArtifactsDir}\nUsá 'Abrir resultado' y luego '✓ Pasó' o '✗ Falló'."
                        : row.RunStatus);
            var quota = ResultWindows(row);
            var weekRes = BenchmarkWeeklyCalibration.ResolveRun(row, lastWeeklyCalibration);
            var shortDisplay = !quota.HasFiveHours ? "—"
                : Ui.FormatReading(row.Attempt.Measurement(false), showArrow: true);
            var weekDisplay = !quota.HasWeekly ? "—"
                : (weekRes.EffectiveDrop is > 0 || weekRes.IsSubOnePct) ? $"↓ {weekRes.Display}"
                : weekRes.Display;
            return new BenchmarkRunRow(
                LocalTime(row.Attempt.Sent),
                row.Attempt.Provider,
                BenchmarkSource(row),
                VersusEngine.ShortTaskName(row.Task),
                $"{row.Attempt.Model} · {row.Attempt.Effort}",
                skillsShort,
                skillsHint,
                resultText,
                resultHint,
                shortDisplay,
                weekDisplay,
                row.RunId is not null && ResultApiCosts?.TryGetValue(row.RunId, out var apiC) == true ? apiC.FormatCompact() : "—",
                FormatDuration(row.Attempt.DurationMs),
                row);
        }).ToArray();

        suppressBmSelection = true;
        try
        {
            ResultsUi.BenchmarkRunsGrid.ItemsSource = runsPage;
            if (bmDetailOpen && previous is not null && runsPage.FirstOrDefault(r => r.Raw.SameEntry(previous)) is { } matchRun)
                ResultsUi.BenchmarkRunsGrid.SelectedItem = matchRun;
            else
            {
                ResultsUi.BenchmarkRunsGrid.SelectedItem = null;
                bmDetailOpen = false;
                lastOpenedBmRun = null;
            }
        }
        finally { suppressBmSelection = false; }

        Paginator.RenderBar(ResultsUi.BmRunsPagerBar, ResultsUi.BmRunsPager, ResultsUi.BmRunsPageInfo, recentSource.Length, bmRunsPager, Paginator.TableSizes,
            () => { bmDetailOpen = false; RenderBenchmarks(); });
        RenderSelectedBenchmarkRunDetail();
    }

    private void SelectBenchmarkRun(object sender, SelectionChangedEventArgs e)
    {
        if (suppressBmSelection) return;
        if (ResultsUi.BenchmarkRunsGrid.SelectedItem is BenchmarkRunRow row)
        {
            bmDetailOpen = true;
            lastOpenedBmRun = row.Raw;
        }
        RenderSelectedBenchmarkRunDetail();
    }

    private void ClickBenchmarkRunRow(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Ui.FindClickedRowItem<BenchmarkRunRow>(e.OriginalSource as DependencyObject) is { } clicked
            && bmDetailOpen && clicked.Raw.SameEntry(lastOpenedBmRun))
        {
            CloseBenchmarkRunDetail();
            e.Handled = true;
        }
    }

    private void CloseBenchmarkRunDetail()
    {
        bmDetailOpen = false;
        lastOpenedBmRun = null;
        suppressBmSelection = true;
        try { ResultsUi.BenchmarkRunsGrid.SelectedItem = null; }
        finally { suppressBmSelection = false; }
        if (ResultsUi.BenchmarkRunDetailCard is not null) ResultsUi.BenchmarkRunDetailCard.Visibility = Visibility.Collapsed;
    }

    private static void SetBenchmarkActionIcon(Button button, string resource)
    {
        button.SetResourceReference(Ui.HeaderIconProperty, resource);
        button.SetResourceReference(ContentControl.ContentTemplateProperty, "ActionCaption");
    }

    private void AddBenchmarkLogAction(Panel actions, BenchmarkRun run, bool compact = true)
    {
        if (run.Origin == BenchmarkRun.Imported || BuildAttemptLogButton(run) is not { } button) return;
        if (compact)
        {
            button.Content = "Log";
            button.Padding = new Thickness(8, 3, 8, 3);
            button.FontSize = 11.5;
        }
        SetBenchmarkActionIcon(button, "IconPromptGeo");
        button.Margin = new Thickness(0, 0, 6, 0);
        actions.Children.Add(button);
    }

    private void RenderSelectedBenchmarkRunDetail()
    {
        if (ResultsUi.BenchmarkRunDetailCard is null || ResultsUi.BenchmarkRunDetailPanel is null) return;
        ResultsUi.BenchmarkRunDetailPanel.Children.Clear();
        if (!bmDetailOpen || ResultsUi.BenchmarkRunsGrid.SelectedItem is not BenchmarkRunRow row)
        {
            ResultsUi.BenchmarkRunDetailCard.Visibility = Visibility.Collapsed;
            return;
        }
        var wasHidden = ResultsUi.BenchmarkRunDetailCard.Visibility != Visibility.Visible;
        ResultsUi.BenchmarkRunDetailCard.Visibility = Visibility.Visible;
        if (wasHidden) Motion.RevealDrawer(ResultsUi.BenchmarkRunDetailCard, bringIntoView: true);
        var run = row.Raw;
        var att = run.Attempt;

        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var border = Ui.Theme("BorderSubtle");
        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");
        var success = Ui.Theme("AccentSuccess");
        var amber = Ui.Theme("AccentAmber");

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        AddBenchmarkLogAction(actions, run, compact: false);
        Ui.AddArtifactGradeButtons(actions, run, OpenBenchmarkArtifact, GradeBenchmarkRun, compact: false);
        var delBtn = new Button { Content = "Eliminar intento", Style = Ui.FindStyle("DangerButton"), Padding = new Thickness(9, 4, 9, 4), FontSize = 11.5, Margin = new Thickness(12, 0, 12, 0) };
        SetBenchmarkActionIcon(delBtn, "IconTrashGeo");
        delBtn.Click += DeleteSelectedBenchmarkRun;
        actions.Children.Add(delBtn);
        var closeBtn = new Button { Content = "Cerrar detalle", Padding = new Thickness(9, 4, 9, 4), FontSize = 11.5 };
        closeBtn.Click += (_, _) => CloseBenchmarkRunDetail();
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);

        var titleCol = new StackPanel();
        titleCol.Children.Add(new TextBlock
        {
            Text = $"{VersusEngine.ShortTaskName(run.Task)}  ·  {att.Model} ({att.Effort})  ·  {att.Provider}",
            FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = primary, TextWrapping = TextWrapping.Wrap,
        });
        var subRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        subRow.Children.Add(Ui.Icon("IconCalendarGeo", muted, size: 11, margin: new Thickness(0, 0, 4, 0)));
        subRow.Children.Add(new TextBlock
        {
            Text = $"{LocalTime(att.Sent)} · {run.Evaluation?.Method ?? "Manual"} · {att.ExecutionMode ?? "Agéntico"}" + (att.CliVersion is { } cv ? $" · CLI {cv}" : ""),
            Foreground = muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        titleCol.Children.Add(subRow);
        var source = BenchmarkSource(run);
        var plan = att.ComparisonPlan;
        titleCol.Children.Add(new TextBlock {
            Text = source + (plan.Length == 0 ? "" : $" · {plan}") +
                (run.Origin == BenchmarkRun.Capture ? " · El consumo ya figura en el chat." :
                 run.Origin == BenchmarkRun.Imported ? " · Excluida del consumo personal." : ""),
            Foreground = muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
        });
        foreach (var weekly in new[] { false, true })
            if (BenchmarkForecast.Compare(run, weekly) is { } pair)
                titleCol.Children.Add(new TextBlock {
                    Text = $"{(weekly ? "Semanal" : "5 h")} · previsto {Percent(pair.Predicted)} · medido {Percent(pair.Actual)} · diferencia {Percent(Math.Abs(pair.Actual - pair.Predicted))}",
                    Foreground = primary, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                });
        header.Children.Add(titleCol);
        ResultsUi.BenchmarkRunDetailPanel.Children.Add(header);
        ResultsUi.BenchmarkRunDetailPanel.Children.Add(actions);

        var runApi = run.RunId is not null && ResultApiCosts?.TryGetValue(run.RunId, out var rc) == true ? rc.FormatCompact() : "—";
        var tiles = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(-3, 0, -3, 10) };
        var windows = ResultWindows(run);
        if (benchmarkAxisMode == "api")
            AddMiniMetricTile(tiles, "Costo API equiv.", runApi, surfaceAlt, border, muted, primary);
        else if (benchmarkAxisMode == "week" && windows.HasWeekly)
        {
            var weekRes = BenchmarkWeeklyCalibration.ResolveRun(run, lastWeeklyCalibration);
            var wVal = weekRes.EffectiveDrop is > 0 || weekRes.IsSubOnePct ? $"↓ {weekRes.Display}" : weekRes.Display;
            AddMiniMetricTile(tiles, weekRes.IsEstimated ? "Cuota semanal (est.)" : "Cuota semanal", wVal, surfaceAlt, border, muted, primary);
        }
        else if (windows.HasFiveHours)
        {
            var sVal = Ui.FormatReading(att.Measurement(false), showArrow: true);
            AddMiniMetricTile(tiles, "Cuota 5 h", sVal, surfaceAlt, border, muted, primary);
        }
        AddMiniMetricTile(tiles, "Tiempo", FormatDuration(att.DurationMs), surfaceAlt, border, muted, primary);
        AddMiniMetricTile(tiles, "Pasos · tokens",
            (att.Calls.HasValue ? $"{Number(att.Calls)} p." : "—") + (att.TokensTotal.HasValue ? $" · {CompactTokens(att.TokensTotal.Value)}" : ""),
            surfaceAlt, border, muted, primary);
        AddMiniMetricTile(tiles, "Caché intra-corrida",
            att.CacheHitPct.HasValue ? Percent(att.CacheHitPct) : "—",
            surfaceAlt, border, muted, primary);
        tiles.Columns = tiles.Children.Count;
        ResultsUi.BenchmarkRunDetailPanel.Children.Add(tiles);

        var skillLine = !att.HasSkills
            ? "Sin skills"
            : att.SkillsActivated is { Length: > 0 } act
                ? $"Skills activadas: {string.Join(", ", act)}  (de {att.NormalizedSkills})"
                : $"Skills disponibles: {att.NormalizedSkills} (sin activación registrada)";
        ResultsUi.BenchmarkRunDetailPanel.Children.Add(new TextBlock
        {
            Text = skillLine, Foreground = muted, FontSize = 11.5, Margin = new Thickness(2, 0, 0, 8), TextWrapping = TextWrapping.Wrap,
        });

        var failed = BenchmarkChecks.ExtractFailedTests(run.Evaluation);
        if (failed.Length == 0 && run.Passed == true)
        {
            ResultsUi.BenchmarkRunDetailPanel.Children.Add(new TextBlock
            {
                Text = run.Evaluation is { Completed: { } c, Total: > 0 }
                    ? $"✓  Todos los tests aprobados ({c}/{run.Evaluation.Total})"
                    : "✓  Intento aprobado",
                Foreground = success, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 2, 0, 4),
            });
        }
        else if (failed.Length == 0 && !string.IsNullOrWhiteSpace(run.RunStatus))
        {
            ResultsUi.BenchmarkRunDetailPanel.Children.Add(new TextBlock
            {
                Text = "⚠  " + run.RunStatus, Foreground = amber, FontSize = 11.5, Margin = new Thickness(2, 2, 0, 4),
            });
        }

        if (BenchmarkTestList.Build(run.Evaluation) is { } tests)
            ResultsUi.BenchmarkRunDetailPanel.Children.Add(tests);
    }
    private static void AddMiniMetricTile(
        System.Windows.Controls.Primitives.UniformGrid parent,
        string label, string value, Brush bg, Brush border, Brush muted, Brush primary)
    {
        var tile = new Border
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(3, 0, 3, 0),
        };
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = label, Foreground = muted, FontSize = 11 });
        s.Children.Add(new TextBlock
        {
            Text = value,
            Foreground = primary,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
            ToolTip = value,
        });
        tile.Child = s;
        parent.Children.Add(tile);
    }

}

// Ambas vistas de detalle limitan los tests a las corridas de la página actual.
internal sealed class BenchmarkDetailPager
{
    private readonly PaginatorState pages = new(3);
    private string? group;

    internal T[] Show<T>(Panel host, string? key, T[] runs, Action refresh)
    {
        if (group != key) pages.Reset();
        group = key;
        var (visible, count) = pages.Slice(runs);
        if (count == 1) return visible;

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(new TextBlock
        {
            Text = $"Corridas {pages.FirstItemIndex + 1}–{pages.FirstItemIndex + visible.Length} de {runs.Length}",
            Style = Ui.FindStyle("Meta"), VerticalAlignment = VerticalAlignment.Center,
        });
        void AddButton(string label, int offset)
        {
            var target = pages.Page + offset;
            var button = new Button
            {
                Content = label, IsEnabled = target >= 0 && target < count,
                Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(8, 0, 0, 0),
            };
            button.Click += (_, _) => { pages.Page = target; refresh(); };
            bar.Children.Add(button);
        }
        AddButton("Anteriores", -1);
        AddButton("Siguientes", 1);
        host.Children.Add(bar);
        return visible;
    }
}

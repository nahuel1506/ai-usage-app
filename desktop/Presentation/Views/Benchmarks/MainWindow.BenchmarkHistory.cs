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
    private void FilterBenchmarks(object sender, SelectionChangedEventArgs e)
    {
        if (updatingBenchmarkFilters || ResultsUi.BenchmarkLeaderboardGrid is null) return;
        bmLeaderboardPager.Reset();
        bmRunsPager.Reset();
        bmDeltaPager.Reset();
        lbDetailOpen = false;
        bmDetailOpen = false;
        SaveBenchmarkPreferences();
        RenderBenchmarks();
    }

    private void JumpToBenchmarkRunTab(object sender, RoutedEventArgs e)
    {
        BenchmarksUi.BenchmarksTabControl.SelectedItem = BenchmarksUi.BmRunTab;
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
                RenderBenchmarks();
                if (IsVersusVisible) RenderVersus();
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

    private void ClearAllBenchmarks(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || benchmarkRecoveryTimer?.IsEnabled == true)
        {
            ResultsUi.BenchmarkStatus.Text = "Esperá a que termine el benchmark para limpiar el historial.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
            return;
        }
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
            ResultsUi.BenchmarkStatus.Text = "Historial de benchmarks limpiado.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ResultsUi.BenchmarkStatus.Text = "No se pudo limpiar el historial.";
        }
    }

    private void ExportBenchmarksCsv(object sender, RoutedEventArgs e)
    {
        try
        {
            var rows = FilterLeaderboardModelEffort(GetFilteredBenchmarkRuns(BenchmarkStore.Read()));
            if (rows.Length == 0)
            {
                ResultsUi.BenchmarkStatus.Text = "No hay intentos visibles para exportar.";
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
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ResultsUi.BenchmarkStatus.Text = "No se pudo exportar el archivo CSV.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
    }

    private void ExportBenchmarksJson(object sender, RoutedEventArgs e)
    {
        try
        {
            var rows = FilterLeaderboardModelEffort(GetFilteredBenchmarkRuns(BenchmarkStore.Read()));
            if (rows.Length == 0)
            {
                ResultsUi.BenchmarkStatus.Text = "No hay corridas visibles para exportar.";
                ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
                return;
            }
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Exportar corridas anonimizadas (.json)",
                Filter = "JSON de benchmarks (*.json)|*.json",
                FileName = $"benchmarks-compartido-{DateTime.Now:yyyyMMdd-HHmm}.json",
            };
            if (dialog.ShowDialog(this) != true) return;
            BenchmarkStore.ExportAnonymizedJson(rows, dialog.FileName);
            ResultsUi.BenchmarkStatus.Text = $"Exportadas {Number(rows.Length)} corridas anonimizadas a {Path.GetFileName(dialog.FileName)} (sin cuentas ni rutas locales).";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ResultsUi.BenchmarkStatus.Text = "No se pudo exportar el archivo JSON.";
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
            Title = "Importar corridas anonimizadas de benchmarks (.json)",
            Filter = "JSON de benchmarks (*.json)|*.json",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var summary = BenchmarkStore.ImportAnonymizedJson(dialog.FileName);
            RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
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

    private BenchmarkRun[] GetFilteredBenchmarkRuns(IReadOnlyList<BenchmarkRun> all) =>
        BenchmarkExecutionService.FilterRuns(
            all,
            ResultsUi.BenchmarkFilterTask?.SelectedItem as string,
            ResultsUi.BenchmarkFilterSkill?.SelectedIndex ?? 0);

    private void RenderBenchmarks()
    {
        if (BenchmarksPanel.Visibility != Visibility.Visible) return;
        var provider = Current.Kind;
        BenchmarkRun[] allRows;
        try { allRows = BenchmarkStore.ReadSnapshot().Runs; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ResultsUi.BenchmarkStatus.Text = "No se pudo leer el registro local de benchmarks.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
            return;
        }

        var isResultsTab = ReferenceEquals(BenchmarksUi.BenchmarksTabControl?.SelectedItem, BenchmarksUi.BmResultsTab);
        var providerChanged = benchmarkPageProvider != provider;
        if (providerChanged)
        {
            benchmarkPageProvider = provider;
            RunUi.BenchmarkManualTaskPicker.ItemsSource = BenchmarkCatalog.Tasks;
            RunUi.BenchmarkManualTaskPicker.SelectedIndex = -1;
        }

        var providerName = provider.ToString();
        RunUi.BenchmarkCapture.Visibility = benchmarkCandidate?.Provider == providerName ? Visibility.Visible : Visibility.Collapsed;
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
            var updatedTasks = BenchmarkCatalog.GetEnriched(allRows, task => task.CanRunIsolated &&
                (providers[ProviderKind.Codex].Detected || providers[ProviderKind.ClaudeCode].Detected && !task.UsesDocker || task.SupportsAntigravity));
            if (RunUi.BenchmarkTaskPicker.ItemsSource is not TaskTemplate[] existingTasks || !existingTasks.SequenceEqual(updatedTasks))
            {
                RunUi.BenchmarkTaskPicker.ItemsSource = updatedTasks;
                RunUi.BenchmarkTaskPicker.SelectedItem = updatedTasks.FirstOrDefault(t => t.Id == currentTaskId) ?? updatedTasks.FirstOrDefault();
            }
            else if (providerChanged && RunUi.BenchmarkTaskPicker.SelectedIndex < 0 && updatedTasks.Length > 0)
            {
                RunUi.BenchmarkTaskPicker.SelectedIndex = 0;
            }
            SyncBenchmarkQueueList(updatedTasks);
            if (isResultsTab)
            {
                var prevTask = (ResultsUi.BenchmarkFilterTask.SelectedItem as string) ?? savedBm.LeaderboardTask;
                var taskOptions = new[] { "Todas las tareas" }
                    .Concat(allRows.Select(r => r.Task).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, TextOrder))
                    .ToArray();
                if (ResultsUi.BenchmarkFilterTask.ItemsSource is not string[] cur || !cur.SequenceEqual(taskOptions))
                    ResultsUi.BenchmarkFilterTask.ItemsSource = taskOptions;
                ResultsUi.BenchmarkFilterTask.SelectedItem = prevTask is not null && taskOptions.Contains(prevTask) ? prevTask : taskOptions[0];
                if (ResultsUi.ClaudeLeaderboardFilter is not null)
                    ResultsUi.ClaudeLeaderboardFilter.Visibility = VisibleWhen(
                        providers[ProviderKind.ClaudeCode].Detected ||
                        allRows.Any(r => r.Attempt.Provider.Equals("ClaudeCode", StringComparison.OrdinalIgnoreCase)));
            }
        }
        finally { updatingBenchmarkFilters = false; }

        UpdateBenchmarkTaskDetails();
        RefreshPendingQueueBanner();
        _ = EnsureBenchmarkApiCostsAsync(allRows);
        if (isResultsTab)
        {
            UpdateRecentScopeButtons();
            RenderBenchmarkLeaderboard(allRows);
            RenderBenchmarkRunsAndDeltas(allRows, providerName);
        }
        if (IsValueTabVisible) RenderBenchmarkValueTab();
    }

    private void RenderBenchmarkRunsAndDeltas(BenchmarkRun[] allRows, string providerName)
    {
        var windows = BenchmarkWindows(allRows);
        var show5h = benchmarkAxisMode == "5h" && windows.HasFiveHours;
        var showWeek = benchmarkAxisMode == "week" && windows.HasWeekly;
        var showApi = benchmarkAxisMode == "api";
        ResultsUi.DeltaShortCol.Visibility = ResultsUi.RecentShortCol.Visibility = ResultsUi.DriftShortCol.Visibility = VisibleWhen(show5h);
        ResultsUi.DeltaWeekCol.Visibility = ResultsUi.RecentWeekCol.Visibility = ResultsUi.DriftWeekCol.Visibility = VisibleWhen(showWeek);
        ResultsUi.DeltaApiCol.Visibility = ResultsUi.RecentApiCol.Visibility = ResultsUi.DriftApiCol.Visibility = VisibleWhen(showApi);

        var deltas = BenchmarkLeaderboardEngine.ComputeSkillDeltas(allRows, benchmarkApiCosts, lastWeeklyCalibration);
        ResultsUi.BenchmarkSkillDeltaHistory.Visibility = deltas.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ResultsUi.BenchmarkSkillDeltaExpander is not null)
            ResultsUi.BenchmarkSkillDeltaExpander.Header = $"Impacto de skills · {deltas.Length} {(deltas.Length == 1 ? "par A/B" : "pares A/B")}";
        var (deltaPage, _) = bmDeltaPager.Slice(deltas);
        ResultsUi.BenchmarkSkillDeltaGrid.ItemsSource = deltaPage;
        Paginator.RenderBar(ResultsUi.BmDeltaPagerBar, ResultsUi.BmDeltaPager, ResultsUi.BmDeltaPageInfo, deltas.Length, bmDeltaPager, Paginator.CompactTableSizes, RenderBenchmarks);

        var driftRows = BenchmarkLeaderboardEngine.ComputeVersionDrift(allRows, benchmarkApiCosts, lastWeeklyCalibration);
        ResultsUi.BenchmarkDriftCard.Visibility = driftRows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ResultsUi.BenchmarkDriftExpander is not null)
            ResultsUi.BenchmarkDriftExpander.Header = $"Evolución por fecha y versión · {driftRows.Length} {(driftRows.Length == 1 ? "serie" : "series")}";
        ResultsUi.BenchmarkDriftGrid.ItemsSource = driftRows;

        ResultsUi.BenchmarkStatus.Text = benchmarkCandidate?.Provider != providerName
            ? ""
            : "Usá el mismo ID y versión para todas las repeticiones de la tarea.";
        ResultsUi.BenchmarkStatus.Visibility = string.IsNullOrEmpty(ResultsUi.BenchmarkStatus.Text) ? Visibility.Collapsed : Visibility.Visible;

        var activeRunnerTaskId = (RunUi.BenchmarkTaskPicker.SelectedItem as TaskTemplate)?.Id;
        var recentSource = recentRunsScope == "task" && !string.IsNullOrWhiteSpace(activeRunnerTaskId)
            ? allRows.Where(r => string.Equals(r.Task, activeRunnerTaskId, StringComparison.OrdinalIgnoreCase)).OrderByDescending(r => r.Attempt.Sent).ToArray()
            : allRows.OrderByDescending(r => r.Attempt.Sent).ToArray();
        if (ResultsUi.BenchmarkRunsExpander is not null)
            ResultsUi.BenchmarkRunsExpander.Header = recentSource.Length > 0
                ? $"Historial completo de corridas · {recentSource.Length}"
                : "Historial completo de corridas";

        var prevRunId = (ResultsUi.BenchmarkRunsGrid.SelectedItem as BenchmarkRunRow)?.RunId ?? lastOpenedBmRunId;
        var (runsSlice, _) = bmRunsPager.Slice(recentSource);
        var runsPage = runsSlice.Select(row =>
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
            var (resultText, _) = Ui.FormatVerdict(row);
            var failedList = BenchmarkStore.ExtractFailedTests(row.Evaluation);
            var resultHint = failedList.Length > 0
                ? $"{row.Evaluation?.Completed}/{row.Evaluation?.Total} tests aprobados\nFallaron:\n" + string.Join("\n", failedList.Take(8).Select(t => "• " + BenchmarkStore.HumanizeTestName(t)))
                : row.Evaluation?.Detail
                    ?? (row.Evaluation?.ArtifactsDir is not null
                        ? $"Artefactos guardados en {row.Evaluation.ArtifactsDir}\nUsá 'Abrir resultado' y luego '✓ Pasó' o '✗ Falló'."
                        : row.RunStatus);
            var quota = BenchmarkWindows(row.Attempt);
            var weekRes = BenchmarkWeeklyCalibration.ResolveRun(row, lastWeeklyCalibration);
            var shortDisplay = !quota.HasFiveHours ? "—"
                : row.Attempt.Short is { Status: "observed", Drop: > 0 } ? Ui.FormatDropText(row.Attempt.Short.Drop)
                : Ui.FormatReading(row.Attempt.Short);
            var weekDisplay = !quota.HasWeekly ? "—"
                : (weekRes.EffectiveDrop is > 0 || weekRes.IsSubOnePct) ? $"↓ {weekRes.Display}"
                : weekRes.Display;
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
                shortDisplay,
                weekDisplay,
                row.RunId is not null && benchmarkApiCosts.TryGetValue(row.RunId, out var apiC) ? apiC.FormatCompact() : "—",
                FormatDuration(row.Attempt.DurationMs),
                row);
        }).ToArray();

        suppressBmSelection = true;
        try
        {
            ResultsUi.BenchmarkRunsGrid.ItemsSource = runsPage;
            if (bmDetailOpen && prevRunId is not null && runsPage.FirstOrDefault(r => r.RunId == prevRunId) is { } matchRun)
                ResultsUi.BenchmarkRunsGrid.SelectedItem = matchRun;
            else
            {
                ResultsUi.BenchmarkRunsGrid.SelectedItem = null;
                if (bmDetailOpen && prevRunId is not null && !runsPage.Any(r => r.RunId == prevRunId))
                    bmDetailOpen = false;
            }
        }
        finally { suppressBmSelection = false; }

        Paginator.RenderBar(ResultsUi.BmRunsPagerBar, ResultsUi.BmRunsPager, ResultsUi.BmRunsPageInfo, recentSource.Length, bmRunsPager, Paginator.TableSizes,
            () => { bmDetailOpen = false; RenderBenchmarks(); },
            recentSource.Length > 0 ? "Hacé clic en una fila para desplegar u ocultar su detalle." : null);
        RenderSelectedBenchmarkRunDetail();
    }

    private void SelectBenchmarkRun(object sender, SelectionChangedEventArgs e)
    {
        if (suppressBmSelection) return;
        if (ResultsUi.BenchmarkRunsGrid.SelectedItem is BenchmarkRunRow row)
        {
            bmDetailOpen = true;
            lastOpenedBmRunId = row.RunId;
        }
        RenderSelectedBenchmarkRunDetail();
    }

    private void ClickBenchmarkRunRow(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Ui.FindClickedRowItem<BenchmarkRunRow>(e.OriginalSource as DependencyObject) is { } clicked
            && bmDetailOpen && clicked.RunId == lastOpenedBmRunId)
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
        try { ResultsUi.BenchmarkRunsGrid.SelectedItem = null; }
        finally { suppressBmSelection = false; }
        if (ResultsUi.BenchmarkRunDetailCard is not null) ResultsUi.BenchmarkRunDetailCard.Visibility = Visibility.Collapsed;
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

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (BuildAttemptLogButton(run) is { } logButton)
        {
            logButton.Margin = new Thickness(0, 0, 6, 0);
            actions.Children.Add(logButton);
        }
        Ui.AddArtifactGradeButtons(actions, run, OpenBenchmarkArtifact, GradeBenchmarkRun, compact: false);
        var delBtn = new Button { Content = "Eliminar intento", Style = Ui.FindStyle("DangerButton"), Padding = new Thickness(9, 4, 9, 4), FontSize = 11.5, Margin = new Thickness(12, 0, 12, 0) };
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
            FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = primary,
        });
        var subRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        subRow.Children.Add(Ui.Icon("IconCalendarGeo", muted, size: 11, margin: new Thickness(0, 0, 4, 0)));
        subRow.Children.Add(new TextBlock
        {
            Text = $"{LocalTime(att.Sent)} · {run.Evaluation?.Method ?? "Manual"} · {att.ExecutionMode ?? "Agéntico"}" + (att.CliVersion is { } cv ? $" · CLI {cv}" : ""),
            Foreground = muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
        });
        titleCol.Children.Add(subRow);
        header.Children.Add(titleCol);
        ResultsUi.BenchmarkRunDetailPanel.Children.Add(header);

        var runApi = run.RunId is not null && benchmarkApiCosts.TryGetValue(run.RunId, out var rc) ? rc.FormatCompact() : "—";
        var tiles = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(-3, 0, -3, 10) };
        var windows = BenchmarkWindows(att);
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
            var sVal = att.Short is { Status: "observed", Drop: > 0 } ? Ui.FormatDropText(att.Short.Drop) : Ui.FormatReading(att.Short);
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
            ? "Skills: Sin skills (baseline)"
            : att.SkillsActivated is { Length: > 0 } act
                ? $"Skills activadas: {string.Join(", ", act)}  (de {att.NormalizedSkills})"
                : $"Skills disponibles: {att.NormalizedSkills} (sin activación registrada)";
        ResultsUi.BenchmarkRunDetailPanel.Children.Add(new TextBlock
        {
            Text = skillLine, Foreground = muted, FontSize = 11.5, Margin = new Thickness(2, 0, 0, 8), TextWrapping = TextWrapping.Wrap,
        });

        var failed = BenchmarkStore.ExtractFailedTests(run.Evaluation);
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

        if (Ui.BuildTestBreakdownExpander(run.Evaluation, expandFailures: true) is { } exp)
            ResultsUi.BenchmarkRunDetailPanel.Children.Add(exp);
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

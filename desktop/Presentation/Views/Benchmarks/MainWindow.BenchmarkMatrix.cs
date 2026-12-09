using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private BenchmarkMatrix[] matrixScopes = [];
    private BenchmarkMatrix? matrixScope;
    private BenchmarkMatrix.TaskKey? matrixTask;
    private string? matrixColumn;
    private LeaderboardEntry[] matrixEntries = [];
    private readonly PaginatorState matrixPager = new(10);
    private bool changingMatrixScope, matrixCommon;
    private bool matrixPlotShown = true;
    private string matrixAxis = "5h";
    private QuotaAvailability resultWindows, matrixWindows;

    private void RefreshResultAxes()
    {
        if (ResultsUi.MatrixTab.IsSelected && matrixScope is not null)
            UpdateBenchmarkAxisButtons(matrixWindows, matrixAxis);
        else UpdateBenchmarkAxisButtons(resultWindows);
    }

    private void ResolveMatrixAxis(BenchmarkMatrix matrix)
    {
        var attempts = matrix.Rows.SelectMany(r => r.Entries).Select(e => e.Runs[0]).ToArray();
        matrixWindows = RecordedBenchmarkWindows(attempts);
        matrixAxis = benchmarkAxisMode switch
        {
            "5h" when !matrixWindows.HasFiveHours => matrixWindows.HasWeekly ? "week" : "time",
            "week" when !matrixWindows.HasWeekly => matrixWindows.HasFiveHours ? "5h" : "time",
            _ => benchmarkAxisMode,
        };
        RefreshResultAxes();
    }

    private void RenderBenchmarkMatrix(LeaderboardEntry[] entries, bool noHistory)
    {
        var ui = ResultsUi;
        ui.MatrixComparisonFilter.Visibility = VisibleWhen(comparisonActive || ui.BmCommonTasks.IsChecked == true);
        ui.MatrixComparisonFilter.Content = comparisonActive ? $"Comparación de {comparisonKeys.Count} configuraciones  ×" : "Solo tareas en común  ×";
        var filters = new List<string>();
        if (ui.BenchmarkFilterTask.SelectedIndex > 0) filters.Add(ui.BenchmarkFilterTask.SelectedItem.ToString()!);
        if (ui.BenchmarkFilterSkill.SelectedIndex > 0) filters.Add(ui.BenchmarkFilterSkill.SelectedIndex == 1 ? "Sin skills" : "Con skills");
        if (ui.BenchmarkFilterMinRuns.SelectedIndex > 0) filters.Add("3 o más corridas");
        if (availableLeaderboardModels.Any(m => excludedLeaderboardModels.Contains(m.Model))) filters.Add("Modelos");
        if (availableLeaderboardEfforts.Any(e => excludedLeaderboardEfforts.Contains(e.Effort))) filters.Add("Esfuerzo");
        ui.BmFilterToggle.Content = filters.Count > 0 ? $"Filtros ({filters.Count})" : "Filtros";
        ui.BmFilterToggle.ToolTip = filters.Count > 0 ? string.Join(" · ", filters) : "Filtrar por tarea, skills, muestra, modelos y esfuerzo";
        matrixScopes = BenchmarkMatrix.Build(entries, ResultApiCosts);
        var previous = matrixScope?.Scope;
        matrixScope = matrixScopes.FirstOrDefault(m => m.Scope == previous) ?? matrixScopes.FirstOrDefault();
        if (previous != matrixScope?.Scope)
        {
            matrixPager.Reset();
            matrixCommon = false;
            matrixTask = null;
            matrixColumn = null;
        }

        changingMatrixScope = true;
        try
        {
            ui.MatrixScopePicker.Visibility = VisibleWhen(matrixScopes.Length > 1);
            var labels = matrixScopes.Select(x => MatrixPresentation.Scope(x.Scope)).ToArray();
            // Distinguish two accounts on the same plan without exposing local identifiers.
            var duplicates = labels.GroupBy(s => s).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            var options = labels.Select((name, i) => duplicates.Contains(name) ? $"{name} · cuenta {i + 1}" : name).ToArray();
            if (ui.MatrixScopePicker.ItemsSource is not string[] current || !current.SequenceEqual(options))
                ui.MatrixScopePicker.ItemsSource = options;
            ui.MatrixScopePicker.SelectedIndex = matrixScope is null ? -1 : Array.IndexOf(matrixScopes, matrixScope);
        }
        finally { changingMatrixScope = false; }

        ui.MatrixJumpRun.Visibility = VisibleWhen(noHistory && !ShowingImportedResults);
        if (matrixScope is null)
        {
            matrixEntries = [];
            ui.BmScatterTitle.Text = noHistory ? "Todavía no hay resultados" : "Sin corridas evaluadas";
            ui.BmScatterScopeLabel.Text = noHistory ? "La primera prueba evaluada aparecerá acá."
                : "Revisá la tarea, los modelos o las condiciones de comparación.";
            ui.MatrixNote.Text = ui.MatrixUnits.Text = "";
            ui.MatrixCommon.Visibility = ui.MatrixPagerBar.Visibility = Visibility.Collapsed;
            ui.MatrixGrid.Children.Clear();
            ui.MatrixDetail.Children.Clear();
            ui.BenchmarkScatterChart.Children.Clear();
            UpdateMatrixPlot();
            return;
        }
        RenderMatrixSelection();
    }

    private void UpdateMatrixPlot()
    {
        ResultsUi.BenchmarkEfficiency.Visibility = VisibleWhen(matrixPlotShown && matrixScope is not null);
        ResultsUi.MatrixNote.Visibility = VisibleWhen(matrixPlotShown || matrixCommon);
        var name = matrixPlotShown ? "Ocultar gráfico" : "Mostrar gráfico";
        ResultsUi.BmMatrixPlot.ToolTip = name;
        AutomationProperties.SetName(ResultsUi.BmMatrixPlot, name);
        ResultsUi.MatrixPlotArrow.RenderTransform = new RotateTransform(matrixPlotShown ? -90 : 90);
        ResultsUi.BmMatrixPlot.Visibility = VisibleWhen(matrixScope is not null && ResultsUi.MatrixTab.IsSelected);
    }

    private void SelectMatrixCell(BenchmarkMatrix.TaskKey? task, string? column, bool fromChart = false)
    {
        if (!fromChart) matrixCommon = task is null;
        matrixTask = task;
        matrixColumn = column;
        RenderMatrixSelection(fromChart);
    }

    private void RenderMatrixSelection(bool fromChart = false)
    {
        if (matrixScope is not { } matrix) return;
        var ui = ResultsUi;
        ResolveMatrixAxis(matrix);
        var rows = matrix.Rows;
        var index = Array.FindIndex(rows, row => row.Task == matrixTask);
        if (index < 0) index = 0;
        var row = rows[index];
        matrixTask = row.Task;
        matrixCommon &= matrix.CommonEntries.Length > 0;
        matrixEntries = matrixCommon ? matrix.CommonEntries : row.Entries;
        var entry = matrixEntries.FirstOrDefault(e => e.Key == matrixColumn)
            ?? matrixEntries.FirstOrDefault(e => BenchmarkMatrix.Metric(e, matrixAxis).HasValue)
            ?? matrixEntries[0];
        matrixColumn = entry.Key;

        ui.BmScatterTitle.Text = matrixCommon ? "Tareas en común" : MatrixPresentation.TaskTitle(row.Task.Name);
        ui.BmScatterTitle.ToolTip = matrixCommon ? null : MatrixPresentation.TaskHint(row.Task);
        var subtitle = new List<string>();
        if (matrixScopes.Length == 1) subtitle.Add(MatrixPresentation.Scope(matrix.Scope));
        if (matrixCommon)
            subtitle.Add((entry.DistinctTaskCount == 1 ? "1 tarea" : $"{entry.DistinctTaskCount} tareas") + " · promedio de aciertos y medianas por configuración");
        else
        {
            if (row.Task.Tests is > 0) subtitle.Add($"{row.Task.Tests} pruebas");
            if (row.Task.Version is null) subtitle.Add("Versión sin verificar");
            if (row.Task.Clean == false) subtitle.Add("Auditoría incompleta");
            subtitle.Add("Última corrida evaluada por configuración");
        }
        ui.BmScatterScopeLabel.Text = string.Join(" · ", subtitle);
        ui.BmParetoCheck.IsEnabled = matrixCommon || row.Task is { Version: not null, Clean: not false };
        ui.BmParetoCheck.ToolTip = ui.BmParetoCheck.IsEnabled
            ? "Une las configuraciones que logran más aciertos sin aumentar el consumo, el tiempo o el costo."
            : "Se requiere una versión identificable de la tarea y una auditoría sin incidencias.";
        ui.MatrixCommon.Visibility = VisibleWhen(matrix.CommonEntries.Length > 0 && rows.Length > 1);
        ui.MatrixCommon.Content = matrixCommon ? "Volver a la tarea" : $"En común ({matrix.CommonEntries.FirstOrDefault()?.DistinctTaskCount ?? 0})";
        ui.MatrixUnits.Text = MatrixPresentation.Units(matrixAxis);
        ui.MatrixNote.Text = matrixCommon
            ? "Cada tarea cuenta una vez. Solo se grafican las configuraciones con el eje medido en todas las tareas comunes."
            : MatrixPresentation.Guide(matrixAxis);
        UpdateMatrixPlot();

        if (!matrixCommon) matrixPager.Page = index / matrixPager.PageSize;
        var (page, _) = matrixPager.Slice(rows);
        var selected = MatrixPresentation.Table(ui, matrix, page, matrixCommon ? null : row.Task,
            matrixColumn, matrixAxis, lastScatterColors, lastScatterColorByEffort, SelectMatrixCell, PrepareMissingCell);
        if (fromChart && selected is not null)
        {
            ui.MatrixGrid.Dispatcher.InvokeAsync(() =>
            {
                if (!selected.IsVisible) return;
                var x = selected.TranslatePoint(new Point(), ui.MatrixScroll).X;
                if (x < 0) ui.MatrixScroll.ScrollToHorizontalOffset(ui.MatrixScroll.HorizontalOffset + x - 3);
                else if (x + selected.ActualWidth > ui.MatrixScroll.ViewportWidth)
                    ui.MatrixScroll.ScrollToHorizontalOffset(ui.MatrixScroll.HorizontalOffset + x + selected.ActualWidth - ui.MatrixScroll.ViewportWidth + 3);
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        Paginator.RenderBar(ui.MatrixPagerBar, ui.MatrixPager, ui.MatrixPageInfo,
            rows.Length, matrixPager, Paginator.CompactTableSizes, () =>
            {
                if (!matrixCommon) matrixTask = matrixPager.Slice(rows).Items[0].Task;
                RenderMatrixSelection();
            });
        MatrixPresentation.Detail(ui, entry, matrixEntries, matrixWindows, matrixAxis,
            !ShowingImportedResults, ui.BmParetoCheck.IsEnabled, OpenMatrixConfiguration);
        RenderScatterLegend(matrixEntries);
        RedrawBenchmarkScatter();
    }

    private void PrepareMissingCell(BenchmarkMatrix.TaskKey task, LeaderboardEntry column)
    {
        var candidate = column.Runs[0].Attempt;
        var variant = BenchmarkMatrix.Variant(column);
        PrepareMatrixRun(task.Name, candidate.Provider, variant.Length > 0 ? variant : candidate.Model, candidate.Effort, candidate.SkillsHash);
    }

    private void OpenMatrixConfiguration(LeaderboardEntry entry)
    {
        var index = Array.FindIndex(lastLeaderboardEntries, item => item.Runs.Any(r => ReferenceEquals(r, entry.Runs[0])));
        if (index < 0) return;
        selectedLeaderboardKey = lastLeaderboardEntries[index].Key;
        bmLeaderboardPager.Page = index / bmLeaderboardPager.PageSize;
        lbDetailOpen = true;
        ResultsUi.AnalysisTabs.SelectedItem = ResultsUi.BmRankingTab;
        ApplyLeaderboardPageAndSelection();
        ResultsUi.BenchmarkGroupDetailCard.Dispatcher.InvokeAsync(
            () => ResultsUi.BenchmarkGroupDetailCard.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }
}

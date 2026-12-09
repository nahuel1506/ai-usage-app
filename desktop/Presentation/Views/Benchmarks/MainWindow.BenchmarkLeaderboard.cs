using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;
using FilterChoice = QuotaLab.Presentation.Views.Benchmarks.BenchmarkResultsTabView.FilterChoice;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private string benchmarkAxisMode = "5h"; // "5h" | "week" | "time" | "api"
    private string lastBenchmarkQuotaWindow = "5h";
    private string heatmapFilterMode = "diff"; // "all" | "diff"
    private bool heatmapFilterUserSet;
    private TestHeatmapData? lastHeatmapData;
    private bool heatmapGridDirty;
    private bool benchmarkShowPareto = true;
    private readonly HashSet<string> excludedLeaderboardModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> excludedLeaderboardEfforts = new(StringComparer.OrdinalIgnoreCase);
    private (string Model, string Provider, int RunCount)[] availableLeaderboardModels = [];
    private (string Effort, int RunCount)[] availableLeaderboardEfforts = [];
    private readonly HashSet<string> comparisonKeys = new(StringComparer.OrdinalIgnoreCase);
    private bool comparisonActive;
    private LeaderboardEntry[] lastLeaderboardEntries = [];
    private BenchmarkDecisionsController? decisionController;

    private void RenderDecisionSections(BenchmarkRun[] runs, int minRuns, bool commonOnly)
    {
        var quotaMode = !ShowingImportedResults && benchmarkAxisMode is "5h" or "week";
        ResultsUi.DecisionTab.Visibility = VisibleWhen(quotaMode && runs.Length > 0);
        if (!quotaMode && decisionController == null) return;
        var sections = quotaMode ? BenchmarkDecisions.ForResults(runs, IsCurrentBenchmark, minRuns, commonOnly) : [];
        decisionController ??= new BenchmarkDecisionsController(ResultsUi.Decisions);
        decisionController.SetResults(sections, benchmarkAxisMode == "week",
            scope => providers[scope.Provider].QuotaFor(scope.Pool),
            scope => providers[scope.Provider] is { LatestSucceeded: true } state ? state.LatestSample : null);
    }

    private LeaderboardRowVm[] lastLeaderboardRowVms = [];
    private Dictionary<string, SolidColorBrush> lastLeaderboardColors = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, SolidColorBrush> lastScatterColors = new(StringComparer.OrdinalIgnoreCase);
    private bool lastScatterColorByEffort;
    private IReadOnlyDictionary<string, WeeklyCalibrationPool> lastWeeklyCalibration = new Dictionary<string, WeeklyCalibrationPool>();
    private string? highlightedLeaderboardSeries;
    private string? selectedLeaderboardKey;
    private bool lbDetailOpen;
    private bool suppressLbSelection;
    private readonly PaginatorState bmLeaderboardPager = new(15);
    private readonly BenchmarkDetailPager leaderboardRunPages = new();

    private sealed record LeaderboardRowVm(
        LeaderboardEntry Entry,
        string RankNum,
        string Model,
        string Provider,
        Brush ModelDotBrush,
        string Effort,
        string SkillsBadge,
        string SkillsHint,
        string ScoreText,
        string ScoreSub,
        string ScoreHint,
        double ScoreBarValue,
        string ScoreBarKey,
        string ScoreColorKey,
        string ShortText,
        string ShortHint,
        string ShortColorKey,
        FontWeight ShortWeight,
        string ShortCoverage,
        string WeekText,
        string WeekHint,
        string WeekColorKey,
        FontWeight WeekWeight,
        string WeekCoverage,
        string ApiText,
        string ApiHint,
        string ApiColorKey,
        FontWeight ApiWeight,
        string DurationText,
        string SampleText,
        string SampleHint)
    {
        public string Configuration => $"{Effort} · {Provider}";
        public bool Included { get; set; }
    }

    private void UpdateBenchmarkComparison(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement source) return;
        switch (source.Tag)
        {
            case "matrixView":
                RefreshResultAxes();
                return;
            case "plot":
                matrixPlotShown = !matrixPlotShown;
                UpdateMatrixPlot();
                return;
            case "commonMatrix":
                matrixCommon = !matrixCommon;
                RenderMatrixSelection();
                return;
            case "matrixScope":
                if (!changingMatrixScope && ResultsUi.MatrixScopePicker.SelectedIndex is var scope && scope >= 0 && scope < matrixScopes.Length)
                {
                    matrixScope = matrixScopes[scope];
                    matrixTask = null;
                    matrixColumn = null;
                    matrixCommon = false;
                    matrixPager.Reset();
                    RenderMatrixSelection();
                }
                return;
            case "pick" when source is CheckBox { DataContext: LeaderboardRowVm row } box:
                if (box.IsChecked == true) comparisonKeys.Add(row.Entry.Key);
                else comparisonKeys.Remove(row.Entry.Key);
                if (!comparisonActive)
                {
                    UpdateComparisonButtons();
                    return;
                }
                if (comparisonKeys.Count < 2) EndBenchmarkComparison();
                break;
            case "batch":
                resultBatchIds = [];
                bmRunsPager.Reset();
                bmDeltaPager.Reset();
                lbDetailOpen = bmDetailOpen = false;
                break;
            case "compare":
                comparisonActive = !comparisonActive && comparisonKeys.Count >= 2;
                ResultsUi.BmCommonTasks.IsChecked = comparisonActive;
                break;
            case "clear":
                comparisonKeys.Clear();
                EndBenchmarkComparison();
                break;
        }
        bmLeaderboardPager.Page = 0;
        RenderBenchmarks();
    }

    private void EndBenchmarkComparison()
    {
        comparisonActive = false;
        ResultsUi.BmCommonTasks.IsChecked = false;
    }

    private void UpdateComparisonButtons()
    {
        ResultsUi.BmCompareButton.Content = comparisonActive ? "Ver todas" : comparisonKeys.Count == 0 ? "Comparar" : $"Comparar ({comparisonKeys.Count})";
        ResultsUi.BmCompareButton.IsEnabled = comparisonKeys.Count >= 2;
        ResultsUi.BmClearComparison.Visibility = VisibleWhen(comparisonKeys.Count > 0);
    }

    private void SelectBenchmarkUnit(object sender, RoutedEventArgs e)
    {
        var unit = (string)((Button)sender).Tag;
        ApplyBenchmarkAxisMode(unit);
    }

    private void SelectBenchmarkWindow(object sender, RoutedEventArgs e)
    {
        var window = (string)((Button)sender).Tag;
        if (window is not ("5h" or "week")) return;
        lastBenchmarkQuotaWindow = window;
        ApplyBenchmarkAxisMode(window);
    }

    private void ApplyBenchmarkAxisMode(string mode)
    {
        if (mode is not ("5h" or "week" or "api" or "time") || mode == benchmarkAxisMode) return;
        benchmarkAxisMode = mode;
        if (mode is "5h" or "week") lastBenchmarkQuotaWindow = mode;
        UpdateBenchmarkAxisButtons();
        if (!ShowingImportedResults) SaveBenchmarkPreferences();
        RenderBenchmarks();
    }

    private void UpdateBenchmarkAxisButtons(QuotaAvailability? available = null, string? displayedMode = null)
    {
        if (ResultsUi.BmTimeBtn is null || ResultsUi.BmUnitApiBtn is null) return;
        var quota = available ?? new QuotaAvailability(true, true);
        ResultsUi.BmUnitApiBtn.Visibility = VisibleWhen(!ShowingImportedResults);
        ResultsUi.BmWindow5hBtn.Visibility = VisibleWhen(quota.HasFiveHours);
        ResultsUi.BmWindowWeekBtn.Visibility = VisibleWhen(quota.HasWeekly);
        Ui.ApplySegmentedSelection(displayedMode ?? benchmarkAxisMode, ResultsUi.BmWindow5hBtn,
            ResultsUi.BmWindowWeekBtn, ResultsUi.BmTimeBtn, ResultsUi.BmUnitApiBtn);
    }

    private void ToggleBenchmarkPareto(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (ReferenceEquals(sender, ResultsUi.BmParetoCheck))
        {
            benchmarkShowPareto = ResultsUi.BmParetoCheck.IsChecked == true;
            if (!ShowingImportedResults) SaveBenchmarkPreferences();
        }
        RedrawBenchmarkScatter();
    }

    private void SelectAllLeaderboardModels(object sender, RoutedEventArgs e)
    {
        excludedLeaderboardModels.Clear();
        highlightedLeaderboardSeries = null;
        bmLeaderboardPager.Reset();
        RenderBenchmarks();
    }

    private void SelectCodexLeaderboardModels(object sender, RoutedEventArgs e) => FilterLeaderboardModelsByProvider("Codex");
    private void SelectAntigravityLeaderboardModels(object sender, RoutedEventArgs e) => FilterLeaderboardModelsByProvider("Antigravity");
    private void SelectClaudeLeaderboardModels(object sender, RoutedEventArgs e) => FilterLeaderboardModelsByProvider("ClaudeCode");

    private void FilterLeaderboardModelsByProvider(string providerName)
    {
        excludedLeaderboardModels.Clear();
        foreach (var item in availableLeaderboardModels)
            if (!string.Equals(item.Provider, providerName, StringComparison.OrdinalIgnoreCase))
                excludedLeaderboardModels.Add(item.Model);
        highlightedLeaderboardSeries = null;
        bmLeaderboardPager.Reset();
        RenderBenchmarks();
    }

    private void ClearLeaderboardModels(object sender, RoutedEventArgs e)
    {
        excludedLeaderboardModels.Clear();
        foreach (var item in availableLeaderboardModels) excludedLeaderboardModels.Add(item.Model);
        highlightedLeaderboardSeries = null;
        bmLeaderboardPager.Reset();
        lbDetailOpen = false;
        selectedLeaderboardKey = null;
        RenderBenchmarks();
    }

    private void SelectAllLeaderboardEfforts(object sender, RoutedEventArgs e)
    {
        excludedLeaderboardEfforts.Clear();
        bmLeaderboardPager.Reset();
        RenderBenchmarks();
    }

    private void ClearLeaderboardEfforts(object sender, RoutedEventArgs e)
    {
        excludedLeaderboardEfforts.Clear();
        foreach (var item in availableLeaderboardEfforts) excludedLeaderboardEfforts.Add(item.Effort);
        bmLeaderboardPager.Reset();
        lbDetailOpen = false;
        selectedLeaderboardKey = null;
        RenderBenchmarks();
    }

    private BenchmarkRun[] FilterLeaderboardModelEffort(IEnumerable<BenchmarkRun> runs) =>
        runs.Where(r =>
        {
            var model = string.IsNullOrWhiteSpace(r.Attempt.Model) ? "Sin modelo" : r.Attempt.Model;
            var effort = string.IsNullOrWhiteSpace(r.Attempt.Effort) ? "Por defecto" : EffortLabel(r.Attempt.Effort);
            return !excludedLeaderboardModels.Contains(model) && !excludedLeaderboardEfforts.Contains(effort);
        }).ToArray();

    private void RenderBenchmarkLeaderboard(IReadOnlyList<BenchmarkRun> allRows, BenchmarkRun[] calibrationHistory)
    {
        lastWeeklyCalibration = ShowingImportedResults ? BenchmarkWeeklyCalibration.BuildMap([])
            : BenchmarkWeeklyCalibration.BuildMap(calibrationHistory.Where(IsCurrentBenchmark), AnalyticsByProvider(), providers[ProviderKind.Codex].AccountScope);
        var scopedRuns = GetFilteredBenchmarkRuns(allRows);
        var quota = ResultWindows(scopedRuns);
        if (!quota.Any && benchmarkAxisMode is "5h" or "week") benchmarkAxisMode = "time";
        else if (benchmarkAxisMode == "5h" && !quota.HasFiveHours && quota.HasWeekly) benchmarkAxisMode = "week";
        else if (benchmarkAxisMode == "week" && !quota.HasWeekly && quota.HasFiveHours) benchmarkAxisMode = "5h";
        if (benchmarkAxisMode is "5h" or "week") lastBenchmarkQuotaWindow = benchmarkAxisMode;

        ResultsUi.LeaderboardShortCol.Visibility = VisibleWhen(benchmarkAxisMode != "api" && quota.HasFiveHours);
        ResultsUi.LeaderboardWeekCol.Visibility = VisibleWhen(benchmarkAxisMode != "api" && quota.HasWeekly);
        ResultsUi.LeaderboardApiCol.Visibility = VisibleWhen(benchmarkAxisMode == "api");
        resultWindows = quota;
        UpdateBenchmarkAxisButtons(quota);
        RenderLeaderboardFilters(scopedRuns);

        var filteredRuns = FilterLeaderboardModelEffort(scopedRuns);
        var minRuns = ResultsUi.BenchmarkFilterMinRuns?.SelectedIndex == 1 ? 3 : 1;
        var entries = BenchmarkLeaderboardEngine.ComputeLeaderboard(filteredRuns, benchmarkAxisMode, minRuns, ResultApiCosts, lastWeeklyCalibration);
        var availableKeys = entries.Select(entry => entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        comparisonKeys.IntersectWith(availableKeys);
        if (comparisonActive && comparisonKeys.Count < 2) EndBenchmarkComparison();
        UpdateComparisonButtons();

        var commonOnly = ResultsUi.BmCommonTasks.IsChecked == true;
        ResultsUi.BmCommonTasks.IsEnabled = commonOnly || entries.Length >= 2;
        if (comparisonActive)
            entries = entries.Where(entry => comparisonKeys.Contains(entry.Key)).ToArray();
        RenderDecisionSections(comparisonActive ? entries.SelectMany(e => e.Runs).ToArray() : filteredRuns, minRuns, commonOnly);
        if (comparisonActive || commonOnly)
        {
            var matchingRuns = commonOnly
                ? BenchmarkLeaderboardEngine.CommonTaskRuns(entries)
                : entries.SelectMany(entry => entry.Runs).ToArray();
            var ranked = BenchmarkLeaderboardEngine.ComputeLeaderboard(matchingRuns, benchmarkAxisMode, minRuns,
                ResultApiCosts, lastWeeklyCalibration);
            entries = ranked.Length == entries.Length ? ranked : [];
        }
        if (benchmarkAxisMode == "time")
        {
            entries = entries.OrderByDescending(e => e.EvaluatedCount > 0).ThenByDescending(e => Math.Round(e.ScorePct, 2))
                .ThenBy(e => e.MedianDurationMs > 0 ? e.MedianDurationMs : double.MaxValue)
                .Select((e, i) => e with { Rank = i + 1 }).ToArray();
        }
        var scope = (commonOnly, entries.Length) switch
        {
            (true, 0) => "Sin tareas en común para esta muestra. Revisá los filtros.",
            (false, 0) => "Sin resultados para estos filtros.",
            (true, _) => entries[0].DistinctTaskCount == 1 ? "1 tarea compartida" : $"{entries[0].DistinctTaskCount} tareas compartidas",
            _ => "Puntaje promedio por tarea",
        };
        if (entries.Length > 1 && entries.All(entry => entry.EvaluatedCount > 0 && entry.DistinctTaskCount == 1)
            && entries.All(entry => entry.ScorePct == entries[0].ScorePct)
            && entries.SelectMany(e => e.Runs).Select(r => r.Task).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            scope = "Empate en el puntaje de esta tarea";
        var metric = benchmarkAxisMode == "time" ? "Mediana de duración"
            : ShowingImportedResults ? quota.Any ? "Cuota del archivo" : "Sin lecturas de cuota"
            : benchmarkAxisMode == "api" ? "Equivalente API estimado"
            : entries.Any(entry => entry.WeekIsEstimated)
                ? "Cuota medida · ≈ estimación"
                : "Mediana de cuota medida";
        ResultsUi.BmScopeSummary.Text = entries.Length == 0 ? scope : $"{scope} · {metric}";
        lastLeaderboardEntries = entries;

        var selectedTaskFilter = ResultsUi.BenchmarkFilterTask?.SelectedItem as string;
        var isSingleTask = !string.IsNullOrWhiteSpace(selectedTaskFilter) && selectedTaskFilter != "Todas las tareas";
        var distinctModels = entries.Select(e => e.Model).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var distinctEfforts = entries.Select(e => e.Effort).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(EffortRank).ToArray();
        lastScatterColorByEffort = distinctModels.Length == 1 && distinctEfforts.Length >= 2;
        lastScatterColors = new Dictionary<string, SolidColorBrush>(StringComparer.OrdinalIgnoreCase);
        if (lastScatterColorByEffort)
        {
            for (var i = 0; i < distinctEfforts.Length; i++)
                lastScatterColors[distinctEfforts[i]] = ChartRenderer.SeriesBrush(i);
        }
        else
        {
            foreach (var kv in lastLeaderboardColors) lastScatterColors[kv.Key] = kv.Value;
        }

        ResultsUi.BmEmptyJumpRunBtn.Visibility = allRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RenderBenchmarkMatrix(entries, allRows.Count == 0);
        lastLeaderboardRowVms = entries.Select(e => BuildLeaderboardRowVm(e, benchmarkAxisMode, isSingleTask)).ToArray();
        ApplyLeaderboardPageAndSelection();
        RenderTestHeatmap(entries);
    }

    private void SelectHeatmapFilter(object sender, RoutedEventArgs e)
    {
        var next = (string)((Button)sender).Tag;
        if (next is not ("all" or "diff") || next == heatmapFilterMode) return;
        heatmapFilterUserSet = true;
        heatmapFilterMode = next;
        RenderTestHeatmap(lastLeaderboardEntries);
    }

    private void ExpandTestHeatmap(object sender, RoutedEventArgs e)
    {
        if (heatmapGridDirty && lastHeatmapData is not null)
            PopulateTestHeatmapGrid(lastHeatmapData);
    }

    private void RenderTestHeatmap(LeaderboardEntry[] entries)
    {
        if (ResultsUi.BenchmarkHeatmapCard is null || ResultsUi.BenchmarkHeatmapGrid is null) return;
        var data = BenchmarkLeaderboardEngine.ComputeTestHeatmap(entries);

        if (data.Columns.Length == 0 || data.Rows.Length == 0)
        {
            lastHeatmapData = null;
            heatmapGridDirty = false;
            ResultsUi.BenchmarkHeatmapCard.Visibility = Visibility.Collapsed;
            ResultsUi.BenchmarkHeatmapGrid.Children.Clear();
            return;
        }

        lastHeatmapData = data;
        ResultsUi.BenchmarkHeatmapCard.Visibility = Visibility.Visible;
        if (!heatmapFilterUserSet)
            heatmapFilterMode = data.DisagreementCount > 0 ? "diff" : "all";
        ResultsUi.BmHeatmapDiffBtn.IsEnabled = data.DisagreementCount > 0;
        if (heatmapFilterMode == "diff" && data.DisagreementCount == 0)
            heatmapFilterMode = "all";
        Ui.ApplySegmentedSelection(heatmapFilterMode, ResultsUi.BmHeatmapAllBtn, ResultsUi.BmHeatmapDiffBtn);

        var visibleCount = heatmapFilterMode == "diff"
            ? data.Rows.Count(r => r.HasDisagreement)
            : data.Rows.Length;

        if (ResultsUi.BenchmarkHeatmapHeaderText is not null)
            ResultsUi.BenchmarkHeatmapHeaderText.Text = $"{data.Rows.Length} tests · {data.Columns.Length} configuraciones"
                + (data.DisagreementCount > 0 ? $" ({data.DisagreementCount} con diferencias)" : "");
        if (ResultsUi.BenchmarkHeatmapSummary is not null)
            ResultsUi.BenchmarkHeatmapSummary.Text = heatmapFilterMode == "diff"
                ? $"{visibleCount} tests con resultados distintos"
                : $"{visibleCount} tests evaluados · verde = 100 %, ámbar = parcial, rojo = 0 %";

        heatmapGridDirty = true;
        if (ResultsUi.BenchmarkHeatmapCard?.IsSelected == true)
            PopulateTestHeatmapGrid(data);
        else if (ResultsUi.BenchmarkHeatmapGrid.Children.Count > 0)
            ResultsUi.BenchmarkHeatmapGrid.Children.Clear();
    }

    private void PopulateTestHeatmapGrid(TestHeatmapData data)
    {
        heatmapGridDirty = false;
        var visibleRows = heatmapFilterMode == "diff"
            ? data.Rows.Where(r => r.HasDisagreement).ToArray()
            : data.Rows;

        var grid = ResultsUi.BenchmarkHeatmapGrid;
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();

        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330), MinWidth = 220 });
        for (var ci = 0; ci < data.Columns.Length; ci++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(106), MinWidth = 94 });

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header row
        for (var ri = 0; ri < visibleRows.Length; ri++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });

        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");
        var border = Ui.Theme("BorderSubtle");
        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var successBg = Ui.Theme("BgSuccessTint");
        var successBorder = Ui.Theme("BorderSuccess");
        var successFg = Ui.Theme("AccentSuccess");
        var warnBg = Ui.Theme("BgWarningTint");
        var warnFg = Ui.Theme("AccentAmber");
        var dangerBg = Ui.Theme("BgDangerTint");
        var dangerBorder = Ui.Theme("BorderDanger");
        var dangerFg = Ui.Theme("AccentDanger");

        var testColHdr = new TextBlock
        {
            Text = "Test",
            FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = muted,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 2, 8, 6),
        };
        Grid.SetRow(testColHdr, 0);
        Grid.SetColumn(testColHdr, 0);
        grid.Children.Add(testColHdr);

        for (var ci = 0; ci < data.Columns.Length; ci++)
        {
            var col = data.Columns[ci];
            var hdr = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(3, 0, 3, 6),
                ToolTip = col.Tooltip,
            };
            hdr.Children.Add(new TextBlock
            {
                Text = col.Header, FontSize = 11, FontWeight = FontWeights.SemiBold,
                Foreground = primary, TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 98, HorizontalAlignment = HorizontalAlignment.Center,
            });
            hdr.Children.Add(new TextBlock
            {
                Text = col.SubHeader, FontSize = 11, Foreground = muted,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 98,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            Grid.SetRow(hdr, 0);
            Grid.SetColumn(hdr, ci + 1);
            grid.Children.Add(hdr);
        }

        for (var ri = 0; ri < visibleRows.Length; ri++)
        {
            var row = visibleRows[ri];
            var lbl = new TextBlock
            {
                Text = row.DisplayLabel,
                FontSize = 11.5,
                FontWeight = row.HasDisagreement ? FontWeights.Medium : FontWeights.Normal,
                Foreground = row.HasDisagreement ? primary : muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 10, 0),
                ToolTip = row.TestId,
            };
            Grid.SetRow(lbl, ri + 1);
            Grid.SetColumn(lbl, 0);
            grid.Children.Add(lbl);

            for (var ci = 0; ci < row.Cells.Length; ci++)
            {
                var cell = row.Cells[ci];
                var (cellBg, cellBorder, cellFg) = cell.PassRatePct switch
                {
                    null => (surfaceAlt, border, muted),
                    >= 99.9 => (successBg, successBorder, successFg),
                    <= 0.1 => (dangerBg, dangerBorder, dangerFg),
                    _ => (warnBg, warnFg, warnFg),
                };
                var box = new Border
                {
                    Background = cellBg,
                    BorderBrush = cellBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Margin = new Thickness(3, 2, 3, 2),
                    ToolTip = cell.Tooltip,
                    Child = new TextBlock
                    {
                        Text = cell.Display,
                        Foreground = cellFg,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                Grid.SetRow(box, ri + 1);
                Grid.SetColumn(box, ci + 1);
                grid.Children.Add(box);
            }
        }
    }

    private void ApplyLeaderboardPageAndSelection()
    {
        var prevLbKey = selectedLeaderboardKey ?? (ResultsUi.BenchmarkLeaderboardGrid.SelectedItem as LeaderboardRowVm)?.Entry.Key;
        var (lbPage, _) = bmLeaderboardPager.Slice(lastLeaderboardRowVms);
        LeaderboardRowVm? matchedLbRow = null;
        suppressLbSelection = true;
        try
        {
            ResultsUi.BenchmarkLeaderboardGrid.ItemsSource = lbPage;
            if (lbDetailOpen && prevLbKey is not null && lbPage.FirstOrDefault(r => r.Entry.Key == prevLbKey) is { } matchEntry)
            {
                ResultsUi.BenchmarkLeaderboardGrid.SelectedItem = matchEntry;
                matchedLbRow = matchEntry;
            }
            else
            {
                ResultsUi.BenchmarkLeaderboardGrid.SelectedItem = null;
                if (lbDetailOpen && prevLbKey is not null && !lbPage.Any(r => r.Entry.Key == prevLbKey))
                {
                    lbDetailOpen = false;
                    selectedLeaderboardKey = null;
                }
            }
        }
        finally { suppressLbSelection = false; }

        if (matchedLbRow is not null)
            ResultsUi.BenchmarkLeaderboardGrid.ScrollIntoView(matchedLbRow);

        Paginator.RenderBar(ResultsUi.BmLeaderboardPagerBar, ResultsUi.BmLeaderboardPager, ResultsUi.BmLeaderboardPageInfo,
            lastLeaderboardRowVms.Length, bmLeaderboardPager, Paginator.TableSizes,
            () => { lbDetailOpen = false; selectedLeaderboardKey = null; ApplyLeaderboardPageAndSelection(); RedrawBenchmarkScatter(); });

        RenderSelectedLeaderboardDetail();
    }

    private void InvalidateLeaderboardFilters()
    {
        if (MountedBenchmarks?.ResultsTab is not { } results) return;
        results.BmModelChoices.Children.Clear();
        results.BmEffortChoices.Children.Clear();
    }

    private void RenderLeaderboardFilters(BenchmarkRun[] scopedRuns)
    {
        if (ResultsUi.BmModelChoices is null || ResultsUi.BmEffortChoices is null) return;

        var models = scopedRuns
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Attempt.Model) ? "Sin modelo" : r.Attempt.Model, StringComparer.OrdinalIgnoreCase)
            .Select(g => (
                Model: g.First().Attempt.Model is { Length: > 0 } m ? m : "Sin modelo",
                Provider: g.GroupBy(r => r.Attempt.Provider).OrderByDescending(p => p.Count()).First().Key,
                RunCount: g.Count()))
            .OrderBy(x => x.Model, TextOrder)
            .ToArray();

        var efforts = scopedRuns
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Attempt.Effort) ? "Por defecto" : EffortLabel(r.Attempt.Effort), StringComparer.OrdinalIgnoreCase)
            .Select(g => (Effort: g.Key, RunCount: g.Count()))
            .OrderBy(x => EffortRank(x.Effort))
            .ThenBy(x => x.Effort, TextOrder)
            .ToArray();

        var modelsChanged = !availableLeaderboardModels.SequenceEqual(models);
        var effortsChanged = !availableLeaderboardEfforts.SequenceEqual(efforts);
        availableLeaderboardModels = models;
        availableLeaderboardEfforts = efforts;

        lastLeaderboardColors = new Dictionary<string, SolidColorBrush>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < models.Length; i++)
            lastLeaderboardColors[models[i].Model] = ChartRenderer.SeriesBrush(i);

        var activeModels = models.Count(m => !excludedLeaderboardModels.Contains(m.Model));
        var activeEfforts = efforts.Count(e => !excludedLeaderboardEfforts.Contains(e.Effort));

        ResultsUi.BmModelsFilter.Visibility = VisibleWhen(models.Length > 0);
        ResultsUi.BmEffortsFilter.Visibility = VisibleWhen(efforts.Length > 0);
        ResultsUi.BmModelsTitle.Content = $"Modelos · {activeModels} de {models.Length}";
        ResultsUi.BmEffortsTitle.Content = $"Esfuerzo · {activeEfforts} de {efforts.Length}";

        ResultsUi.RenderFilterChoices(ResultsUi.BmModelChoices, modelsChanged,
            models.Select(m => new FilterChoice(m.Model, m.RunCount, lastLeaderboardColors[m.Model], m.Provider)),
            excludedLeaderboardModels, OnToggleModelCheck);
        ResultsUi.RenderFilterChoices(ResultsUi.BmEffortChoices, effortsChanged,
            efforts.Select(e => new FilterChoice(e.Effort, e.RunCount)),
            excludedLeaderboardEfforts, OnToggleEffortCheck);
    }

    private void OnToggleModelCheck(string modelName, bool isOn)
    {
        if (isOn) excludedLeaderboardModels.Remove(modelName);
        else excludedLeaderboardModels.Add(modelName);
        if (!isOn && string.Equals(highlightedLeaderboardSeries, modelName, StringComparison.OrdinalIgnoreCase))
            highlightedLeaderboardSeries = null;
        bmLeaderboardPager.Reset();
        RenderBenchmarks();
    }

    private void OnToggleEffortCheck(string effortName, bool isOn)
    {
        if (isOn) excludedLeaderboardEfforts.Remove(effortName);
        else excludedLeaderboardEfforts.Add(effortName);
        bmLeaderboardPager.Reset();
        RenderBenchmarks();
    }

    private void RenderScatterLegend(LeaderboardEntry[] entries)
    {
        if (ResultsUi.BmScatterLegend is null || ResultsUi.BmScatterLegendBar is null) return;
        ResultsUi.BmScatterLegend.Children.Clear();
        var seriesItems = lastScatterColorByEffort
            ? entries.Select(e => e.Effort).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(EffortRank).ToArray()
            : entries.Select(e => e.Model).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (highlightedLeaderboardSeries is not null && !seriesItems.Contains(highlightedLeaderboardSeries, StringComparer.OrdinalIgnoreCase))
            highlightedLeaderboardSeries = null;

        ResultsUi.BmScatterLegendBar.Visibility = seriesItems.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (seriesItems.Length == 0) return;

        var primary = Ui.Theme("TextPrimary");
        var muted = Ui.Theme("TextMuted");
        var tint = Ui.Theme("BgSurfaceTint");

        if (lastScatterColorByEffort)
        {
            ResultsUi.BmScatterLegend.Children.Add(new TextBlock
            {
                Text = "Esfuerzo:",
                Foreground = muted,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 2),
            });
        }

        foreach (var label in seriesItems)
        {
            var color = lastScatterColors.TryGetValue(label, out var c) ? c : ChartRenderer.SeriesBrush(0);
            var isFocused = string.Equals(highlightedLeaderboardSeries, label, StringComparison.OrdinalIgnoreCase);
            var isDimmed = highlightedLeaderboardSeries is not null && !isFocused;

            var inner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            inner.Children.Add(new Ellipse
            {
                Width = 9, Height = 9, Fill = color, Opacity = isDimmed ? 0.3 : 1.0,
                Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            inner.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = isFocused ? primary : (isDimmed ? muted : primary),
                FontSize = 11.8,
                FontWeight = isFocused ? FontWeights.SemiBold : FontWeights.Medium,
                Opacity = isDimmed ? 0.45 : 1.0,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var item = new Border
            {
                Background = isFocused ? tint : Brushes.Transparent,
                BorderBrush = isFocused ? color : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2.5, 8, 2.5),
                Margin = new Thickness(0, 0, 6, 2),
                Cursor = Cursors.Hand,
                Child = inner,
                ToolTip = isFocused ? "Clic para mostrar todos" : $"Clic para resaltar {label} en el gráfico",
            };
            item.MouseLeftButtonUp += (_, _) =>
            {
                highlightedLeaderboardSeries = isFocused ? null : label;
                RenderScatterLegend(matrixEntries);
                RedrawBenchmarkScatter();
            };
            ResultsUi.BmScatterLegend.Children.Add(item);
        }
    }

    private LeaderboardRowVm BuildLeaderboardRowVm(LeaderboardEntry entry, string axisMode, bool isSingleTask)
    {
        var seriesKey = lastScatterColorByEffort ? entry.Effort : entry.Model;
        var dotBrush = lastScatterColors.TryGetValue(seriesKey, out var c) ? c : ChartRenderer.SeriesBrush(0);

        var skillsBadge = entry.HasSkills ? "Con skills" : "Sin skills";
        var hasEval = entry.EvaluatedCount > 0;
        var scoreText = hasEval ? Percent(entry.ScorePct) : "Sin evaluar";
        var scoreSub = !hasEval
            ? ""
            : isSingleTask && entry.SingleTaskTestTotal is > 0 && entry.AvgTestsPassed.HasValue
                ? (entry.EvaluatedCount == 1
                    ? $"{entry.AvgTestsPassed.Value.ToString("0", Locale)}/{entry.SingleTaskTestTotal.Value} tests"
                    : $"{entry.AvgTestsPassed.Value.ToString("0.#", Locale)}/{entry.SingleTaskTestTotal.Value} prom.")
                : entry.DistinctTaskCount > 1
                    ? $"{entry.DistinctTaskCount} tareas"
                    : entry.ScoreStdDev is >= 0.05
                        ? $"±{Percent(entry.ScoreStdDev)}"
                        : (isSingleTask ? "" : "1 tarea");
        var scoreBarVal = hasEval ? Math.Clamp(entry.ScorePct, 0, 100) : 0;
        var scoreBarKey = !hasEval ? "TextMuted" : entry.ScorePct switch
        {
            >= 90 => "AccentSuccess",
            >= 70 => "AccentPrimary",
            >= 40 => "AccentAmber",
            _ => "AccentDanger",
        };
        var scoreColorKey = !hasEval ? "TextMuted" : (entry.ScorePct >= 90 ? "AccentSuccess" : "TextPrimary");

        var shortText = entry.Median5h.HasValue ? Percent(entry.Median5h) : "—";
        var shortHint = entry.Median5h.HasValue
            ? $"Mediana medida de 5 h: {Percent(entry.Median5h)} ({entry.Obs5hCount} de {entry.TotalRuns} corridas con lectura)"
            : "Sin lecturas de cuota 5 h en estas corridas";
        var shortColorKey = entry.Median5h.HasValue ? (axisMode == "5h" ? "AccentPrimary" : "TextPrimary") : "TextMuted";
        var shortWeight = axisMode == "5h" && entry.Median5h.HasValue ? FontWeights.Bold : FontWeights.SemiBold;

        var weekText = !entry.MedianWeek.HasValue ? "—"
            : entry.WeekIsSubOnePct ? "< 1 %"
            : entry.WeekIsEstimated ? $"≈{Percent(entry.MedianWeek)}"
            : Percent(entry.MedianWeek);
        var weekHint = !entry.MedianWeek.HasValue
            ? "Sin lecturas semanales en estas corridas"
            : entry.WeekIsEstimated
                ? $"Mediana semanal estimada: ≈{Percent(entry.MedianWeek)} ({entry.ObsWeekCount} de {entry.TotalRuns} corridas)\n{entry.WeekCalibrationNote}"
                : $"Mediana semanal medida: {Percent(entry.MedianWeek)} ({entry.ObsWeekCount} de {entry.TotalRuns} corridas con lectura)"
                    + (string.IsNullOrEmpty(entry.WeekCalibrationNote) ? "" : $"\n{entry.WeekCalibrationNote}");
        var weekColorKey = entry.MedianWeek.HasValue ? (axisMode == "week" ? "AccentPrimary" : "TextPrimary") : "TextMuted";
        var weekWeight = axisMode == "week" && entry.MedianWeek.HasValue ? FontWeights.Bold : FontWeights.SemiBold;

        var apiCost = entry.MedianApiCost;
        var apiText = apiCost?.FormatCompact() ?? "—";
        var apiHint = apiCost is not null
            ? $"{apiCost.FormatTooltip()}\n({entry.ApiPricedCount} de {entry.TotalRuns} corridas tarifadas)"
            : "Sin desglose de tokens tarifables para estas corridas";
        var apiColorKey = axisMode == "api" && apiCost is not null ? "AccentPurple" : (apiCost is not null ? "TextPrimary" : "TextMuted");
        var apiWeight = axisMode == "api" && apiCost is not null ? FontWeights.Bold : FontWeights.Normal;

        var sampleText = $"{entry.EvaluatedCount}/{entry.TotalRuns}";
        var sampleHint = $"{entry.EvaluatedCount} de {entry.TotalRuns} corridas evaluadas · {entry.PassedRuns} aprobadas al 100 %. Cada tarea aporta el mismo peso al puntaje.";
        string Coverage(int count) => count == 0 ? "Sin lectura" : $"{count} de {entry.TotalRuns}";
        return new LeaderboardRowVm(
            entry,
            entry.Rank.ToString(CultureInfo.InvariantCulture),
            entry.Model, entry.PlanLabel, dotBrush,
            entry.Effort,
            skillsBadge, entry.SkillsHint,
            scoreText, scoreSub, entry.ScoreHint, scoreBarVal, scoreBarKey, scoreColorKey,
            shortText, shortHint, shortColorKey, shortWeight, Coverage(entry.Obs5hCount),
            weekText, weekHint, weekColorKey, weekWeight, Coverage(entry.ObsWeekCount),
            apiText, apiHint, apiColorKey, apiWeight,
            entry.DurationDisplay,
            sampleText, sampleHint)
        {
            Included = comparisonKeys.Contains(entry.Key),
        };
    }

    private void RedrawBenchmarkScatter()
    {
        if (ResultsUi.BenchmarkScatterChart is null || !ResultsUi.BenchmarkScatterChart.IsVisible) return;
        ChartRenderer.DrawBenchmarkScatterChart(
            ResultsUi.BenchmarkScatterChart,
            ResultsUi.BenchmarkScatterEmpty,
            ResultsUi.BmScatterMeta,
            matrixEntries,
            lastScatterColors,
            colorByEffort: lastScatterColorByEffort,
            axisMode: matrixAxis,
            showPareto: benchmarkShowPareto && ResultsUi.BmParetoCheck.IsEnabled,
            selectedKey: matrixColumn,
            highlightedSeries: highlightedLeaderboardSeries,
            yAxisTitle: matrixCommon ? "Aciertos por tarea" : "Aciertos",
            onSelectEntry: entry => SelectMatrixCell(matrixTask, entry.Key, fromChart: true),
            onHover: key => MatrixPresentation.Hover(ResultsUi, key));
    }

    private void SelectLeaderboardEntry(object sender, SelectionChangedEventArgs e)
    {
        if (suppressLbSelection) return;
        if (ResultsUi.BenchmarkLeaderboardGrid.SelectedItem is LeaderboardRowVm row)
        {
            lbDetailOpen = true;
            selectedLeaderboardKey = row.Entry.Key;
        }
        RenderSelectedLeaderboardDetail();
        RedrawBenchmarkScatter();
    }

    private void ClickLeaderboardRow(object sender, MouseButtonEventArgs e)
    {
        if (Ui.FindClickedRowItem<LeaderboardRowVm>(e.OriginalSource as DependencyObject) is { } clicked
            && lbDetailOpen && clicked.Entry.Key == selectedLeaderboardKey)
        {
            CloseLeaderboardDetail();
            e.Handled = true;
        }
    }

    private void CloseLeaderboardDetail()
    {
        lbDetailOpen = false;
        selectedLeaderboardKey = null;
        suppressLbSelection = true;
        try { ResultsUi.BenchmarkLeaderboardGrid.SelectedItem = null; }
        finally { suppressLbSelection = false; }
        if (ResultsUi.BenchmarkGroupDetailCard is not null) ResultsUi.BenchmarkGroupDetailCard.Visibility = Visibility.Collapsed;
        RedrawBenchmarkScatter();
    }

    private void RenderSelectedLeaderboardDetail()
    {
        if (ResultsUi.BenchmarkGroupDetailCard is null || ResultsUi.BenchmarkGroupDetailPanel is null) return;
        ResultsUi.BenchmarkGroupDetailPanel.Children.Clear();
        if (!lbDetailOpen || ResultsUi.BenchmarkLeaderboardGrid.SelectedItem is not LeaderboardRowVm rowVm)
        {
            ResultsUi.BenchmarkGroupDetailCard.Visibility = Visibility.Collapsed;
            return;
        }
        var entry = rowVm.Entry;
        var wasHidden = ResultsUi.BenchmarkGroupDetailCard.Visibility != Visibility.Visible;
        ResultsUi.BenchmarkGroupDetailCard.Visibility = Visibility.Visible;
        if (wasHidden) Motion.RevealDrawer(ResultsUi.BenchmarkGroupDetailCard, bringIntoView: true);

        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");
        var accent = Ui.Theme("AccentPrimary");

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var closeBtn = new Button { Content = "Cerrar detalle", Padding = new Thickness(9, 4, 9, 4), FontSize = 11.5 };
        closeBtn.Click += (_, _) => CloseLeaderboardDetail();
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);

        var titleCol = new StackPanel();
        titleCol.Children.Add(new TextBlock
        {
            Text = $"{entry.RankText} · {entry.Model} ({entry.Effort}) · {(entry.HasSkills ? "Con skills" : "Sin skills")}",
            FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = primary, TextWrapping = TextWrapping.Wrap,
        });
        var summaryParts = new List<string>
        {
            entry.PlanLabel,
            $"{entry.EvaluatedCount} de {entry.TotalRuns} evaluadas",
        };
        if (entry.WeekIsEstimated) summaryParts.Add("≈ Cuota semanal estimada");
        titleCol.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", summaryParts), TextWrapping = TextWrapping.Wrap,
            Foreground = muted, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0),
        });
        header.Children.Add(titleCol);
        ResultsUi.BenchmarkGroupDetailPanel.Children.Add(header);

        void AddMetricItem(WrapPanel host, UIElement content, string? tooltip = null)
        {
            if (host.Children.Count > 0)
            {
                host.Children.Add(new TextBlock
                {
                    Text = "·", Foreground = muted, FontSize = 11,
                    Margin = new Thickness(7, 4, 7, 0), VerticalAlignment = VerticalAlignment.Center,
                });
            }
            if (content is FrameworkElement fe)
            {
                fe.Margin = new Thickness(0, 4, 0, 0);
                if (!string.IsNullOrEmpty(tooltip)) fe.ToolTip = tooltip;
            }
            host.Children.Add(content);
        }

        TextBlock MakeMetricText(string text, Brush fg, FontWeight? weight = null) => new()
        {
            Text = text, Foreground = fg, FontSize = 11.2,
            FontWeight = weight ?? FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center,
        };

        var visibleRuns = leaderboardRunPages.Show(ResultsUi.BenchmarkGroupDetailPanel, entry.Key, entry.Runs,
            RenderSelectedLeaderboardDetail);
        foreach (var run in visibleRuns)
        {
            var att = run.Attempt;
            var (verdictText, verdictBrush) = Ui.FormatVerdict(run);
            var weekRes = BenchmarkWeeklyCalibration.ResolveRun(run, lastWeeklyCalibration);

            var cardBody = new StackPanel();
            var top = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            AddBenchmarkLogAction(actions, run);
            Ui.AddArtifactGradeButtons(actions, run, OpenBenchmarkArtifact, GradeBenchmarkRun, compact: true);
            var delBtn = new Button
            {
                Content = "Eliminar",
                Style = Ui.FindStyle("DangerButton"),
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 11,
                Margin = new Thickness(8, 0, 0, 0),
            };
            SetBenchmarkActionIcon(delBtn, "IconTrashGeo");
            delBtn.Click += (_, _) => DeleteBenchmarkRun(run, VersusEngine.ShortTaskName(run.Task), $"{att.Model} · {att.Effort}", LocalTime(att.Sent));
            actions.Children.Add(delBtn);
            DockPanel.SetDock(actions, Dock.Right);
            top.Children.Add(actions);

            var headline = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            headline.Children.Add(new TextBlock { Text = verdictText, Foreground = verdictBrush, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            headline.Children.Add(new TextBlock { Text = VersusEngine.ShortTaskName(run.Task), Foreground = primary, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            headline.Children.Add(new TextBlock { Text = LocalTime(att.Sent), Foreground = muted, FontSize = 11.2, VerticalAlignment = VerticalAlignment.Center });
            top.Children.Add(headline);
            cardBody.Children.Add(top);

            var metricsRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            var shortReading = att.Measurement(false);
            if (shortReading.ObservedDrop is { } d5)
                AddMetricItem(metricsRow, Ui.BuildDropIndicator(d5, "5 h", fontSize: 11.2));
            else
            {
                var s5 = Ui.FormatReading(shortReading);
                if (s5 != "—") AddMetricItem(metricsRow, MakeMetricText($"5 h: {s5}", muted));
            }
            if (weekRes.Display != "—")
            {
                if (weekRes.EffectiveDrop is > 0 || weekRes.IsSubOnePct)
                {
                    var wWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var weekBrush = accent;
                    wWrap.Children.Add(new TextBlock { Text = "↓ ", Foreground = weekBrush, FontSize = 11.2, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                    wWrap.Children.Add(MakeMetricText(weekRes.Display, weekBrush, FontWeights.SemiBold));
                    wWrap.Children.Add(MakeMetricText(" semanal", muted, FontWeights.Normal));
                    AddMetricItem(metricsRow, wWrap, weekRes.Tooltip);
                }
                else AddMetricItem(metricsRow, MakeMetricText($"Semanal · {weekRes.Display}", muted), weekRes.Tooltip);
            }
            if (run.RunId is not null && ResultApiCosts?.TryGetValue(run.RunId, out var rCost) == true)
                AddMetricItem(metricsRow, MakeMetricText($"API {rCost.FormatCompact()}", benchmarkAxisMode == "api" ? accent : muted), rCost.FormatTooltip());
            AddMetricItem(metricsRow, MakeMetricText(FormatDuration(att.DurationMs), muted));
            if (att.Calls.HasValue || att.TokensTotal.HasValue)
            {
                var stepTok = (att.Calls.HasValue ? $"{Number(att.Calls)} {(att.Calls == 1 ? "paso" : "pasos")}" : "")
                    + (att.Calls.HasValue && att.TokensTotal.HasValue ? " · " : "")
                    + (att.TokensTotal.HasValue ? $"{CompactTokens(att.TokensTotal.Value)} tokens" : "");
                var cacheTip = att.CacheHitPct.HasValue ? $"Caché intra-corrida: {Percent(att.CacheHitPct)}" : null;
                AddMetricItem(metricsRow, MakeMetricText(stepTok, muted), cacheTip);
            }
            if (att.SkillsActivated is { Length: > 0 } act)
                AddMetricItem(metricsRow, MakeMetricText($"{act.Length} {(act.Length == 1 ? "skill usada" : "skills usadas")}", accent, FontWeights.SemiBold), $"Activadas: {string.Join(", ", act)}");
            cardBody.Children.Add(metricsRow);

            if (BenchmarkTestList.Build(run.Evaluation) is { } tests)
                cardBody.Children.Add(tests);

            ResultsUi.BenchmarkGroupDetailPanel.Children.Add(new Border
            {
                Style = Ui.FindStyle("FlatGroup"),
                Margin = new Thickness(0, 0, 0, 7), Child = cardBody,
            });
        }
    }
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private string benchmarkAxisMode = "5h"; // "5h" | "week" | "api"
    private string lastBenchmarkQuotaWindow = "5h";
    private string heatmapFilterMode = "diff"; // "all" | "diff"
    private bool heatmapFilterUserSet;
    private TestHeatmapData? lastHeatmapData;
    private bool heatmapGridDirty;
    private bool benchmarkShowPareto = true;
    private readonly ReentrancyGuard filterMenusGuard = new();
    private readonly HashSet<string> excludedLeaderboardModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> excludedLeaderboardEfforts = new(StringComparer.OrdinalIgnoreCase);
    private (string Model, string Provider, int RunCount)[] availableLeaderboardModels = [];
    private (string Effort, int RunCount)[] availableLeaderboardEfforts = [];
    private LeaderboardEntry[] lastLeaderboardEntries = [];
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

    private sealed record LeaderboardRowVm(
        LeaderboardEntry Entry,
        string RankNum,
        Brush RankBg,
        Brush RankBorder,
        Brush RankFg,
        string Model,
        string Provider,
        Brush ModelDotBrush,
        string Effort,
        string SkillsBadge,
        string SkillsHint,
        Brush SkillsBg,
        Brush SkillsBorder,
        Brush SkillsFg,
        string ScoreText,
        string ScoreSub,
        string ScoreHint,
        double ScoreBarValue,
        Brush ScoreBarBrush,
        Brush ScoreFg,
        string ShortText,
        string ShortHint,
        Brush ShortFg,
        FontWeight ShortWeight,
        bool ShortHasDrop,
        string WeekText,
        string WeekHint,
        Brush WeekFg,
        FontWeight WeekWeight,
        bool WeekHasDrop,
        string ApiText,
        string ApiHint,
        Brush ApiFg,
        FontWeight ApiWeight,
        string DurationText,
        string SampleText,
        string SampleHint,
        Brush SampleBg,
        Brush SampleBorder,
        Brush SampleFg);

    private void SelectBenchmarkUnit(object sender, RoutedEventArgs e)
    {
        var unit = (string)((Button)sender).Tag;
        var nextMode = unit == "api"
            ? "api"
            : lastBenchmarkQuotaWindow is "week" ? "week" : "5h";
        ApplyBenchmarkAxisMode(nextMode);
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
        if (mode is not ("5h" or "week" or "api") || mode == benchmarkAxisMode) return;
        benchmarkAxisMode = mode;
        if (mode is "5h" or "week") lastBenchmarkQuotaWindow = mode;
        UpdateBenchmarkAxisButtons();
        SaveBenchmarkPreferences();
        RenderBenchmarks();
    }

    private void UpdateBenchmarkAxisButtons(QuotaAvailability? available = null)
    {
        if (ResultsUi.BmUnitQuotaBtn is null || ResultsUi.BmUnitApiBtn is null) return;
        var quota = available ?? new QuotaAvailability(true, true);
        var isApi = benchmarkAxisMode == "api" || !quota.Any;
        ResultsUi.BmUnitQuotaBtn.Visibility = VisibleWhen(quota.Any);
        Ui.ApplySegmentedSelection(isApi ? "api" : "quota", ResultsUi.BmUnitQuotaBtn, ResultsUi.BmUnitApiBtn);

        ResultsUi.BmWindowToggleBox.Visibility = VisibleWhen(!isApi && quota.HasFiveHours && quota.HasWeekly);
        Ui.ApplySegmentedSelection(benchmarkAxisMode == "week" ? "week" : "5h",
            ResultsUi.BmWindow5hBtn, ResultsUi.BmWindowWeekBtn);
    }

    private void ToggleBenchmarkPareto(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        benchmarkShowPareto = ResultsUi.BmParetoCheck?.IsChecked == true;
        SaveBenchmarkPreferences();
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

    private void RenderBenchmarkLeaderboard(IReadOnlyList<BenchmarkRun> allRows)
    {
        lastWeeklyCalibration = BenchmarkWeeklyCalibration.BuildMap(allRows, AnalyticsByProvider());
        var scopedRuns = GetFilteredBenchmarkRuns(allRows);
        var quota = BenchmarkWindows(scopedRuns);
        if (!quota.Any) benchmarkAxisMode = "api";
        else if (benchmarkAxisMode == "5h" && !quota.HasFiveHours && quota.HasWeekly) benchmarkAxisMode = "week";
        else if (benchmarkAxisMode == "week" && !quota.HasWeekly && quota.HasFiveHours) benchmarkAxisMode = "5h";
        if (benchmarkAxisMode is "5h" or "week") lastBenchmarkQuotaWindow = benchmarkAxisMode;

        ResultsUi.LeaderboardShortCol.Visibility = VisibleWhen(benchmarkAxisMode == "5h" && quota.HasFiveHours);
        ResultsUi.LeaderboardWeekCol.Visibility = VisibleWhen(benchmarkAxisMode == "week" && quota.HasWeekly);
        ResultsUi.LeaderboardApiCol.Visibility = VisibleWhen(benchmarkAxisMode == "api");
        UpdateBenchmarkAxisButtons(quota);
        RenderLeaderboardFilterMenus(scopedRuns);

        var filteredRuns = FilterLeaderboardModelEffort(scopedRuns);
        var minRuns = ResultsUi.BenchmarkFilterMinRuns?.SelectedIndex == 1 ? 3 : 1;
        var entries = BenchmarkLeaderboardEngine.ComputeLeaderboard(filteredRuns, benchmarkAxisMode, minRuns, benchmarkApiCosts, lastWeeklyCalibration);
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

        ResultsUi.BmScatterTitle.Text = benchmarkAxisMode switch
        {
            "week" => "Score vs cuota semanal",
            "api" => "Score vs costo equivalente API (USD)",
            _ when quota.HasFiveHours => "Score vs cuota de 5 h",
            _ => "Puntaje de las pruebas",
        };
        if (ResultsUi.BmScatterScopeLabel is not null)
        {
            var scopeBase = isSingleTask ? VersusEngine.ShortTaskName(selectedTaskFilter!) : "Promedio ponderado";
            ResultsUi.BmScatterScopeLabel.Text = distinctModels.Length == 1 ? $"· {distinctModels[0]} · {scopeBase}" : $"· {scopeBase}";
        }
        ResultsUi.BmEmptyJumpRunBtn.Visibility = allRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RenderScatterLegend(entries);
        lastLeaderboardRowVms = entries.Select(e => BuildLeaderboardRowVm(e, benchmarkAxisMode, isSingleTask)).ToArray();
        ApplyLeaderboardPageAndSelection();
        RedrawBenchmarkScatter();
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
        var data = BenchmarkLeaderboardEngine.ComputeTestHeatmap(
            entries,
            BenchmarkStore.HumanizeTestName,
            BenchmarkStore.ExtractFailedTests);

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
            ResultsUi.BenchmarkHeatmapHeaderText.Text = $"Mapa de calor · {data.Rows.Length} tests × {data.Columns.Length} configs"
                + (data.DisagreementCount > 0 ? $" ({data.DisagreementCount} con diferencias)" : "");
        if (ResultsUi.BenchmarkHeatmapSummary is not null)
            ResultsUi.BenchmarkHeatmapSummary.Text = heatmapFilterMode == "diff"
                ? $"Mostrando los {visibleCount} tests donde divergen los modelos"
                : $"{visibleCount} tests evaluados · verde = 100 %, ámbar = parcial, rojo = 0 %";

        heatmapGridDirty = true;
        if (ResultsUi.BenchmarkHeatmapExpander?.IsExpanded == true)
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
                Text = col.SubHeader, FontSize = 10, Foreground = muted,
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
            () => { lbDetailOpen = false; selectedLeaderboardKey = null; ApplyLeaderboardPageAndSelection(); RedrawBenchmarkScatter(); },
            lastLeaderboardRowVms.Length > 0 ? "Hacé clic en una fila (o marcador del gráfico) para inspeccionar sus corridas." : null);

        RenderSelectedLeaderboardDetail();
    }

    private void InvalidateLeaderboardFilterMenus()
    {
        ResultsUi?.BmModelsMenuList?.Children.Clear();
        ResultsUi?.BmEffortsMenuList?.Children.Clear();
    }

    private void RenderLeaderboardFilterMenus(BenchmarkRun[] scopedRuns)
    {
        if (ResultsUi.BmModelsMenuList is null || ResultsUi.BmEffortsMenuList is null) return;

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

        if (ResultsUi.BmModelsDropBtn is not null) ResultsUi.BmModelsDropBtn.IsEnabled = models.Length > 0;
        if (ResultsUi.BmEffortsDropBtn is not null) ResultsUi.BmEffortsDropBtn.IsEnabled = efforts.Length > 0;

        UpdateDropdownCountBadge(ResultsUi.BmModelsCountText, ResultsUi.BmModelsBadge, activeModels, models.Length);
        UpdateDropdownCountBadge(ResultsUi.BmEffortsCountText, ResultsUi.BmEffortsBadge, activeEfforts, efforts.Length);

        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var borderSubtle = Ui.Theme("BorderSubtle");
        var textPrimary = Ui.Theme("TextPrimary");
        var textMuted = Ui.Theme("TextMuted");

        // Only rebuild menu trees when options actually changed or empty (never while popup is open)
        if ((modelsChanged || ResultsUi.BmModelsMenuList.Children.Count == 0) && ResultsUi.BmModelsPopup?.IsOpen != true)
        {
            ResultsUi.BmModelsMenuList.Children.Clear();
            foreach (var item in models)
            {
                var modelName = item.Model;
                var dotBrush = lastLeaderboardColors[modelName];
                var provBadge = new Border
                {
                    Background = surfaceAlt, BorderBrush = borderSubtle, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = item.Provider, Foreground = textMuted, FontSize = 11 },
                };
                var label = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                label.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = dotBrush, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
                label.Children.Add(new TextBlock
                {
                    Text = modelName, Foreground = textPrimary, FontSize = 12, FontWeight = FontWeights.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                });
                ResultsUi.BmModelsMenuList.Children.Add(Ui.BuildPopupCheckRow(
                    modelName, !excludedLeaderboardModels.Contains(modelName), label, provBadge, OnToggleModelCheck));
            }
        }
        else
        {
            using (filterMenusGuard.Enter())
                Ui.SyncPopupChecks(ResultsUi.BmModelsMenuList, name => !excludedLeaderboardModels.Contains(name));
        }

        if ((effortsChanged || ResultsUi.BmEffortsMenuList.Children.Count == 0) && ResultsUi.BmEffortsPopup?.IsOpen != true)
        {
            ResultsUi.BmEffortsMenuList.Children.Clear();
            foreach (var item in efforts)
            {
                var effortName = item.Effort;
                var countLbl = new TextBlock
                {
                    Text = $"{item.RunCount}", Foreground = textMuted, FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 2, 0),
                };
                var label = new TextBlock
                {
                    Text = effortName, Foreground = textPrimary, FontSize = 12, FontWeight = FontWeights.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ResultsUi.BmEffortsMenuList.Children.Add(Ui.BuildPopupCheckRow(
                    effortName, !excludedLeaderboardEfforts.Contains(effortName), label, countLbl, OnToggleEffortCheck));
            }
        }
        else
        {
            using (filterMenusGuard.Enter())
                Ui.SyncPopupChecks(ResultsUi.BmEffortsMenuList, name => !excludedLeaderboardEfforts.Contains(name));
        }
    }

    private void OnToggleModelCheck(string modelName, bool isOn)
    {
        if (filterMenusGuard.IsActive) return;
        if (isOn) excludedLeaderboardModels.Remove(modelName);
        else excludedLeaderboardModels.Add(modelName);
        if (!isOn && string.Equals(highlightedLeaderboardSeries, modelName, StringComparison.OrdinalIgnoreCase))
            highlightedLeaderboardSeries = null;
        bmLeaderboardPager.Reset();
        RenderBenchmarks();
    }

    private void OnToggleEffortCheck(string effortName, bool isOn)
    {
        if (filterMenusGuard.IsActive) return;
        if (isOn) excludedLeaderboardEfforts.Remove(effortName);
        else excludedLeaderboardEfforts.Add(effortName);
        bmLeaderboardPager.Reset();
        RenderBenchmarks();
    }

    private static void UpdateDropdownCountBadge(TextBlock? text, Border? badge, int active, int total)
    {
        if (text is null || badge is null) return;
        var accent = Ui.Theme("AccentPrimary");
        var muted = Ui.Theme("TextMuted");
        var tint = Ui.Theme("BgSurfaceTint");
        var borderTint = Ui.Theme("BorderTint");
        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var borderSubtle = Ui.Theme("BorderSubtle");

        if (total == 0)
        {
            text.Text = "—";
            text.Foreground = muted;
            badge.Background = surfaceAlt;
            badge.BorderBrush = borderSubtle;
        }
        else if (active == total)
        {
            text.Text = $"Todos ({total})";
            text.Foreground = muted;
            badge.Background = surfaceAlt;
            badge.BorderBrush = borderSubtle;
        }
        else
        {
            text.Text = $"{active} / {total}";
            text.Foreground = accent;
            badge.Background = tint;
            badge.BorderBrush = borderTint;
        }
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
                RenderScatterLegend(lastLeaderboardEntries);
                RedrawBenchmarkScatter();
            };
            ResultsUi.BmScatterLegend.Children.Add(item);
        }
    }

    private LeaderboardRowVm BuildLeaderboardRowVm(LeaderboardEntry entry, string axisMode, bool isSingleTask)
    {
        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var borderSubtle = Ui.Theme("BorderSubtle");
        var tint = Ui.Theme("BgSurfaceTint");
        var borderTint = Ui.Theme("BorderTint");
        var successTint = Ui.Theme("BgSuccessTint");
        var borderSuccess = Ui.Theme("BorderSuccess");
        var partialBg = Ui.Theme("BgWarningTint");
        var primary = Ui.Theme("TextPrimary");
        var muted = Ui.Theme("TextMuted");
        var accent = Ui.Theme("AccentPrimary");
        var teal = Ui.Theme("AccentSecondary");
        var success = Ui.Theme("AccentSuccess");
        var amber = Ui.Theme("AccentAmber");
        var danger = Ui.Theme("AccentDanger");
        var purple = Ui.Theme("AccentPurple");

        var (rankBg, rankBorder, rankFg) = entry.Rank switch
        {
            1 => (partialBg, amber, amber),
            2 => (tint, borderTint, accent),
            3 => (surfaceAlt, borderSubtle, primary),
            _ => (Brushes.Transparent, Brushes.Transparent, muted),
        };

        var seriesKey = lastScatterColorByEffort ? entry.Effort : entry.Model;
        var dotBrush = lastScatterColors.TryGetValue(seriesKey, out var c) ? c : ChartRenderer.SeriesBrush(0);

        var skillsBadge = entry.HasSkills ? "Con skills" : "—";
        var skillsBg = entry.HasSkills ? tint : Brushes.Transparent;
        var skillsBorder = entry.HasSkills ? borderTint : Brushes.Transparent;
        var skillsFg = entry.HasSkills ? accent : muted;

        var hasEval = entry.EvaluatedCount > 0;
        var scoreText = hasEval ? Percent(entry.ScorePct) : "Sin evaluar";
        var scoreSub = !hasEval
            ? $"{entry.TotalRuns} sin vered."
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
        var scoreBarBrush = !hasEval ? muted : entry.ScorePct switch
        {
            >= 90 => success,
            >= 70 => accent,
            >= 40 => amber,
            _ => danger,
        };
        var scoreFg = !hasEval ? muted : (entry.ScorePct >= 90 ? success : primary);

        var shortText = entry.Median5h.HasValue ? Percent(entry.Median5h) : "—";
        var shortHint = entry.Median5h.HasValue
            ? $"Mediana de cuota 5 h: {Percent(entry.Median5h)} ({entry.Obs5hCount} de {entry.TotalRuns} corridas con lectura)"
            : "Sin lecturas de cuota 5 h en estas corridas";
        var shortFg = entry.Median5h.HasValue ? (axisMode == "5h" ? accent : primary) : muted;
        var shortWeight = axisMode == "5h" && entry.Median5h.HasValue ? FontWeights.Bold : FontWeights.SemiBold;

        var weekText = !entry.MedianWeek.HasValue ? "—"
            : entry.WeekIsSubOnePct ? "< 1 %"
            : entry.WeekIsEstimated ? $"~{Percent(entry.MedianWeek)}"
            : Percent(entry.MedianWeek);
        var weekHint = !entry.MedianWeek.HasValue
            ? "Sin lecturas semanales en estas corridas"
            : entry.WeekIsEstimated
                ? $"Mediana semanal estimada: ~{Percent(entry.MedianWeek)} ({entry.ObsWeekCount} de {entry.TotalRuns} corridas)\n{entry.WeekCalibrationNote}"
                : $"Mediana semanal: {Percent(entry.MedianWeek)} ({entry.ObsWeekCount} de {entry.TotalRuns} corridas con lectura)"
                    + (string.IsNullOrEmpty(entry.WeekCalibrationNote) ? "" : $"\n{entry.WeekCalibrationNote}");
        var weekFg = entry.MedianWeek.HasValue ? (axisMode == "week" ? accent : primary) : muted;
        var weekWeight = axisMode == "week" && entry.MedianWeek.HasValue ? FontWeights.Bold : FontWeights.SemiBold;

        var apiCost = entry.MedianApiCost;
        var apiText = apiCost?.FormatCompact() ?? "—";
        var apiHint = apiCost is not null
            ? $"{apiCost.FormatTooltip()}\n({entry.ApiPricedCount} de {entry.TotalRuns} corridas tarifadas)"
            : "Sin desglose de tokens tarifables para estas corridas";
        var apiFg = axisMode == "api" && apiCost is not null ? purple : (apiCost is not null ? primary : muted);
        var apiWeight = axisMode == "api" && apiCost is not null ? FontWeights.Bold : FontWeights.Normal;

        var reliable = entry.EvaluatedCount >= 3;
        var sampleText = $"n={entry.EvaluatedCount}";
        var sampleBg = reliable ? successTint : surfaceAlt;
        var sampleBorder = reliable ? borderSuccess : borderSubtle;
        var sampleFg = reliable ? success : muted;
        var sampleHint = $"{entry.EvaluatedCount} {(entry.EvaluatedCount == 1 ? "corrida evaluada" : "corridas evaluadas")} ({entry.PassedRuns}/{entry.EvaluatedCount} aprobadas al 100 %)"
            + (reliable ? "\nMuestra estable (≥ 3 corridas)." : "\nCorré al menos 3 repeticiones para promedios más estables.");

        var shortHasDrop = entry.Median5h is > 0;
        var weekHasDrop = entry.MedianWeek is > 0 || entry.WeekIsSubOnePct;
        return new LeaderboardRowVm(
            entry,
            entry.Rank.ToString(CultureInfo.InvariantCulture),
            rankBg, rankBorder, rankFg,
            entry.Model, entry.Provider, dotBrush,
            entry.Effort,
            skillsBadge, entry.SkillsHint, skillsBg, skillsBorder, skillsFg,
            scoreText, scoreSub, entry.ScoreHint, scoreBarVal, scoreBarBrush, scoreFg,
            shortText, shortHint, shortFg, shortWeight, shortHasDrop,
            weekText, weekHint, weekFg, weekWeight, weekHasDrop,
            apiText, apiHint, apiFg, apiWeight,
            entry.DurationDisplay,
            sampleText, sampleHint, sampleBg, sampleBorder, sampleFg);
    }

    private void RedrawBenchmarkScatter()
    {
        if (ResultsUi.BenchmarkScatterChart is null || !ResultsUi.BenchmarkScatterChart.IsVisible) return;
        var selectedTaskFilter = ResultsUi.BenchmarkFilterTask?.SelectedItem as string;
        var yTitle = !string.IsNullOrWhiteSpace(selectedTaskFilter) && selectedTaskFilter != "Todas las tareas"
            ? $"Score · {VersusEngine.ShortTaskName(selectedTaskFilter)} (%)"
            : "Score promedio (% tests aprobados)";
        ChartRenderer.DrawBenchmarkScatterChart(
            ResultsUi.BenchmarkScatterChart,
            ResultsUi.BenchmarkScatterEmpty,
            ResultsUi.BmScatterMeta,
            lastLeaderboardEntries,
            lastScatterColors,
            colorByEffort: lastScatterColorByEffort,
            axisMode: benchmarkAxisMode,
            showPareto: benchmarkShowPareto,
            selectedKey: lbDetailOpen ? selectedLeaderboardKey : null,
            highlightedSeries: highlightedLeaderboardSeries,
            yAxisTitle: yTitle,
            onSelectEntry: entry =>
            {
                if (lbDetailOpen && selectedLeaderboardKey == entry.Key)
                {
                    CloseLeaderboardDetail();
                    return;
                }
                selectedLeaderboardKey = entry.Key;
                lbDetailOpen = true;
                var idx = Array.FindIndex(lastLeaderboardEntries, e => e.Key == entry.Key);
                if (idx >= 0) bmLeaderboardPager.Page = idx / bmLeaderboardPager.PageSize;
                ApplyLeaderboardPageAndSelection();
                RedrawBenchmarkScatter();
            });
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

        var surface = Ui.Theme("BgSurface");
        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var border = Ui.Theme("BorderSubtle");
        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");
        var danger = Ui.Theme("AccentDanger");
        var accent = Ui.Theme("AccentPrimary");

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var closeBtn = new Button { Content = "Cerrar ✕", Padding = new Thickness(9, 4, 9, 4), FontSize = 11.5 };
        closeBtn.Click += (_, _) => CloseLeaderboardDetail();
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);

        var titleCol = new StackPanel();
        titleCol.Children.Add(new TextBlock
        {
            Text = $"{entry.RankText} · {entry.Model} ({entry.Effort}) · {(entry.HasSkills ? "Con skills" : "Sin skills")}",
            FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = primary,
        });
        var summaryParts = new List<string>
        {
            entry.Provider,
            $"{entry.TotalRuns} {(entry.TotalRuns == 1 ? "corrida" : "corridas")}",
            $"Score {Percent(entry.ScorePct)}",
        };
        if (entry.Median5h.HasValue) summaryParts.Add($"5 h {Percent(entry.Median5h)}");
        if (entry.MedianWeek.HasValue) summaryParts.Add($"Sem. {(entry.WeekIsSubOnePct ? "< 1 %" : entry.WeekIsEstimated ? "~" + Percent(entry.MedianWeek) : Percent(entry.MedianWeek))}");
        if (entry.MedianApiCost is { } medCost) summaryParts.Add($"API {medCost.FormatCompact()}");
        summaryParts.Add($"Tiempo {entry.DurationDisplay}");
        titleCol.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", summaryParts),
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

        foreach (var run in entry.Runs)
        {
            var att = run.Attempt;
            var (verdictText, verdictBrush) = Ui.FormatVerdict(run);
            var weekRes = BenchmarkWeeklyCalibration.ResolveRun(run, lastWeeklyCalibration);

            var cardBody = new StackPanel();
            var top = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (BuildAttemptLogButton(run) is { } logBtn)
            {
                logBtn.Content = "Log";
                logBtn.Padding = new Thickness(8, 3, 8, 3);
                logBtn.FontSize = 11;
                logBtn.Margin = new Thickness(0, 0, 6, 0);
                actions.Children.Add(logBtn);
            }
            Ui.AddArtifactGradeButtons(actions, run, OpenBenchmarkArtifact, GradeBenchmarkRun, compact: true);
            var delBtn = new Button
            {
                Content = "Eliminar",
                Style = Ui.FindStyle("DangerButton"),
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 11,
                Margin = new Thickness(8, 0, 0, 0),
            };
            delBtn.Click += (_, _) => DeleteBenchmarkRun(run, VersusEngine.ShortTaskName(run.Task), $"{att.Model} · {att.Effort}", LocalTime(att.Sent));
            actions.Children.Add(delBtn);
            DockPanel.SetDock(actions, Dock.Right);
            top.Children.Add(actions);

            var headline = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            headline.Children.Add(new TextBlock { Text = verdictText, Foreground = verdictBrush, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            headline.Children.Add(new TextBlock { Text = VersusEngine.ShortTaskName(run.Task), Foreground = primary, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            headline.Children.Add(new TextBlock { Text = LocalTime(att.Sent), Foreground = muted, FontSize = 11.2, VerticalAlignment = VerticalAlignment.Center });
            top.Children.Add(headline);
            cardBody.Children.Add(top);

            var metricsRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            if (att.Short is { Status: "observed", Drop: { } d5 })
                AddMetricItem(metricsRow, Ui.BuildDropIndicator(d5, "5 h", fontSize: 11.2));
            else
            {
                var s5 = Ui.FormatReading(att.Short);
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
                    wWrap.Children.Add(MakeMetricText(" sem.", muted, FontWeights.Normal));
                    AddMetricItem(metricsRow, wWrap, weekRes.Tooltip);
                }
                else AddMetricItem(metricsRow, MakeMetricText($"Sem.: {weekRes.Display}", muted), weekRes.Tooltip);
            }
            if (run.RunId is not null && benchmarkApiCosts.TryGetValue(run.RunId, out var rCost))
                AddMetricItem(metricsRow, MakeMetricText($"API {rCost.FormatCompact()}", benchmarkAxisMode == "api" ? accent : muted), rCost.FormatTooltip());
            AddMetricItem(metricsRow, MakeMetricText(FormatDuration(att.DurationMs), muted));
            if (att.Calls.HasValue || att.TokensTotal.HasValue)
            {
                var stepTok = (att.Calls.HasValue ? $"{Number(att.Calls)} p." : "")
                    + (att.Calls.HasValue && att.TokensTotal.HasValue ? " · " : "")
                    + (att.TokensTotal.HasValue ? CompactTokens(att.TokensTotal.Value) : "");
                var cacheTip = att.CacheHitPct.HasValue ? $"Caché intra-corrida: {Percent(att.CacheHitPct)}" : null;
                AddMetricItem(metricsRow, MakeMetricText(stepTok, muted), cacheTip);
            }
            if (att.SkillsActivated is { Length: > 0 } act)
                AddMetricItem(metricsRow, MakeMetricText($"{act.Length} {(act.Length == 1 ? "skill usada" : "skills usadas")}", accent, FontWeights.SemiBold), $"Activadas: {string.Join(", ", act)}");
            cardBody.Children.Add(metricsRow);

            // Only show failed tests directly (compact); keep passing tests cleanly collapsed in a bounded scrollable list
            if (Ui.BuildFailedTestsSummary(run.Evaluation, leftMargin: 2, overflowSuffix: " (expandí la lista abajo)") is { } failPanel)
                cardBody.Children.Add(failPanel);

            if (Ui.BuildTestBreakdownExpander(run.Evaluation, expandFailures: false) is { } exp)
                cardBody.Children.Add(exp);

            ResultsUi.BenchmarkGroupDetailPanel.Children.Add(new Border
            {
                Background = surfaceAlt, BorderBrush = border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 0, 7), Child = cardBody,
            });
        }
    }
}

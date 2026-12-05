using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AIUsage.Core.Models;
using AIUsage.Modules.Benchmarks.Domain;
using AIUsage.Modules.Benchmarks.Storage;
using AIUsage.Presentation.Charts;
using AIUsage.Presentation.Shared;
using static AIUsage.Core.Formatting.Formatters;

namespace AIUsage;

public partial class MainWindow
{
    private string benchmarkAxisMode = "5h"; // "5h" | "week" | "api"
    private bool benchmarkShowPareto = true;
    private bool updatingAaChecks;
    private readonly HashSet<string> excludedLeaderboardModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> excludedLeaderboardEfforts = new(StringComparer.OrdinalIgnoreCase);
    private (string Model, string Provider, int RunCount)[] availableLeaderboardModels = [];
    private (string Effort, int RunCount)[] availableLeaderboardEfforts = [];
    private LeaderboardEntry[] lastLeaderboardEntries = [];
    private LeaderboardRowVm[] lastLeaderboardRowVms = [];
    private Dictionary<string, SolidColorBrush> lastLeaderboardColors = new(StringComparer.OrdinalIgnoreCase);
    private string? highlightedLeaderboardModel;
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
        string WeekText,
        string WeekHint,
        Brush WeekFg,
        FontWeight WeekWeight,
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

    private void SelectBenchmarkAxis(object sender, RoutedEventArgs e)
    {
        var mode = (string)((Button)sender).Tag;
        if (mode is not ("5h" or "week" or "api") || mode == benchmarkAxisMode) return;
        benchmarkAxisMode = mode;
        UpdateBenchmarkAxisButtons();
        RenderBenchmarks();
    }

    private void UpdateBenchmarkAxisButtons()
    {
        if (ResultsUi.BmAxis5hBtn is null || ResultsUi.BmAxisWeekBtn is null || ResultsUi.BmAxisApiBtn is null) return;
        Ui.ApplySegmentedSelection(benchmarkAxisMode, ResultsUi.BmAxis5hBtn, ResultsUi.BmAxisWeekBtn, ResultsUi.BmAxisApiBtn);
    }

    private void ToggleBenchmarkPareto(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        benchmarkShowPareto = ResultsUi.BmParetoCheck?.IsChecked == true;
        RedrawBenchmarkScatter();
    }

    private void SelectAllLeaderboardModels(object sender, RoutedEventArgs e)
    {
        excludedLeaderboardModels.Clear();
        highlightedLeaderboardModel = null;
        bmLeaderboardPager.Reset();
        RenderBenchmarks();
    }

    private void SelectCodexLeaderboardModels(object sender, RoutedEventArgs e) => FilterLeaderboardModelsByProvider("Codex");
    private void SelectAntigravityLeaderboardModels(object sender, RoutedEventArgs e) => FilterLeaderboardModelsByProvider("Antigravity");

    private void FilterLeaderboardModelsByProvider(string providerName)
    {
        excludedLeaderboardModels.Clear();
        foreach (var item in availableLeaderboardModels)
            if (!string.Equals(item.Provider, providerName, StringComparison.OrdinalIgnoreCase))
                excludedLeaderboardModels.Add(item.Model);
        highlightedLeaderboardModel = null;
        bmLeaderboardPager.Reset();
        RenderBenchmarks();
    }

    private void ClearLeaderboardModels(object sender, RoutedEventArgs e)
    {
        excludedLeaderboardModels.Clear();
        foreach (var item in availableLeaderboardModels) excludedLeaderboardModels.Add(item.Model);
        highlightedLeaderboardModel = null;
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

    private void RenderBenchmarkLeaderboard(List<BenchmarkRun> allRows)
    {
        var scopedRuns = GetFilteredBenchmarkRuns(allRows);
        var quota = BenchmarkWindows(scopedRuns);
        ResultsUi.BmAxis5hBtn.Visibility = ResultsUi.LeaderboardShortCol.Visibility = VisibleWhen(quota.HasFiveHours);
        ResultsUi.BmAxisWeekBtn.Visibility = ResultsUi.LeaderboardWeekCol.Visibility = VisibleWhen(quota.HasWeekly);
        if (benchmarkAxisMode == "5h" && !quota.HasFiveHours && quota.HasWeekly) benchmarkAxisMode = "week";
        if (benchmarkAxisMode == "week" && !quota.HasWeekly && quota.HasFiveHours) benchmarkAxisMode = "5h";
        UpdateBenchmarkAxisButtons();
        RenderArtificialAnalysisFilters(scopedRuns);

        var aaRuns = FilterLeaderboardModelEffort(scopedRuns);
        var minRuns = ResultsUi.BenchmarkFilterMinRuns?.SelectedIndex == 1 ? 3 : 1;
        var entries = BenchmarkLeaderboardEngine.ComputeLeaderboard(aaRuns, benchmarkAxisMode, minRuns, benchmarkApiCosts);
        lastLeaderboardEntries = entries;

        var selectedTaskFilter = ResultsUi.BenchmarkFilterTask?.SelectedItem as string;
        var isSingleTask = !string.IsNullOrWhiteSpace(selectedTaskFilter) && selectedTaskFilter != "Todas las tareas";
        ResultsUi.BmScatterTitle.Text = benchmarkAxisMode switch
        {
            "week" => "Score vs cuota semanal",
            "api" => "Score vs costo equivalente API (USD)",
            _ when quota.HasFiveHours => "Score vs cuota de 5 h",
            _ => "Puntaje de las pruebas",
        };
        if (ResultsUi.BmScatterScopeLabel is not null)
            ResultsUi.BmScatterScopeLabel.Text = isSingleTask ? VersusEngine.ShortTaskName(selectedTaskFilter!) : "Promedio de suite";
        ResultsUi.BmEmptyJumpRunBtn.Visibility = allRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RenderScatterLegend(entries);
        lastLeaderboardRowVms = entries.Select(e => BuildLeaderboardRowVm(e, benchmarkAxisMode)).ToArray();
        ApplyLeaderboardPageAndSelection();
        RedrawBenchmarkScatter();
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

    private void RenderArtificialAnalysisFilters(BenchmarkRun[] scopedRuns)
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
            updatingAaChecks = true;
            try { Ui.SyncPopupChecks(ResultsUi.BmModelsMenuList, name => !excludedLeaderboardModels.Contains(name)); }
            finally { updatingAaChecks = false; }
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
            updatingAaChecks = true;
            try { Ui.SyncPopupChecks(ResultsUi.BmEffortsMenuList, name => !excludedLeaderboardEfforts.Contains(name)); }
            finally { updatingAaChecks = false; }
        }
    }

    private void OnToggleModelCheck(string modelName, bool isOn)
    {
        if (updatingAaChecks) return;
        if (isOn) excludedLeaderboardModels.Remove(modelName);
        else excludedLeaderboardModels.Add(modelName);
        if (!isOn && string.Equals(highlightedLeaderboardModel, modelName, StringComparison.OrdinalIgnoreCase))
            highlightedLeaderboardModel = null;
        bmLeaderboardPager.Reset();
        RenderBenchmarks();
    }

    private void OnToggleEffortCheck(string effortName, bool isOn)
    {
        if (updatingAaChecks) return;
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
        var visibleModels = entries
            .Select(e => e.Model)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (highlightedLeaderboardModel is not null && !visibleModels.Contains(highlightedLeaderboardModel, StringComparer.OrdinalIgnoreCase))
            highlightedLeaderboardModel = null;

        ResultsUi.BmScatterLegendBar.Visibility = visibleModels.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (visibleModels.Length == 0) return;

        var primary = Ui.Theme("TextPrimary");
        var muted = Ui.Theme("TextMuted");
        var tint = Ui.Theme("BgSurfaceTint");

        foreach (var model in visibleModels)
        {
            var color = lastLeaderboardColors.TryGetValue(model, out var c) ? c : ChartRenderer.SeriesBrush(0);
            var isFocused = string.Equals(highlightedLeaderboardModel, model, StringComparison.OrdinalIgnoreCase);
            var isDimmed = highlightedLeaderboardModel is not null && !isFocused;

            var inner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            inner.Children.Add(new Ellipse
            {
                Width = 9, Height = 9, Fill = color, Opacity = isDimmed ? 0.3 : 1.0,
                Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            inner.Children.Add(new TextBlock
            {
                Text = model,
                Foreground = isFocused ? primary : (isDimmed ? muted : primary),
                FontSize = 12,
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
                Padding = new Thickness(7, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 2),
                Cursor = Cursors.Hand,
                Child = inner,
                ToolTip = isFocused ? "Clic para mostrar todos los modelos" : $"Clic para resaltar {model} en el gráfico",
            };
            item.MouseLeftButtonUp += (_, _) =>
            {
                highlightedLeaderboardModel = isFocused ? null : model;
                RenderScatterLegend(lastLeaderboardEntries);
                RedrawBenchmarkScatter();
            };
            ResultsUi.BmScatterLegend.Children.Add(item);
        }
    }

    private LeaderboardRowVm BuildLeaderboardRowVm(LeaderboardEntry entry, string axisMode)
    {
        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var borderSubtle = Ui.Theme("BorderSubtle");
        var tint = Ui.Theme("BgSurfaceTint");
        var borderTint = Ui.Theme("BorderTint");
        var successTint = Ui.Theme("BgSuccessTint");
        var borderSuccess = Ui.Theme("BorderSuccess");
        var partialBg = Ui.Theme("MeasurementPartialBg");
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

        var dotBrush = lastLeaderboardColors.TryGetValue(entry.Model, out var c) ? c : ChartRenderer.SeriesBrush(0);

        var skillsBadge = entry.HasSkills ? "Con skills" : "Sin skills";
        var skillsBg = entry.HasSkills ? tint : surfaceAlt;
        var skillsBorder = entry.HasSkills ? borderTint : borderSubtle;
        var skillsFg = entry.HasSkills ? accent : muted;

        var hasEval = entry.EvaluatedCount > 0;
        var scoreText = hasEval ? Percent(entry.ScorePct) : "Sin evaluar";
        var scoreSub = !hasEval
            ? $"{entry.TotalRuns} sin vered."
            : entry.TestsTotalSum > 0
                ? $"{entry.TestsPassedSum}/{entry.TestsTotalSum} tests"
                : entry.ScoreStdDev.HasValue
                    ? $"±{Percent(entry.ScoreStdDev)}"
                    : $"{entry.PassedRuns}/{entry.EvaluatedCount}";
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
        var shortFg = axisMode == "5h" && entry.Median5h.HasValue ? accent : muted;
        var shortWeight = axisMode == "5h" && entry.Median5h.HasValue ? FontWeights.Bold : FontWeights.Normal;

        var weekText = entry.MedianWeek.HasValue ? Percent(entry.MedianWeek) : "—";
        var weekHint = entry.MedianWeek.HasValue
            ? $"Mediana semanal: {Percent(entry.MedianWeek)} ({entry.ObsWeekCount} de {entry.TotalRuns} corridas con lectura)"
            : "Sin lecturas semanales en estas corridas";
        var weekFg = axisMode == "week" && entry.MedianWeek.HasValue ? teal : muted;
        var weekWeight = axisMode == "week" && entry.MedianWeek.HasValue ? FontWeights.Bold : FontWeights.Normal;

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

        return new LeaderboardRowVm(
            entry,
            entry.Rank.ToString(CultureInfo.InvariantCulture),
            rankBg, rankBorder, rankFg,
            entry.Model, entry.Provider, dotBrush,
            entry.Effort,
            skillsBadge, entry.SkillsHint, skillsBg, skillsBorder, skillsFg,
            scoreText, scoreSub, entry.ScoreHint, scoreBarVal, scoreBarBrush, scoreFg,
            shortText, shortHint, shortFg, shortWeight,
            weekText, weekHint, weekFg, weekWeight,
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
            lastLeaderboardColors,
            axisMode: benchmarkAxisMode,
            showPareto: benchmarkShowPareto,
            selectedKey: lbDetailOpen ? selectedLeaderboardKey : null,
            highlightedModel: highlightedLeaderboardModel,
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
        ResultsUi.BenchmarkGroupDetailCard.Visibility = Visibility.Visible;

        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var border = Ui.Theme("BorderSubtle");
        var muted = Ui.Theme("TextMuted");
        var primary = Ui.Theme("TextPrimary");

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var closeBtn = new Button { Content = "Ocultar corridas ✕", Padding = new Thickness(9, 4, 9, 4), FontSize = 11.5 };
        closeBtn.Click += (_, _) => CloseLeaderboardDetail();
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);

        var titleCol = new StackPanel();
        titleCol.Children.Add(new TextBlock
        {
            Text = $"{entry.RankText}  ·  {entry.Model} ({entry.Effort})  ·  {entry.Provider}  ·  {entry.SkillsLabel}",
            FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = primary,
        });
        titleCol.Children.Add(new TextBlock
        {
            Text = $"{entry.TotalRuns} {(entry.TotalRuns == 1 ? "corrida" : "corridas")} · Score {entry.ScoreDisplay}"
                + (entry.ScoreStdDev.HasValue ? $" · ±{Percent(entry.ScoreStdDev)}" : "")
                + $" · Caché prom. {entry.CacheDisplay}",
            Foreground = muted, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0),
        });
        header.Children.Add(titleCol);
        ResultsUi.BenchmarkGroupDetailPanel.Children.Add(header);

        foreach (var run in entry.Runs)
        {
            var att = run.Attempt;
            var (verdictText, verdictBrush) = Ui.FormatVerdict(run);

            var cardBody = new StackPanel();
            var top = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Ui.AddArtifactGradeButtons(actions, run, OpenBenchmarkArtifact, GradeBenchmarkRun, compact: true);
            var delBtn = new Button { Content = "Eliminar", Style = Ui.FindStyle("DangerButton"), Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
            delBtn.Click += (_, _) => DeleteBenchmarkRun(run, VersusEngine.ShortTaskName(run.Task), $"{att.Model} · {att.Effort}", LocalTime(att.Sent));
            actions.Children.Add(delBtn);
            DockPanel.SetDock(actions, Dock.Right);
            top.Children.Add(actions);

            var leftInfo = new StackPanel();
            var headline = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            headline.Children.Add(new TextBlock { Text = verdictText, Foreground = verdictBrush, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            headline.Children.Add(new TextBlock { Text = VersusEngine.ShortTaskName(run.Task), Foreground = primary, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            headline.Children.Add(Ui.Icon("IconCalendarGeo", muted, size: 11, margin: new Thickness(0, 0, 4, 0)));
            headline.Children.Add(new TextBlock { Text = LocalTime(att.Sent), Foreground = muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
            leftInfo.Children.Add(headline);

            var runApiText = run.RunId is not null && benchmarkApiCosts.TryGetValue(run.RunId, out var rCost)
                ? $" · API: {rCost.FormatCompact()}" : "";
            var quota = FormatBenchmarkQuota(att);
            var metricsLine = (quota.Length > 0 ? quota + " · " : "") + $"Tiempo {FormatDuration(att.DurationMs)}{runApiText}"
                + (att.Calls.HasValue ? $" · {Number(att.Calls)} p." : "")
                + (att.TokensTotal.HasValue ? $" · {CompactTokens(att.TokensTotal.Value)}" : "")
                + (att.CacheHitPct.HasValue ? $" · Caché {Percent(att.CacheHitPct)}" : "");
            if (att.SkillsActivated is { Length: > 0 } act)
                metricsLine += $" · Skills usadas: {string.Join(", ", act)}";
            leftInfo.Children.Add(new TextBlock { Text = metricsLine, Foreground = muted, FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            top.Children.Add(leftInfo);
            cardBody.Children.Add(top);

            if (Ui.BuildTestBreakdownExpander(run.Evaluation) is { } exp)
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

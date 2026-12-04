using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using static AIUsage.Formatters;

namespace AIUsage;

public partial class MainWindow
{
    private sealed class VersusSlotState
    {
        public string? OptionKey { get; set; }
        public string SkillsFilter { get; set; } = "Todas";
    }

    private readonly List<VersusSlotState> versusSlots = [new(), new()];
    private readonly Dictionary<ProviderKind, BenchmarkModelOption[]> versusLiveCatalogs = [];
    private VersusOption[] versusOptions = [];
    private VersusContenderSnapshot[] currentVersusSnapshots = [];
    private string versusPeriod = "30d";
    private string versusChartMetric = "bmPass";
    private bool versusCatalogsLoaded;
    private bool updatingVersusFilters;

    private bool IsVersusVisible =>
        BenchmarksPanel is not null
        && BenchmarksPanel.Visibility == Visibility.Visible
        && BenchmarksTabControl?.SelectedIndex == 1;

    private void SelectBenchmarkTab(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !ReferenceEquals(e.OriginalSource, BenchmarksTabControl)) return;
        if (BenchmarksTabControl.SelectedIndex == 1)
        {
            RenderVersus();
            _ = Dispatcher.InvokeAsync(RedrawActiveCharts, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        else if (BenchmarksTabControl.SelectedIndex == 2)
        {
            RenderBenchmarks();
        }
    }

    private void SelectVersusPeriod(object sender, RoutedEventArgs e)
    {
        var period = (string)((Button)sender).Tag;
        if (period == versusPeriod) return;
        versusPeriod = period;
        UpdateVersusPeriodButtons();
        RenderVersus();
    }

    private void UpdateVersusPeriodButtons()
    {
        if (VersusPeriod24hBtn is null) return;
        var activeBg = (Brush)Application.Current.Resources["AccentPrimary"];
        var mutedFg = (Brush)Application.Current.Resources["TextMuted"];
        foreach (var btn in new[] { VersusPeriod24hBtn, VersusPeriod7dBtn, VersusPeriod30dBtn })
        {
            var selected = Equals(btn.Tag, versusPeriod);
            btn.Background = selected ? activeBg : Brushes.Transparent;
            btn.Foreground = selected ? Brushes.White : mutedFg;
        }
    }

    private void SelectVersusChartMetric(object sender, RoutedEventArgs e)
    {
        var metric = (string)((Button)sender).Tag;
        if (metric == versusChartMetric) return;
        versusChartMetric = metric;
        UpdateVersusMetricButtons();
        if (VersusChart.IsVisible)
            ChartRenderer.DrawVersusChart(VersusChart, VersusChartEmpty, currentVersusSnapshots, versusChartMetric);
    }

    private void UpdateVersusMetricButtons()
    {
        if (VersusMetBmPassBtn is null) return;
        var activeBg = (Brush)Application.Current.Resources["AccentPrimary"];
        var mutedFg = (Brush)Application.Current.Resources["TextMuted"];
        foreach (var btn in new[] { VersusMetBmPassBtn, VersusMetBm5hBtn, VersusMetBmWeekBtn, VersusMetBmTimeBtn, VersusMet5hBtn, VersusMetWeekBtn })
        {
            var selected = Equals(btn.Tag, versusChartMetric);
            btn.Background = selected ? activeBg : Brushes.Transparent;
            btn.Foreground = selected ? Brushes.White : mutedFg;
        }
    }

    private void AddVersusContender(object sender, RoutedEventArgs e)
    {
        if (versusSlots.Count >= VersusEngine.SlotLetters.Length) return;
        var used = new HashSet<string>(versusSlots.Select(s => s.OptionKey ?? ""), StringComparer.OrdinalIgnoreCase);
        var next = versusOptions.FirstOrDefault(o => !used.Contains(o.Key)) ?? versusOptions.FirstOrDefault();
        versusSlots.Add(new VersusSlotState { OptionKey = next?.Key });
        RenderVersus();
    }

    private void FilterVersusTask(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingVersusFilters && IsVersusVisible) RenderVersus();
    }

    private async Task EnsureVersusCatalogsAsync()
    {
        if (versusCatalogsLoaded) return;
        versusCatalogsLoaded = true;
        var tasks = new[] { ProviderKind.Codex, ProviderKind.Antigravity }.Select(async kind =>
        {
            var root = await ReadBenchmarkProviderAsync(kind, models: true);
            var options = root.Rows("models").Select(model =>
            {
                var id = model.Text("id") ?? "";
                var efforts = model.Rows("efforts").Where(effort => IsModelId(effort.Text("variant")))
                    .Select(effort => new BenchmarkEffortOption(effort.Text("id") ?? "default",
                        effort.Text("id") is { } level && level != "default" ? EffortLabel(level) : "Predeterminado", effort.Text("variant")!))
                    .ToArray();
                return new BenchmarkModelOption(id, model.Text("label") ?? id, model.Text("pool"), model.Text("defaultEffort"), efforts);
            }).Where(option => IsModelId(option.Id) && option.Efforts.Length > 0).ToArray();
            return (kind, options);
        });
        foreach (var (kind, options) in await Task.WhenAll(tasks))
            if (options.Length > 0) versusLiveCatalogs[kind] = options;
        if (IsVersusVisible) RenderVersus();
    }

    private void RenderVersus()
    {
        if (VersusPickersGrid is null) return;
        _ = EnsureVersusCatalogsAsync();
        UpdateVersusPeriodButtons();
        UpdateVersusMetricButtons();

        if (VersusRunTaskPicker.ItemsSource is null)
        {
            VersusRunTaskPicker.ItemsSource = BenchmarkTasks.Where(t => t.CanRunIsolated).ToArray();
            VersusRunTaskPicker.SelectedIndex = 0;
        }

        List<BenchmarkRun> allBenchmarks;
        try { allBenchmarks = BenchmarkStore.Read(); }
        catch { allBenchmarks = []; }

        versusOptions = VersusEngine.CollectOptions(providers, allBenchmarks, versusLiveCatalogs);

        // Seed default A & B with top 2 observed distinct models if empty
        if (versusOptions.Length > 0)
        {
            var preferred = providers.Values
                .SelectMany(state => state.CurrentAnalytics.Get("periods").Get("30d").Rows("byModelEffort")
                    .Select(r => (Provider: state.Kind, Model: r.Text("model") ?? "", Effort: VersusEngine.NormalizeEffortKey(r.Text("effort")), Turns: r.Count("turns") ?? 0)))
                .OrderByDescending(x => x.Turns)
                .Select(x => $"{x.Provider}|{x.Model}|{x.Effort}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(k => versusOptions.Any(o => o.Key.Equals(k, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var slot in versusSlots)
            {
                if (slot.OptionKey is not null && versusOptions.Any(o => o.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase)))
                {
                    used.Add(slot.OptionKey);
                    continue;
                }
                var pick = preferred.FirstOrDefault(k => !used.Contains(k))
                    ?? versusOptions.FirstOrDefault(o => !used.Contains(o.Key))?.Key
                    ?? versusOptions[0].Key;
                slot.OptionKey = pick;
                used.Add(pick);
            }
        }

        // Update benchmark task filter
        updatingVersusFilters = true;
        try
        {
            var prevTask = VersusTaskFilter.SelectedItem as string;
            var taskList = new[] { "Todas las tareas" }
                .Concat(allBenchmarks.Select(r => r.Task).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, TextOrder))
                .ToArray();
            if (VersusTaskFilter.ItemsSource is not string[] existing || !existing.SequenceEqual(taskList))
                VersusTaskFilter.ItemsSource = taskList;
            VersusTaskFilter.SelectedItem = prevTask is not null && taskList.Contains(prevTask) ? prevTask : taskList[0];
        }
        finally { updatingVersusFilters = false; }

        var selectedTask = VersusTaskFilter.SelectedItem as string;
        VersusAddContenderBtn.IsEnabled = versusSlots.Count < VersusEngine.SlotLetters.Length && !benchmarkSuiteRunning;

        // Build contender picker strip
        RenderVersusContenderPickers();

        // Build snapshots
        var snapshots = new List<VersusContenderSnapshot>();
        for (var i = 0; i < versusSlots.Count; i++)
        {
            var slot = versusSlots[i];
            var opt = versusOptions.FirstOrDefault(o => o.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase));
            if (opt is null) continue;
            snapshots.Add(VersusEngine.BuildSnapshot(i, opt, providers, versusPeriod, allBenchmarks, selectedTask, slot.SkillsFilter));
        }
        currentVersusSnapshots = snapshots.ToArray();

        // Render visual side-by-side cards, matrix, and chart
        RenderVersusCards(currentVersusSnapshots);
        RenderVersusMatrix(currentVersusSnapshots);
        if (VersusChart.IsVisible)
            ChartRenderer.DrawVersusChart(VersusChart, VersusChartEmpty, currentVersusSnapshots, versusChartMetric);

        var runnable = currentVersusSnapshots.Where(s => s.Option.VariantId is not null).ToArray();
        var distinctPools = runnable.Select(s => $"{s.Option.Provider}|{(s.Option.Provider == ProviderKind.Codex ? "codex" : s.Option.Pool ?? "gemini")}").Distinct().Count();
        VersusRunButton.IsEnabled = !benchmarkSuiteRunning && runnable.Length >= 2 && VersusRunTaskPicker.SelectedItem is TaskTemplate;
        VersusRunHint.Text = runnable.Length >= 2
            ? distinctPools >= 2
                ? $"Listo para correr {runnable.Length} competidores ({distinctPools} pools de cuota independientes → puede correr en paralelo sin mezclar cuotas)."
                : $"Listo para correr {runnable.Length} competidores (mismo pool de cuota → rondas secuenciales intercaladas para medir cada baja exacta)."
            : "Elegí al menos 2 competidores presentes en el catálogo activo de Codex/Antigravity para lanzar un benchmark Versus.";
    }

    private void RenderVersusContenderPickers()
    {
        VersusPickersGrid.Columns = Math.Clamp(versusSlots.Count, 2, 3);
        VersusPickersGrid.Children.Clear();
        var surface = (Brush)Application.Current.Resources["BgSurface"];
        var border = (Brush)Application.Current.Resources["BorderSubtle"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];

        for (var i = 0; i < versusSlots.Count; i++)
        {
            var index = i;
            var slot = versusSlots[index];
            var letter = index < VersusEngine.SlotLetters.Length ? VersusEngine.SlotLetters[index] : $"#{index + 1}";
            var accent = ChartRenderer.Palette[index % ChartRenderer.Palette.Length];

            var card = new Border
            {
                Background = surface,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(6, 0, 6, 10),
            };

            var stack = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            if (versusSlots.Count > 2)
            {
                var removeBtn = new Button
                {
                    Content = "×",
                    Padding = new Thickness(7, 1, 7, 1),
                    FontSize = 12,
                    IsEnabled = !benchmarkSuiteRunning,
                    ToolTip = "Quitar este competidor",
                };
                removeBtn.Click += (_, _) =>
                {
                    if (versusSlots.Count <= 2) return;
                    versusSlots.RemoveAt(index);
                    RenderVersus();
                };
                DockPanel.SetDock(removeBtn, Dock.Right);
                header.Children.Add(removeBtn);
            }

            var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            badgeRow.Children.Add(new Border
            {
                Background = accent,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(0, 0, 7, 0),
                Child = new TextBlock { Text = letter, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 11 },
            });
            badgeRow.Children.Add(new TextBlock
            {
                Text = $"Competidor {letter}",
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
            });
            header.Children.Add(badgeRow);
            stack.Children.Add(header);

            var picker = new ComboBox
            {
                ItemsSource = versusOptions,
                DisplayMemberPath = nameof(VersusOption.DisplayLabel),
                SelectedItem = versusOptions.FirstOrDefault(o => o.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase)),
                IsEnabled = !benchmarkSuiteRunning,
                Margin = new Thickness(0, 0, 0, 6),
            };
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is VersusOption chosen && chosen.Key != slot.OptionKey)
                {
                    slot.OptionKey = chosen.Key;
                    RenderVersus();
                }
            };
            stack.Children.Add(picker);

            var skillRow = new DockPanel();
            skillRow.Children.Add(new TextBlock
            {
                Text = "Skills (bm):",
                Foreground = muted,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 6, 0),
            });
            var skillBox = new ComboBox
            {
                ItemsSource = new[] { "Todas", "Sin skills", "Con skills" },
                SelectedItem = slot.SkillsFilter,
                MinHeight = 26,
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 11.5,
                IsEnabled = !benchmarkSuiteRunning,
            };
            skillBox.SelectionChanged += (_, _) =>
            {
                if (skillBox.SelectedItem is string val && val != slot.SkillsFilter)
                {
                    slot.SkillsFilter = val;
                    RenderVersus();
                }
            };
            skillRow.Children.Add(skillBox);
            stack.Children.Add(skillRow);

            card.Child = stack;
            VersusPickersGrid.Children.Add(card);
        }
    }

    private void RenderVersusCards(VersusContenderSnapshot[] snapshots)
    {
        VersusCardsGrid.Columns = Math.Clamp(snapshots.Length, 1, 4);
        VersusCardsGrid.Children.Clear();
        VersusEmptyNotice.Visibility = snapshots.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (snapshots.Length == 0) return;

        var surface = (Brush)Application.Current.Resources["BgSurface"];
        var surfaceAlt = (Brush)Application.Current.Resources["BgSurfaceAlt"];
        var border = (Brush)Application.Current.Resources["BorderSubtle"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var success = (Brush)Application.Current.Resources["AccentSuccess"];

        // Identify leaders for badges
        var best5h = snapshots.Where(s => s.UsageAvg5hDrop.HasValue).OrderBy(s => s.UsageAvg5hDrop!.Value).FirstOrDefault()?.SlotLabel;
        var bestPass = snapshots.Where(s => s.BmPassRatePct.HasValue).OrderByDescending(s => s.BmPassRatePct!.Value).FirstOrDefault()?.SlotLabel;

        foreach (var snap in snapshots)
        {
            var accent = ChartRenderer.Palette[snap.ColorIndex % ChartRenderer.Palette.Length];
            var card = new Border
            {
                Background = surface,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16),
                Margin = new Thickness(6, 0, 6, 12),
            };
            var stack = new StackPanel();

            // Header with colored badge
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var providerTag = new Border
            {
                Background = surfaceAlt,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock { Text = snap.Option.Provider.ToString(), Foreground = muted, FontSize = 10.5, FontWeight = FontWeights.SemiBold },
            };
            DockPanel.SetDock(providerTag, Dock.Right);
            top.Children.Add(providerTag);

            var titleStack = new StackPanel { Orientation = Orientation.Horizontal };
            titleStack.Children.Add(new Border
            {
                Background = accent,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = snap.SlotLabel, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 11.5 },
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = snap.Option.Model,
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            top.Children.Add(titleStack);
            stack.Children.Add(top);

            stack.Children.Add(new TextBlock
            {
                Text = $"Esfuerzo: {snap.Option.EffortLabel} · {Number(snap.UsageTurns)} prompts ({versusPeriod})",
                Foreground = muted,
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 10),
            });

            // Benchmark block FIRST (primary Versus focus)
            stack.Children.Add(new TextBlock
            {
                Text = $"BENCHMARKS ({snap.SkillsFilter.ToUpperInvariant()})",
                Foreground = muted,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 5),
            });
            AddVersusMetricLine(stack, "Aprobación",
                snap.BmEvaluated > 0 ? $"{Percent(snap.BmPassRatePct)} ({snap.BmPassed}/{snap.BmEvaluated})" : "Sin corridas",
                snap.SlotLabel == bestPass && snapshots.Count(s => s.BmPassRatePct.HasValue) >= 2 ? success : null, muted);
            if (snap.BmTestScoreLabel is not null)
                AddVersusMetricLine(stack, "Tests aprobados", snap.BmTestScoreLabel, null, muted);
            AddVersusMetricLine(stack, "Mediana 5 h · sem.", $"{Percent(snap.BmMed5hDrop)} · {Percent(snap.BmMedWeekDrop)}", null, muted);
            AddVersusMetricLine(stack, "Tiempo · pasos",
                $"{(snap.BmMedDurationSec.HasValue ? TimeSpan.FromSeconds(snap.BmMedDurationSec.Value).ToString(@"m\:ss") : "—")} · {(snap.BmMedCalls.HasValue ? snap.BmMedCalls.Value.ToString("0.#", Locale) : "—")}",
                null, muted);

            // If this contender has a saved artifact (e.g. custom/visual frontend or 3D), show quick review actions right on the card!
            var latestArtifactRun = BenchmarkStore.Read()
                .Where(r => r.Evaluation?.ArtifactsDir is not null && Directory.Exists(r.Evaluation.ArtifactsDir)
                    && string.Equals(r.Attempt.Provider, snap.Option.Provider.ToString(), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(r.Attempt.Model, snap.Option.Model, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(VersusEngine.NormalizeEffortKey(r.Attempt.Effort), snap.Option.EffortRaw, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.Attempt.Sent)
                .FirstOrDefault();
            if (latestArtifactRun is not null)
            {
                var artifactRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
                var openBtn = new Button { Content = "Abrir resultado", Padding = new Thickness(9, 3, 9, 3), FontSize = 11, Margin = new Thickness(0, 0, 6, 0) };
                openBtn.Click += (_, _) => OpenBenchmarkArtifact(latestArtifactRun.Evaluation?.ArtifactsDir, latestArtifactRun.Evaluation?.EntryFile);
                var passBtn = new Button { Content = "✓ Pasó", Padding = new Thickness(8, 3, 8, 3), FontSize = 11, Margin = new Thickness(0, 0, 5, 0) };
                passBtn.Click += (_, _) => { BenchmarkStore.UpdateVerdict(latestArtifactRun, true); RenderVersus(); RenderBenchmarks(); };
                var failBtn = new Button { Content = "✗ Falló", Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
                failBtn.Click += (_, _) => { BenchmarkStore.UpdateVerdict(latestArtifactRun, false); RenderVersus(); RenderBenchmarks(); };
                artifactRow.Children.Add(openBtn);
                artifactRow.Children.Add(passBtn);
                artifactRow.Children.Add(failBtn);
                stack.Children.Add(artifactRow);
            }

            // Divider
            stack.Children.Add(new Border { Height = 1, Background = border, Margin = new Thickness(0, 10, 0, 10) });

            // Usage block (complementary real-world telemetry)
            stack.Children.Add(new TextBlock { Text = $"USO REAL Y CUOTA ({versusPeriod})", Foreground = muted, FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) });
            AddVersusMetricLine(stack, "5 h / prompt", snap.UsageAvg5hDrop.HasValue ? $"{Percent(snap.UsageAvg5hDrop)} ({snap.UsageMeasured5h})" : "—",
                snap.SlotLabel == best5h && snapshots.Count(s => s.UsageAvg5hDrop.HasValue) >= 2 ? success : null, muted);
            AddVersusMetricLine(stack, "Semanal / prompt", snap.UsageAvgWeekDrop.HasValue ? $"{Percent(snap.UsageAvgWeekDrop)} ({snap.UsageMeasuredWeek})" : "—", null, muted);
            AddVersusMetricLine(stack, "Pasos · caché · API",
                $"{(snap.UsageAvgSteps.HasValue ? snap.UsageAvgSteps.Value.ToString("0.#", Locale) : "—")} · {Percent(snap.UsageCacheHitPct)} · {Money(snap.UsageAvgCostUsd)}",
                null, muted);

            card.Child = stack;
            VersusCardsGrid.Children.Add(card);
        }
    }

    private static void AddVersusMetricLine(StackPanel parent, string label, string value, Brush? highlight, Brush muted)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var valBlock = new TextBlock
        {
            Text = highlight is not null ? "★ " + value : value,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12,
        };
        if (highlight is not null) valBlock.Foreground = highlight;
        DockPanel.SetDock(valBlock, Dock.Right);
        row.Children.Add(valBlock);
        row.Children.Add(new TextBlock { Text = label, Foreground = muted, FontSize = 11.5 });
        parent.Children.Add(row);
    }

    private void RenderVersusMatrix(VersusContenderSnapshot[] snapshots)
    {
        VersusMatrixGrid.Columns.Clear();
        VersusMatrixGrid.ItemsSource = null;
        if (snapshots.Length == 0) return;

        VersusMatrixGrid.Columns.Add(new DataGridTextColumn { Header = "Bloque", Binding = new Binding("Category"), Width = new DataGridLength(0.8, DataGridLengthUnitType.Star) });
        VersusMatrixGrid.Columns.Add(new DataGridTextColumn { Header = "Métrica", Binding = new Binding("Metric"), Width = new DataGridLength(1.6, DataGridLengthUnitType.Star) });

        for (var i = 0; i < snapshots.Length; i++)
        {
            var snap = snapshots[i];
            VersusMatrixGrid.Columns.Add(new DataGridTextColumn
            {
                Header = $"[{snap.SlotLabel}] {snap.Option.Model}",
                Binding = new Binding($"Values[{i}]"),
                Width = new DataGridLength(1.15, DataGridLengthUnitType.Star),
            });
        }

        VersusMatrixGrid.Columns.Add(new DataGridTextColumn
        {
            Header = snapshots.Length == 2 ? "Diferencia (B vs A)" : "Líder",
            Binding = new Binding("Summary"),
            Width = new DataGridLength(1.5, DataGridLengthUnitType.Star),
            ElementStyle = (Style)Resources["QuotaValueCell"],
        });

        VersusMatrixGrid.ItemsSource = VersusEngine.BuildMatrix(snapshots);
    }

    private async void RunVersusBenchmark(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || VersusRunTaskPicker.SelectedItem is not TaskTemplate template) return;
        var contenders = currentVersusSnapshots.Where(s => s.Option.VariantId is not null).ToArray();
        if (contenders.Length < 2)
        {
            VersusRunStatus.Text = "Necesitás al menos 2 competidores ejecutables (presentes en el catálogo de Codex o Antigravity).";
            return;
        }

        CustomBenchmarkSpec? customSpec = null;
        if (template.IsCustom)
        {
            try { customSpec = ReadCustomBenchmarkSpec(); }
            catch (InvalidOperationException ex) { VersusRunStatus.Text = ex.Message; return; }
        }

        var useSelectedSkills = VersusRunSkillsMode.SelectedIndex == 1;
        var selectedSkills = useSelectedSkills ? GetSelectedBenchmarkSkills() : [];
        if (useSelectedSkills && selectedSkills.Length == 0)
        {
            LoadBenchmarkSkills();
            selectedSkills = GetSelectedBenchmarkSkills();
            if (selectedSkills.Length == 0)
            {
                VersusRunStatus.Text = "No hay skills seleccionadas. Marcá tus skills en la pestaña Ejecutar o elegí 'Sin skills'.";
                return;
            }
        }

        var rounds = VersusRunRounds.SelectedIndex + 1;
        var allowParallel = VersusParallelCheck?.IsChecked == true && !template.UsesDocker;
        stopBenchmarkSuite = false;
        benchmarkCancelCts?.Dispose();
        benchmarkCancelCts = new CancellationTokenSource();
        var suiteToken = benchmarkCancelCts.Token;

        ClearBenchmarkLog();
        SetBenchmarkRunnerState(true);
        VersusRunButton.IsEnabled = false;
        VersusCancelButton.Visibility = VersusRunProgress.Visibility = Visibility.Visible;
        StartBenchmarkClock(inVersus: true, $"Preparando Versus ({contenders.Length} competidores)…");
        var stagedRoot = Path.Combine(Path.GetTempPath(), "aiusage-versus-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagedRoot);

        try
        {
            var needsCodex = contenders.Any(c => c.Option.Provider == ProviderKind.Codex);
            var needsAgy = contenders.Any(c => c.Option.Provider == ProviderKind.Antigravity);
            var prereqs = await PrepareBenchmarkPrereqsAsync(needsCodex, needsAgy, template, stagedRoot, suiteToken);

            string? skillsDir = null, skillsLabel = "Sin skills", skillsHash = null;
            if (selectedSkills.Length > 0)
            {
                var staged = BenchmarkStore.StageSkillsBundle(selectedSkills, Path.Combine(stagedRoot, "skills-bundle"), benchmarkSkillItems.Select(i => i.Skill).ToArray());
                skillsDir = staged.BundleDir;
                skillsLabel = staged.SkillsLabel;
                skillsHash = staged.SkillsHash;
            }

            // Group contenders by independent quota pool so distinct pools can safely run in parallel
            var poolGroups = contenders
                .GroupBy(c => $"{c.Option.Provider}|{(c.Option.Provider == ProviderKind.Codex ? "codex" : c.Option.Pool ?? "gemini")}")
                .ToArray();
            var runInParallel = allowParallel && poolGroups.Length >= 2;
            var done = 0;
            var totalRuns = rounds * contenders.Length;

            if (runInParallel)
            {
                AppendBenchmarkLog($"Ejecutando {poolGroups.Length} pools en paralelo ({totalRuns} corridas totales) · {customSpec?.TaskId ?? template.Id}");
                var laneTasks = poolGroups.Select(lane => Task.Run(async () =>
                {
                    for (var round = 1; round <= rounds && !stopBenchmarkSuite && !suiteToken.IsCancellationRequested; round++)
                    {
                        foreach (var contender in lane)
                        {
                            if (stopBenchmarkSuite || suiteToken.IsCancellationRequested) break;
                            var opt = contender.Option;
                            var pool = opt.Provider == ProviderKind.Codex ? "codex" : opt.Pool ?? "gemini";
                            var stepTag = $"R{round}/{rounds} · [{contender.SlotLabel}] {opt.Model}";
                            var nonce = $"vs-{Guid.NewGuid().ToString("N")[..12]}-r{round}";
                            var ctx = new BenchmarkAttemptContext(
                                opt.Provider, pool, opt.Model, opt.EffortRaw, opt.EffortLabel, opt.VariantId!, "Versus",
                                template, customSpec, skillsDir, skillsLabel, skillsHash,
                                nonce, stepTag, stagedRoot,
                                prereqs.HarborTaskDir, prereqs.HarborTaskRef, prereqs.UvxPath,
                                prereqs.CodexBinary, prereqs.CodexAuthPath, prereqs.AgyBinary, prereqs.AgyVersion);
                            var finalRun = await ExecuteSingleAttemptAsync(ctx, suiteToken);
                            Interlocked.Increment(ref done);
                            var resText = finalRun.Passed switch { true => "PASÓ", false => "FALLÓ", _ => finalRun.RunStatus ?? "VISUAL" };
                            AppendBenchmarkLog($"[{contender.SlotLabel}] {opt.Model} terminó: {resText} · 5 h {ReadingLabel(finalRun.Attempt.Short)}");
                            await Dispatcher.InvokeAsync(RenderVersus);
                        }
                    }
                }, suiteToken)).ToArray();
                await Task.WhenAll(laneTasks);
            }
            else
            {
                AppendBenchmarkLog($"Ejecutando rondas secuenciales intercaladas ({totalRuns} corridas) · {customSpec?.TaskId ?? template.Id}");
                for (var round = 1; round <= rounds && !stopBenchmarkSuite && !suiteToken.IsCancellationRequested; round++)
                {
                    foreach (var contender in contenders)
                    {
                        if (stopBenchmarkSuite || suiteToken.IsCancellationRequested) break;
                        var opt = contender.Option;
                        var pool = opt.Provider == ProviderKind.Codex ? "codex" : opt.Pool ?? "gemini";
                        var stepTag = $"R{round}/{rounds} · [{contender.SlotLabel}] {opt.Model} ({done + 1}/{totalRuns})";
                        var nonce = $"vs-{Guid.NewGuid().ToString("N")[..12]}-r{round}";
                        var ctx = new BenchmarkAttemptContext(
                            opt.Provider, pool, opt.Model, opt.EffortRaw, opt.EffortLabel, opt.VariantId!, "Versus",
                            template, customSpec, skillsDir, skillsLabel, skillsHash,
                            nonce, stepTag, stagedRoot,
                            prereqs.HarborTaskDir, prereqs.HarborTaskRef, prereqs.UvxPath,
                            prereqs.CodexBinary, prereqs.CodexAuthPath, prereqs.AgyBinary, prereqs.AgyVersion);
                        var finalRun = await ExecuteSingleAttemptAsync(ctx, suiteToken);
                        done++;
                        var resText = finalRun.Passed switch { true => "PASÓ", false => "FALLÓ", _ => finalRun.RunStatus ?? "VISUAL" };
                        AppendBenchmarkLog($"[{contender.SlotLabel}] {opt.Model} terminó: {resText} · 5 h {ReadingLabel(finalRun.Attempt.Short)}");
                        RenderVersus();
                    }
                }
            }
            StopBenchmarkClock();
            VersusRunStatus.Text = $"Versus finalizado: {done} corridas guardadas y comparadas.";
        }
        catch (OperationCanceledException)
        {
            StopBenchmarkClock();
            VersusRunStatus.Text = "Versus cancelado. Los intentos completados ya quedaron guardados.";
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException or JsonException)
        {
            StopBenchmarkClock();
            AppendBenchmarkLog("Error Versus: " + error.Message);
            VersusRunStatus.Text = error.Message;
        }
        finally
        {
            StopBenchmarkClock();
            try { if (Directory.Exists(stagedRoot)) Directory.Delete(stagedRoot, recursive: true); }
            catch { }
            benchmarkCancelCts?.Dispose();
            benchmarkCancelCts = null;
            VersusCancelButton.Visibility = VersusRunProgress.Visibility = Visibility.Collapsed;
            SetBenchmarkRunnerState(false);
            RenderVersus();
            RenderBenchmarks();
        }
    }
}

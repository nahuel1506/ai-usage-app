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

        var runnableCount = currentVersusSnapshots.Count(s => s.Option.VariantId is not null);
        VersusRunButton.IsEnabled = !benchmarkSuiteRunning && runnableCount >= 2 && VersusRunTaskPicker.SelectedItem is TaskTemplate;
        VersusRunHint.Text = runnableCount >= 2
            ? $"Listo para correr {runnableCount} competidores en rondas intercaladas (nonce anti-caché en cada intento)."
            : "Elegí al menos 2 competidores presentes en el catálogo activo de Codex/Antigravity para lanzar un benchmark Versus automático.";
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
            AddVersusMetricLine(stack, "Mediana 5 h · sem.", $"{Percent(snap.BmMed5hDrop)} · {Percent(snap.BmMedWeekDrop)}", null, muted);
            AddVersusMetricLine(stack, "Tiempo · pasos",
                $"{(snap.BmMedDurationSec.HasValue ? TimeSpan.FromSeconds(snap.BmMedDurationSec.Value).ToString(@"m\:ss") : "—")} · {(snap.BmMedCalls.HasValue ? snap.BmMedCalls.Value.ToString("0.#", Locale) : "—")}",
                null, muted);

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
        if (benchmarkSuiteRunning || VersusRunTaskPicker.SelectedItem is not TaskTemplate { HarborTask: { } task } template) return;
        var contenders = currentVersusSnapshots.Where(s => s.Option.VariantId is not null).ToArray();
        if (contenders.Length < 2)
        {
            VersusRunStatus.Text = "Necesitás al menos 2 competidores ejecutables (presentes en el catálogo de Codex o Antigravity).";
            return;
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
        stopBenchmarkSuite = false;
        benchmarkCancelCts?.Dispose();
        benchmarkCancelCts = new CancellationTokenSource();
        var suiteToken = benchmarkCancelCts.Token;

        ClearBenchmarkLog();
        SetBenchmarkRunnerState(true);
        VersusRunButton.IsEnabled = false;
        VersusCancelButton.Visibility = VersusRunProgress.Visibility = Visibility.Visible;
        var stagedRoot = Path.Combine(Path.GetTempPath(), "aiusage-versus-" + Guid.NewGuid().ToString("N"));
        var stagedTask = Path.Combine(stagedRoot, task);

        try
        {
            var docker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "resources", "bin", "docker.exe");
            if (!File.Exists(docker)) throw new InvalidOperationException("Se necesita Docker Desktop para ejecutar el Versus.");
            VersusRunStatus.Text = "Verificando Docker Desktop y Harbor 0.27.0…";
            var dockerInfo = await RunBenchmarkProcessAsync(docker, ["--context", "desktop-linux", "info", "--format", "{{.OSType}}"], true, TimeSpan.FromSeconds(15), suiteToken);
            if (dockerInfo.ExitCode != 0 || dockerInfo.Output.Trim() != "linux")
                throw new InvalidOperationException("Abrí Docker Desktop en modo Linux y volvé a intentar.");

            var uvx = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "uvx.exe");
            if (!File.Exists(uvx)) uvx = "uvx.exe";
            var isolationScript = Collector.FindScript("benchmark_isolation.py");
            var adapterDirectory = Path.GetDirectoryName(isolationScript)!;

            VersusRunStatus.Text = "Preparando tarea aislada…";
            var prepared = await RunBenchmarkProcessAsync(uvx, ["--from", HarborPackage, "python", "-B", isolationScript, task, stagedTask], true, TimeSpan.FromMinutes(3), suiteToken);
            if (prepared.ExitCode != 0 || !Regex.IsMatch(prepared.Output.Trim(), "^sha256:[a-f0-9]{64}$"))
                throw new InvalidOperationException("No se pudo preparar la tarea oficial.");
            var taskRef = prepared.Output.Trim();

            string? skillsDir = null, skillsLabel = "Sin skills", skillsHash = null;
            if (selectedSkills.Length > 0)
            {
                var staged = BenchmarkStore.StageSkillsBundle(selectedSkills, Path.Combine(stagedRoot, "skills-bundle"), benchmarkSkillItems.Select(i => i.Skill).ToArray());
                skillsDir = staged.BundleDir;
                skillsLabel = staged.SkillsLabel;
                skillsHash = staged.SkillsHash;
            }

            var agyPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", "agy.exe");
            string? agyVersion = null;
            if (contenders.Any(c => c.Option.Provider == ProviderKind.Antigravity))
            {
                if (!File.Exists(agyPath)) throw new InvalidOperationException("Falta Antigravity CLI para uno de los competidores.");
                var ver = await RunBenchmarkProcessAsync(agyPath, ["--version"], true, TimeSpan.FromSeconds(15), suiteToken);
                agyVersion = ver.Output.Trim();
                if (ver.ExitCode != 0 || !BenchmarkStore.IsSupportedAgyVersion(agyVersion))
                    throw new InvalidOperationException($"Antigravity CLI >= 1.5.19 requerido (detectado: {agyVersion}).");
            }

            var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (string.IsNullOrWhiteSpace(codexHome))
                codexHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            var authPath = Path.GetFullPath(Path.Combine(codexHome, "auth.json"));
            if (contenders.Any(c => c.Option.Provider == ProviderKind.Codex) && !File.Exists(authPath))
                throw new InvalidOperationException("Harbor necesita el inicio de sesión de Codex en auth.json.");

            var totalRuns = rounds * contenders.Length;
            var done = 0;
            for (var round = 1; round <= rounds && !stopBenchmarkSuite && !suiteToken.IsCancellationRequested; round++)
            {
                foreach (var contender in contenders)
                {
                    if (stopBenchmarkSuite || suiteToken.IsCancellationRequested) break;
                    done++;
                    var opt = contender.Option;
                    var isCodex = opt.Provider == ProviderKind.Codex;
                    var pool = isCodex ? "codex" : opt.Pool ?? "gemini";
                    var stepTag = $"Ronda {round}/{rounds} · [{contender.SlotLabel}] {opt.Model} ({done}/{totalRuns})";
                    VersusRunStatus.Text = $"{stepTag} · preparando nonce anti-caché y cuota inicial…";

                    var nonce = $"vs-{Guid.NewGuid().ToString("N")[..12]}-r{round}";
                    var nonceRes = await RunBenchmarkProcessAsync(uvx, ["--from", HarborPackage, "python", "-B", isolationScript, "--nonce", stagedTask, nonce], true, TimeSpan.FromSeconds(30), suiteToken);
                    if (nonceRes.ExitCode != 0) throw new InvalidOperationException("No se pudo aplicar el nonce anti-caché.");

                    var before = await ReadBenchmarkQuotaAsync(opt.Provider);
                    if (before is null) throw new InvalidOperationException($"{opt.Provider} no devolvió la cuota de tu sesión.");

                    var runId = "aiusage-" + Guid.NewGuid().ToString("N");
                    var start = DateTimeOffset.UtcNow;
                    var cliVer = isCodex ? DefaultCodexContainerVersion : agyVersion;
                    var initial = new BenchmarkCandidate(
                        start, start, opt.Provider.ToString(), before.Quota.Text("plan"), pool,
                        opt.Model, opt.EffortLabel, 0, null,
                        BenchmarkReading.Unavailable, BenchmarkReading.Unavailable, "Versus",
                        SkillsLabel: skillsLabel, SkillsHash: skillsHash,
                        CliVersion: cliVer, CacheNonce: nonce, ExecutionMode: isCodex ? "Agéntico" : "One-shot");
                    BenchmarkStore.Store(new BenchmarkRun(template.Id, null, initial, null, runId, "En ejecución"));

                    VersusRunStatus.Text = $"{stepTag} · ejecutando en entorno aislado…";
                    var sharedArgs = new[]
                    {
                        "--from", HarborPackage, "harbor", "run", "--path", stagedTask,
                        "--env", "docker", "--job-name", runId,
                        "--extra-docker-compose", Path.Combine(stagedRoot, isCodex ? "sandbox-compose.json" : "offline-compose.json"),
                        "--jobs-dir", BenchmarkStore.BenchmarkJobs, "--n-attempts", "1", "--n-concurrent", "1", "--max-retries", "0", "--quiet",
                    };
                    var agentArgs = isCodex
                        ? new List<string>
                        {
                            "--agent", "benchmark_isolation:IsolatedCodex", "--model", "openai/" + opt.VariantId!,
                            "--ak", "version=" + DefaultCodexContainerVersion,
                            "--ak", "config=" + JsonSerializer.Serialize(new
                            {
                                model_reasoning_effort = opt.EffortRaw == "unspecified" ? "medium" : opt.EffortRaw,
                                approval_policy = "never",
                                sandbox_workspace_write = new { network_access = false },
                                web_search = "disabled",
                                features = new Dictionary<string, bool> { ["apps"] = false, ["in_app_browser"] = false, ["plugins"] = false, ["multi_agent"] = false, ["multi_agent_v2"] = false, ["memories"] = false },
                            }),
                            "--ak", "web_search=disabled",
                            "--ae", "CODEX_AUTH_JSON_PATH=" + authPath,
                        }
                        : new List<string>
                        {
                            "--agent", "benchmark_antigravity:IsolatedAntigravity", "--model", opt.VariantId!,
                            "--skip-model-parsing-and-provider-mapping",
                            "--ak", "benchmark_task=" + task,
                            "--ak", "agy_binary=" + agyPath,
                            "--ak", "cache_nonce=" + nonce,
                        };
                    if (skillsDir is not null) { agentArgs.Add("--ak"); agentArgs.Add("skills_bundle=" + skillsDir); }

                    var exec = await RunBenchmarkProcessAsync(uvx, [.. sharedArgs, .. agentArgs], false, BenchmarkAttemptTimeout, suiteToken, adapterDirectory, streamToLog: true);
                    var ended = DateTimeOffset.UtcNow;
                    await Task.Delay(TimeSpan.FromSeconds(8), suiteToken);
                    var after = await ReadBenchmarkQuotaAsync(opt.Provider);
                    var concurrent = HasConcurrentLocalActivity(opt.Provider, before.At, after?.At ?? ended);

                    var measured = initial with
                    {
                        Ended = ended,
                        DurationMs = (long)Math.Max(0, (ended - start).TotalMilliseconds),
                        Short = SuiteReading(before, after, 300, pool, concurrent),
                        Week = SuiteReading(before, after, 10080, pool, concurrent),
                    };
                    var grade = ReadSuiteGrade(runId, task);
                    if (grade is not null)
                    {
                        var u = grade.Usage;
                        measured = measured with
                        {
                            DurationMs = grade.DurationMs ?? measured.DurationMs,
                            Calls = u?.Calls, TokensTotal = u?.TokensTotal, CachedTokens = u?.CachedTokens,
                            CacheHitPct = u?.CacheHitPct, CliVersion = u?.CliVersion ?? measured.CliVersion,
                            ExecutionMode = u?.ExecutionMode ?? measured.ExecutionMode, SkillsActivated = u?.SkillsActivated,
                        };
                        BenchmarkStore.Store(new BenchmarkRun(template.Id, grade.Passed, measured,
                            grade.Evaluation with { Method = isCodex ? "Harbor · aislado" : "Harbor · entrega de código", TaskRef = taskRef }, runId));
                    }
                    else
                    {
                        BenchmarkStore.Store(new BenchmarkRun(template.Id, null, measured, null, runId,
                            exec.ExitCode == 0 ? "Evaluación no disponible" : $"Error de Harbor ({exec.ExitCode})"));
                    }
                    RenderVersus();
                }
            }
            VersusRunStatus.Text = $"Versus finalizado: {done} corridas guardadas y comparadas.";
        }
        catch (OperationCanceledException)
        {
            VersusRunStatus.Text = "Versus cancelado. Los intentos completados ya quedaron guardados.";
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException or JsonException)
        {
            VersusRunStatus.Text = error.Message;
        }
        finally
        {
            try { if (Directory.Exists(stagedRoot)) Directory.Delete(stagedRoot, recursive: true); }
            catch { }
            benchmarkCancelCts?.Dispose();
            benchmarkCancelCts = null;
            VersusCancelButton.Visibility = VersusRunProgress.Visibility = Visibility.Collapsed;
            SetBenchmarkRunnerState(false);
            RenderVersus();
        }
    }
}

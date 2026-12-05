using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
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
    }

    private sealed record VersusFamilyChoice(string FamilyKey, string FamilyLabel);

    private readonly List<VersusSlotState> versusSlots = [new(), new()];
    private readonly Dictionary<ProviderKind, BenchmarkModelOption[]> versusLiveCatalogs = [];
    private readonly ConcurrentDictionary<int, string> versusLiveSlotPhases = new();
    private DateTimeOffset lastLiveVersusCardRefresh = DateTimeOffset.MinValue;
    private VersusOption[] versusOptions = [];
    private VersusRaceSummary[] versusRaces = [];
    private VersusContenderSnapshot[] currentVersusSnapshots = [];
    private string versusPeriod = "30d";
    private string versusScopeMode = "race"; // "race" | "history"
    private string? selectedVersusBatchId;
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

    private void SelectVersusScopeMode(object sender, RoutedEventArgs e)
    {
        var mode = (string)((Button)sender).Tag;
        if (mode == versusScopeMode) return;
        versusScopeMode = mode;
        UpdateVersusScopeButtons();
        RenderVersus();
    }

    private void UpdateVersusScopeButtons()
    {
        if (VersusModeRaceBtn is null) return;
        var activeBg = (Brush)Application.Current.Resources["AccentPrimary"];
        var mutedFg = (Brush)Application.Current.Resources["TextMuted"];
        foreach (var btn in new[] { VersusModeRaceBtn, VersusModeHistoryBtn })
        {
            var selected = Equals(btn.Tag, versusScopeMode);
            btn.Background = selected ? activeBg : Brushes.Transparent;
            btn.Foreground = selected ? Brushes.White : mutedFg;
        }
        if (VersusRaceScopeBar is not null)
            VersusRaceScopeBar.Visibility = versusScopeMode == "race" ? Visibility.Visible : Visibility.Collapsed;
        if (VersusHistoryScopeBar is not null)
            VersusHistoryScopeBar.Visibility = versusScopeMode == "history" ? Visibility.Visible : Visibility.Collapsed;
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

    private void SelectVersusRace(object sender, SelectionChangedEventArgs e)
    {
        if (updatingVersusFilters || VersusRacePicker.SelectedItem is not VersusRaceSummary race) return;
        selectedVersusBatchId = race.BatchId;
        // Align visible contender slots to the participants of this concrete race when idle
        if (!benchmarkSuiteRunning && race.Runs.Length >= 2)
        {
            var participantKeys = race.Runs
                .Select(r =>
                {
                    var prov = string.Equals(r.Attempt.Provider, "Antigravity", StringComparison.OrdinalIgnoreCase)
                        ? ProviderKind.Antigravity : ProviderKind.Codex;
                    return $"{prov}|{r.Attempt.Model}|{VersusEngine.NormalizeEffortKey(r.Attempt.Effort)}";
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(k => versusOptions.Any(o => o.Key.Equals(k, StringComparison.OrdinalIgnoreCase)))
                .Take(VersusEngine.SlotLetters.Length)
                .ToArray();
            if (participantKeys.Length >= 2)
            {
                versusSlots.Clear();
                foreach (var k in participantKeys)
                    versusSlots.Add(new VersusSlotState { OptionKey = k });
            }
        }
        RenderVersus();
    }

    private void SelectVersusRunTask(object sender, SelectionChangedEventArgs e)
    {
        UpdateVersusCustomNotice();
        UpdateVersusRunButtonState();
    }

    private void UpdateVersusCustomNotice()
    {
        if (VersusCustomNotice is null) return;
        var isCustom = VersusRunTaskPicker?.SelectedItem is TaskTemplate { IsCustom: true };
        VersusCustomNotice.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        if (!isCustom) return;
        var prompt = (CustomPromptBox?.Text ?? "").Trim();
        var evalMode = CustomEvalModePicker?.SelectedIndex == 1 ? "Revisión visual" : "Tests automáticos";
        VersusCustomSummary.Text = string.IsNullOrWhiteSpace(prompt)
            ? "Todavía no escribiste el prompt personalizado. Hacé clic en «Editar prompt en Ejecutar» para definir consigna y evaluación."
            : $"Prompt listo ({evalMode}): «{(prompt.Length > 95 ? prompt[..95] + "…" : prompt)}»";
    }

    private void JumpToCustomPromptConfig(object sender, RoutedEventArgs e)
    {
        BenchmarksTabControl.SelectedIndex = 0;
        var customTemplate = BenchmarkTasks.FirstOrDefault(t => t.IsCustom);
        if (customTemplate is not null && BenchmarkTaskPicker.ItemsSource is IEnumerable<TaskTemplate> items)
        {
            var match = items.FirstOrDefault(t => t.IsCustom);
            if (match is not null) BenchmarkTaskPicker.SelectedItem = match;
        }
        CustomPromptBox?.Focus();
    }

    private void SelectVersusSkillsMode(object sender, SelectionChangedEventArgs e)
    {
        if (VersusToggleSkillsBtn is null) return;
        var withSkills = VersusRunSkillsMode.SelectedIndex == 1;
        VersusToggleSkillsBtn.Visibility = withSkills ? Visibility.Visible : Visibility.Collapsed;
        if (!withSkills && VersusSkillsDrawer is not null)
            VersusSkillsDrawer.Visibility = Visibility.Collapsed;
        if (withSkills && benchmarkSkillItems.Length == 0)
            LoadBenchmarkSkills();
        UpdateVersusSkillsUi();
    }

    private void ToggleVersusSkillsDrawer(object sender, RoutedEventArgs e)
    {
        if (VersusSkillsDrawer is null) return;
        if (benchmarkSkillItems.Length == 0) LoadBenchmarkSkills();
        VersusSkillsDrawer.Visibility = VersusSkillsDrawer.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;
        UpdateVersusSkillsUi();
    }

    private void UpdateVersusSkillsUi()
    {
        if (VersusSkillsConItem is null) return;
        if (VersusSkillsList is not null && !ReferenceEquals(VersusSkillsList.ItemsSource, benchmarkSkillItems))
            VersusSkillsList.ItemsSource = benchmarkSkillItems;
        var all = benchmarkSkillItems.Select(i => i.Skill).ToArray();
        var chosen = GetSelectedBenchmarkSkills();
        VersusSkillsConItem.Content = chosen.Length > 0 ? $"Con skills ({chosen.Length})" : "Con skills";
        if (VersusSkillsDrawerSummary is not null)
        {
            VersusSkillsDrawerSummary.Text = all.Length == 0
                ? "No se encontraron archivos SKILL.md. Usá Carpeta… para elegir tu directorio."
                : chosen.Length == 0
                    ? $"0 de {all.Length} seleccionadas · marcá al menos una."
                    : $"Activas para esta carrera ({chosen.Length}/{all.Length}): {BenchmarkStore.FormatSkillsLabel(chosen, all)}";
        }
    }

    private void AddVersusContender(object sender, RoutedEventArgs e)
    {
        if (versusSlots.Count >= VersusEngine.SlotLetters.Length) return;
        var used = new HashSet<string>(versusSlots.Select(s => s.OptionKey ?? ""), StringComparer.OrdinalIgnoreCase);
        var next = versusOptions.FirstOrDefault(o => !used.Contains(o.Key) && o.VariantId is not null)
            ?? versusOptions.FirstOrDefault(o => !used.Contains(o.Key))
            ?? versusOptions.FirstOrDefault();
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
        if (benchmarkSkillItems.Length == 0) LoadBenchmarkSkills();
        UpdateVersusScopeButtons();
        UpdateVersusPeriodButtons();
        UpdateVersusSkillsUi();

        List<BenchmarkRun> allBenchmarks;
        try { allBenchmarks = BenchmarkStore.Read(); }
        catch { allBenchmarks = []; }

        var selectedTaskId = (VersusRunTaskPicker.SelectedItem as TaskTemplate)?.Id;
        var enrichedVersusTasks = GetEnrichedTasks(allBenchmarks, t => t.CanRunIsolated);
        VersusRunTaskPicker.ItemsSource = enrichedVersusTasks;
        VersusRunTaskPicker.SelectedItem = enrichedVersusTasks.FirstOrDefault(t => t.Id == selectedTaskId)
            ?? enrichedVersusTasks.FirstOrDefault();
        UpdateVersusCustomNotice();

        versusOptions = VersusEngine.CollectOptions(providers, allBenchmarks, versusLiveCatalogs);
        versusRaces = VersusEngine.CollectRaces(allBenchmarks);

        // Seed default A & B contenders if empty
        if (versusOptions.Length > 0)
        {
            var preferred = new List<string>();
            if (versusRaces.Length > 0)
            {
                foreach (var run in versusRaces[0].Runs)
                {
                    var prov = string.Equals(run.Attempt.Provider, "Antigravity", StringComparison.OrdinalIgnoreCase)
                        ? ProviderKind.Antigravity : ProviderKind.Codex;
                    preferred.Add($"{prov}|{run.Attempt.Model}|{VersusEngine.NormalizeEffortKey(run.Attempt.Effort)}");
                }
            }
            preferred.AddRange(providers.Values
                .SelectMany(state => state.CurrentAnalytics.Get("periods").Get("30d").Rows("byModelEffort")
                    .Select(r => (Provider: state.Kind, Model: r.Text("model") ?? "", Effort: VersusEngine.NormalizeEffortKey(r.Text("effort")), Turns: r.Count("turns") ?? 0)))
                .OrderByDescending(x => x.Turns)
                .Select(x => $"{x.Provider}|{x.Model}|{x.Effort}"));

            var cleanPref = preferred.Distinct(StringComparer.OrdinalIgnoreCase)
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
                var pick = cleanPref.FirstOrDefault(k => !used.Contains(k))
                    ?? versusOptions.FirstOrDefault(o => !used.Contains(o.Key) && o.VariantId is not null)?.Key
                    ?? versusOptions.FirstOrDefault(o => !used.Contains(o.Key))?.Key
                    ?? versusOptions[0].Key;
                slot.OptionKey = pick;
                used.Add(pick);
            }
        }

        // Update concrete race picker & historical task filter
        updatingVersusFilters = true;
        try
        {
            VersusRacePicker.ItemsSource = versusRaces;
            var activeRace = versusRaces.FirstOrDefault(r => r.BatchId == selectedVersusBatchId)
                ?? versusRaces.FirstOrDefault();
            selectedVersusBatchId = activeRace?.BatchId;
            VersusRacePicker.SelectedItem = activeRace;
            VersusRacePicker.Visibility = versusRaces.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            VersusRaceEmptyHint.Visibility = versusRaces.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

            var prevTask = VersusTaskFilter.SelectedItem as string;
            var taskList = new[] { "Todas las tareas" }
                .Concat(allBenchmarks.Select(r => r.Task).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, TextOrder))
                .ToArray();
            if (VersusTaskFilter.ItemsSource is not string[] existing || !existing.SequenceEqual(taskList))
                VersusTaskFilter.ItemsSource = taskList;
            VersusTaskFilter.SelectedItem = prevTask is not null && taskList.Contains(prevTask) ? prevTask : taskList[0];
        }
        finally { updatingVersusFilters = false; }

        VersusAddContenderBtn.IsEnabled = versusSlots.Count < VersusEngine.SlotLetters.Length && !benchmarkSuiteRunning;

        // Render cascading contender pickers (Familia -> Modelo -> Esfuerzo)
        RenderVersusContenderPickers();

        // Determine active benchmark scope (Concrete Race vs Historical)
        var isRaceMode = versusScopeMode == "race";
        var selectedRace = isRaceMode ? versusRaces.FirstOrDefault(r => r.BatchId == selectedVersusBatchId) : null;
        IReadOnlyList<BenchmarkRun> scopeRuns = isRaceMode
            ? (selectedRace?.Runs ?? [])
            : allBenchmarks;
        var taskFilter = isRaceMode ? null : VersusTaskFilter.SelectedItem as string;
        var skillsFilter = isRaceMode
            ? "Todas"
            : (VersusHistorySkillFilter?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Todas";

        // Build snapshots
        var snapshots = new List<VersusContenderSnapshot>();
        for (var i = 0; i < versusSlots.Count; i++)
        {
            var slot = versusSlots[i];
            var opt = versusOptions.FirstOrDefault(o => o.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase));
            if (opt is null) continue;
            snapshots.Add(VersusEngine.BuildSnapshot(i, opt, providers, versusPeriod, scopeRuns, taskFilter, skillsFilter));
        }
        currentVersusSnapshots = snapshots.ToArray();

        // Render Verdict Cards + Concise Benchmark Matrix + Optional Real Usage Matrix
        RenderVersusCards(currentVersusSnapshots, isRaceMode, selectedRace);
        RenderVersusMatrices(currentVersusSnapshots, isRaceMode, selectedRace, taskFilter, skillsFilter);
        UpdateVersusRunButtonState();
    }

    private void UpdateVersusRunButtonState()
    {
        if (VersusRunButton is null) return;
        var runnable = currentVersusSnapshots.Where(s => s.Option.VariantId is not null).ToArray();
        var distinctPools = runnable.Select(s => $"{s.Option.Provider}|{(s.Option.Provider == ProviderKind.Codex ? "codex" : s.Option.Pool ?? "gemini")}").Distinct().Count();
        VersusRunButton.IsEnabled = !benchmarkSuiteRunning && runnable.Length >= 2 && VersusRunTaskPicker.SelectedItem is TaskTemplate;
        VersusRunHint.Text = runnable.Length >= 2
            ? distinctPools >= 2
                ? $"{runnable.Length} competidores en {distinctPools} pools de cuota independientes — corren en paralelo sin mezclar mediciones."
                : $"{runnable.Length} competidores en el mismo pool — corren en rondas secuenciales para medir cada baja exacta."
            : "Elegí al menos 2 competidores activos de Codex o Antigravity para lanzar una carrera.";
    }

    /// <summary>
    /// Renders clean 3-part cascading pickers per contender: Familia -> Modelo -> Esfuerzo.
    /// </summary>
    private void RenderVersusContenderPickers()
    {
        VersusPickersGrid.Columns = Math.Clamp(versusSlots.Count, 2, 3);
        VersusPickersGrid.Children.Clear();
        var surfaceAlt = (Brush)Application.Current.Resources["BgSurfaceAlt"];
        var border = (Brush)Application.Current.Resources["BorderSubtle"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];

        var families = versusOptions
            .GroupBy(o => o.FamilyKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => new VersusFamilyChoice(g.Key, g.First().FamilyLabel))
            .ToArray();

        for (var i = 0; i < versusSlots.Count; i++)
        {
            var index = i;
            var slot = versusSlots[index];
            var letter = index < VersusEngine.SlotLetters.Length ? VersusEngine.SlotLetters[index] : $"#{index + 1}";
            var accent = ChartRenderer.Palette[index % ChartRenderer.Palette.Length];
            var currentOpt = versusOptions.FirstOrDefault(o => o.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                ?? versusOptions.FirstOrDefault();

            var card = new Border
            {
                Background = surfaceAlt,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 9, 11, 10),
                Margin = new Thickness(6, 0, 6, 8),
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
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            });
            header.Children.Add(badgeRow);
            stack.Children.Add(header);

            // 3-column cascading selector: Familia | Modelo | Esfuerzo
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });

            var famPanel = new StackPanel();
            famPanel.Children.Add(new TextBlock { Text = "Familia", Foreground = muted, FontSize = 10, Margin = new Thickness(2, 0, 0, 2) });
            var familyPicker = new ComboBox
            {
                ItemsSource = families,
                DisplayMemberPath = nameof(VersusFamilyChoice.FamilyLabel),
                SelectedItem = currentOpt is not null ? families.FirstOrDefault(f => f.FamilyKey.Equals(currentOpt.FamilyKey, StringComparison.OrdinalIgnoreCase)) : families.FirstOrDefault(),
                IsEnabled = !benchmarkSuiteRunning,
                MinHeight = 28,
                Padding = new Thickness(7, 3, 7, 3),
                FontSize = 11.5,
            };
            famPanel.Children.Add(familyPicker);
            Grid.SetColumn(famPanel, 0);
            grid.Children.Add(famPanel);

            var activeFamilyKey = (familyPicker.SelectedItem as VersusFamilyChoice)?.FamilyKey ?? currentOpt?.FamilyKey;
            var familyModels = versusOptions
                .Where(o => string.Equals(o.FamilyKey, activeFamilyKey, StringComparison.OrdinalIgnoreCase))
                .Select(o => o.Model)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var modPanel = new StackPanel();
            modPanel.Children.Add(new TextBlock { Text = "Modelo", Foreground = muted, FontSize = 10, Margin = new Thickness(2, 0, 0, 2) });
            var modelPicker = new ComboBox
            {
                ItemsSource = familyModels,
                SelectedItem = currentOpt is not null && familyModels.Contains(currentOpt.Model, StringComparer.OrdinalIgnoreCase)
                    ? familyModels.First(m => m.Equals(currentOpt.Model, StringComparison.OrdinalIgnoreCase))
                    : familyModels.FirstOrDefault(),
                IsEnabled = !benchmarkSuiteRunning,
                MinHeight = 28,
                Padding = new Thickness(7, 3, 7, 3),
                FontSize = 11.5,
            };
            modPanel.Children.Add(modelPicker);
            Grid.SetColumn(modPanel, 2);
            grid.Children.Add(modPanel);

            var activeModel = modelPicker.SelectedItem as string ?? currentOpt?.Model;
            var modelEfforts = versusOptions
                .Where(o => string.Equals(o.FamilyKey, activeFamilyKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(o.Model, activeModel, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var effPanel = new StackPanel();
            effPanel.Children.Add(new TextBlock { Text = "Esfuerzo", Foreground = muted, FontSize = 10, Margin = new Thickness(2, 0, 0, 2) });
            var effortPicker = new ComboBox
            {
                ItemsSource = modelEfforts,
                DisplayMemberPath = nameof(VersusOption.EffortLabel),
                SelectedItem = currentOpt is not null
                    ? modelEfforts.FirstOrDefault(o => o.Key.Equals(currentOpt.Key, StringComparison.OrdinalIgnoreCase)) ?? modelEfforts.FirstOrDefault()
                    : modelEfforts.FirstOrDefault(),
                IsEnabled = !benchmarkSuiteRunning,
                MinHeight = 28,
                Padding = new Thickness(7, 3, 7, 3),
                FontSize = 11.5,
            };
            effPanel.Children.Add(effortPicker);
            Grid.SetColumn(effPanel, 4);
            grid.Children.Add(effPanel);

            familyPicker.SelectionChanged += (_, _) =>
            {
                if (familyPicker.SelectedItem is not VersusFamilyChoice chosenFam) return;
                var firstInFam = versusOptions.FirstOrDefault(o => o.FamilyKey.Equals(chosenFam.FamilyKey, StringComparison.OrdinalIgnoreCase) && o.VariantId is not null)
                    ?? versusOptions.FirstOrDefault(o => o.FamilyKey.Equals(chosenFam.FamilyKey, StringComparison.OrdinalIgnoreCase));
                if (firstInFam is not null && !firstInFam.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                {
                    slot.OptionKey = firstInFam.Key;
                    RenderVersus();
                }
            };

            modelPicker.SelectionChanged += (_, _) =>
            {
                if (modelPicker.SelectedItem is not string chosenModel) return;
                var preferredEffort = currentOpt?.EffortRaw;
                var pick = versusOptions.FirstOrDefault(o =>
                        o.FamilyKey.Equals(activeFamilyKey, StringComparison.OrdinalIgnoreCase)
                        && o.Model.Equals(chosenModel, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(o.EffortRaw, preferredEffort, StringComparison.OrdinalIgnoreCase))
                    ?? versusOptions.FirstOrDefault(o =>
                        o.FamilyKey.Equals(activeFamilyKey, StringComparison.OrdinalIgnoreCase)
                        && o.Model.Equals(chosenModel, StringComparison.OrdinalIgnoreCase));
                if (pick is not null && !pick.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                {
                    slot.OptionKey = pick.Key;
                    RenderVersus();
                }
            };

            effortPicker.SelectionChanged += (_, _) =>
            {
                if (effortPicker.SelectedItem is VersusOption chosenOpt && !chosenOpt.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                {
                    slot.OptionKey = chosenOpt.Key;
                    RenderVersus();
                }
            };

            stack.Children.Add(grid);
            card.Child = stack;
            VersusPickersGrid.Children.Add(card);
        }
    }

    private void RenderVersusCards(VersusContenderSnapshot[] snapshots, bool isRaceMode, VersusRaceSummary? selectedRace)
    {
        VersusCardsGrid.Columns = Math.Clamp(snapshots.Length, 1, 3);
        VersusCardsGrid.Children.Clear();
        VersusEmptyNotice.Visibility = snapshots.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (snapshots.Length == 0) return;

        var surface = (Brush)Application.Current.Resources["BgSurface"];
        var surfaceAlt = (Brush)Application.Current.Resources["BgSurfaceAlt"];
        var trackBg = (Brush)Application.Current.Resources["TrackBg"];
        var border = (Brush)Application.Current.Resources["BorderSubtle"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var primary = (Brush)Application.Current.Resources["TextPrimary"];
        var success = (Brush)Application.Current.Resources["AccentSuccess"];
        var danger = (Brush)Application.Current.Resources["AccentDanger"];
        var amber = (Brush)Application.Current.Resources["AccentAmber"];
        var accentBlue = (Brush)Application.Current.Resources["AccentPrimary"];

        foreach (var snap in snapshots)
        {
            var accent = ChartRenderer.Palette[snap.ColorIndex % ChartRenderer.Palette.Length];
            var latest = snap.LatestRun;
            var isRunning = latest?.RunStatus == "En ejecución"
                || (benchmarkSuiteRunning && versusLiveSlotPhases.ContainsKey(snap.ColorIndex));
            var livePhase = versusLiveSlotPhases.TryGetValue(snap.ColorIndex, out var lp) ? lp : null;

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

            // 1. Header: [A] Model · Effort + Status Verdict Pill
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var (pillText, pillBg) = isRunning
                ? ("En curso…", accentBlue)
                : snap.BmRuns == 0
                    ? ("Sin datos", muted)
                    : latest?.Passed == true && (isRaceMode || snap.BmPassRatePct == 100)
                        ? ("Pasó", success)
                        : latest?.Evaluation?.ArtifactsDir is not null && latest.Passed is null
                            ? ("Revisar visual", amber)
                            : latest?.Passed == false || snap.BmEvaluated > 0 && snap.BmPassed == 0
                                ? ("Falló", danger)
                                : !string.IsNullOrWhiteSpace(latest?.RunStatus)
                                    ? (latest.RunStatus!, danger)
                                    : ($"{Percent(snap.BmPassRatePct)} aprob.", amber);

            var verdictPill = new Border
            {
                Background = pillBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = pillText, Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold },
            };
            DockPanel.SetDock(verdictPill, Dock.Right);
            top.Children.Add(verdictPill);

            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new Border
            {
                Background = accent,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = snap.SlotLabel, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 11.5 },
            });
            var nameBlock = new StackPanel();
            nameBlock.Children.Add(new TextBlock
            {
                Text = snap.Option.Model,
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            nameBlock.Children.Add(new TextBlock
            {
                Text = $"{snap.Option.Provider} · Esfuerzo {snap.Option.EffortLabel}"
                    + (latest?.Attempt.HasSkills == true ? $" · {latest.Attempt.NormalizedSkills}" : snap.BmRuns > 0 ? " · Sin skills" : ""),
                Foreground = muted,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            titleStack.Children.Add(nameBlock);
            top.Children.Add(titleStack);
            stack.Children.Add(top);

            // Live phase banner while executing
            if (isRunning && !string.IsNullOrWhiteSpace(livePhase))
            {
                stack.Children.Add(new Border
                {
                    Background = surfaceAlt,
                    BorderBrush = accentBlue,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 0, 10),
                    Child = new TextBlock { Text = livePhase, Foreground = accentBlue, FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                });
            }

            // 2. Visual Test Score Bar
            if (snap.BmTestsTotal > 0)
            {
                var pct = snap.BmTestScorePct ?? 0;
                var barColor = pct >= 99.9 ? success : pct >= 50 ? amber : danger;
                var scoreHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                var scoreVal = new TextBlock
                {
                    Text = $"{snap.BmTestsPassed} / {snap.BmTestsTotal} tests ({Percent(pct)})",
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12,
                    Foreground = barColor,
                };
                DockPanel.SetDock(scoreVal, Dock.Right);
                scoreHeader.Children.Add(scoreVal);
                scoreHeader.Children.Add(new TextBlock { Text = isRaceMode ? "Resultado de tests" : $"Tests ({snap.BmRuns} corr.)", Foreground = muted, FontSize = 11.5 });
                stack.Children.Add(scoreHeader);

                var barHost = new Grid { Height = 8, Margin = new Thickness(0, 0, 0, 12) };
                barHost.Children.Add(new Border { Background = trackBg, CornerRadius = new CornerRadius(4) });
                var fillGrid = new Grid();
                var ratio = Math.Clamp(pct / 100.0, 0, 1);
                fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.015, ratio), GridUnitType.Star) });
                fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 1 - ratio), GridUnitType.Star) });
                if (ratio > 0)
                {
                    var fill = new Border { Background = barColor, CornerRadius = new CornerRadius(4) };
                    Grid.SetColumn(fill, 0);
                    fillGrid.Children.Add(fill);
                }
                barHost.Children.Add(fillGrid);
                stack.Children.Add(barHost);
            }
            else if (snap.BmRuns == 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = isRaceMode && selectedRace is not null
                        ? "Este competidor no participó en la carrera seleccionada."
                        : "Sin corridas registradas con los filtros actuales.",
                    Foreground = muted,
                    FontSize = 12,
                    Margin = new Thickness(0, 2, 0, 10),
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            // 3. Clean 4-tile essential metrics grid (only when runs exist)
            if (snap.BmRuns > 0)
            {
                var metricsGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(-3, 0, -3, 10) };
                var q5 = snap.BmMed5hDrop.HasValue ? Percent(snap.BmMed5hDrop) : (latest is not null ? ReadingLabel(latest.Attempt.Short) : "—");
                var qw = snap.BmMedWeekDrop.HasValue ? Percent(snap.BmMedWeekDrop) : (latest is not null ? ReadingLabel(latest.Attempt.Week) : "—");
                var tm = snap.BmMedDurationSec.HasValue ? TimeSpan.FromSeconds(snap.BmMedDurationSec.Value).ToString(@"m\:ss") : "—";
                var st = snap.BmMedCalls.HasValue
                    ? $"{snap.BmMedCalls.Value.ToString("0.#", Locale)} p." + (snap.BmMedTokens.HasValue ? $" · {VersusEngine.CompactTokens(snap.BmMedTokens.Value)}" : "")
                    : "—";

                AddMiniMetricTile(metricsGrid, "Cuota 5 h", q5, surfaceAlt, border, muted, primary);
                AddMiniMetricTile(metricsGrid, "Cuota sem.", qw, surfaceAlt, border, muted, primary);
                AddMiniMetricTile(metricsGrid, "Tiempo", tm, surfaceAlt, border, muted, primary);
                AddMiniMetricTile(metricsGrid, "Pasos · tok", st, surfaceAlt, border, muted, primary);
                stack.Children.Add(metricsGrid);
            }

            // 4. Readable Test Breakdown (only for concrete run / latest run)
            if (latest is not null && !isRunning)
            {
                var failedTests = BenchmarkStore.ExtractFailedTests(latest.Evaluation);
                var passedTests = latest.Evaluation?.PassedTests ?? [];

                if (failedTests.Length > 0)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = $"TESTS FALLIDOS ({failedTests.Length})",
                        Foreground = danger,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, 2, 0, 4),
                    });
                    var shown = failedTests.Take(5).ToArray();
                    foreach (var test in shown)
                    {
                        stack.Children.Add(new TextBlock
                        {
                            Text = "✗  " + BenchmarkStore.HumanizeTestName(test),
                            Foreground = primary,
                            FontSize = 11.5,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(2, 0, 0, 2),
                            ToolTip = test,
                        });
                    }
                    if (failedTests.Length > shown.Length)
                    {
                        var moreExp = new Expander
                        {
                            Header = $"Ver {failedTests.Length - shown.Length} fallos más",
                            Foreground = muted,
                            FontSize = 11,
                            Margin = new Thickness(0, 2, 0, 2),
                        };
                        var morePanel = new StackPanel { Margin = new Thickness(6, 4, 0, 0) };
                        foreach (var test in failedTests.Skip(shown.Length))
                        {
                            morePanel.Children.Add(new TextBlock
                            {
                                Text = "✗  " + BenchmarkStore.HumanizeTestName(test),
                                Foreground = primary,
                                FontSize = 11,
                                TextWrapping = TextWrapping.Wrap,
                                Margin = new Thickness(0, 0, 0, 2),
                                ToolTip = test,
                            });
                        }
                        moreExp.Content = morePanel;
                        stack.Children.Add(moreExp);
                    }
                }
                else if (latest.Passed == true)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = latest.Evaluation is { Completed: { } c, Total: > 0 }
                            ? $"✓  Todos los tests aprobados ({c}/{latest.Evaluation.Total})"
                            : "✓  Benchmark aprobado",
                        Foreground = success,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, 2, 0, 4),
                    });
                }
                else if (!string.IsNullOrWhiteSpace(latest.RunStatus) && latest.Evaluation?.ArtifactsDir is null)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = "⚠  " + latest.RunStatus,
                        Foreground = danger,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 4),
                    });
                }

                if (passedTests.Length > 0)
                {
                    var passExp = new Expander
                    {
                        Header = $"Ver {passedTests.Length} tests aprobados",
                        Foreground = muted,
                        FontSize = 11,
                        Margin = new Thickness(0, 3, 0, 0),
                    };
                    var passPanel = new StackPanel { Margin = new Thickness(6, 4, 0, 0) };
                    foreach (var test in passedTests)
                    {
                        passPanel.Children.Add(new TextBlock
                        {
                            Text = "✓  " + BenchmarkStore.HumanizeTestName(test),
                            Foreground = muted,
                            FontSize = 11,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 0, 0, 2),
                            ToolTip = test,
                        });
                    }
                    passExp.Content = passPanel;
                    stack.Children.Add(passExp);
                }

                if (latest.Attempt.SkillsActivated is { Length: > 0 } activated)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = $"Skills usadas: {string.Join(", ", activated)}",
                        Foreground = muted,
                        FontSize = 11,
                        Margin = new Thickness(0, 4, 0, 0),
                        TextWrapping = TextWrapping.Wrap,
                    });
                }

                // Quick visual artifact review controls
                if (latest.Evaluation?.ArtifactsDir is { } artDir && Directory.Exists(artDir))
                {
                    var artifactRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                    var openBtn = new Button { Content = "Abrir resultado", Padding = new Thickness(9, 3, 9, 3), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
                    openBtn.Click += (_, _) => OpenBenchmarkArtifact(artDir, latest.Evaluation?.EntryFile);
                    var passBtn = new Button { Content = "✓ Pasó", Padding = new Thickness(8, 3, 8, 3), FontSize = 11.5, Margin = new Thickness(0, 0, 5, 0) };
                    passBtn.Click += (_, _) => { BenchmarkStore.UpdateVerdict(latest, true); RenderVersus(); RenderBenchmarks(); };
                    var failBtn = new Button { Content = "✗ Falló", Padding = new Thickness(8, 3, 8, 3), FontSize = 11.5 };
                    failBtn.Click += (_, _) => { BenchmarkStore.UpdateVerdict(latest, false); RenderVersus(); RenderBenchmarks(); };
                    artifactRow.Children.Add(openBtn);
                    artifactRow.Children.Add(passBtn);
                    artifactRow.Children.Add(failBtn);
                    stack.Children.Add(artifactRow);
                }
            }

            card.Child = stack;
            VersusCardsGrid.Children.Add(card);
        }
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
        s.Children.Add(new TextBlock { Text = label, Foreground = muted, FontSize = 10 });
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

    private void RenderVersusMatrices(
        VersusContenderSnapshot[] snapshots,
        bool isRaceMode,
        VersusRaceSummary? selectedRace,
        string? taskFilter,
        string skillsFilter)
    {
        VersusMatrixScopeBadge.Text = isRaceMode
            ? (selectedRace is not null ? $"{selectedRace.ShortTask} · {selectedRace.SkillsSummary}" : "Sin carrera seleccionada")
            : $"Histórico · {(string.IsNullOrEmpty(taskFilter) ? "Todas las tareas" : VersusEngine.ShortTaskName(taskFilter))} · Skills: {skillsFilter}";

        PopulateComparisonGrid(VersusMatrixGrid, snapshots, VersusEngine.BuildBenchmarkMatrix(snapshots, isRaceMode));
        PopulateComparisonGrid(VersusUsageGrid, snapshots, VersusEngine.BuildUsageMatrix(snapshots));
    }

    private void PopulateComparisonGrid(DataGrid grid, VersusContenderSnapshot[] snapshots, VersusMatrixRow[] rows)
    {
        grid.Columns.Clear();
        grid.ItemsSource = null;
        if (snapshots.Length == 0) return;

        grid.Columns.Add(new DataGridTextColumn { Header = "Métrica", Binding = new Binding("Metric"), Width = new DataGridLength(1.4, DataGridLengthUnitType.Star) });
        for (var i = 0; i < snapshots.Length; i++)
        {
            var snap = snapshots[i];
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = $"[{snap.SlotLabel}] {snap.Option.Model}",
                Binding = new Binding($"Values[{i}]"),
                Width = new DataGridLength(1.2, DataGridLengthUnitType.Star),
            });
        }
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = snapshots.Length == 2 ? "Diferencia (B vs A)" : "Líder",
            Binding = new Binding("Summary"),
            Width = new DataGridLength(1.45, DataGridLengthUnitType.Star),
            ElementStyle = (Style)Resources["QuotaValueCell"],
        });

        grid.ItemsSource = rows;
    }

    private async void RunVersusBenchmark(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || VersusRunTaskPicker.SelectedItem is not TaskTemplate template) return;
        var contenders = currentVersusSnapshots.Where(s => s.Option.VariantId is not null).ToArray();
        if (contenders.Length < 2)
        {
            VersusRunStatus.Text = "Necesitás al menos 2 competidores activos de Codex o Antigravity.";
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
                VersusRunStatus.Text = "No hay skills seleccionadas. Tocá «Elegir…» para marcar skills o elegí «Sin skills».";
                return;
            }
        }

        var rounds = VersusRunRounds.SelectedIndex + 1;
        var allowParallel = VersusParallelCheck?.IsChecked == true && !template.UsesDocker;
        var batchId = "vs-" + Guid.NewGuid().ToString("N")[..12];

        // Lock UI onto this concrete race immediately so history NEVER mixes in!
        versusScopeMode = "race";
        selectedVersusBatchId = batchId;
        versusLiveSlotPhases.Clear();
        if (VersusSkillsDrawer is not null) VersusSkillsDrawer.Visibility = Visibility.Collapsed;

        stopBenchmarkSuite = false;
        benchmarkCancelCts?.Dispose();
        benchmarkCancelCts = new CancellationTokenSource();
        var suiteToken = benchmarkCancelCts.Token;

        ClearBenchmarkLog();
        SetBenchmarkRunnerState(true);
        VersusRunButton.IsEnabled = false;
        VersusCancelButton.Visibility = VersusRunProgress.Visibility = Visibility.Visible;
        StartBenchmarkClock(inVersus: true, $"Preparando carrera ({contenders.Length} competidores)…");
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

            var poolGroups = contenders
                .GroupBy(c => $"{c.Option.Provider}|{(c.Option.Provider == ProviderKind.Codex ? "codex" : c.Option.Pool ?? "gemini")}")
                .ToArray();
            var runInParallel = allowParallel && poolGroups.Length >= 2;
            var done = 0;
            var totalRuns = rounds * contenders.Length;

            Action<string> MakePhaseUpdater(int slotIdx) => phase =>
            {
                versusLiveSlotPhases[slotIdx] = phase;
                var now = DateTimeOffset.UtcNow;
                if ((now - lastLiveVersusCardRefresh).TotalMilliseconds < 450) return;
                lastLiveVersusCardRefresh = now;
                Dispatcher.InvokeAsync(() =>
                {
                    if (!IsVersusVisible) return;
                    var isRace = versusScopeMode == "race";
                    var race = isRace ? versusRaces.FirstOrDefault(r => r.BatchId == selectedVersusBatchId) : null;
                    RenderVersusCards(currentVersusSnapshots, isRace, race);
                });
            };

            if (runInParallel)
            {
                AppendBenchmarkLog($"Carrera en paralelo ({poolGroups.Length} pools · {totalRuns} corridas) · {customSpec?.TaskId ?? template.Id}");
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
                                prereqs.CodexBinary, prereqs.CodexAuthPath, prereqs.AgyBinary, prereqs.AgyVersion,
                                BatchId: batchId,
                                LogPrefix: $"[{contender.SlotLabel}]",
                                OnLivePhase: MakePhaseUpdater(contender.ColorIndex));
                            var finalRun = await ExecuteSingleAttemptAsync(ctx, suiteToken);
                            versusLiveSlotPhases.TryRemove(contender.ColorIndex, out _);
                            Interlocked.Increment(ref done);
                            var resText = finalRun.Passed switch { true => "PASÓ", false => "FALLÓ", _ => finalRun.RunStatus ?? "VISUAL" };
                            var scoreText = finalRun.Evaluation is { Completed: { } c, Total: > 0 } ? $" ({c}/{finalRun.Evaluation.Total})" : "";
                            AppendBenchmarkLog($"[{contender.SlotLabel}] {opt.Model} terminó: {resText}{scoreText} · 5 h {ReadingLabel(finalRun.Attempt.Short)}");
                            await Dispatcher.InvokeAsync(RenderVersus);
                        }
                    }
                }, suiteToken)).ToArray();
                await Task.WhenAll(laneTasks);
            }
            else
            {
                AppendBenchmarkLog($"Carrera secuencial intercalada ({totalRuns} corridas) · {customSpec?.TaskId ?? template.Id}");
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
                            prereqs.CodexBinary, prereqs.CodexAuthPath, prereqs.AgyBinary, prereqs.AgyVersion,
                            BatchId: batchId,
                            LogPrefix: $"[{contender.SlotLabel}]",
                            OnLivePhase: MakePhaseUpdater(contender.ColorIndex));
                        var finalRun = await ExecuteSingleAttemptAsync(ctx, suiteToken);
                        versusLiveSlotPhases.TryRemove(contender.ColorIndex, out _);
                        done++;
                        var resText = finalRun.Passed switch { true => "PASÓ", false => "FALLÓ", _ => finalRun.RunStatus ?? "VISUAL" };
                        var scoreText = finalRun.Evaluation is { Completed: { } c, Total: > 0 } ? $" ({c}/{finalRun.Evaluation.Total})" : "";
                        AppendBenchmarkLog($"[{contender.SlotLabel}] {opt.Model} terminó: {resText}{scoreText} · 5 h {ReadingLabel(finalRun.Attempt.Short)}");
                        RenderVersus();
                    }
                }
            }
            StopBenchmarkClock();
            VersusRunStatus.Text = $"Carrera finalizada: {done} corridas guardadas y comparadas.";
        }
        catch (OperationCanceledException)
        {
            StopBenchmarkClock();
            VersusRunStatus.Text = "Carrera cancelada. Los intentos completados ya quedaron guardados.";
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException or JsonException)
        {
            StopBenchmarkClock();
            AppendBenchmarkLog("Error Versus: " + error.Message);
            VersusRunStatus.Text = error.Message;
        }
        finally
        {
            versusLiveSlotPhases.Clear();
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

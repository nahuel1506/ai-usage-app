using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab;

public partial class MainWindow
{
    private void RenderVersusContenderPickers(VersusOption[] options)
    {
        // Always sync fixed header action buttons regardless of picker cache
        var usedKeys = new HashSet<string>(versusSlots.Select(s => s.OptionKey ?? ""), StringComparer.OrdinalIgnoreCase);
        var canAdd = !benchmarkSuiteRunning && !loadingVersusCatalogs
            && versusSlots.Count < VersusEngine.SlotLetters.Length
            && versusOptions.Any(o => o.VariantId is not null && CanRunProvider(o.Provider) && !usedKeys.Contains(o.Key));
        var mainOpt = ConfiguredVersusOptions().FirstOrDefault();
        var baseModelEfforts = mainOpt is null
            ? []
            : versusOptions.Where(o =>
                o.VariantId is not null && CanRunProvider(o.Provider)
                && o.FamilyKey.Equals(mainOpt.FamilyKey, StringComparison.OrdinalIgnoreCase)
                && o.Model.Equals(mainOpt.Model, StringComparison.OrdinalIgnoreCase)).Take(VersusEngine.SlotLetters.Length).ToArray();
        var allBaseEffortsLoaded = baseModelEfforts.Length > 1
            && baseModelEfforts.All(e => usedKeys.Contains(e.Key))
            && versusSlots.Count == baseModelEfforts.Length;

        if (RunUi.AddVersusContenderBtn is not null)
            RunUi.AddVersusContenderBtn.IsEnabled = canAdd;
        if (RunUi.SweepAllEffortsBtn is not null)
        {
            var showSweep = baseModelEfforts.Length > 1 && !allBaseEffortsLoaded;
            RunUi.SweepAllEffortsBtn.Visibility = VisibleWhen(showSweep);
            RunUi.SweepAllEffortsBtn.IsEnabled = !benchmarkSuiteRunning && !loadingVersusCatalogs && showSweep;
            RunUi.SweepAllEffortsBtn.Content = mainOpt is not null
                ? $"Comparar esfuerzos ({baseModelEfforts.Length})"
                : "Comparar esfuerzos";
            RunUi.SweepAllEffortsBtn.ToolTip = mainOpt is not null
                ? $"Carga los {baseModelEfforts.Length} niveles de esfuerzo de {mainOpt.Model} ({string.Join(", ", baseModelEfforts.Select(e => e.EffortLabel))})."
                : null;
        }
        if (RunUi.ResetVersusSlotsBtn is not null)
        {
            RunUi.ResetVersusSlotsBtn.Visibility = VisibleWhen(versusSlots.Count > 1);
            RunUi.ResetVersusSlotsBtn.IsEnabled = !benchmarkSuiteRunning;
        }

        // Sync unified Skills segmented bar: Sin skills | Con skills | A/B | Por modelo
        var showPerModelSkills = globalSkillsMode == "per_model";
        RunUi.ApplySkillsPerModelBtn.Visibility = VisibleWhen(versusSlots.Count > 1 || showPerModelSkills);
        Ui.ApplySegmentedSelection(globalSkillsMode,
            RunUi.ApplySkillsOffBtn, RunUi.ApplySkillsOnBtn, RunUi.ApplySkillsAbBtn, RunUi.ApplySkillsPerModelBtn);
        RunUi.ApplySkillsOffBtn.IsEnabled = RunUi.ApplySkillsOnBtn.IsEnabled =
            RunUi.ApplySkillsAbBtn.IsEnabled = RunUi.ApplySkillsPerModelBtn.IsEnabled = !benchmarkSuiteRunning;

        var needsSkills = AnySlotUsesSkills;
        if (needsSkills && benchmarkSkillItems.Length == 0)
            LoadBenchmarkSkills();
        RunUi.ToggleSkillsDrawerBtn.Visibility = VisibleWhen(needsSkills);
        RunUi.ToggleSkillsDrawerBtn.IsEnabled = !benchmarkSuiteRunning;
        if (!needsSkills)
        {
            benchmarkSkillsDrawerOpen = false;
            RunUi.BenchmarkSkillsDrawer.Visibility = Visibility.Collapsed;
        }
        UpdateBenchmarkSkillSummary();

        var sigs = versusSlots.Select(slot => $"{slot.OptionKey}|{(int)slot.SkillMode}|{showPerModelSkills}").ToArray();
        if (renderedPickerSignatures.SequenceEqual(sigs) && renderedPickerOptions.SequenceEqual(options)
            && pickersWereLocked == benchmarkSuiteRunning && pickersWereLoading == loadingVersusCatalogs) return;
        renderedPickerSignatures = sigs;
        renderedPickerOptions = options;
        pickersWereLocked = benchmarkSuiteRunning;
        pickersWereLoading = loadingVersusCatalogs;

        RunUi.VersusPickersGrid.Columns = versusSlots.Count == 1 ? 1 : 2;
        RunUi.VersusPickersGrid.Children.Clear();
        var subCardStyle = (Style)FindResource("SubCard");

        var families = options
            .GroupBy(o => o.FamilyKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => new VersusFamilyChoice(g.Key, g.First().FamilyLabel))
            .ToArray();

        for (var i = 0; i < versusSlots.Count; i++)
        {
            var index = i;
            var slot = versusSlots[index];
            var letter = VersusEngine.SlotLetters[index];
            var currentOpt = options.FirstOrDefault(o => o.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                ?? options.FirstOrDefault();

            var card = new Border
            {
                Style = subCardStyle,
                Padding = new Thickness(12, 10, 12, 11),
                Margin = new Thickness(6, 0, 6, 10),
            };

            var stack = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };

            var rightHeader = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (showPerModelSkills)
            {
                var slotSkillPicker = new ComboBox
                {
                    MinHeight = 25,
                    Width = 114,
                    Padding = new Thickness(7, 2, 7, 2),
                    FontSize = 11,
                    IsEnabled = !benchmarkSuiteRunning,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Configuración de skills solo para este modelo.",
                };
                slotSkillPicker.Items.Add(new ComboBoxItem { Content = "Sin skills" });
                slotSkillPicker.Items.Add(new ComboBoxItem { Content = "Con skills" });
                slotSkillPicker.Items.Add(new ComboBoxItem { Content = "A/B skills" });
                slotSkillPicker.SelectedIndex = (int)slot.SkillMode;
                slotSkillPicker.SelectionChanged += (_, _) =>
                {
                    var nextMode = (SkillMode)Math.Clamp(slotSkillPicker.SelectedIndex, 0, 2);
                    if (slot.SkillMode == nextMode) return;
                    slot.SkillMode = nextMode;
                    if (nextMode != SkillMode.Without && benchmarkSkillItems.Length == 0)
                        LoadBenchmarkSkills();
                    SaveBenchmarkPreferences();
                    RenderVersus();
                };
                rightHeader.Children.Add(slotSkillPicker);
            }

            if (versusSlots.Count > 1 && index > 0)
            {
                var removeBtn = new Button
                {
                    Content = "✕",
                    Style = Ui.FindStyle("TitleIconButton"),
                    Width = 22,
                    Height = 22,
                    Padding = new Thickness(0),
                    FontSize = 10.5,
                    Margin = new Thickness(showPerModelSkills ? 8 : 0, 0, 0, 0),
                    IsEnabled = !benchmarkSuiteRunning,
                    ToolTip = "Quitar este modelo",
                };
                removeBtn.Click += (_, _) =>
                {
                    if (benchmarkSuiteRunning || versusSlots.Count <= 1) return;
                    versusSlots.RemoveAt(index);
                    SaveBenchmarkPreferences();
                    RenderVersus();
                };
                rightHeader.Children.Add(removeBtn);
            }
            if (rightHeader.Children.Count > 0)
            {
                DockPanel.SetDock(rightHeader, Dock.Right);
                header.Children.Add(rightHeader);
            }

            var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var badge = Ui.BuildBadge(letter, "BgSurfaceAlt", ChartRenderer.SeriesColorKey(index));
            badge.Margin = new Thickness(0, 0, 8, 0);
            badgeRow.Children.Add(badge);
            if (currentOpt is not null && Ui.ModelFamilyBadge(currentOpt.Model, 13.5, new Thickness(0, 0, 6, 0)) is { } famBadge)
                badgeRow.Children.Add(famBadge);
            badgeRow.Children.Add(new TextBlock
            {
                Text = currentOpt is not null ? currentOpt.Model : $"Competidor {letter}",
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (currentOpt is not null && !string.IsNullOrWhiteSpace(currentOpt.EffortLabel) && currentOpt.EffortLabel != "—")
            {
                badgeRow.Children.Add(new TextBlock
                {
                    Text = $" · {currentOpt.EffortLabel}",
                    FontSize = 11.5,
                    Foreground = Ui.Theme("TextMuted"),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            header.Children.Add(badgeRow);
            stack.Children.Add(header);

            // 3-column cascading selector: Proveedor | Modelo | Esfuerzo
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });

            static TextBlock FieldLabel(string caption)
            {
                var tb = new TextBlock { Text = caption, FontSize = 11, Margin = new Thickness(2, 0, 0, 3) };
                tb.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                return tb;
            }

            var famPanel = new StackPanel();
            famPanel.Children.Add(FieldLabel("Proveedor"));
            var familyPicker = new ComboBox
            {
                ItemsSource = families,
                DisplayMemberPath = nameof(VersusFamilyChoice.FamilyLabel),
                SelectedItem = currentOpt is not null ? families.FirstOrDefault(f => f.FamilyKey.Equals(currentOpt.FamilyKey, StringComparison.OrdinalIgnoreCase)) : families.FirstOrDefault(),
                IsEnabled = !benchmarkSuiteRunning && options.Length > 0,
                MinHeight = 29,
                Padding = new Thickness(7, 3, 7, 3),
                FontSize = 11.5,
            };
            famPanel.Children.Add(familyPicker);
            Grid.SetColumn(famPanel, 0);
            grid.Children.Add(famPanel);

            var activeFamilyKey = (familyPicker.SelectedItem as VersusFamilyChoice)?.FamilyKey ?? currentOpt?.FamilyKey;
            var familyModels = options
                .Where(o => string.Equals(o.FamilyKey, activeFamilyKey, StringComparison.OrdinalIgnoreCase))
                .Select(o => o.Model)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var modPanel = new StackPanel();
            modPanel.Children.Add(FieldLabel("Modelo"));
            var modelPicker = new ComboBox
            {
                ItemsSource = familyModels,
                ItemTemplate = ModelFamilyIcon.BuildComboItemTemplate(),
                SelectedItem = currentOpt is not null && familyModels.Contains(currentOpt.Model, StringComparer.OrdinalIgnoreCase)
                    ? familyModels.First(m => m.Equals(currentOpt.Model, StringComparison.OrdinalIgnoreCase))
                    : familyModels.FirstOrDefault(),
                IsEnabled = !benchmarkSuiteRunning && options.Length > 0,
                MinHeight = 29,
                Padding = new Thickness(7, 3, 7, 3),
                FontSize = 11.5,
            };
            modPanel.Children.Add(modelPicker);
            Grid.SetColumn(modPanel, 2);
            grid.Children.Add(modPanel);

            var activeModel = modelPicker.SelectedItem as string ?? currentOpt?.Model;
            var modelEfforts = options
                .Where(o => string.Equals(o.FamilyKey, activeFamilyKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(o.Model, activeModel, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var effPanel = new StackPanel();
            effPanel.Children.Add(FieldLabel("Esfuerzo"));
            var effortPicker = new ComboBox
            {
                ItemsSource = modelEfforts,
                DisplayMemberPath = nameof(VersusOption.EffortLabel),
                SelectedItem = currentOpt is not null
                    ? modelEfforts.FirstOrDefault(o => o.Key.Equals(currentOpt.Key, StringComparison.OrdinalIgnoreCase)) ?? modelEfforts.FirstOrDefault()
                    : modelEfforts.FirstOrDefault(),
                IsEnabled = !benchmarkSuiteRunning && options.Length > 0,
                MinHeight = 29,
                Padding = new Thickness(7, 3, 7, 3),
                FontSize = 11.5,
            };
            effPanel.Children.Add(effortPicker);
            Grid.SetColumn(effPanel, 4);
            grid.Children.Add(effPanel);

            familyPicker.SelectionChanged += (_, _) =>
            {
                if (familyPicker.SelectedItem is not VersusFamilyChoice chosenFam) return;
                var firstInFam = options.FirstOrDefault(o => o.FamilyKey.Equals(chosenFam.FamilyKey, StringComparison.OrdinalIgnoreCase) && o.VariantId is not null)
                    ?? options.FirstOrDefault(o => o.FamilyKey.Equals(chosenFam.FamilyKey, StringComparison.OrdinalIgnoreCase));
                if (firstInFam is not null && !firstInFam.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                {
                    slot.OptionKey = firstInFam.Key;
                    SaveBenchmarkPreferences();
                    RenderVersus();
                }
            };

            modelPicker.SelectionChanged += (_, _) =>
            {
                if (modelPicker.SelectedItem is not string chosenModel) return;
                var preferredEffort = currentOpt?.EffortRaw;
                var pick = options.FirstOrDefault(o =>
                        o.FamilyKey.Equals(activeFamilyKey, StringComparison.OrdinalIgnoreCase)
                        && o.Model.Equals(chosenModel, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(o.EffortRaw, preferredEffort, StringComparison.OrdinalIgnoreCase))
                    ?? options.FirstOrDefault(o =>
                        o.FamilyKey.Equals(activeFamilyKey, StringComparison.OrdinalIgnoreCase)
                        && o.Model.Equals(chosenModel, StringComparison.OrdinalIgnoreCase));
                if (pick is not null && !pick.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                {
                    slot.OptionKey = pick.Key;
                    SaveBenchmarkPreferences();
                    RenderVersus();
                }
            };

            effortPicker.SelectionChanged += (_, _) =>
            {
                if (effortPicker.SelectedItem is VersusOption chosenOpt && !chosenOpt.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                {
                    slot.OptionKey = chosenOpt.Key;
                    SaveBenchmarkPreferences();
                    RenderVersus();
                }
            };

            stack.Children.Add(grid);
            card.Child = stack;
            RunUi.VersusPickersGrid.Children.Add(card);
        }
    }
}

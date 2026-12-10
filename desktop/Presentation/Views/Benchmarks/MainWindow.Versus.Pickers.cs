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
        var baseModelEfforts = BaseEffortOptions();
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
            if (showSweep)
            {
                var main = baseModelEfforts[0];
                RunUi.SweepAllEffortsBtn.Content = $"Comparar esfuerzos de A ({baseModelEfforts.Length})";
                RunUi.SweepAllEffortsBtn.ToolTip = $"Revisar los niveles de {main.Model} antes de cambiar las filas.";
                RunUi.EffortPreviewText.Text = $"{main.Model}   ·   {string.Join("   ·   ", baseModelEfforts.Select(o => o.EffortLabel))}";
                RunUi.EffortPreviewChange.Text = versusSlots.Count > 1
                    ? "Se conserva A y se reemplazan las demás filas. Todos los niveles usarán las skills de A."
                    : "Se agrega una fila por cada nivel adicional. Todas usarán las skills de A.";
            }
        }
        if (RunUi.ResetVersusSlotsBtn is not null)
        {
            RunUi.ResetVersusSlotsBtn.Visibility = VisibleWhen(versusSlots.Count > 2);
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
        RunUi.BenchmarkSkillsPanel.Visibility = VisibleWhen(needsSkills);

        var sigs = versusSlots.Select(slot => $"{slot.OptionKey}|{(int)slot.SkillMode}|{showPerModelSkills}").ToArray();
        if (renderedPickerSignatures.SequenceEqual(sigs) && renderedPickerOptions.SequenceEqual(options)
            && pickersWereLocked == benchmarkSuiteRunning && pickersWereLoading == loadingVersusCatalogs) return;
        renderedPickerSignatures = sigs;
        renderedPickerOptions = options;
        pickersWereLocked = benchmarkSuiteRunning;
        pickersWereLoading = loadingVersusCatalogs;

        RunUi.EffortPreview.Visibility = Visibility.Collapsed;
        RunUi.VersusPickersGrid.Children.Clear();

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

            ListBox? slotSkillPicker = null;
            if (showPerModelSkills)
            {
                slotSkillPicker = new ListBox
                {
                    Style = Ui.FindStyle("InlineChoices"),
                    ItemsSource = new[] { "Sin skills", "Con skills", "A/B" },
                    SelectedIndex = (int)slot.SkillMode,
                    IsEnabled = !benchmarkSuiteRunning,
                    ToolTip = "Elegí si este modelo usa las skills compartidas o se compara con y sin ellas.",
                };
                slotSkillPicker.SelectionChanged += (_, args) =>
                {
                    if (Ui.RestoreRequiredChoice(slotSkillPicker, args)) return;
                    var nextMode = (SkillMode)Math.Clamp(slotSkillPicker.SelectedIndex, 0, 2);
                    if (slot.SkillMode == nextMode) return;
                    slot.SkillMode = nextMode;
                    if (nextMode != SkillMode.Without && benchmarkSkillItems.Length == 0)
                        LoadBenchmarkSkills();
                    SaveBenchmarkPreferences();
                    RenderVersus();
                };
                System.Windows.Automation.AutomationProperties.SetName(slotSkillPicker, $"Skills de {letter}");
            }

            Button? removeBtn = null;
            if (versusSlots.Count > 1)
            {
                removeBtn = new Button
                {
                    Content = "×",
                    Style = Ui.FindStyle("SegmentButton"),
                    Width = 30, Height = 30, FontSize = 16, Padding = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsEnabled = !benchmarkSuiteRunning,
                    ToolTip = $"Quitar configuración {letter}",
                };
                System.Windows.Automation.AutomationProperties.SetName(removeBtn, $"Quitar configuración {letter}");
                removeBtn.Click += (_, _) =>
                {
                    if (benchmarkSuiteRunning || versusSlots.Count <= 1) return;
                    versusSlots.RemoveAt(index);
                    SaveBenchmarkPreferences();
                    RenderVersus();
                };
            }

            var familyPicker = new ComboBox
            {
                ItemsSource = families,
                DisplayMemberPath = nameof(VersusFamilyChoice.FamilyLabel),
                SelectedItem = currentOpt is not null ? families.FirstOrDefault(f => f.FamilyKey.Equals(currentOpt.FamilyKey, StringComparison.OrdinalIgnoreCase)) : families.FirstOrDefault(),
                IsEnabled = !benchmarkSuiteRunning && options.Length > 0,
                MinHeight = 30,
                Padding = new Thickness(7, 3, 7, 3),
                FontSize = 12.5,
            };
            System.Windows.Automation.AutomationProperties.SetName(familyPicker, $"Proveedor de {letter}");
            familyPicker.ToolTip = (familyPicker.SelectedItem as VersusFamilyChoice)?.FamilyLabel;

            var activeFamilyKey = (familyPicker.SelectedItem as VersusFamilyChoice)?.FamilyKey ?? currentOpt?.FamilyKey;
            var familyModels = options
                .Where(o => string.Equals(o.FamilyKey, activeFamilyKey, StringComparison.OrdinalIgnoreCase))
                .Select(o => o.Model)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var modelPicker = new ComboBox
            {
                ItemsSource = familyModels,
                ItemTemplate = (DataTemplate)FindResource("ModelPickerTemplate"),
                SelectedItem = currentOpt is not null && familyModels.Contains(currentOpt.Model, StringComparer.OrdinalIgnoreCase)
                    ? familyModels.First(m => m.Equals(currentOpt.Model, StringComparison.OrdinalIgnoreCase))
                    : familyModels.FirstOrDefault(),
                IsEnabled = !benchmarkSuiteRunning && options.Length > 0,
                MinHeight = 30,
                Padding = new Thickness(7, 3, 7, 3),
                FontSize = 12.5,
            };
            System.Windows.Automation.AutomationProperties.SetName(modelPicker, $"Modelo de {letter}");
            modelPicker.ToolTip = modelPicker.SelectedItem;

            var activeModel = modelPicker.SelectedItem as string ?? currentOpt?.Model;
            var modelEfforts = options
                .Where(o => string.Equals(o.FamilyKey, activeFamilyKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(o.Model, activeModel, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var effortPicker = new ListBox { Style = Ui.FindStyle("InlineChoices") };
            effortPicker.ItemsSource = modelEfforts;
            effortPicker.DisplayMemberPath = nameof(VersusOption.EffortLabel);
            effortPicker.SelectedItem = currentOpt is not null
                ? modelEfforts.FirstOrDefault(o => o.Key.Equals(currentOpt.Key, StringComparison.OrdinalIgnoreCase)) ?? modelEfforts.FirstOrDefault()
                : modelEfforts.FirstOrDefault();
            effortPicker.IsEnabled = !benchmarkSuiteRunning && options.Length > 0;
            System.Windows.Automation.AutomationProperties.SetName(effortPicker, $"Esfuerzo de {letter}");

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

            effortPicker.SelectionChanged += (_, args) =>
            {
                if (Ui.RestoreRequiredChoice(effortPicker, args)) return;
                if (effortPicker.SelectedItem is VersusOption chosenOpt && !chosenOpt.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                {
                    slot.OptionKey = chosenOpt.Key;
                    SaveBenchmarkPreferences();
                    RenderVersus();
                }
            };

            var badge = Ui.BuildBadge(letter, "BgSurfaceAlt", ChartRenderer.SeriesColorKey(index));
            RunUi.AddContenderRow(badge, familyPicker, modelPicker, effortPicker, slotSkillPicker, removeBtn,
                showHeaders: index == 0, reserveRemove: versusSlots.Count > 1);
        }
    }
}

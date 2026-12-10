using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab;

public partial class MainWindow
{
    private void RenderVersusContenderPickers(VersusOption[] options)
    {
        var usedKeys = new HashSet<string>(versusSlots.Select(s => s.OptionKey ?? ""), StringComparer.OrdinalIgnoreCase);
        var canAdd = !benchmarkSuiteRunning && !loadingVersusCatalogs
            && versusSlots.Count < VersusEngine.SlotLetters.Length
            && options.Length > 0;
        var baseModelEfforts = BaseEffortOptions();
        var allBaseEffortsLoaded = baseModelEfforts.Length > 1
            && baseModelEfforts.All(e => usedKeys.Contains(e.Key))
            && versusSlots.Count == baseModelEfforts.Length;

        if (RunUi.ModelsCountText is not null)
            RunUi.ModelsCountText.Text = $"{versusSlots.Count} de {VersusEngine.SlotLetters.Length}";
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
                    ? "Se conserva A y se reemplazan las demás filas. Todos los niveles conservarán las skills de A."
                    : "Se agrega una fila por cada nivel adicional. Todas conservarán las skills de A.";
            }
        }
        if (RunUi.ResetVersusSlotsBtn is not null)
        {
            RunUi.ResetVersusSlotsBtn.Visibility = VisibleWhen(versusSlots.Count > 1);
            RunUi.ResetVersusSlotsBtn.IsEnabled = !benchmarkSuiteRunning;
        }

        var firstHasSkills = versusSlots.Count > 0 && versusSlots[0].SkillPaths.Count > 0;
        var sigs = versusSlots.Select(slot =>
            $"{slot.OptionKey}|{slot.CanonicalSkillKey()}|{slot.CompareAB}|{firstHasSkills}").ToArray();
        if (renderedPickerSignatures.SequenceEqual(sigs) && renderedPickerOptions.SequenceEqual(options)
            && pickersWereLocked == benchmarkSuiteRunning && pickersWereLoading == loadingVersusCatalogs) return;
        renderedPickerSignatures = sigs;
        renderedPickerOptions = options;
        pickersWereLocked = benchmarkSuiteRunning;
        pickersWereLoading = loadingVersusCatalogs;

        RunUi.EffortPreview.Visibility = Visibility.Collapsed;
        RunUi.VersusPickersGrid.Children.Clear();

        var providerChoices = options
            .Select(o => o.Provider)
            .Distinct()
            .OrderBy(p => p switch { ProviderKind.Codex => 0, ProviderKind.ClaudeCode => 1, ProviderKind.Antigravity => 2, _ => 3 })
            .Select(p => new VersusProviderChoice(p, p.DisplayName(), Ui.ProviderMarkKey(p)))
            .ToArray();

        var brandedTemplate = (DataTemplate)FindResource("BrandedChoiceTemplate");

        var skillNamesByPath = benchmarkSkillItems.Length > 0
            ? benchmarkSkillItems.ToDictionary(i => i.Skill.FilePath, i => i.Skill, StringComparer.OrdinalIgnoreCase)
            : (AnySlotUsesSkills
                ? AvailableBenchmarkSkills().ToDictionary(s => s.FilePath, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, SkillOption>(StringComparer.OrdinalIgnoreCase));

        for (var i = 0; i < versusSlots.Count; i++)
        {
            var index = i;
            var slot = versusSlots[index];
            var letter = VersusEngine.SlotLetters[index];
            var currentOpt = options.FirstOrDefault(o => o.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                ?? options.FirstOrDefault();

            var selectedProvider = currentOpt is not null
                ? providerChoices.FirstOrDefault(p => p.Provider == currentOpt.Provider) ?? providerChoices.FirstOrDefault()
                : providerChoices.FirstOrDefault();

            var providerPicker = new ComboBox
            {
                ItemsSource = providerChoices,
                ItemTemplate = brandedTemplate,
                SelectedItem = selectedProvider,
                IsEnabled = !benchmarkSuiteRunning && options.Length > 0,
                MinHeight = 30,
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 12.5,
            };
            TextSearch.SetTextPath(providerPicker, nameof(VersusProviderChoice.Label));
            AutomationProperties.SetName(providerPicker, $"Proveedor de {letter}");
            providerPicker.ToolTip = selectedProvider?.Label;

            var activeProvider = selectedProvider?.Provider ?? currentOpt?.Provider ?? ProviderKind.Codex;
            var providerModels = options
                .Where(o => o.Provider == activeProvider)
                .Select(o => o.Model)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(model => new VersusModelChoice(model, model, Ui.ModelMarkKey(model, activeProvider)))
                .ToArray();

            var selectedModel = currentOpt is not null
                ? providerModels.FirstOrDefault(m => m.Model.Equals(currentOpt.Model, StringComparison.OrdinalIgnoreCase)) ?? providerModels.FirstOrDefault()
                : providerModels.FirstOrDefault();

            var modelPicker = new ComboBox
            {
                ItemsSource = providerModels,
                ItemTemplate = brandedTemplate,
                SelectedItem = selectedModel,
                IsEnabled = !benchmarkSuiteRunning && providerModels.Length > 0,
                MinHeight = 30,
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 12.5,
            };
            TextSearch.SetTextPath(modelPicker, nameof(VersusModelChoice.Label));
            AutomationProperties.SetName(modelPicker, $"Modelo de {letter}");
            modelPicker.ToolTip = selectedModel?.Label;

            var activeModel = selectedModel?.Model ?? currentOpt?.Model;
            var modelEfforts = activeModel is null
                ? []
                : options.Where(o =>
                    o.Provider == activeProvider
                    && string.Equals(o.Model, activeModel, StringComparison.OrdinalIgnoreCase)).ToArray();

            var effortPicker = new ListBox { Style = Ui.FindStyle("InlineChoices") };
            effortPicker.ItemsSource = modelEfforts;
            effortPicker.DisplayMemberPath = nameof(VersusOption.EffortLabel);
            effortPicker.SelectedItem = currentOpt is not null
                ? modelEfforts.FirstOrDefault(o => o.Key.Equals(currentOpt.Key, StringComparison.OrdinalIgnoreCase)) ?? modelEfforts.FirstOrDefault()
                : modelEfforts.FirstOrDefault();
            effortPicker.IsEnabled = !benchmarkSuiteRunning && options.Length > 0;
            AutomationProperties.SetName(effortPicker, $"Esfuerzo de {letter}");

            providerPicker.SelectionChanged += (_, _) =>
            {
                if (providerPicker.SelectedItem is not VersusProviderChoice chosen) return;
                var preferredEffort = currentOpt?.EffortRaw;
                var pick = options.FirstOrDefault(o =>
                        o.Provider == chosen.Provider
                        && o.VariantId is not null
                        && string.Equals(o.EffortRaw, preferredEffort, StringComparison.OrdinalIgnoreCase))
                    ?? options.FirstOrDefault(o => o.Provider == chosen.Provider && o.VariantId is not null)
                    ?? options.FirstOrDefault(o => o.Provider == chosen.Provider);
                if (pick is not null && !pick.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase))
                {
                    slot.OptionKey = pick.Key;
                    SaveBenchmarkPreferences();
                    RenderVersus();
                }
            };

            modelPicker.SelectionChanged += (_, _) =>
            {
                if (modelPicker.SelectedItem is not VersusModelChoice chosen) return;
                var preferredEffort = currentOpt?.EffortRaw;
                var pick = options.FirstOrDefault(o =>
                        o.Provider == activeProvider
                        && o.Model.Equals(chosen.Model, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(o.EffortRaw, preferredEffort, StringComparison.OrdinalIgnoreCase))
                    ?? options.FirstOrDefault(o =>
                        o.Provider == activeProvider
                        && o.Model.Equals(chosen.Model, StringComparison.OrdinalIgnoreCase));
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

            var duplicateBtn = BuildCardIconButton(
                "IconCopyGeo",
                $"Duplicar configuración {letter}",
                "Duplicar esta configuración para comparar otro esfuerzo o conjunto de skills",
                !benchmarkSuiteRunning && versusSlots.Count < VersusEngine.SlotLetters.Length);
            duplicateBtn.Click += (_, _) => DuplicateVersusContender(index);

            Button? removeBtn = null;
            if (versusSlots.Count > 1)
            {
                removeBtn = BuildCardIconButton(
                    "IconTrashGeo",
                    $"Quitar configuración {letter}",
                    $"Quitar configuración {letter}",
                    !benchmarkSuiteRunning);
                removeBtn.Margin = new Thickness(2, 0, 0, 0);
                removeBtn.Click += (_, _) =>
                {
                    if (benchmarkSuiteRunning || versusSlots.Count <= 1) return;
                    versusSlots.RemoveAt(index);
                    SaveBenchmarkPreferences();
                    RenderVersus();
                };
            }

            // Per-model skills button + removable inline chips
            var skillCount = slot.SkillPaths.Count;
            var skillsBtn = new Button
            {
                Content = skillCount > 0 ? $"Skills ({skillCount})" : "Elegir skills…",
                Style = skillCount > 0 ? Ui.FindStyle("SubtleAccentButton") : (Style)FindResource(typeof(Button)),
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 12,
                IsEnabled = !benchmarkSuiteRunning,
                ContentTemplate = (DataTemplate)FindResource("ActionCaption"),
                ToolTip = $"Elegir las skills exclusivas para Modelo {letter} (o aplicarlas a todos)",
            };
            Ui.SetHeaderIcon(skillsBtn, (Geometry)FindResource("IconBoltGeo"));
            AutomationProperties.SetName(skillsBtn, $"Elegir skills de {letter}");
            skillsBtn.Click += (_, _) => OpenSlotSkillsPicker(index);

            var chipsHost = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            if (skillCount == 0)
            {
                chipsHost.Children.Add(new TextBlock
                {
                    Text = "Sin skills",
                    Style = Ui.FindStyle("Meta"),
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            else
            {
                const int maxVisibleChips = 5;
                var visiblePaths = slot.SkillPaths.Take(maxVisibleChips).ToArray();
                foreach (var skillPath in visiblePaths)
                {
                    var pathCopy = skillPath;
                    var resolved = skillNamesByPath.GetValueOrDefault(pathCopy);
                    var displayName = resolved?.Name ?? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(pathCopy)) ?? pathCopy;
                    var chip = new Button
                    {
                        Content = $"{displayName} ×",
                        Style = Ui.FindStyle("SegmentButton"),
                        Padding = new Thickness(7, 2, 7, 2),
                        Margin = new Thickness(0, 2, 5, 2),
                        FontSize = 11.5,
                        IsEnabled = !benchmarkSuiteRunning,
                        ToolTip = resolved is not null ? $"{resolved.DetailHint}\nClic para quitar de {letter}" : $"Clic para quitar de {letter}",
                    };
                    AutomationProperties.SetName(chip, $"Quitar skill {displayName} de {letter}");
                    chip.Click += (_, _) =>
                    {
                        if (benchmarkSuiteRunning) return;
                        var next = slot.SkillPaths.Where(p => !string.Equals(p, pathCopy, StringComparison.OrdinalIgnoreCase)).ToArray();
                        slot.SetSkills(next);
                        SaveBenchmarkPreferences();
                        RenderVersus();
                    };
                    chipsHost.Children.Add(chip);
                }

                var overflow = skillCount - visiblePaths.Length;
                if (overflow > 0)
                {
                    var moreBtn = new Button
                    {
                        Content = $"+{overflow} más",
                        Style = Ui.FindStyle("SegmentButton"),
                        Padding = new Thickness(7, 2, 7, 2),
                        Margin = new Thickness(0, 2, 0, 2),
                        FontSize = 11.5,
                        IsEnabled = !benchmarkSuiteRunning,
                        ToolTip = "Ver o editar todas las skills elegidas para este modelo",
                    };
                    moreBtn.Click += (_, _) => OpenSlotSkillsPicker(index);
                    chipsHost.Children.Add(moreBtn);
                }
            }

            Button? copyFromABtn = null;
            if (index > 0 && skillCount == 0 && firstHasSkills)
            {
                copyFromABtn = new Button
                {
                    Content = "Copiar de A",
                    Style = Ui.FindStyle("SegmentButton"),
                    Padding = new Thickness(7, 2, 7, 2),
                    FontSize = 11.5,
                    IsEnabled = !benchmarkSuiteRunning,
                    ToolTip = "Copiar el conjunto de skills elegido en Modelo A",
                };
                AutomationProperties.SetName(copyFromABtn, $"Copiar skills de A a {letter}");
                copyFromABtn.Click += (_, _) =>
                {
                    if (benchmarkSuiteRunning || versusSlots.Count == 0) return;
                    slot.SetSkills(versusSlots[0].SkillPaths);
                    SaveBenchmarkPreferences();
                    RenderVersus();
                };
            }

            var abCheck = new CheckBox
            {
                Content = "Comparar A/B (con y sin)",
                IsChecked = skillCount > 0 && slot.CompareAB,
                IsEnabled = !benchmarkSuiteRunning && skillCount > 0,
                FontSize = 12,
                ToolTip = skillCount > 0
                    ? "Corre este modelo dos veces por ronda: con estas skills y sin skills."
                    : "Elegí al menos una skill para activar la comparación A/B.",
            };
            AutomationProperties.SetName(abCheck, $"Comparar A/B de {letter}");
            abCheck.Click += (_, _) =>
            {
                if (benchmarkSuiteRunning || slot.SkillPaths.Count == 0) return;
                slot.CompareAB = abCheck.IsChecked == true;
                SaveBenchmarkPreferences();
                RenderVersus();
            };

            var runsPerRound = slot.SkillMode == SkillMode.Compare ? 2 : 1;
            var runsCaption = runsPerRound == 1 ? "1 corrida" : $"{runsPerRound} corridas";
            var badge = Ui.BuildBadge(letter, "BgSurfaceAlt", ChartRenderer.SeriesColorKey(index));
            RunUi.AddContenderCard(badge, providerPicker, modelPicker, effortPicker, runsCaption, duplicateBtn, removeBtn,
                skillsBtn, chipsHost, copyFromABtn, abCheck);
        }
    }

    private Button BuildCardIconButton(string iconKey, string automationName, string toolTip, bool enabled)
    {
        var path = new Path
        {
            Data = (Geometry)FindResource(iconKey),
            StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 14.5,
            Height = 14.5,
            Stretch = Stretch.Uniform,
        };
        var btn = new Button
        {
            Style = Ui.FindStyle("TitleIconButton"),
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = enabled,
            ToolTip = toolTip,
            Content = path,
        };
        path.SetBinding(Shape.StrokeProperty, new Binding(nameof(Control.Foreground)) { Source = btn });
        AutomationProperties.SetName(btn, automationName);
        return btn;
    }
}

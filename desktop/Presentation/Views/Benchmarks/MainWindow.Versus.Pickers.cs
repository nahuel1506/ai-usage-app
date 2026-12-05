using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AIUsage.Core.Models;
using AIUsage.Modules.Benchmarks.Domain;
using AIUsage.Modules.Benchmarks.Execution;
using AIUsage.Modules.Benchmarks.Storage;
using AIUsage.Presentation.Charts;
using AIUsage.Presentation.Shared;
using static AIUsage.Core.Formatting.Formatters;
using SkillMode = AIUsage.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace AIUsage;

public partial class MainWindow
{
    private void RenderVersusContenderPickers(VersusOption[] options)
    {
        var keys = versusSlots.Select(slot => slot.OptionKey).ToArray();
        if (renderedPickerKeys.SequenceEqual(keys) && renderedPickerOptions.SequenceEqual(options)
            && pickersWereLocked == benchmarkSuiteRunning && pickersWereLoading == loadingVersusCatalogs) return;
        renderedPickerKeys = keys;
        renderedPickerOptions = options;
        pickersWereLocked = benchmarkSuiteRunning;
        pickersWereLoading = loadingVersusCatalogs;

        RunUi.VersusPickersGrid.Columns = 2;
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
            var accent = ChartRenderer.Palette[index % ChartRenderer.Palette.Length];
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
            if (versusSlots.Count > 1 && index > 0)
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
                    if (benchmarkSuiteRunning || versusSlots.Count <= 1) return;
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
                Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock { Text = letter, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 11 },
            });
            badgeRow.Children.Add(new TextBlock
            {
                Text = index == 0 ? "Modelo A (base)" : $"Competidor {letter}",
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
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
            RunUi.VersusPickersGrid.Children.Add(card);
        }

        // Visual ghost card right inside the 2-column grid to invite side-by-side comparison
        var usedKeys = new HashSet<string>(versusSlots.Select(s => s.OptionKey ?? ""), StringComparer.OrdinalIgnoreCase);
        var canAdd = !benchmarkSuiteRunning && !loadingVersusCatalogs
            && versusSlots.Count < VersusEngine.SlotLetters.Length
            && versusOptions.Any(o => o.VariantId is not null && !usedKeys.Contains(o.Key));
        if (canAdd)
            RunUi.VersusPickersGrid.Children.Add(BuildAddContenderCard(versusSlots.Count == 1));
    }

    private UIElement BuildAddContenderCard(bool isFirstComparison)
    {
        var host = new Grid
        {
            Margin = new Thickness(6, 0, 6, 10),
            MinHeight = 96,
            Cursor = Cursors.Hand,
            ToolTip = "Agregá otro modelo o esfuerzo para compararlo en la misma prueba.",
        };

        var fillBg = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = Brushes.Transparent,
        };
        host.Children.Add(fillBg);

        var dash = new Rectangle
        {
            RadiusX = 10,
            RadiusY = 10,
            StrokeThickness = 1.4,
            StrokeDashArray = new DoubleCollection { 5, 3 },
            IsHitTestVisible = false,
        };
        dash.SetResourceReference(Shape.StrokeProperty, "BorderTint");
        host.Children.Add(dash);

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 12, 14, 12),
        };

        var plusCircle = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(17),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        plusCircle.SetResourceReference(Border.BackgroundProperty, "BgSurfaceTint");
        plusCircle.SetResourceReference(Border.BorderBrushProperty, "BorderTint");
        plusCircle.BorderThickness = new Thickness(1);
        var plusTxt = new TextBlock
        {
            Text = "+",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -2, 0, 0),
        };
        plusTxt.SetResourceReference(TextBlock.ForegroundProperty, "AccentPrimary");
        plusCircle.Child = plusTxt;
        content.Children.Add(plusCircle);

        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = isFirstComparison ? "Comparar contra otro modelo" : "Agregar otro competidor",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "AccentPrimary");
        labels.Children.Add(title);

        var sub = new TextBlock
        {
            Text = $"Otro esfuerzo o proveedor (hasta {VersusEngine.SlotLetters.Length})",
            FontSize = 11.5,
            Margin = new Thickness(0, 2, 0, 0),
        };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        labels.Children.Add(sub);
        content.Children.Add(labels);
        host.Children.Add(content);

        host.MouseEnter += (_, _) => fillBg.SetResourceReference(Border.BackgroundProperty, "BgSurfaceTint");
        host.MouseLeave += (_, _) => fillBg.Background = Brushes.Transparent;
        host.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            AddVersusContender(host, new RoutedEventArgs());
        };
        return host;
    }
}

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
    private void RenderVersusCards(VersusContenderSnapshot[] snapshots, bool isRaceMode)
    {
        RunUi.VersusCardsGrid.Columns = Math.Clamp(snapshots.Length, 1, 2);
        RunUi.VersusCardsGrid.Children.Clear();
        if (snapshots.Length == 0) return;

        var surface = (Brush)Application.Current.Resources["BgSurface"];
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
            var isRunning = latest?.RunStatus == BenchmarkRun.Running;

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
                    ? ("Sin corrida", muted)
                    : snap.BmEvaluated > 0 && snap.BmPassed == snap.BmEvaluated
                        ? ("Pasó", success)
                        : latest?.Evaluation?.ArtifactsDir is not null && latest.Passed is null
                            ? ("Revisar visual", amber)
                            : snap.BmEvaluated > 0 && snap.BmPassed == 0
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
                Text = snap.Option.Model + (snap.SkillCondition is { } condition ? $" · {condition}" : ""),
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            nameBlock.Children.Add(new TextBlock
            {
                Text = $"{snap.Option.Provider} · Esfuerzo {snap.Option.EffortLabel}"
                    + (latest?.Attempt.HasSkills == true ? $" · {latest.Attempt.NormalizedSkills}" : ""),
                Foreground = muted,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            titleStack.Children.Add(nameBlock);
            top.Children.Add(titleStack);
            stack.Children.Add(top);

            // Non-redundant test & log details (metrics and totals already live in the comparison matrix above)
            if (latest is not null && !isRunning)
            {
                if (latest.Trial is { Rounds: > 1 } trial)
                    stack.Children.Add(new TextBlock
                    {
                        Text = $"Detalle de la ronda {trial.Round} de {trial.Rounds}",
                        Foreground = muted, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 8),
                    });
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
                else if (latest.Passed == true && latest.Evaluation?.Total is null)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = latest.Evaluation is { Completed: { } c, Total: > 0 }
                            ? $"✓  Validaciones aprobadas ({c}/{latest.Evaluation.Total})"
                            : "✓  Prueba aprobada",
                        Foreground = success,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, 2, 0, 4),
                    });
                }
                else if (latest.RunStatus is { Length: > 0 } status && status != BenchmarkRun.Running &&
                    latest.Evaluation?.ArtifactsDir is null)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = status == BenchmarkRun.Interrupted ? "El intento terminó sin guardar una evaluación." : status,
                        Foreground = danger,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 4),
                    });
                }

                if (BuildAttemptLogButton(latest) is { } logButton)
                {
                    logButton.HorizontalAlignment = HorizontalAlignment.Left;
                    logButton.Margin = new Thickness(0, 4, 0, 0);
                    stack.Children.Add(logButton);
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
                    Ui.AddArtifactGradeButtons(artifactRow, latest, OpenBenchmarkArtifact,
                        (runToGrade, passed) => { BenchmarkStore.UpdateVerdict(runToGrade, passed); RenderVersus(); RenderBenchmarks(); },
                        compact: true);
                    stack.Children.Add(artifactRow);
                }
            }

            card.Child = stack;
            RunUi.VersusCardsGrid.Children.Add(card);
        }
    }

    private void RenderVersusMatrices(
        VersusContenderSnapshot[] snapshots,
        bool isRaceMode,
        VersusRaceSummary? selectedRace,
        string? taskFilter,
        string skillsFilter)
    {
        RunUi.VersusMatrixScopeBadge.Text = isRaceMode
            ? selectedRace is not null ? $"{selectedRace.ShortTask} · {selectedRace.SkillsSummary}" : "Preparando prueba"
            : $"{VersusEngine.ShortTaskName(taskFilter ?? "")} · {skillsFilter}";
        PopulateComparisonGrid(RunUi.VersusMatrixGrid, snapshots, VersusEngine.BuildBenchmarkMatrix(snapshots, isRaceMode));
        var byModel = snapshots.DistinctBy(s => s.Option.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        PopulateComparisonGrid(RunUi.VersusUsageGrid, byModel, VersusEngine.BuildUsageMatrix(byModel));
    }

    private sealed record ComparisonCellVm(
        string Text,
        string? Delta,
        string? ToolTip,
        Brush Background,
        Brush Border,
        Brush Foreground,
        FontWeight FontWeight,
        Thickness Padding);

    private sealed record ComparisonRowVm(string Metric, ComparisonCellVm[] Cells);

    private void PopulateComparisonGrid(DataGrid grid, VersusContenderSnapshot[] snapshots, VersusMatrixRow[] rows)
    {
        grid.Columns.Clear();
        grid.ItemsSource = null;
        if (snapshots.Length == 0) return;

        var primary = Ui.Theme("TextPrimary");
        var success = Ui.Theme("AccentSuccess");
        var successBg = Ui.Theme("BgSuccessTint");
        var successBorder = Ui.Theme("BorderSuccess");

        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Métrica",
            Binding = new Binding(nameof(ComparisonRowVm.Metric)),
            MinWidth = 150,
            Width = new DataGridLength(1.15, DataGridLengthUnitType.Star),
        });

        for (var i = 0; i < snapshots.Length; i++)
        {
            var snap = snapshots[i];
            var detail = snap.SkillCondition is { } condition ? $"{snap.Option.EffortLabel} · {condition}" : snap.Option.EffortLabel;
            var col = new DataGridTemplateColumn
            {
                Header = $"{snap.SlotLabel} · {snap.Option.Model}\n{detail}",
                MinWidth = 148,
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                CellTemplate = BuildComparisonCellTemplate(i),
            };
            grid.Columns.Add(col);
        }

        var vms = rows.Select(row =>
        {
            var cells = new ComparisonCellVm[snapshots.Length];
            for (var i = 0; i < snapshots.Length; i++)
            {
                var isWinner = row.BestIndex == i;
                var val = i < row.Values.Length ? row.Values[i] : "—";
                var baseTip = row.Tooltips is not null && i < row.Tooltips.Length ? row.Tooltips[i] : null;
                var tip = isWinner && !string.IsNullOrWhiteSpace(row.Summary)
                    ? (string.IsNullOrWhiteSpace(baseTip) ? row.Summary : $"{row.Summary}\n{baseTip}")
                    : baseTip;
                cells[i] = isWinner
                    ? new ComparisonCellVm(val, row.BestDelta, tip, successBg, successBorder, success, FontWeights.Bold, new Thickness(8, 2.5, 8, 2.5))
                    : new ComparisonCellVm(val, null, tip, Brushes.Transparent, Brushes.Transparent, primary, FontWeights.Normal, new Thickness(2, 2, 2, 2));
            }
            return new ComparisonRowVm(row.Metric, cells);
        }).ToArray();

        grid.ItemsSource = vms;
    }

    private static DataTemplate BuildComparisonCellTemplate(int index)
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetBinding(Border.BackgroundProperty, new Binding($"Cells[{index}].Background"));
        borderFactory.SetBinding(Border.BorderBrushProperty, new Binding($"Cells[{index}].Border"));
        borderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        borderFactory.SetBinding(Border.PaddingProperty, new Binding($"Cells[{index}].Padding"));
        borderFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        borderFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.SetBinding(FrameworkElement.ToolTipProperty, new Binding($"Cells[{index}].ToolTip"));

        var stackFactory = new FrameworkElementFactory(typeof(StackPanel));
        stackFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        stackFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var valFactory = new FrameworkElementFactory(typeof(TextBlock));
        valFactory.SetBinding(TextBlock.TextProperty, new Binding($"Cells[{index}].Text"));
        valFactory.SetBinding(TextBlock.ForegroundProperty, new Binding($"Cells[{index}].Foreground"));
        valFactory.SetBinding(TextBlock.FontWeightProperty, new Binding($"Cells[{index}].FontWeight"));
        valFactory.SetValue(TextBlock.FontSizeProperty, 12.2);
        valFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        stackFactory.AppendChild(valFactory);

        var deltaFactory = new FrameworkElementFactory(typeof(TextBlock));
        deltaFactory.SetBinding(TextBlock.TextProperty, new Binding($"Cells[{index}].Delta") { StringFormat = "  {0}" });
        deltaFactory.SetBinding(TextBlock.ForegroundProperty, new Binding($"Cells[{index}].Foreground"));
        deltaFactory.SetValue(TextBlock.FontSizeProperty, 10.5);
        deltaFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        deltaFactory.SetValue(UIElement.OpacityProperty, 0.85);
        deltaFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        stackFactory.AppendChild(deltaFactory);

        borderFactory.AppendChild(stackFactory);
        return new DataTemplate { VisualTree = borderFactory };
    }
}

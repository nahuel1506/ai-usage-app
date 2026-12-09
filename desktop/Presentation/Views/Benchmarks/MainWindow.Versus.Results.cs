using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private readonly BenchmarkDetailPager batchRunPages = new();

    private void RenderVersusRunDetails(VersusContenderSnapshot[] snapshots)
    {
        RunUi.VersusRunsDetailList.Children.Clear();
        var completed = snapshots
            .Where(s => s.LatestRun is { RunStatus: not BenchmarkRun.Running })
            .ToArray();
        if (completed.Length == 0) return;

        var primary = Ui.Theme("TextPrimary");
        var danger = Ui.Theme("AccentDanger");
        var accent = Ui.Theme("AccentPrimary");

        var totalFailures = completed.Sum(s => BenchmarkChecks.ExtractFailedTests(s.LatestRun!.Evaluation).Length);
        var count = completed.Length == 1 ? "1 corrida" : $"{completed.Length} corridas";
        RunUi.VersusDetailsHeaderText.Content = totalFailures == 0
            ? count : $"{count} · {totalFailures} {(totalFailures == 1 ? "fallo" : "fallos")}";

        var visibleRuns = batchRunPages.Show(RunUi.VersusRunsDetailList, selectedVersusBatchId, completed,
            () => RenderVersusRunDetails(currentVersusSnapshots));
        foreach (var snap in visibleRuns)
        {
            var latest = snap.LatestRun!;
            var (verdictText, verdictBrush) = Ui.FormatVerdict(latest);

            var rowBody = new StackPanel();
            var top = new DockPanel();

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            AddBenchmarkLogAction(actions, latest);
            if (latest.Evaluation?.ArtifactsDir is { } artDir && Directory.Exists(artDir))
            {
                Ui.AddArtifactGradeButtons(actions, latest, OpenBenchmarkArtifact,
                    (runToGrade, passed) => { BenchmarkStore.UpdateVerdict(runToGrade, passed); RenderVersus(); RenderBenchmarks(); },
                    compact: true);
            }
            DockPanel.SetDock(actions, Dock.Right);
            top.Children.Add(actions);

            var left = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var slotBadge = Ui.BuildBadge(snap.SlotLabel, "BgSurface", ChartRenderer.SeriesColorKey(snap.ColorIndex));
            slotBadge.Margin = new Thickness(0, 0, 8, 0);
            left.Children.Add(slotBadge);

            var labelText = $"{snap.Option.Model} · {snap.Option.EffortLabel}"
                + (snap.SkillCondition is { } cond ? $" · {cond}" : "");
            left.Children.Add(new TextBlock
            {
                Text = labelText, TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Foreground = primary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
            });
            left.Children.Add(new TextBlock
            {
                Text = verdictText,
                Foreground = verdictBrush,
                FontWeight = FontWeights.SemiBold,
                FontSize = 11.8,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (latest.Attempt.SkillsActivated is { Length: > 0 } activated)
            {
                left.Children.Add(new TextBlock
                {
                    Text = $" · {activated.Length} {(activated.Length == 1 ? "skill usada" : "skills usadas")}",
                    Foreground = accent,
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(4, 0, 0, 0),
                    ToolTip = $"Activadas por el modelo: {string.Join(", ", activated)}",
                });
            }
            top.Children.Add(left);
            rowBody.Children.Add(top);

            if (latest.RunStatus is { Length: > 0 } status && latest.Evaluation?.ArtifactsDir is null
                && BenchmarkChecks.ExtractFailedTests(latest.Evaluation).Length == 0)
            {
                rowBody.Children.Add(new TextBlock
                {
                    Text = status == BenchmarkRun.Interrupted ? "El intento terminó sin guardar una evaluación." : status,
                    Foreground = danger,
                    FontSize = 11.2,
                    Margin = new Thickness(28, 4, 0, 0),
                });
            }

            if (BenchmarkTestList.Build(latest.Evaluation) is { } tests)
            {
                tests.Margin = new Thickness(28, 4, 0, 0);
                rowBody.Children.Add(tests);
            }

            RunUi.VersusRunsDetailList.Children.Add(new Border
            {
                Style = Ui.FindStyle("FlatGroup"),
                Margin = new Thickness(0, 0, 0, 7),
                Child = rowBody,
            });
        }
    }

    private void RenderVersusMatrices(VersusContenderSnapshot[] snapshots)
    {
        PopulateComparisonGrid(RunUi.VersusMatrixGrid, snapshots, VersusEngine.BuildBenchmarkMatrix(snapshots, isConcreteRace: true, VersusWindows));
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
        var muted = Ui.Theme("TextMuted");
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
                var isPlaceholder = val is "—" or "Sin corrida" or "Sin lectura" or "En ejecución" or "En pausa";
                cells[i] = isWinner
                    ? new ComparisonCellVm(val, row.BestDelta, tip, successBg, successBorder, success, FontWeights.Bold, new Thickness(8, 2.5, 8, 2.5))
                    : new ComparisonCellVm(val, null, tip, Brushes.Transparent, Brushes.Transparent, isPlaceholder ? muted : primary, FontWeights.Normal, new Thickness(2, 2, 2, 2));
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

using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class ExperimentJournalView
{
    private string? shownEntry;

    internal void ShowAttempts(string entry, bool requested)
    {
        var single = Attempts.Items.Count == 1;
        ComparisonLink.Visibility = ReviewRail.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
        if (single || requested)
        {
            // A specific attempt was selected from the library or ranking. The user
            // can still go back to the batch overview with the comparison link.
            Review.Visibility = Visibility.Visible;
            Comparison.Visibility = Visibility.Collapsed;
            Comparison.Children.Clear();
            if (requested || entry != shownEntry) DetailScroll.ScrollToTop();
        }
        else if (entry != shownEntry)
        {
            Comparison.Visibility = Visibility.Visible;
            Review.Visibility = Visibility.Collapsed;
            DetailScroll.ScrollToTop();
        }
        shownEntry = entry;
        RenderOverview();
    }

    private void BackToComparison(object sender, RoutedEventArgs e)
    {
        Review.Visibility = Visibility.Collapsed;
        Comparison.Visibility = Visibility.Visible;
        RenderOverview();
        DetailScroll.ScrollToTop();
    }

    private void Inspect(JournalAttempt row)
    {
        Attempts.SelectedItem = row;
        Comparison.Visibility = Visibility.Collapsed;
        Review.Visibility = Visibility.Visible;
        Attempts.ScrollIntoView(row);
        DetailScroll.ScrollToTop();
    }

    private static bool SameTaskRevision(JournalAttempt a, JournalAttempt b) =>
        a.Run.Task == b.Run.Task && a.Run.TaskVersion != null && a.Run.TaskVersion == b.Run.TaskVersion &&
        a.Run.Evaluation?.Total == b.Run.Evaluation?.Total && a.Run.Evaluation?.Method == b.Run.Evaluation?.Method;

    internal FrameworkElement? TestEvidence(JournalAttempt selected)
    {
        var rows = Attempts.Items.Cast<JournalAttempt>().Where(r => r == selected || SameTaskRevision(r, selected))
            .Select(r => (r.Letter, Failed: BenchmarkChecks.ExtractFailedTests(r.Run.Evaluation).ToHashSet(),
                Passed: (r.Run.Evaluation?.PassedTests ?? []).ToHashSet())).ToArray();
        return BenchmarkTestList.Build(selected.Run.Evaluation, test =>
            string.Join("   ·   ", rows.Select(row => row.Letter + "  " +
                (row.Failed.Contains(test) ? "Falló" : row.Passed.Contains(test) ? "Aprobó" : "Sin dato"))));
    }

    private void RenderOverview()
    {
        if (Comparison.Visibility != Visibility.Visible) return;
        Comparison.Children.Clear();
        var rows = Attempts.Items.Cast<JournalAttempt>().ToArray();
        if (rows.Length == 0) return;
        if (rows is [var first, var second] && SameTaskRevision(first, second)
            && first.Run.Evaluation is { Completed: int a, Total: int total } && total > 0 && a >= 0 && a <= total
            && second.Run.Evaluation is { Completed: int b } && b >= 0 && b <= total)
        {
            var best = a > b ? first : second;
            var message = a == b ? $"Ambas corridas lograron {a} de {total} aciertos"
                : $"{best.Letter} · {Math.Max(a,b)} de {total} aciertos";
            if (first.Run.IsOptimization)
            {
                var left = BenchmarkLeaderboardEngine.RunScorePct(first.Run);
                var right = BenchmarkLeaderboardEngine.RunScorePct(second.Run);
                message = (left, right) switch
                {
                    (double x, double y) when Math.Round(x, 2) == Math.Round(y, 2) => $"Empate en calidad · {first.Score}",
                    (double x, double y) => $"{(x > y ? first : second).Letter} obtuvo {Math.Abs(x-y).ToString("0.##", Locale)} puntos más de calidad",
                    _ => "Faltan mediciones de calidad para comparar"
                };
            }
            var delta = second.Run.Attempt.DurationMs - first.Run.Attempt.DurationMs;
            if (first.Run.Attempt.DurationMs > 0 && second.Run.Attempt.DurationMs > 0 && Math.Abs(delta) >= 1000)
                message += $"    ·    {(delta > 0 ? first : second).Letter} tardó {FormatDuration(Math.Abs(delta))} menos";
            var summary = new Border { Padding = new Thickness(14,12,14,12), Margin = new Thickness(0,0,0,18),
                CornerRadius = new CornerRadius(6), Child = Text(message, 15) };
            summary.SetResourceReference(Border.BackgroundProperty, "BgCanvas");
            Comparison.Children.Add(summary);
        }
        var columns = Math.Clamp((int)((PageBody.ActualWidth - 130) / 235), 1, 3);
        foreach (var batch in rows.Chunk(columns))
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 22) };
            Comparison.Children.Add(grid);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PageBody.ActualWidth < 450 ? 86 : 132) });
            foreach (var row in batch) grid.ColumnDefinitions.Add(new ColumnDefinition());
            void Line(string label, Func<JournalAttempt, FrameworkElement> content, bool duration = false)
            {
                FrameworkElement caption = Text(label, 12, true);
                if (duration) caption = Ui.WithTimer(caption);
                var r = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int i = 0; i <= batch.Length; i++)
                {
                    var cell = new Border
                    {
                        BorderThickness = new Thickness(0, r == 0 ? 2 : 1, 0, 0),
                        Padding = new Thickness(i == 0 ? 0 : 10, 10, 8, 10),
                        Child = i == 0 ? caption : content(batch[i - 1])
                    };
                    var current = i > 0 && ReferenceEquals(batch[i - 1], Attempts.SelectedItem);
                    cell.SetResourceReference(Border.BorderBrushProperty, current && r == 0 ? "AccentPrimary" : "BorderSubtle");
                    if (current) cell.SetResourceReference(Border.BackgroundProperty, "BgCanvas");
                    Grid.SetRow(cell, r);
                    Grid.SetColumn(cell, i);
                    grid.Children.Add(cell);
                }
            }
            Line("Configuración", row => new StackPanel
            {
                ToolTip = row.Description,
                Children =
                {
                    ModelMetadata.Heading(row.Letter, row.Run.Attempt.Model, row.Run.Attempt.Effort, 15),
                    Text($"{row.Run.Attempt.Provider} · {row.Condition}", 12, true)
                }
            });
            Line(rows.All(r => r.Run.IsOptimization) ? "Calidad" : "Resultado", row => new StackPanel
            {
                Children = { Text(row.Score, 18), Text(row.Rate, 12, true) }
            });
            if (rows[0].Windows.HasFiveHours) Line("Uso 5 h", row => Text(row.Short, 15));
            if (rows[0].Windows.HasWeekly) Line("Uso semanal", row => Text(row.Weekly, 15));
            Line("Duración", row => Text(row.Duration), duration: true);
            if (rows.Any(r => r.Run.Attempt.TokensTotal.HasValue))
                Line("Tokens", row => Text(row.Run.Attempt.TokensTotal is { } tokens ? Number(tokens) : "—"));
            Line("Revisión", row =>
            {
                var failed = BenchmarkChecks.ExtractFailedTests(row.Run.Evaluation).Length;
                var button = new Button
                {
                    Content = failed switch { 0 => "Ver detalle", 1 => "Revisar 1 fallo", _ => $"Revisar {failed} fallos" },
                    Style = Ui.FindStyle("SubtleAccentButton"), HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(9,5,9,5)
                };
                button.Click += (_, _) => Inspect(row);
                return button;
            });
        }

        static TextBlock Text(string value, int size = 13, bool muted = false)
        {
            var text = new TextBlock
            {
                Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center, FontWeight = size > 13 ? FontWeights.SemiBold : FontWeights.Normal
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, muted ? "TextMuted" : "TextPrimary");
            return text;
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchmarkTestList
{
    private static StackPanel QualityBreakdown(double?[] scores)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 16, 8, 0) };
        panel.Children.Add(new TextBlock { Text = "Calidad por caso", FontWeight = FontWeights.SemiBold, FontSize = 15 });
        for (var i = 0; i < scores.Length; i++)
        {
            var points = scores[i];
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 2) };
            var label = new TextBlock { Width = 72, Text = $"Caso {i + 1}" };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            row.Children.Add(label);
            var metric = new TextBlock
            {
                Width = 86, TextAlignment = TextAlignment.Right,
                Text = points?.ToString("0.##", QuotaLab.Core.Formatting.Formatters.Locale) ?? "Inválido"
            };
            metric.SetResourceReference(TextBlock.ForegroundProperty, points.HasValue ? "TextPrimary" : "AccentDanger");
            DockPanel.SetDock(metric, Dock.Right);
            row.Children.Add(metric);
            var bar = new ProgressBar { Maximum = 100, Value = points ?? 0, Height = 5, BorderThickness = new Thickness(0) };
            bar.SetResourceReference(Control.ForegroundProperty, "AccentPrimary");
            bar.SetResourceReference(Control.BackgroundProperty, "TrackBg");
            row.Children.Add(bar);
            panel.Children.Add(row);
        }
        return panel;
    }

    internal static FrameworkElement? Build(BenchmarkEvaluation? evaluation, Func<string, string>? outcome = null)
    {
        if (evaluation is { HasCaseQuality: true, CaseQuality: { } scores })
            return QualityBreakdown(scores);
        var review = outcome != null;
        var failed = BenchmarkChecks.ExtractFailedTests(evaluation);
        var passed = evaluation?.PassedTests ?? [];
        if (failed.Length == 0 && passed.Length == 0) return null;

        var tests = new StackPanel { Margin = new Thickness(0, 2, 4, 0) };
        void AddTests(string[] names, bool success)
        {
            if (review && names.Length > 0)
                tests.Children.Add(new TextBlock
                {
                    Text = (success ? "Pruebas aprobadas" : "Pruebas fallidas") + $" · {names.Length}",
                    FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,12,0,6)
                });
            var color = Ui.Theme(success ? "TextMuted" : "AccentDanger");
            var icon = success ? "IconCheckGeo" : "IconFailureGeo";
            foreach (var name in names)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), ToolTip = name };
                row.Children.Add(Ui.Icon(icon, color, 13, new Thickness(0, 0, 6, 0)));
                var label = BenchmarkChecks.HumanizeTestName(name);
                System.Windows.Automation.AutomationProperties.SetName(row, $"{(success ? "Aprobado" : "Fallido")} · {label}");
                row.Children.Add(new TextBlock
                {
                    Text = label, Foreground = color, FontSize = review ? 13 : 12, TextWrapping = review ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (!success && outcome != null)
                {
                    var detail = new TextBlock
                    {
                        Text = name + Environment.NewLine + outcome(name), TextWrapping = TextWrapping.Wrap,
                        FontSize = 12, Margin = new Thickness(24, 0, 4, 9),
                        Visibility = name == names[0] ? Visibility.Visible : Visibility.Collapsed
                    };
                    var button = new Button
                    {
                        Content = row, Style = Ui.FindStyle("SegmentButton"),
                        HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4,6,4,6)
                    };
                    button.Click += (_, _) => detail.Visibility = detail.Visibility == Visibility.Visible
                        ? Visibility.Collapsed : Visibility.Visible;
                    tests.Children.Add(button);
                    tests.Children.Add(detail);
                }
                else tests.Children.Add(row);
            }
        }
        AddTests(failed, false);
        AddTests(passed, true);
        return new ScrollViewer
        {
            Margin = new Thickness(0, 5, 0, 0), MaxHeight = review ? 460 : 138,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = tests,
        };
    }
}

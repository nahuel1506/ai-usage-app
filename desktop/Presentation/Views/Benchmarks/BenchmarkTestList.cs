using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchmarkTestList
{
    internal static FrameworkElement? Build(BenchmarkEvaluation? evaluation)
    {
        var failed = BenchmarkChecks.ExtractFailedTests(evaluation);
        var passed = evaluation?.PassedTests ?? [];
        if (failed.Length == 0 && passed.Length == 0) return null;

        var tests = new StackPanel { Margin = new Thickness(0, 2, 4, 0) };
        void AddTests(string[] names, bool success)
        {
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
                    Text = label, Foreground = color, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                });
                tests.Children.Add(row);
            }
        }
        AddTests(failed, false);
        AddTests(passed, true);
        return new ScrollViewer
        {
            Margin = new Thickness(0, 5, 0, 0), MaxHeight = 138,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = tests,
        };
    }
}

using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchmarkPreparationLayout
{
    internal static double SideMargin(double width) => width < 440 ? 12 : width < 820 ? 18 : 26;

    internal static void Fit(double width, ColumnDefinition gap, ColumnDefinition secondary, Border panel)
    {
        bool wide = width >= 850;
        gap.Width = new GridLength(wide ? 20 : 0);
        secondary.Width = wide ? new GridLength(42, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(panel, wide ? 2 : 0);
        Grid.SetRow(panel, wide ? 0 : 1);
        panel.BorderThickness = wide ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);
        panel.Padding = wide ? new Thickness(20, 0, 0, 0) : new Thickness(0, 12, 0, 0);
        panel.Margin = wide ? new Thickness() : new Thickness(0, 16, 0, 0);
    }
}

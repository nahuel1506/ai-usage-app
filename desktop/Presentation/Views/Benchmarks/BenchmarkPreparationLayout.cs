using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchmarkPreparationLayout
{
    internal static double SideMargin(double width) => width < 440 ? 12 : width < 820 ? 18 : 26;

    internal static void FitHeader(double width, WrapPanel buttons)
    {
        var stack = width < 535;
        Grid.SetRow(buttons, stack ? 1 : 0);
        buttons.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        buttons.Margin = stack ? new Thickness(0, 6, 0, 0) : new Thickness();
    }
}

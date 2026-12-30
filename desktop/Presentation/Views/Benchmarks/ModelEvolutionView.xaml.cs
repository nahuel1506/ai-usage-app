using System.Windows.Controls;
using System.Windows.Shapes;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal partial class ModelEvolutionView : UserControl
{
    internal ModelEvolutionController Controller { get; }

    internal ModelEvolutionView(string scope, Func<string, string> taskName)
    {
        InitializeComponent();
        Controller = new(this, scope, taskName);
    }

    internal void DrawLines(double?[] heights, int baseline)
    {
        Lines.Children.Clear();
        if (heights.Length == 0) return;
        var step = Chart.ActualWidth / heights.Length;
        for (int i = 1; i < heights.Length; i++)
        {
            if (heights[i - 1] is not double start || heights[i] is not double end) continue;
            var line = new Line { X1 = step * (i - .5), X2 = step * (i + .5), Y1 = start, Y2 = end, StrokeThickness = 2 };
            if (i <= baseline) line.StrokeDashArray = [2, 3];
            line.SetResourceReference(Shape.StrokeProperty, i <= baseline ? "TextMuted" : "AccentPrimary");
            Lines.Children.Add(line);
        }
    }
}

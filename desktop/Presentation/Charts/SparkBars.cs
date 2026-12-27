using System.Windows;
using System.Windows.Media;

namespace QuotaLab.Presentation.Charts;

internal sealed class SparkBars : FrameworkElement
{
    private readonly IReadOnlyList<double?> values;
    private readonly double maximum;
    private readonly Brush color;

    internal SparkBars(IReadOnlyList<double?> values, double maximum, Brush color)
    {
        this.values = values;
        this.maximum = maximum;
        this.color = color;
        IsHitTestVisible = false;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(96, availableSize.Width), Math.Min(24, availableSize.Height));

    protected override void OnRender(DrawingContext dc)
    {
        if (values.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        var step = ActualWidth / values.Count;
        var width = Math.Min(12, step - Math.Min(4, step * .3));
        var track = (Brush)FindResource("TrackBg");
        dc.PushOpacity(.84);
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is not { } value || !double.IsFinite(value) || value < 0) continue;
            if (value > 0 && !(maximum > 0 && double.IsFinite(maximum))) continue;
            var height = value == 0 ? 2 : Math.Max(3, ActualHeight * (value / maximum));
            height = Math.Min(height, ActualHeight);
            var x = step * (i + .5) - width / 2;
            var rect = new Rect(x, ActualHeight - height, width, height);
            dc.DrawRoundedRectangle(value == 0 ? track : color, null, rect, 2, 2);
        }
        dc.Pop();
    }
}

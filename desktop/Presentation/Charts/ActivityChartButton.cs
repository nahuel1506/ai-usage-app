using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QuotaLab.Presentation.Charts;

// A native target per mark keeps keyboard activation, focus, tooltips and hit testing
// on the same geometry. An arc never covers the independent control inside the ring.
internal sealed class ActivityChartButton : Button
{
    internal ActivityChartButton(string label, Action? open, bool showToolTip = true)
    {
        Style = null;
        Template = null;
        FocusVisualStyle = null;
        Focusable = open != null;
        Cursor = open == null ? Cursors.Arrow : Cursors.Hand;
        if (showToolTip)
        {
            ToolTip = label;
            ToolTipService.SetInitialShowDelay(this, 600);
        }
        AutomationProperties.SetName(this, label);
        Click += (_, args) =>
        {
            args.Handled = true;
            open?.Invoke();
        };
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
    }

    internal void Place(Geometry shape, Size size)
    {
        Clip = shape;
        Arrange(new Rect(size));
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Clip is { } arc)
        {
            var focus = IsKeyboardFocused ? new Pen((Brush)FindResource("TextPrimary"), 2) : null;
            dc.DrawGeometry(Background, focus, arc);
            return;
        }
        // QuotaCurve draws focus on the point, independently of its larger hit area.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
    }
}

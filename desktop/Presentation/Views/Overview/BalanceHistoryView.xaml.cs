using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuotaLab.Presentation.Views.Overview;

public partial class BalanceHistoryView : UserControl
{
    public BalanceHistoryView()
    {
        InitializeComponent();
        MouseEnter += (_, _) => ShowAnnotations();
        MouseLeave += (_, _) => ShowAnnotations();
        IsKeyboardFocusWithinChanged += (_, _) => ShowAnnotations();
        OpenLargestDrop.IsVisibleChanged += (_, _) => ShowAnnotations();
        MeasuredPanel.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (!PeriodLink.Focus()) Keyboard.ClearFocus();
            e.Handled = true;
        };
    }

    private void ShowAnnotations()
    {
        var inspecting = IsMouseOver || IsKeyboardFocusWithin;
        RangeLabel.Visibility = inspecting && (MeasuredPanel.IsKeyboardFocusWithin || !OpenLargestDrop.IsEnabled)
            ? Visibility.Visible : Visibility.Collapsed;
        if (inspecting == Plot.ShowResets) return;
        Plot.ShowResets = inspecting;
        Plot.InvalidateVisual();
    }
}

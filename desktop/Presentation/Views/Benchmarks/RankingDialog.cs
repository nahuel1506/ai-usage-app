using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Views.Activity;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal static class RankingDialog
{
    internal static FrameworkElement Show(FrameworkElement anchor, string heading, string subtitle,
        Func<bool, FrameworkElement> build, double maxWidth = 720)
    {
        var layer = ActivityDialogLayer.For(anchor);
        var detail = new ActivityDetail();
        if (!string.IsNullOrWhiteSpace(subtitle)) detail.Note(subtitle);
        bool compact = Math.Min(maxWidth, layer.ActualWidth - 44) - 50 < RankingTable.CompactWidth;
        var panel = new Border { Child = build(compact), Margin = new Thickness(0, 5, 0, 0) };
        panel.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged || e.NewSize.Width <= 0 || compact == (e.NewSize.Width < RankingTable.CompactWidth)) return;
            compact = !compact;
            panel.Child = build(compact);
        };
        detail.Add(panel);
        detail.ShowModal(anchor, heading, maxWidth);
        return layer.CurrentContent!;
    }
}

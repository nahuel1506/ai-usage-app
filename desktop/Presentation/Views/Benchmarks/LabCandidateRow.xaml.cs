using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabCandidateRow : UserControl
{
    public LabCandidateRow() => InitializeComponent();

    private void FitLevels(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || sender is not WrapPanel panel) return;
        var width = e.NewSize.Width;
        panel.ItemWidth = width is >= 270 and < 385 ? Math.Floor(width / 3) : double.NaN;
    }
}

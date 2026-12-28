using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record LabSavedEntry(string Title, string Path, string Details, Geometry Mark, Action Choose);

public partial class LabSavedList : UserControl
{
    public LabSavedList() => InitializeComponent();

    private void SelectEntry(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LabSavedEntry item }) item.Choose();
    }
}

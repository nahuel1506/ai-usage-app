using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarksView : UserControl
{
    public BenchmarksView() => InitializeComponent();

    internal event SelectionChangedEventHandler? SelectBenchmarkTabRequested;

    private void SelectBenchmarkTab(object sender, SelectionChangedEventArgs e) => SelectBenchmarkTabRequested?.Invoke(sender, e);
}

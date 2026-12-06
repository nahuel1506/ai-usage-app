using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkValueTabView : UserControl
{
    public BenchmarkValueTabView() => InitializeComponent();

    internal event RoutedEventHandler? ClickTranslatePresetRequested;
    internal event RoutedEventHandler? SelectValueProviderRequested;
    internal event SelectionChangedEventHandler? SelectValueCalibSourceRequested;
    internal event TextChangedEventHandler? EditBenchmarkValueMonthlyRequested;
    internal event TextChangedEventHandler? EditValueTranslateUsdRequested;

    private void ClickTranslatePreset(object sender, RoutedEventArgs e) => ClickTranslatePresetRequested?.Invoke(sender, e);
    private void SelectValueProvider(object sender, RoutedEventArgs e) => SelectValueProviderRequested?.Invoke(sender, e);
    private void SelectValueCalibSource(object sender, SelectionChangedEventArgs e) => SelectValueCalibSourceRequested?.Invoke(sender, e);
    private void EditBenchmarkValueMonthly(object sender, TextChangedEventArgs e) => EditBenchmarkValueMonthlyRequested?.Invoke(sender, e);
    private void EditValueTranslateUsd(object sender, TextChangedEventArgs e) => EditValueTranslateUsdRequested?.Invoke(sender, e);
}

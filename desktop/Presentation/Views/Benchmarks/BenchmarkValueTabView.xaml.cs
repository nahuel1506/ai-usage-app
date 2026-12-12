using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkValueTabView : UserControl
{
    public BenchmarkValueTabView()
    {
        InitializeComponent();
        BenchmarkValueMonthly.TextChanged += UpdateThreshold;
        OtherPlanPrice.TextChanged += UpdateThreshold;
        SuccessfulTasks.TextChanged += UpdateThreshold;
        PlanThreshold.Text = ThresholdText();
    }

    private (string Key, string? Account)? planContext;

    internal bool SetPlanContext(string key, string? account)
    {
        if (planContext == (key, account)) return false;
        planContext = (key, account);
        OtherPlanPrice.Clear();
        SuccessfulTasks.Clear();
        return true;
    }

    private void UpdateThreshold(object sender, TextChangedEventArgs args) => PlanThreshold.Text = ThresholdText();

    private string ThresholdText() => BenchmarkPlanPresenter.Format(
        BenchmarkValueMonthly.Text, OtherPlanPrice.Text, SuccessfulTasks.Text);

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

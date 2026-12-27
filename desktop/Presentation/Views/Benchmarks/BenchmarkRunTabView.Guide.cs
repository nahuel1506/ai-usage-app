using System.Windows;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkRunTabView
{
    private bool running;

    internal void ShowPreparation() => SetTracking(running);
    internal void ShowTracking() => SetTracking(true);

    private void SetTracking(bool tracking)
    {
        TrackingPanel.Visibility = Visible(tracking);
        BenchmarkSetup.Visibility = BenchmarkLaunchFooter.Visibility = Visible(!tracking);
        if (tracking) SettingsPopup.IsOpen = false;
        BenchmarkRunScroll.ScrollToTop();
    }

    internal void SetRunning(bool active)
    {
        running = active;
        ReturnToPreparation.Visibility = Visible(!active);
        BenchmarkRunFooter.Visibility = Visible(active);
        if (active) ShowTracking();
        else EndTracking();
    }

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    private void ReturnFromTracking(object sender, RoutedEventArgs e) => ShowPreparation();

    internal void UpdateGuide(BenchmarkGuideSummary summary, string settingsSummary, bool hasCustomSettings = false)
    {
        GuideTotal.Text = summary.Total.ToString();
        GuideTotalLabel.Text = summary.Total == 1 ? "corrida" : "corridas";
        BenchmarkSelectionSummary.Text = summary.Formula;
        SettingsToggle.Content = hasCustomSettings ? settingsSummary : summary.Settings;
        SettingsToggle.ToolTip = hasCustomSettings ? null : settingsSummary;
    }
}

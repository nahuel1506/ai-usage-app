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

    internal void UpdateGuide(BenchmarkGuideSummary summary)
    {
        GuideTotal.Text = summary.Total.ToString();
        GuideTotalLabel.Text = summary.Total == 1 ? "corrida" : "corridas";
        BenchmarkSelectionSummary.Text = summary.Formula;
        BenchmarkSelectionSummary.Visibility = Visible(summary.Total > 1);
        GuideTotal.Visibility = GuideTotalLabel.Visibility = Visible(summary.Total > 0);
    }
}

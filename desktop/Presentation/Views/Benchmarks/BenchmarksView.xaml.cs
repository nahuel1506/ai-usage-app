using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarksView : UserControl
{
    private bool running;

    public BenchmarksView()
    {
        InitializeComponent();
        ResultsTab.AnalysisTabs.Template = (ControlTemplate)Resources["SinglePane"];
        SyncNavigation();
    }

    internal event Action? TrackingRequested;

    private void OpenLibrary(object sender, RoutedEventArgs e) => BmLibraryTab.IsSelected = true;
    private void Track(object sender, RoutedEventArgs e) => TrackingRequested?.Invoke();

    internal void SetRunning(bool active, bool lab)
    {
        running = active;
        TrackingButton.Visibility = active && !(lab ? BmLabTab : BmRunTab).IsSelected ? Visibility.Visible : Visibility.Collapsed;
        Journal.RepeatButton.IsEnabled = !active;
        SyncNavigation();
    }

    private void SyncNavigation()
    {
        var library = BmLibraryTab.IsSelected;
        LibraryButton.Content = Library.ReturnLabel;
        LibraryButton.Visibility = library ? Visibility.Collapsed : Visibility.Visible;
        Navigation.Visibility = library ? TrackingButton.Visibility :
            (BmLabTab.IsSelected || BmRunTab.IsSelected) && !running ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ShowProviders(bool codex, bool antigravity, bool claude)
    {
        static Visibility When(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        ResultsTab.CodexLeaderboardFilter.Visibility = When(codex);
        ResultsTab.AntigravityLeaderboardFilter.Visibility = When(antigravity);
        ResultsTab.ClaudeLeaderboardFilter.Visibility = When(claude);
    }

    internal event SelectionChangedEventHandler? SelectBenchmarkTabRequested;

    private void SelectBenchmarkTab(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || Library is null || BmRunTab is null || BmLabTab is null) return;
        SyncNavigation();
        SelectBenchmarkTabRequested?.Invoke(sender, e);
    }
}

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
        ResultsTab.AnalysisTabs.Style = (Style)Resources["ResultNavigation"];
        ResultsTab.AnalysisTabs.SelectionChanged += (sender, e) =>
        {
            if (ReferenceEquals(sender, e.OriginalSource)) SyncNavigation();
        };
        SyncNavigation();
    }

    internal event Action? TrackingRequested;
    internal event Action? FilesRequested;
    internal event Action? CompareRequested;

    private void OpenLibrary(object sender, RoutedEventArgs e) => BmLibraryTab.IsSelected = true;
    private void OpenJournal(object sender, RoutedEventArgs e) => BmJournalTab.IsSelected = true;
    private void OpenResults(object sender, RoutedEventArgs e)
    {
        if (!BmResultsTab.IsSelected && !BmCommunityTab.IsSelected) CompareRequested?.Invoke();
        ResultsTab.AnalysisTabs.SelectedItem = ResultsTab.MatrixTab;
        BmResultsTab.IsSelected = true;
        BenchmarkResultsScroll.ScrollToTop();
    }
    private void OpenAnalysis(object sender, RoutedEventArgs e)
    {
        ResultsTab.AnalysisTabs.SelectedItem = BmCommunityTab.IsSelected ? ResultsTab.MatrixTab : ResultsTab.BmRankingTab;
        BmResultsTab.IsSelected = true;
        BenchmarkResultsScroll.ScrollToTop();
    }

    private void OpenCommunity(object sender, RoutedEventArgs e) => BmCommunityTab.IsSelected = true;
    private void OpenPlan(object sender, RoutedEventArgs e) => BmValueTab.IsSelected = true;
    private void Track(object sender, RoutedEventArgs e) => TrackingRequested?.Invoke();
    private void OpenFiles(object sender, RoutedEventArgs e) => FilesRequested?.Invoke();

    internal void SetRunning(bool active, bool lab)
    {
        running = active;
        TrackingButton.Visibility = active && !(lab ? BmLabTab : BmRunTab).IsSelected ? Visibility.Visible : Visibility.Collapsed;
        Journal.RepeatButton.IsEnabled = !active;
        SyncNavigation();
    }

    private void SyncNavigation()
    {
        var comparing = BmResultsTab.IsSelected || BmCommunityTab.IsSelected;
        var library = BmLibraryTab.IsSelected;
        Grid.SetRow(Navigation, library ? 2 : 0);
        Navigation.BorderThickness = library ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 0, 1);
        LibraryButton.Visibility = library ? Visibility.Collapsed : Visibility.Visible;
        Navigation.Visibility = (BmLabTab.IsSelected || BmRunTab.IsSelected) && !running ? Visibility.Collapsed : Visibility.Visible;
        Sources.Visibility = comparing ? Visibility.Visible : Visibility.Collapsed;
        JournalFooter.Visibility = BmJournalTab.IsSelected ? Visibility.Visible : Visibility.Collapsed;
        Ui.SetButtonSelection(JournalButton, BmJournalTab.IsSelected);
        Ui.SetButtonSelection(CompareButton, comparing);
        LocalButton.Content = BmCommunityTab.IsSelected ? "Mis pruebas" : "Análisis detallado";
        Ui.SetButtonSelection(LocalButton, BmResultsTab.IsSelected && !ResultsTab.MatrixTab.IsSelected);
        Ui.SetButtonSelection(CommunityButton, BmCommunityTab.IsSelected);
    }

    internal void ShowProviders(bool codex, bool antigravity, bool claude)
    {
        static Visibility When(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        var count = (codex ? 1 : 0) + (antigravity ? 1 : 0) + (claude ? 1 : 0);
        ValueTab.ValueProviderPicker.Visibility = When(count > 1);
        ValueTab.ValProvCodexBtn.Visibility = ResultsTab.CodexLeaderboardFilter.Visibility = When(codex);
        ValueTab.ValProvAgBtn.Visibility = ResultsTab.AntigravityLeaderboardFilter.Visibility = When(antigravity);
        ValueTab.ValProvClaudeBtn.Visibility = ResultsTab.ClaudeLeaderboardFilter.Visibility = When(claude);
        PlanButton.Visibility = BmValueTab.Visibility = When(count > 0);
        if (count == 0 && BmValueTab.IsSelected) BenchmarksTabControl.SelectedItem = BmResultsTab;
    }

    internal void SelectValueProvider(string tag) =>
        Ui.ApplySegmentedSelection(tag, ValueTab.ValProvCodexBtn, ValueTab.ValProvAgBtn, ValueTab.ValProvClaudeBtn);

    internal event SelectionChangedEventHandler? SelectBenchmarkTabRequested;

    private void SelectBenchmarkTab(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || JournalFooter is null) return;
        SyncNavigation();
        SelectBenchmarkTabRequested?.Invoke(sender, e);
    }
}

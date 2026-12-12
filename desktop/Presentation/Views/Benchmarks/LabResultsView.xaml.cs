using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabResultsView : UserControl
{
    public LabResultsView()
    {
        InitializeComponent();
        foreach (var pane in new[] { ReviewSection, TechnicalDetails, PromptDetails })
        {
            pane.Expanded += (_, e) => { if (e.OriginalSource == pane) SyncPage(); };
            pane.Collapsed += (_, e) => { if (e.OriginalSource == pane) SyncPage(); };
        }
    }

    private void SyncPage()
    {
        var reviewing = ReviewSection.IsExpanded || TechnicalDetails.IsExpanded || PromptDetails.IsExpanded;
        Overview.Visibility = Footer.Visibility = TopActions.Visibility = reviewing ? Visibility.Collapsed : Visibility.Visible;
        BackToComparison.Visibility = reviewing ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ScrollToTop();
    }

    private void ReturnToComparison(object sender, RoutedEventArgs e) =>
        ReviewSection.IsExpanded = TechnicalDetails.IsExpanded = PromptDetails.IsExpanded = false;
    private void EditVote(object sender, RoutedEventArgs e) => ReviewSection.IsExpanded = true;
    private void ShowPrompt(object sender, RoutedEventArgs e) => PromptDetails.IsExpanded = true;
    private void ShowTests(object sender, RoutedEventArgs e) => Review(TestsTab);
    private void ShowPreview(object sender, RoutedEventArgs e) => Review(PreviewTab);
    private void ShowFiles(object sender, RoutedEventArgs e) => Review(ChangesTab);

    internal void Review(TabItem tab)
    {
        DetailTabs.SelectedItem = tab;
        TechnicalDetails.IsExpanded = true;
    }

    private void FitWorkspace(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < 740;
        DockPanel.SetDock(ReviewRail, narrow ? Dock.Top : Dock.Right);
        ReviewRail.Width = narrow ? double.NaN : 240;
        ReviewRail.Margin = narrow ? new Thickness(0,0,0,12) : new Thickness(18,0,0,0);
    }

    // Buttons inside a data template have their own name scope.
    internal event RoutedEventHandler? ContinueRequested;
    internal event RoutedEventHandler? ChooseRequested;
    internal event RoutedEventHandler? PageRequested;
    internal event RoutedEventHandler? FolderRequested;
    internal event RoutedEventHandler? ChangesRequested;
    internal event RoutedEventHandler? ExportRequested;

    private void FitGrades(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) Grades.ItemWidth = e.NewSize.Width >= 1000 ? e.NewSize.Width / 2 : e.NewSize.Width;
    }

    private void ContinueFrom(object sender, RoutedEventArgs e) => ContinueRequested?.Invoke(sender, e);
    internal void UpdateProposalColumns()
    {
        Proposals.Tag = Proposals.ActualWidth >= 720 && Proposals.Items.Count > 1 ? 2 : 1;
    }

    private void FitProposals(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) UpdateProposalColumns();
    }

    private void ChooseProposal(object sender, RoutedEventArgs e) => ChooseRequested?.Invoke(sender, e);
    private void OpenPage(object sender, RoutedEventArgs e) => PageRequested?.Invoke(sender, e);
    private void OpenFolder(object sender, RoutedEventArgs e) => FolderRequested?.Invoke(sender, e);
    private void OpenChanges(object sender, RoutedEventArgs e) => ChangesRequested?.Invoke(sender, e);
    private void Export(object sender, RoutedEventArgs e) => ExportRequested?.Invoke(sender, e);
}

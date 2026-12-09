using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabResultsView : UserControl
{
    public LabResultsView() => InitializeComponent();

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

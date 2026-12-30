using System.Windows;
using System.Windows.Controls;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkLibraryView : UserControl
{
    internal BenchmarkResultsController Ranking { get; }
    internal event Action? ProjectRequested;
    internal event Action? FilesRequested;
    internal event Action<CommunityView>? CommunityCreated;

    public BenchmarkLibraryView()
    {
        InitializeComponent();
        Ranking = new(this);
    }

    private void ChooseProject(object sender, RoutedEventArgs e) => ProjectRequested?.Invoke();
    private void OpenFiles(object sender, RoutedEventArgs e) => FilesRequested?.Invoke();
    private void LeaveCommunity(object sender, RoutedEventArgs e) => ReturnToCatalog();

    internal void ReturnToCatalog()
    {
        if (Community.Visibility != Visibility.Visible) return;
        Community.Visibility = PersonalButton.Visibility = Visibility.Collapsed;
        ContentScroll.Visibility = Visibility.Visible;
    }

    private void VisitCommunity(object sender, RoutedEventArgs e)
    {
        if (Community.Child is null)
        {
            var view = new CommunityView();
            CommunityCreated?.Invoke(view);
            Community.Child = view;
        }
        ContentScroll.Visibility = Visibility.Collapsed;
        Community.Visibility = PersonalButton.Visibility = Visibility.Visible;
    }

    internal void ShowNotice(string message)
    {
        Notice.Text = message;
        Notice.Visibility = Visibility.Visible;
    }

    private void Fit(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < CompactWidth;
        bool stacked = e.NewSize.Width < (PendingButton.Visibility == Visibility.Visible ? 1290 : 1170);
        DockPanel.SetDock(Actions, stacked ? Dock.Bottom : Dock.Right);
        Actions.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        DockPanel.SetDock(HistoryActions, narrow ? Dock.Bottom : Dock.Right);
        Ranking.Fit(e.NewSize.Width < CompactWidth + 90);
    }
}

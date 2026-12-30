using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class ExperimentJournalView : UserControl
{
    public ExperimentJournalView() => InitializeComponent();

    private void FitDetail(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < 800;
        DockPanel.SetDock(ReviewRail, narrow ? Dock.Top : Dock.Right);
        ReviewRail.Width = narrow ? double.NaN : 300;
        ReviewRail.Margin = narrow ? new Thickness(0,0,0,16) : new Thickness(22,0,0,0);
        if (Comparison.Visibility == Visibility.Visible) RenderOverview();
        DockPanel.SetDock(RepeatButton, narrow ? Dock.Bottom : Dock.Right);
        RepeatButton.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0);
    }

    internal event Action? TrackingRequested;
    internal event Action? NewRequested;
    internal event Action<JournalEntry>? ExperimentSelected;
    internal event Action<JournalEntry>? RepeatRequested;
    internal event Action<JournalAttempt>? AttemptSelected;

    internal JournalEntry? SelectedEntry { get; private set; }
    private string? requestedSelection;
    private JournalRequest? requestedRun;

    internal void SelectEntry(string id)
    {
        requestedSelection = id;
        requestedRun = null;
        DetailScroll.ScrollToHome();
    }

    internal void RequestRun(JournalRequest run)
    {
        requestedRun = run;
        requestedSelection = null;
        DetailScroll.ScrollToHome();
    }

    internal JournalRequest? TakeRequestedRun()
    {
        var result = requestedRun;
        requestedRun = null;
        return result;
    }

    internal string? RecoveryError { get; set; }

    internal void Populate(JournalEntry[] history, string? readError)
    {
        var key = requestedSelection ?? SelectedEntry?.Id;
        SelectedEntry = requestedRun is { } run ? history.FirstOrDefault(run.Matches)
            : key != null ? history.FirstOrDefault(item => item.Id == key) : history.FirstOrDefault();
        if (SelectedEntry == null)
        {
            requestedRun = null;
            readError ??= "La corrida o el proyecto ya no está disponible.";
            ShowCatalog();
        }
        else
        {
            requestedSelection = SelectedEntry.Id;
            ExperimentSelected?.Invoke(SelectedEntry);
        }
        readError ??= RecoveryError;
        ErrorNotice.Text = readError ?? "";
        ErrorNotice.Visibility = readError is null ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = SelectedEntry == null ? Visibility.Visible : Visibility.Collapsed;
        Detail.Visibility = SelectedEntry == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SelectAttempt(object sender, SelectionChangedEventArgs e)
    {
        if (Attempts.SelectedItem is JournalAttempt attempt) AttemptSelected?.Invoke(attempt);
    }

    private void Start(object sender, RoutedEventArgs e) => NewRequested?.Invoke();
    private void RequestTracking(object sender, RoutedEventArgs e) => TrackingRequested?.Invoke();

    internal void SelectProject(string id) => SelectEntry($"lab:{id}");

    internal LabResultsView GetProjectResult() =>
        (LabResultsView)(ProjectResultHost.Child ??= new LabResultsView());

    internal void ShowCatalog()
    {
        DetailScroll.Visibility = Visibility.Visible;
        ProjectResultHost.Visibility = ProjectWaiting.Visibility = Visibility.Collapsed;
    }

    internal void ShowProject(bool ready, bool running)
    {
        DetailScroll.Visibility = Visibility.Collapsed;
        ProjectResultHost.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        ProjectWaiting.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        ProjectStatus.Text = running ? "Experimento en curso" : "El resultado del proyecto no está disponible.";
        ProjectTracking.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Repeat(object sender, RoutedEventArgs e)
    {
        if (SelectedEntry is { } selected) RepeatRequested?.Invoke(selected);
    }
}

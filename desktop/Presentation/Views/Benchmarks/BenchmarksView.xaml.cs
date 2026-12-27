using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarksView : UserControl
{
    private bool running;
    private bool editingProject;

    public BenchmarksView()
    {
        InitializeComponent();
        ResultsTab.AnalysisTabs.Template = (ControlTemplate)Resources["SinglePane"];
        RunTab.SettingsPopup.Child.KeyDown += EditorKeyDown;
        LabTab.SettingsPopup.Child.KeyDown += EditorKeyDown;
        SyncNavigation();
    }

    internal event Action? TrackingRequested;

    private void OpenPreparation(object sender, RoutedEventArgs e)
    {
        if (running) { TrackingRequested?.Invoke(); return; }
        if (editingProject) BmLabTab.IsSelected = true;
        else
        {
            BmRunTab.IsSelected = true;
            RunTab.ShowPreparation();
        }
    }

    private void ReturnToResults(object sender, RoutedEventArgs e)
    {
        if (BmLibraryTab.IsSelected) Library.ReturnToCatalog();
        BmLibraryTab.IsSelected = true;
    }

    private void Track(object sender, RoutedEventArgs e) => TrackingRequested?.Invoke();

    internal bool TryDismissEditor()
    {
        if (Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return false;
        var settings = BmRunTab.IsSelected ? RunTab.SettingsPopup : LabTab.SettingsPopup;
        if (settings.IsOpen) settings.IsOpen = false;
        else if (BmDetailTab.IsSelected || BmResultsTab.IsSelected || BmReportTab.IsSelected) BmLibraryTab.IsSelected = true;
        else return false;
        return true;
    }

    private void EditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) e.Handled = TryDismissEditor();
    }

    internal void SetRunning(bool active, bool lab)
    {
        running = active;
        TrackingButton.Visibility = active && !(lab ? BmLabTab : BmRunTab).IsSelected ? Visibility.Visible : Visibility.Collapsed;
        Journal.RepeatButton.IsEnabled = !active;
        Report.RepeatButton.IsEnabled = !active;
        SyncNavigation();
    }

    private void SyncNavigation()
    {
        bool preparing = BmLabTab.IsSelected || BmRunTab.IsSelected;
        if (preparing && !running) editingProject = BmLabTab.IsSelected;
        Selector.SetIsSelected(ModelsButton, preparing);
        Selector.SetIsSelected(ResultsButton, !preparing);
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
        RunTab.SettingsPopup.IsOpen = LabTab.SettingsPopup.IsOpen = false;
        SyncNavigation();
        SelectBenchmarkTabRequested?.Invoke(sender, e);
    }
}

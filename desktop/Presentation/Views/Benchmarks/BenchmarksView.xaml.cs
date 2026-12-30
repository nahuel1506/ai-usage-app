using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarksView : UserControl
{
    private TabItem? runningTab;
    private bool editingProject;

    internal Button LibraryButton => LabTab.UseLibraryButton;
    internal Button ProjectButton => RunTab.UseProjectButton;
    internal bool IncludesProject => RunTab.ProjectHost.Content != null;

    public BenchmarksView()
    {
        InitializeComponent();
        ResultsTab.AnalysisTabs.Template = (ControlTemplate)Resources["SinglePane"];
        PrepareButton.Click += (_, _) => OpenPreparation(editingProject);
        LibraryButton.Click += (_, _) => OpenPreparation(project: false);
        ProjectButton.Click += (_, _) => OpenPreparation(project: true);
        RunTab.IncludeProjectButton.Click += (_, _) => Combine();
        LabTab.IncludeLibraryButton.Click += (_, _) => Combine();
        RunTab.RemoveProjectButton.Click += (_, _) => SetCombined(false);
        Library.ProjectRequested += () => OpenPreparation(project: true);
        SyncNavigation();
    }

    internal event Action? TrackingRequested;
    internal event Action? SwitchToProjectRequested;
    internal event Action? SwitchToLibraryRequested;
    internal event Action? CombinationChanged;
    internal Func<bool>? CanCombine { get; set; }

    private void Combine()
    {
        if (runningTab != null || CanCombine?.Invoke() == false) return;
        var addingLibrary = editingProject;
        if (addingLibrary) OpenPreparation(false);
        if (!BmRunTab.IsSelected) return;
        SetCombined(true);
        if (addingLibrary) RunTab.ShowLibraryDetails(true);
        RunTab.SourceHeader.BringIntoView();
    }

    internal void SetCombined(bool active)
    {
        if (active == IncludesProject) return;
        if (active) editingProject = false;
        // Keep the original form, rules and draft alive while it changes hosts.
        if (active) BmLabTab.Content = null;
        else RunTab.ProjectHost.Content = null;
        LabTab.SetEmbedded(active);
        if (active) RunTab.ProjectHost.Content = LabTab;
        else BmLabTab.Content = LabTab;
        RunTab.ProjectSection.Visibility = RunTab.LibraryPlan.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        RunTab.ShowLibraryDetails(!active || RunTab.BenchmarkQueuePanel.CustomSelected ||
            RunTab.BenchmarkQueuePanel.SelectedTasks().Length == 0);
        RunTab.IncludeProjectButton.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        ProjectButton.Content = active ? "Solo mi proyecto" : "Usar mi proyecto";
        CombinationChanged?.Invoke();
    }

    private void OpenPreparation(bool project)
    {
        if (runningTab != null) { TrackingRequested?.Invoke(); return; }
        if (project) SetCombined(false);
        // Only transfer configurations when crossing editors. Visiting Results
        // and returning to the same editor must not replace a draft.
        var transfer = project ? SwitchToProjectRequested : SwitchToLibraryRequested;
        if (project != editingProject && transfer != null)
        {
            transfer();
            return;
        }
        if (project) { BmLabTab.IsSelected = true; return; }
        BmRunTab.IsSelected = true;
        RunTab.ShowPreparation();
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
        if (BmDetailTab.IsSelected || BmResultsTab.IsSelected || BmReportTab.IsSelected) BmLibraryTab.IsSelected = true;
        else return false;
        return true;
    }

    private void EditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) e.Handled = TryDismissEditor();
    }

    internal void SetRunning(bool active, bool lab)
    {
        runningTab = active ? (lab ? BmLabTab : BmRunTab) : null;
        LibraryButton.IsEnabled = !active || !lab;
        ProjectButton.IsEnabled = !active || lab;
        Journal.RepeatButton.IsEnabled = !active;
        Report.RepeatButton.IsEnabled = !active;
        SyncNavigation();
    }

    private void SyncNavigation()
    {
        bool preparing = BmLabTab.IsSelected || BmRunTab.IsSelected;
        if (preparing && runningTab == null) editingProject = BmLabTab.IsSelected;
        TrackingButton.Visibility = runningTab is { IsSelected: false } ? Visibility.Visible : Visibility.Collapsed;
        PrepareButton.Visibility = !preparing && runningTab == null ? Visibility.Visible : Visibility.Collapsed;
        ResultsButton.Visibility = BmLibraryTab.IsSelected ? Visibility.Collapsed : Visibility.Visible;
        Selector.SetIsSelected(LibraryButton, BmRunTab.IsSelected);
        Selector.SetIsSelected(ProjectButton, BmLabTab.IsSelected);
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
        if (BmLabTab.IsSelected) SetCombined(false);
        SyncNavigation();
        SelectBenchmarkTabRequested?.Invoke(sender, e);
    }
}

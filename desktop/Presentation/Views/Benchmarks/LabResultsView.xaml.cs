using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Views.Activity;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabResultsView : UserControl
{
    public LabResultsView()
    {
        InitializeComponent();
        NotesPanel.Expanded += (_, _) => NoteButton.Content = "Ocultar nota";
        NotesPanel.Collapsed += (_, _) => NoteButton.Content = "Agregar nota";
        ReviewSection.Expanded += (_, e) =>
        {
            if (e.OriginalSource == ReviewSection) EditReview.Content = "Cerrar edición";
        };
        ReviewSection.Collapsed += (_, e) =>
        {
            if (e.OriginalSource == ReviewSection) EditReview.Content = "Editar evaluación";
        };
        foreach (var pane in new[] { TechnicalDetails, PromptDetails })
        {
            pane.Expanded += (_, e) => { if (e.OriginalSource == pane) SyncPage(); };
            pane.Collapsed += (_, e) => { if (e.OriginalSource == pane) SyncPage(); };
        }
    }

    private void SyncPage()
    {
        var reviewing = TechnicalDetails.IsExpanded || PromptDetails.IsExpanded;
        Overview.Visibility = Footer.Visibility = TopActions.Visibility = reviewing ? Visibility.Collapsed : Visibility.Visible;
        BackToComparison.Visibility = reviewing ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ScrollToTop();
    }

    private void ReturnToComparison(object sender, RoutedEventArgs e) =>
        TechnicalDetails.IsExpanded = PromptDetails.IsExpanded = false;

    private void EditVote(object sender, RoutedEventArgs e)
    {
        ReviewSection.IsExpanded = !ReviewSection.IsExpanded;
        if (ReviewSection.IsExpanded) Vote.Focus();
    }
    private void ToggleNotes(object sender, RoutedEventArgs e)
    {
        NotesPanel.IsExpanded = !NotesPanel.IsExpanded;
        if (NotesPanel.IsExpanded) Notes.Focus();
    }
    private void ShowPrompt(object sender, RoutedEventArgs e) => PromptDetails.IsExpanded = true;
    private void ShowTests(object sender, RoutedEventArgs e) => Review(TestsTab);
    private void ShowPreview(object sender, RoutedEventArgs e) => Review(PreviewTab);
    private void ShowFiles(object sender, RoutedEventArgs e) => Review(ChangesTab);

    private void ShowSelectedCopy(object sender, RoutedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: { } item } picker) picker.ScrollIntoView(item);
    }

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
    internal event RoutedEventHandler? TerminalRequested;
    internal event RoutedEventHandler? ChangesRequested;
    internal event RoutedEventHandler? ExportRequested;
    internal event RoutedEventHandler? SaveCopiesRequested;
    internal string ProjectName { get; set; } = "";
    internal string? ComparisonDelta { get; set; }

    private void FitGrades(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) Grades.ItemWidth = e.NewSize.Width >= 1000 ? e.NewSize.Width / 2 : e.NewSize.Width;
    }

    private void ContinueFrom(object sender, RoutedEventArgs e) => ContinueRequested?.Invoke(sender, e);
    private ActivityDialogLayer? copiesLayer;
    private FrameworkElement? copiesDialog;

    private void OpenConversation(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LabConversationEntry[] messages, CommandParameter: string title } anchor ||
            messages.Length == 0 || !Proposals.Items.Contains(anchor.DataContext)) return;
        var dialog = new LabConversationView();
        dialog.ShowSaved(title, Prompt.Text, messages);
        dialog.Dismiss.Click += CloseComparison;
        copiesLayer = ActivityDialogLayer.For(anchor);
        copiesDialog = dialog;
        dialog.Unloaded += CopiesClosed;
        copiesLayer.Open(anchor, $"Conversación de {title}", 790, dialog, height: 680);
    }

    private void ShowCopies(object sender, RoutedEventArgs e)
    {
        var anchor = (Button)sender;
        var single = anchor != CompareButton;
        var entries = single ? new[] { anchor.DataContext } : Proposals.Items.Cast<object>().ToArray();
        if (entries.Length == 0 || !Proposals.Items.Contains(entries[0])) return;
        copiesLayer = ActivityDialogLayer.For(anchor);
        copiesDialog = (FrameworkElement)((DataTemplate)Resources["CopyComparison"]).LoadContent();
        string title = single ? "Detalle de la entrega" : CompareButton.Content.ToString()!;
        copiesDialog.DataContext = new
        {
            Title = title, Project = ProjectName, Prompt = Prompt.Text, Entries = entries,
            Difference = single ? null : ComparisonDelta,
            CanSave = SaveCopiesButton.Visibility == Visibility.Visible,
            CanOpen = OpenCopiesButton.Visibility == Visibility.Visible
        };
        copiesDialog.Unloaded += CopiesClosed;
        copiesLayer.Open(anchor, title, single ? 570 : 940, copiesDialog);
    }

    private void CopiesClosed(object sender, RoutedEventArgs e)
    {
        if (sender != copiesDialog) return;
        copiesDialog.Unloaded -= CopiesClosed;
        copiesDialog = null;
        copiesLayer = null;
    }

    internal void CloseCopies()
    {
        if (copiesLayer != null && copiesLayer.CurrentContent == copiesDialog) copiesLayer.Close();
    }

    private void FitCopies(object sender, SizeChangedEventArgs e)
    {
        if (sender is ItemsControl list && e.WidthChanged)
            list.Tag = list.ActualWidth >= 665 && list.Items.Count > 1 ? 2 : 1;
    }

    private void CloseComparison(object sender, RoutedEventArgs e) => CloseCopies();

    private void DispatchCopyAction(RoutedEventHandler? action, object sender, RoutedEventArgs e)
    {
        CloseCopies();
        action?.Invoke(sender, e);
    }

    private void ChooseProposal(object sender, RoutedEventArgs e) => DispatchCopyAction(ChooseRequested, sender, e);
    private void SaveFromComparison(object sender, RoutedEventArgs e) => DispatchCopyAction(SaveCopiesRequested, sender, e);
    private void OpenPage(object sender, RoutedEventArgs e) => DispatchCopyAction(PageRequested, sender, e);
    private void OpenFolder(object sender, RoutedEventArgs e) => DispatchCopyAction(FolderRequested, sender, e);
    private void OpenTerminal(object sender, RoutedEventArgs e) => DispatchCopyAction(TerminalRequested, sender, e);
    private void OpenChanges(object sender, RoutedEventArgs e) => DispatchCopyAction(ChangesRequested, sender, e);
    private void Export(object sender, RoutedEventArgs e) => ExportRequested?.Invoke(sender, e);
}

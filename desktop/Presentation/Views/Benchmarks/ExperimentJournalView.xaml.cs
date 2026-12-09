using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class ExperimentJournalView : UserControl
{
    private readonly DataTemplate wideAttempt;

    public ExperimentJournalView()
    {
        InitializeComponent();
        wideAttempt = Attempts.ItemTemplate;
    }

    private void FitDetail(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < 620;
        Attempts.ItemTemplate = narrow ? (DataTemplate)Resources["CompactAttempt"] : wideAttempt;
        ResultHeadings.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        DockPanel.SetDock(RepeatButton, narrow ? Dock.Bottom : Dock.Right);
        DockPanel.SetDock(BalancePanel, narrow ? Dock.Bottom : Dock.Right);
        BalancePanel.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        BalancePanel.Margin = narrow ? new Thickness(0, 12, 0, 0) : new Thickness(18, 0, 0, 0);
        BalancePanel.BorderThickness = narrow ? new Thickness(0) : new Thickness(1, 0, 0, 0);
        BalancePanel.Padding = narrow ? new Thickness(0) : new Thickness(16, 0, 0, 0);
        RepeatButton.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0);
    }

    internal event Action? TrackingRequested;
    internal event Action? NewRequested;
    internal event Action<JournalEntry>? ExperimentSelected;
    internal event Action<JournalEntry>? RepeatRequested;
    internal event Action<JournalAttempt>? AttemptSelected;

    private JournalEntry[] entries = [];
    private bool updating;
    private string? requestedSelection;
    internal string? RecoveryError { get; set; }

    internal void Populate(JournalEntry[] history, string? readError)
    {
        entries = history;
        FollowUp.Visibility = Resume.Visibility;
        readError ??= RecoveryError;
        ErrorNotice.Text = readError ?? "";
        ErrorNotice.Visibility = readError is null ? Visibility.Collapsed : Visibility.Visible;
        RefreshList();
    }

    private void Filter(object sender, TextChangedEventArgs e)
    {
        if (Experiments is not null) RefreshList();
    }

    private void RefreshList()
    {
        var query = Search.Text.Trim();
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var key = requestedSelection ?? (Experiments.SelectedItem as JournalEntry)?.Id;
        var matches = query.Length == 0 ? entries : entries.Where(r => r.Matches(query)).ToArray();
        updating = true;
        try
        {
            Experiments.ItemsSource = matches;
            Experiments.SelectedItem = matches.FirstOrDefault(r => r.Id == key) ?? matches.FirstOrDefault();
            if ((Experiments.SelectedItem as JournalEntry)?.Id == requestedSelection) requestedSelection = null;
        }
        finally { updating = false; }
        var selected = Experiments.SelectedItem as JournalEntry;
        Empty.Visibility = selected == null ? Visibility.Visible : Visibility.Collapsed;
        Detail.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
        if (selected != null)
        {
            ExperimentSelected?.Invoke(selected);
            return;
        }
        ShowCatalog();
        var searching = query.Length > 0;
        EmptyTitle.Text = searching ? "Sin coincidencias" : FollowUp.Visibility == Visibility.Visible ? "Seguimiento" : "Tu primera prueba";
        EmptyHint.Text = searching ? "Probá con otra tarea o modelo."
            : FollowUp.Visibility == Visibility.Visible ? "Elegí una prueba pendiente de la lista para continuar."
            : "Elegí una tarea del catálogo o probá un cambio sobre una copia de tu proyecto. Acá vas a poder comparar aciertos, cuota y tiempo.";
        EmptyButton.Visibility = searching || FollowUp.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SelectExperiment(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Experiments.SelectedItem is not JournalEntry selected) return;
        DetailScroll.ScrollToHome();
        ExperimentSelected?.Invoke(selected);
    }

    private void SelectAttempt(object sender, SelectionChangedEventArgs e)
    {
        if (Attempts.SelectedItem is JournalAttempt attempt) AttemptSelected?.Invoke(attempt);
    }

    private void Start(object sender, RoutedEventArgs e) => NewRequested?.Invoke();
    private void RequestTracking(object sender, RoutedEventArgs e) => TrackingRequested?.Invoke();

    internal void SelectProject(string id)
    {
        requestedSelection = $"lab:{id}";
        if (Search.Text.Length > 0) Search.Clear();
        else RefreshList();
    }

    internal void ShowCatalog()
    {
        DetailScroll.Visibility = Visibility.Visible;
        ProjectResult.Visibility = ProjectWaiting.Visibility = Visibility.Collapsed;
    }

    internal void ShowProject(bool ready, bool running)
    {
        DetailScroll.Visibility = Visibility.Collapsed;
        ProjectResult.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        ProjectWaiting.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        ProjectStatus.Text = running ? "Experimento en curso" : "El resultado del proyecto no está disponible.";
        ProjectTracking.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Repeat(object sender, RoutedEventArgs e)
    {
        if (Experiments.SelectedItem is JournalEntry selected) RepeatRequested?.Invoke(selected);
    }
}

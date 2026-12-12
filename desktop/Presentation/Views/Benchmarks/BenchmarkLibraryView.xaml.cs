using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkLibraryView : UserControl
{
    private sealed record Item(string Id, string Name, string Hint, string Detail, Geometry ActionIcon, bool Runnable, string Recent)
    {
        public Visibility HistoryVisibility => Runnable && Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RecentVisibility => Recent.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        public string HistoryHint => $"Ver resultados de {Name}";
    }
    private sealed record Group(string Title, Geometry Icon, Item[] Tasks);
    public static readonly DependencyProperty GroupColumnsProperty =
        DependencyProperty.Register(nameof(GroupColumns), typeof(int), typeof(BenchmarkLibraryView), new PropertyMetadata(2));
    public int GroupColumns => (int)GetValue(GroupColumnsProperty);

    private bool fromRanking;
    private double rankingOffset;
    private LibraryTask[] catalog = [];
    internal LibraryHistory History { get; } = new();
    private string? customId;
    internal string ReturnLabel => selectedTask != null ? "Resultados" : "Biblioteca";
    private string? selectedTask;
    private string? expandedKey;
    private readonly GeneralRankingView ranking;
    private bool rankingDirty = true;
    private bool catalogChanged;

    public BenchmarkLibraryView()
    {
        InitializeComponent();
        ranking = new GeneralRankingView(SelectTask);
        History.Changed += UpdateHistory;
    }

    internal event Action<string>? TaskRequested;
    internal event Action? ProjectRequested;
    internal event Action? QueueRequested;
    internal event Action? FilesRequested;
    internal event Action<string>? EntrySelected;

    internal void SetTasks(LibraryTask[] tasks)
    {
        catalog = tasks;
        catalogChanged = true;
        customId = tasks.FirstOrDefault(t => !t.CanQueue)?.Id;
        CustomButton.Visibility = customId == null ? Visibility.Collapsed : Visibility.Visible;
        QueueButton.Visibility = tasks.Any(t => t.CanQueue) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateHistory(bool entriesChanged, bool rankingChanged)
    {
        if (entriesChanged || catalogChanged) Refresh();
        rankingDirty |= rankingChanged || catalogChanged;
        if (Detail.Visibility == Visibility.Visible && (rankingChanged || catalogChanged)) RenderSelection();
        catalogChanged = false;
    }

    private bool hard51Only;

    private void Refresh()
    {
        var query = Search.Text.Trim();
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Hard51Button.Visibility = catalog.Any(t => t.IsHard51) ? Visibility.Visible : Visibility.Collapsed;
        Hard51Button.Content = hard51Only ? "← Biblioteca" : "HARD-51 · 51 casos";
        SearchHint.Text = hard51Only ? "Buscar caso o repositorio" : "Buscar tarea, proyecto o modelo";
        var matches = catalog.Where(t => t.CanQueue && (hard51Only ? t.IsHard51 : !t.IsHard51 || query.Length > 0) && t.Matches(query)).ToArray();
        var known = catalog.Where(t => t.CanQueue).Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Item[] retired = hard51Only ? [] : History.Retired(known, query).Select(g => TaskItem(g.Id, g.Name, g.Id, false)).ToArray();
        var entries = History.Entries.AsEnumerable();
        if (hard51Only)
        {
            var cases = catalog.Where(t => t.IsHard51).Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            entries = entries.Where(entry => entry.Runs.Any(run => cases.Contains(run.Task)));
        }
        HistoryList.ItemsSource = query.Length == 0 && !hard51Only ? History.Entries
            : entries.Where(entry => query.Length == 0 || entry.Matches(query)).ToArray();
        FitCatalog(CatalogScroll.ActualWidth);
        var groups = matches.GroupBy(t => (t.IsNative, Group: t.Section))
            .OrderBy(g => g.Key.Group switch
            {
                "Optimización avanzada" => -1, "Bases de datos" => 0,
                "Algoritmos y optimización" => 1, "Sistemas distribuidos" => 2,
                "Terminal-Bench" => 3, _ => 4
            }).ThenBy(g => g.Key.Group, StringComparer.CurrentCultureIgnoreCase);
        var native = new List<Group>();
        var other = new List<Group>();
        foreach (var group in groups)
            (group.Key.IsNative ? native : other).Add(CreateGroup(group.Key.Group,
                group.Select(t => TaskItem(t.Id, t.IsHard51 ? t.Name.Split(" · ", 2)[^1] : t.Name, t.Hint)).ToArray()));
        if (retired.Length > 0) other.Add(CreateGroup("Otras pruebas", retired));
        NativeGroups.ItemsSource = native;
        OtherGroups.ItemsSource = other;
        var count = matches.Length;
        TaskCount.Text = hard51Only ? $"HARD-51 · {count} de 51 casos" : count == 1 ? "1 tarea" : $"{count} tareas";
        Notice.Visibility = Visibility.Collapsed;
        if (count == 0 && retired.Length == 0 && !HistoryList.HasItems)
            ShowNotice(query.Length > 0 ? "No se encontraron pruebas." : "No hay tareas disponibles para los agentes detectados.");
    }

    private Item TaskItem(string id, string name, string hint, bool runnable = true)
    {
        var count = History.Count(id);
        return new(id, name, hint, count switch { 0 => "", 1 => "1 corrida", _ => $"{count} corridas" },
            (Geometry)FindResource(runnable ? "IconPlayGeo" : "IconClockGeo"), runnable, count > 0 ? History.LatestResult(id) : "");
    }

    private Group CreateGroup(string title, Item[] items)
    {
        var icon = title switch
        {
            "Optimización avanzada" => "IconTargetGeo",
            "Bases de datos" => "IconStorageGeo",
            "Algoritmos y optimización" => "IconTrendGeo",
            "Sistemas distribuidos" => "IconLayersGeo",
            "Lenguajes y compiladores" or "Terminal-Bench" => "IconPromptGeo",
            _ => "IconTaskGeo"
        };
        return new(title, (Geometry)FindResource(icon), items);
    }

    private void ChooseTask(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Item item }) return;
        if (item.Runnable) TaskRequested?.Invoke(item.Id);
        else SelectTask(item.Id, null);
    }

    private void ChooseCustom(object sender, RoutedEventArgs e)
    {
        if (customId != null) TaskRequested?.Invoke(customId);
    }

    private void OpenEntry(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: JournalEntry entry }) return;
        EntrySelected?.Invoke(entry.Id);
    }

    private void OpenFiles(object sender, RoutedEventArgs e) => FilesRequested?.Invoke();

    private bool historyExpanded;
    private void ChooseJournal(object sender, RoutedEventArgs e)
    {
        historyExpanded = !historyExpanded;
        FitCatalog(CatalogScroll.ActualWidth);
    }

    private void PickSource(object sender, RoutedEventArgs e) => SetSource(sender == CommunityButton);

    private void SetSource(bool shared)
    {
        Ui.SetButtonSelection(PersonalButton, !shared);
        Ui.SetButtonSelection(CommunityButton, shared);
        Community.Visibility = shared ? Visibility.Visible : Visibility.Collapsed;
        ContentScroll.Visibility = shared ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ReturnToCatalog()
    {
        SetSource(false);
        selectedTask = expandedKey = null;
        Results.Content = null;
        Detail.Visibility = Visibility.Collapsed;
        CatalogScroll.Visibility = Visibility.Visible;
    }

    private void ChooseHistory(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Item item }) SelectTask(item.Id, null);
    }

    private void SelectTask(string? id, string? key)
    {
        RankingSources.Visibility = id == null ? Visibility.Visible : Visibility.Collapsed;
        SetSource(false);
        fromRanking = id != null && Results.Content == ranking;
        if (fromRanking) rankingOffset = ContentScroll.VerticalOffset;
        selectedTask = id;
        expandedKey = key;
        BackButton.Content = fromRanking ? "← Volver al ranking" : "← Volver a la biblioteca";
        CatalogScroll.Visibility = Visibility.Collapsed;
        Detail.Visibility = Visibility.Visible;
        ContentScroll.ScrollToTop();
        RenderSelection();
    }

    private void GoBack(object sender, RoutedEventArgs e)
    {
        if (fromRanking)
        {
            SelectTask(null, null);
            ContentScroll.ScrollToVerticalOffset(rankingOffset);
            return;
        }
        ReturnToCatalog();
    }

    private void RenderSelection()
    {
        if (selectedTask is not { } id)
        {
            if (rankingDirty)
            {
                History.UpdateRanking(ranking, catalog);
                rankingDirty = false;
            }
            Results.Content = ranking;
            return;
        }
        var task = catalog.FirstOrDefault(t => t.Id == id);
        Results.Content = History.Results(id, task, expandedKey, () => TaskRequested?.Invoke(id), key => expandedKey = key);
    }

    internal void ShowNotice(string message)
    {
        Notice.Text = message;
        Notice.Visibility = Visibility.Visible;
    }

    private void ChooseRanking(object sender, RoutedEventArgs e) => SelectTask(null, null);
    private void ChooseProject(object sender, RoutedEventArgs e) => ProjectRequested?.Invoke();
    private void ChooseHard51(object sender, RoutedEventArgs e)
    {
        hard51Only = !hard51Only;
        if (Search.Text.Length == 0) Refresh();
        else Search.Clear();
        Search.Focus();
        CatalogScroll.ScrollToTop();
    }

    private void ChooseQueue(object sender, RoutedEventArgs e) => QueueRequested?.Invoke();
    private void SearchTasks(object sender, TextChangedEventArgs e)
    {
        if (NativeGroups == null) return;
        CatalogScroll.ScrollToTop();
        Refresh();
    }
    private void ResizeGroups(object sender, SizeChangedEventArgs e) => FitCatalog(e.NewSize.Width);

    private void FitCatalog(double width)
    {
        var side = width >= 1060;
        var filtered = !side && !string.IsNullOrWhiteSpace(Search.Text);
        DockPanel.SetDock(Commands, width < 800 ? Dock.Bottom : Dock.Right);
        Commands.Margin = width < 800 ? new Thickness(0,10,0,0) : default;
        var history = HistoryList.HasItems;
        HistoryButton.Content = historyExpanded ? "Ocultar historial" : "Historial";
        HistoryPane.Visibility = (side || filtered || historyExpanded) && history ? Visibility.Visible : Visibility.Collapsed;
        DockPanel.SetDock(HistoryPane, side ? Dock.Right : Dock.Top);
        HistoryPane.Width = side ? 308 : double.NaN;
        HistoryPane.Margin = side ? new Thickness(12,0,0,0) : new Thickness(0,0,0,10);
        HistoryPane.Padding = side ? new Thickness(18,8,0,0) : new Thickness(0,6,0,0);
        HistoryPane.BorderThickness = side ? new Thickness(1,0,0,0) : new Thickness(0,1,0,0);
        HistoryButton.Visibility = !side && !filtered && history ? Visibility.Visible : Visibility.Collapsed;
        HistoryList.MaxHeight = side ? Math.Max(340, CatalogScroll.ActualHeight - 190) : 175;
        var space = width - (side && HistoryPane.Visibility == Visibility.Visible ? 320 : 0);
        SetValue(GroupColumnsProperty, space < 740 ? 1 : space >= 1140 ? 3 : 2);
    }
}

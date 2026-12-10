using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkLibraryView : UserControl
{
    private sealed record Group(string Title, Geometry Icon, LibraryTask[] Tasks);
    private LibraryTask[] catalog = [];

    public BenchmarkLibraryView() => InitializeComponent();

    public static readonly DependencyProperty GroupColumnsProperty =
        DependencyProperty.Register(nameof(GroupColumns), typeof(int), typeof(BenchmarkLibraryView), new PropertyMetadata(2));

    public int GroupColumns => (int)GetValue(GroupColumnsProperty);

    internal event Action<string>? TaskRequested;
    internal event Action? ProjectRequested;
    internal event Action? QueueRequested;

    internal void SetTasks(LibraryTask[] tasks)
    {
        catalog = tasks;
        Refresh();
    }

    private void Refresh()
    {
        var query = Search.Text.Trim();
        var matches = catalog.Where(task => task.Matches(query)).ToArray();
        NativeGroups.ItemsSource = matches.Where(task => task.IsNative).GroupBy(task => task.Group)
            .OrderBy(group => group.Key switch { "Bases de datos" => 0, "Algoritmos y optimización" => 1, "Sistemas distribuidos" => 2, _ => 3 })
            .ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => CreateGroup(group.Key, group)).ToArray();
        OtherGroups.ItemsSource = matches.Where(task => !task.IsNative).GroupBy(task => task.Group)
            .OrderBy(group => group.Key == "Terminal-Bench" ? 0 : 1)
            .Select(group => CreateGroup(group.Key, group)).ToArray();
        TaskCount.Text = matches.Length == 1 ? "1 tarea" : $"{matches.Length} tareas";
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueButton.Visibility = catalog.Any(task => task.CanQueue) ? Visibility.Visible : Visibility.Collapsed;
        Notice.Visibility = Visibility.Collapsed;
        if (matches.Length == 0)
            ShowNotice(query.Length == 0 ? "No hay tareas disponibles para los agentes detectados." : "No se encontraron tareas con esa búsqueda.");
    }

    private Group CreateGroup(string title, IEnumerable<LibraryTask> tasks)
    {
        var icon = title switch
        {
            "Bases de datos" => "IconStorageGeo",
            "Algoritmos y optimización" => "IconTrendGeo",
            "Sistemas distribuidos" => "IconLayersGeo",
            "Lenguajes y compiladores" or "Terminal-Bench" => "IconPromptGeo",
            _ => "IconTaskGeo"
        };
        return new(title, (Geometry)FindResource(icon), tasks.ToArray());
    }

    internal void ShowNotice(string message)
    {
        Notice.Text = message;
        Notice.Visibility = Visibility.Visible;
    }

    private void ChooseTask(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LibraryTask task }) TaskRequested?.Invoke(task.Id);
    }

    private void ChooseProject(object sender, RoutedEventArgs e) => ProjectRequested?.Invoke();
    private void ChooseQueue(object sender, RoutedEventArgs e) => QueueRequested?.Invoke();
    private void SearchTasks(object sender, TextChangedEventArgs e) { if (NativeGroups != null) Refresh(); }
    private void ResizeGroups(object sender, SizeChangedEventArgs e) => SetValue(GroupColumnsProperty, e.NewSize.Width < 660 ? 1 : 2);
}

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkTaskLibrary : UserControl
{
    public const double RowHeight = 33;

    internal void FitRows(double available) =>
        Viewport.MaxHeight = Math.Clamp(Math.Floor(available / RowHeight), 5, 17) * RowHeight;

    // La búsqueda cambia las filas visibles, nunca la selección que se va a ejecutar.
    private sealed class Choice(TaskTemplate task, bool selected, Action changed) : INotifyPropertyChanged
    {
        public TaskTemplate Task { get; } = task;
        private GuideTask Guide { get; } = GuideTask.Describe(task);
        public string Name => Guide.Name;
        public string Detail => Task.IsHard51 ? "Docker" : Guide.Verification switch
        {
            "Harbor" => "Harbor",
            "" => "Criterios",
            var count => count.Replace(" pruebas", " casos")
        };
        public string DetailLabel => $"Ver criterios de {Name}";
        public string Group => Task.IsHard51 ? "HARD-51 · " + Name.Split(" · ", 2)[0] : Task.UsesDocker ? "Terminal-Bench · Docker" : Task.Category;
        public bool Selected
        {
            get => selected;
            set
            {
                if (selected == value) return;
                selected = value;
                PropertyChanged?.Invoke(this, new(nameof(Selected)));
                changed();
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private Choice[] choices = [];
    private Choice[] visible = [];
    private TaskTemplate? custom;
    private bool updating;
    internal bool CustomSelected { get; private set; }
    internal TaskTemplate[] Catalog { get; private set; } = [];
    internal event Action? Changed;
    internal event Action<Button, TaskTemplate>? CriteriaRequested;

    public BenchmarkTaskLibrary()
    {
        InitializeComponent();
        Search.TextChanged += (_, _) => FilterRows();
    }

    internal TaskTemplate[] SelectedTasks() => CustomSelected && custom is not null
        ? [custom] : choices.Where(c => c.Selected).Select(c => c.Task).ToArray();

    internal void SetCatalog(TaskTemplate[] tasks, string[]? saved, string? lastTask)
    {
        if (Catalog.SequenceEqual(tasks)) return;
        var initial = Catalog.Length == 0;
        var previous = initial ? saved ?? (lastTask is null ? null : [lastTask])
            : choices.Where(c => c.Selected).Select(c => c.Task.Id).ToArray();
        var ids = (previous ?? GeneralRanking.CoreTasks).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Catalog = tasks;
        custom = tasks.FirstOrDefault(t => t.IsCustom);
        CustomButton.Visibility = custom == null ? Visibility.Collapsed : Visibility.Visible;
        CustomSelected = custom != null && (initial ? ids.Contains(custom.Id) : CustomSelected);
        choices = tasks.Where(t => !t.IsCustom)
            .OrderBy(t => GeneralRanking.CoreTasks.Contains(t.Id) ? 0 : t.IsHard51 ? 3 : t.UsesDocker ? 2 : 1)
            .Select(t => new Choice(t, ids.Contains(t.Id), NotifySelection)).ToArray();
        FilterRows(resetScroll: initial);
    }

    internal bool SelectTasks(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 1 && custom is not null && ids.Contains(custom.Id))
        {
            SetCustom(true);
            return true;
        }
        var selected = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!selected.IsSubsetOf(choices.Select(c => c.Task.Id))) return false;
        updating = true;
        try
        {
            CustomSelected = false;
            foreach (var row in choices) row.Selected = selected.Contains(row.Task.Id);
            Search.Clear();
            OnlySelected.IsChecked = false;
        }
        finally { updating = false; }
        FilterRows();
        Changed?.Invoke();
        return true;
    }

    internal void SetCustom(bool useCustom)
    {
        CustomSelected = useCustom && custom != null;
        NotifySelection();
    }

    private void FilterRows(bool resetScroll = true)
    {
        if (updating) return;
        var query = Search.Text.Trim();
        Placeholder.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        visible = choices.Where(c => (OnlySelected.IsChecked != true || c.Selected) && GuideTask.Matches(c.Task, query)).ToArray();
        Groups.ItemsSource = visible.GroupBy(c => c.Group)
            .Select(group => new { Caption = group.Key, Icon = CategoryIcon(group.Key), Items = group.ToArray() }).ToArray();
        if (resetScroll) Viewport.ScrollToTop();
        UpdateSummary();
    }

    private Geometry? CategoryIcon(string category) => TryFindResource(GuideTask.Icon(category)) as Geometry;

    private void NotifySelection()
    {
        if (updating) return;
        if (OnlySelected.IsChecked == true) FilterRows(resetScroll: false);
        else UpdateSummary();
        Changed?.Invoke();
    }

    private void UpdateSummary()
    {
        var count = choices.Count(c => c.Selected);
        var hidden = count - visible.Count(c => c.Selected);
        Summary.Text = visible.Length == 0 ? OnlySelected.IsChecked == true && count == 0
            ? "Desactivá «Elegidas» para ver las pruebas." : "Sin coincidencias." : "";
        if (hidden > 0)
            Summary.Text += (Summary.Text.Length > 0 ? " " : "") + (hidden == 1
                ? "Se ejecutará 1 prueba fuera de la búsqueda." : $"Se ejecutarán {hidden} pruebas fuera de la búsqueda.");
        Summary.Visibility = Summary.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.IsEnabled = count > 0;
        var core = GeneralRanking.CoreTasks;
        CoreButton.Visibility = core.All(id => choices.Any(c => c.Task.Id == id)) ? Visibility.Visible : Visibility.Collapsed;
        var isCore = count == core.Count && choices.Where(c => c.Selected).All(c => core.Contains(c.Task.Id));
        CoreButton.Content = !isCore ? $"Elegir las {core.Count} del ranking general"
            : OnlySelected.IsChecked == true ? "Ver toda la biblioteca" : "Ver pruebas del ranking general";
    }

    private void Filter(object sender, RoutedEventArgs e) => FilterRows();
    private void ResetSearch(object sender, RoutedEventArgs e) => Search.Clear();
    private void Clear(object sender, RoutedEventArgs e) => SelectTasks([]);
    private void UseCore(object sender, RoutedEventArgs e)
    {
        var core = GeneralRanking.CoreTasks;
        if (!core.ToHashSet().SetEquals(SelectedTasks().Select(t => t.Id)))
        {
            SelectTasks(core);
            return;
        }
        Search.Clear();
        OnlySelected.IsChecked = OnlySelected.IsChecked != true;
    }
    private void UseCustom(object sender, RoutedEventArgs e) => SetCustom(true);
    private void Inspect(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TaskTemplate task } button) CriteriaRequested?.Invoke(button, task);
    }
}

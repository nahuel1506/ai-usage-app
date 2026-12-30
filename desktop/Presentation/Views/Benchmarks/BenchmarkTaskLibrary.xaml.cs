using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkTaskLibrary : UserControl
{
    public const double RowHeight = 31;

    internal void FitRows(double available) =>
        Viewport.MaxHeight = Math.Clamp(Math.Floor(available / RowHeight), 4, 9) * RowHeight;

    // La búsqueda cambia las filas visibles, nunca la selección que se va a ejecutar.
    private sealed class Choice(TaskTemplate task, bool selected, Action changed) : INotifyPropertyChanged
    {
        public TaskTemplate Task { get; } = task;
        private GuideTask Guide { get; } = GuideTask.Describe(task);
        public string Name => Guide.Name;
        public int? Cases => int.TryParse(Guide.Verification.Split(' ')[0], out var count) ? count : null;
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
        var cases = choices.Where(c => c.Selected).Select(c => c.Cases).ToArray();
        var count = cases.Length;
        var hidden = count - visible.Count(c => c.Selected);
        Summary.Text = visible.Length == 0 ? OnlySelected.IsChecked == true && count == 0
            ? "Desactivá «Solo elegidas» para ver las pruebas." : "Sin coincidencias." : "";
        if (hidden > 0)
            Summary.Text += (Summary.Text.Length > 0 ? " " : "") + (hidden == 1
                ? "Se ejecutará 1 prueba fuera de la búsqueda." : $"Se ejecutarán {hidden} pruebas fuera de la búsqueda.");
        Summary.Visibility = Summary.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.IsEnabled = count > 0;
        var total = count > 0 && cases.All(n => n.HasValue) ? cases.Sum() : null;
        Evaluation.Text = total switch
        {
            null => "Evaluación automática",
            1 => "Evaluación automática · 1 caso por variante",
            _ => $"Evaluación automática · {total} casos por variante"
        };
        var core = GeneralRanking.CoreTasks;
        CoreButton.Visibility = core.All(id => choices.Any(c => c.Task.Id == id)) ? Visibility.Visible : Visibility.Collapsed;
        CoreButton.Content = $"{(CoreSelected() ? "Desmarcar" : "Marcar")} las {core.Count} del ranking";
    }

    private bool CoreSelected() => GeneralRanking.CoreTasks.All(id => choices.Any(c => c.Selected && c.Task.Id == id));

    private void Filter(object sender, RoutedEventArgs e) => FilterRows();
    private void ResetSearch(object sender, RoutedEventArgs e) => Search.Clear();
    private void Clear(object sender, RoutedEventArgs e) => SelectTasks([]);
    private void UseCore(object sender, RoutedEventArgs e)
    {
        var core = GeneralRanking.CoreTasks;
        var selected = SelectedTasks().Select(t => t.Id);
        SelectTasks((CoreSelected() ? selected.Except(core) : selected.Union(core)).ToArray());
    }
    private void UseCustom(object sender, RoutedEventArgs e) => SetCustom(true);
    private void Inspect(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TaskTemplate task } button) CriteriaRequested?.Invoke(button, task);
    }
}

// Cada fila de categorías toma la altura de su grupo más largo, sin agrandar las demás.
internal sealed class BenchmarkCategoryPanel : WrapPanel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var maxColumns = Math.Clamp(InternalChildren.Count, 1, 3);
        var columns = Math.Clamp((int)(availableSize.Width / 284), 1, maxColumns);
        ItemWidth = double.IsFinite(availableSize.Width) ? availableSize.Width / columns : double.NaN;
        return base.MeasureOverride(availableSize);
    }
}

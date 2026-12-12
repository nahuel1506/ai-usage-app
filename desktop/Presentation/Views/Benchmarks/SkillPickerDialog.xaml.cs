using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class SkillPickerDialog : Window
{
    private sealed record SourceFilter(string Key, string Label, int Count, bool IsProject);

    private sealed class SkillItem(SkillOption skill, bool selected) : INotifyPropertyChanged
    {
        private bool isSelected = selected;
        public SkillOption Skill { get; } = skill;
        public string Name => Skill.Name;
        public string Group => Skill.Group;
        public string SourceLabel => Skill.SourceLabel;
        public string DetailHint => Skill.DetailHint;
        public string FilePath => Skill.FilePath;
        public string RemoveLabel => $"Quitar skill {Skill.Name}";
        public bool IsProject => Skill.SourceLabel.StartsWith("Proyecto", StringComparison.Ordinal);
        public string SourceCategory => IsProject ? "Proyecto"
            : Skill.SourceLabel.StartsWith("Claude", StringComparison.Ordinal) ? "Claude Code"
            : Skill.SourceLabel;

        public bool IsSelected
        {
            get => isSelected;
            set
            {
                if (isSelected == value) return;
                isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly Func<SkillOption[]?>? changeFolderCallback;
    private readonly Func<SkillOption[]?>? reloadCallback;
    private readonly bool allowApplyAll;
    private readonly HashSet<string>[] existingSets;
    private List<SkillItem> items = [];
    private SkillItem[] visibleItems = [];
    private string activeSource = "Todas";
    private bool updatingSelection;

    internal bool ApplyToAll { get; private set; }
    internal SkillOption[] SelectedSkills => items.Where(i => i.IsSelected).Select(i => i.Skill).ToArray();

    internal SkillPickerDialog(
        string title,
        IReadOnlyList<SkillOption> available,
        IEnumerable<string> selectedPaths,
        bool allowApplyAll = false,
        Func<SkillOption[]?>? onChangeFolder = null,
        Func<SkillOption[]?>? onReload = null,
        string[][]? existingSets = null)
    {
        InitializeComponent();
        Title = title;
        DialogTitle.Text = title;
        this.allowApplyAll = allowApplyAll;
        this.existingSets = (existingSets ?? []).Select(paths => paths.ToHashSet(StringComparer.OrdinalIgnoreCase)).ToArray();
        changeFolderCallback = onChangeFolder;
        reloadCallback = onReload;

        ApplyAllButton.Visibility = allowApplyAll ? Visibility.Visible : Visibility.Collapsed;
        FolderTools.Visibility = onChangeFolder is not null || onReload is not null ? Visibility.Visible : Visibility.Collapsed;
        ChangeFolderButton.Visibility = onChangeFolder is not null ? Visibility.Visible : Visibility.Collapsed;
        ReloadButton.Visibility = onReload is not null ? Visibility.Visible : Visibility.Collapsed;

        LoadCatalog(available, new HashSet<string>(selectedPaths, StringComparer.OrdinalIgnoreCase));
        Loaded += (_, _) => SearchBox.Focus();
    }

    internal static string[]? PickVariant(Window? owner, string model, SkillOption[] catalog, string[][] existingSets)
    {
        var picker = new SkillPickerDialog($"Otra combinación para {model}", catalog, [], existingSets: existingSets);
        if (owner != null) picker.Owner = owner;
        return picker.ShowDialog() == true ? picker.SelectedSkills.Select(s => s.FilePath).ToArray() : null;
    }

    private void LoadCatalog(IReadOnlyList<SkillOption> available, HashSet<string> selected)
    {
        items = available.Select(s => new SkillItem(s, selected.Contains(s.FilePath))).ToList();
        BuildSourceFilters();
        RefreshFilteredGrid();
        RefreshSelectedBar();
    }

    private void BuildSourceFilters()
    {
        var filters = new List<SourceFilter>
        {
            new("Todas", "Todas", items.Count, false)
        };
        var categories = items
            .GroupBy(i => i.SourceCategory, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Key == "Proyecto")
            .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase);
        foreach (var g in categories)
            filters.Add(new(g.Key, g.Key, g.Count(), g.Key == "Proyecto"));

        if (!filters.Any(f => f.Key.Equals(activeSource, StringComparison.OrdinalIgnoreCase)))
            activeSource = "Todas";

        SourceFilterList.ItemsSource = filters;
        SourceFilterList.SelectedItem = filters.FirstOrDefault(f => f.Key.Equals(activeSource, StringComparison.OrdinalIgnoreCase)) ?? filters[0];
    }

    private void RefreshFilteredGrid()
    {
        var q = SearchBox.Text.Trim();
        ClearSearchButton.Visibility = q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        visibleItems = items.Where(i =>
            (activeSource == "Todas" || i.SourceCategory.Equals(activeSource, StringComparison.OrdinalIgnoreCase)) &&
            (q.Length == 0
             || i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
             || i.Group.Contains(q, StringComparison.OrdinalIgnoreCase)
             || i.SourceLabel.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        SkillsGrid.ItemsSource = visibleItems;
        EmptyStateText.Visibility = visibleItems.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateToggleVisibleButton();
    }

    private void UpdateToggleVisibleButton()
    {
        if (visibleItems.Length == 0)
        {
            ToggleVisibleButton.IsEnabled = false;
            ToggleVisibleButton.Content = "Marcar visibles";
            return;
        }
        ToggleVisibleButton.IsEnabled = true;
        var allSelected = visibleItems.All(i => i.IsSelected);
        ToggleVisibleButton.Content = allSelected
            ? $"Quitar visibles ({visibleItems.Length})"
            : $"Marcar visibles ({visibleItems.Length})";
    }

    private void RefreshSelectedBar()
    {
        var selected = items.Where(i => i.IsSelected).ToArray();
        var count = selected.Length;
        var repeated = existingSets.Any(set => set.SetEquals(selected.Select(i => i.FilePath)));
        ApplyButton.IsEnabled = !repeated;
        DialogSubtitle.Text = repeated
            ? "Esta combinación ya existe. Elegí otras skills."
            : $"{count} de {items.Count} skills seleccionadas";
        SelectedBarTitle.Text = $"Seleccionadas ({count})";
        SelectedEmptyHint.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectedChipsScroll.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearAllSelectedButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectedChipsPanel.ItemsSource = selected;
        ApplyButton.Content = count > 0 ? $"Aplicar ({count})" : "Aplicar (sin skills)";
        if (allowApplyAll)
            ApplyAllButton.Content = count > 0 ? $"Aplicar estas {count} a todos los modelos" : "Quitar skills en todos";
        UpdateToggleVisibleButton();
    }

    private void SourceFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SourceFilterList.SelectedItem is not SourceFilter filter) return;
        if (activeSource == filter.Key) return;
        activeSource = filter.Key;
        RefreshFilteredGrid();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => RefreshFilteredGrid();

    private void ClearSearchClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void SkillCardToggled(object sender, RoutedEventArgs e)
    {
        if (updatingSelection) return;
        RefreshSelectedBar();
    }

    private void ToggleVisibleClick(object sender, RoutedEventArgs e)
    {
        if (visibleItems.Length == 0) return;
        var target = !visibleItems.All(i => i.IsSelected);
        updatingSelection = true;
        try
        {
            foreach (var item in visibleItems) item.IsSelected = target;
        }
        finally { updatingSelection = false; }
        RefreshSelectedBar();
    }

    private void RemoveSelectedChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SkillItem item }) return;
        item.IsSelected = false;
        RefreshSelectedBar();
    }

    private void ClearAllSelectedClick(object sender, RoutedEventArgs e)
    {
        updatingSelection = true;
        try
        {
            foreach (var item in items) item.IsSelected = false;
        }
        finally { updatingSelection = false; }
        RefreshSelectedBar();
    }

    private void ChangeFolderClick(object sender, RoutedEventArgs e)
    {
        if (changeFolderCallback?.Invoke() is not { } updated) return;
        var prev = items.Where(i => i.IsSelected).Select(i => i.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        LoadCatalog(updated, prev);
    }

    private void ReloadClick(object sender, RoutedEventArgs e)
    {
        if (reloadCallback?.Invoke() is not { } updated) return;
        var prev = items.Where(i => i.IsSelected).Select(i => i.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        LoadCatalog(updated, prev);
    }

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        ApplyToAll = false;
        DialogResult = true;
    }

    private void ApplyAllClick(object sender, RoutedEventArgs e)
    {
        ApplyToAll = true;
        DialogResult = true;
    }
}

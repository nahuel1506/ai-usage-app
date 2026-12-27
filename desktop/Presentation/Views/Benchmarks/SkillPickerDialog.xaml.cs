using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class SkillPickerDialog : Window
{
    private sealed class SkillItem(SkillOption skill, bool selected, Action changed) : INotifyPropertyChanged
    {
        public SkillOption Skill { get; } = skill;
        public bool IsSelected
        {
            get => selected;
            set
            {
                if (selected == value) return;
                Update(value);
                changed();
            }
        }

        // Group selection refreshes the totals once after all checkboxes have changed.
        internal void Update(bool value)
        {
            selected = value;
            PropertyChanged?.Invoke(this, new(nameof(IsSelected)));
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class SkillGroup(string name, SkillItem[] entries) : INotifyPropertyChanged
    {
        public string Name { get; } = name;
        public SkillItem[] Entries { get; } = entries;
        public string CountText => $"{Entries.Count(i => i.IsSelected)} de {Entries.Length}";
        public string Action => Entries.All(i => i.IsSelected) ? "Quitar grupo" : "Usar grupo";
        public string ActionName => $"{Action} {Name}";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new(string.Empty));
    }

    private readonly Func<SkillOption[]?>? changeFolderCallback;
    private readonly Func<SkillOption[]?>? reloadCallback;
    private readonly HashSet<string>[] existingSets;
    private readonly bool canCompare;
    private readonly int? runs;
    private SkillItem[] items = [];
    private SkillItem[] visibleItems = [];
    private SkillGroup[] groups = [];

    internal bool ApplyToAll { get; private set; }
    internal bool Compare => CompareCheck.IsEnabled && CompareCheck.IsChecked == true;
    internal SkillOption[] SelectedSkills => items.Where(i => i.IsSelected).Select(i => i.Skill).ToArray();

    internal SkillPickerDialog(
        string title,
        IReadOnlyList<SkillOption> available,
        IEnumerable<string> selectedPaths,
        bool allowApplyAll = false,
        Func<SkillOption[]?>? onChangeFolder = null,
        Func<SkillOption[]?>? onReload = null,
        string[][]? existingSets = null,
        bool? compare = null,
        bool canCompare = true,
        int? runs = null)
    {
        InitializeComponent();
        Title = DialogTitle.Text = title;
        this.canCompare = compare.HasValue && canCompare;
        this.runs = runs;
        this.existingSets = (existingSets ?? []).Select(paths => paths.ToHashSet(StringComparer.OrdinalIgnoreCase)).ToArray();
        changeFolderCallback = onChangeFolder;
        reloadCallback = onReload;
        ApplyAllButton.Visibility = allowApplyAll ? Visibility.Visible : Visibility.Collapsed;
        ChangeFolderButton.Visibility = onChangeFolder != null ? Visibility.Visible : Visibility.Collapsed;
        ReloadButton.Visibility = onReload != null ? Visibility.Visible : Visibility.Collapsed;
        ComparisonSection.Visibility = compare.HasValue ? Visibility.Visible : Visibility.Collapsed;
        LoadCatalog(available, selectedPaths);
        CompareCheck.IsChecked = compare == true && CompareCheck.IsEnabled;
        Loaded += (_, _) =>
        {
            if (SearchBox.IsVisible) SearchBox.Focus();
            else SkillsGrid.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
    }

    internal static string[]? PickVariant(Window? owner, string model, SkillOption[] catalog, string[][] existingSets)
    {
        var picker = new SkillPickerDialog($"Otra combinación para {model}", catalog, [], existingSets: existingSets);
        if (owner != null) picker.Owner = owner;
        return picker.ShowDialog() == true ? picker.SelectedSkills.Select(s => s.FilePath).ToArray() : null;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (Owner is not { IsVisible: true } owner || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target)
            return;

        var surface = owner.Content as FrameworkElement ?? owner;
        var origin = target.TransformFromDevice.Transform(surface.PointToScreen(new Point()));
        Left = origin.X;
        Top = origin.Y;
        Width = surface.ActualWidth;
        Height = surface.ActualHeight;
        Backdrop.SetResourceReference(Panel.BackgroundProperty, "ModalBackdrop");
    }

    private void DismissOutside(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Backdrop) DialogResult = false;
    }

    private void LoadCatalog(IReadOnlyList<SkillOption> available, IEnumerable<string> paths)
    {
        var selected = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        items = available.DistinctBy(s => s.FilePath, StringComparer.OrdinalIgnoreCase)
            .Select(s => new SkillItem(s, selected.Contains(s.FilePath), RefreshSelection)).ToArray();
        bool folderTools = changeFolderCallback != null || reloadCallback != null;
        Card.MaxHeight = items.Length > 8 ? 640 : 534 + (folderTools ? 44 : 0);
        RefreshFilteredGrid();
    }

    private void RefreshFilteredGrid()
    {
        var query = SearchBox.Text.Trim();
        var filtering = query.Length != 0;
        SearchTools.Visibility = items.Length > 8 || filtering || changeFolderCallback != null || reloadCallback != null
            ? Visibility.Visible : Visibility.Collapsed;
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchButton.Visibility = ToggleVisibleButton.Visibility = filtering ? Visibility.Visible : Visibility.Collapsed;
        visibleItems = items.Where(i => !filtering ||
                i.Skill.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Skill.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Skill.SourceLabel.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        groups = visibleItems.GroupBy(i => i.Skill.Group, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SkillGroup(g.Key, g.ToArray())).ToArray();
        SkillsGrid.ItemsSource = groups;
        EmptyStateText.Visibility = groups.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateText.Text = items.Length == 0 ? "No se encontraron skills." : "No hay skills que coincidan con tu búsqueda.";
        ListScroll.ScrollToTop();
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        foreach (var group in groups) group.Refresh();
        ToggleVisibleButton.IsEnabled = visibleItems.Length > 0;
        ToggleVisibleButton.Content = visibleItems.Length > 0 && visibleItems.All(i => i.IsSelected) ? "Quitar visibles" : "Marcar visibles";

        var selected = SelectedSkills;
        int count = selected.Length;
        bool repeated = existingSets.Any(set => set.SetEquals(selected.Select(s => s.FilePath)));
        RepeatedHint.Visibility = repeated ? Visibility.Visible : Visibility.Collapsed;
        ApplyButton.IsEnabled = ApplyAllButton.IsEnabled = !repeated;
        ClearAllSelectedButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CompareCheck.IsEnabled = canCompare && count > 0;
        if (!CompareCheck.IsEnabled) CompareCheck.IsChecked = false;
        ComparisonHint.Text = !canCompare ? "Elegí menos niveles para comparar sin superar el límite de copias."
            : count == 0 ? "Sin selección, todas las corridas se hacen sin skills."
            : Compare ? "Cada configuración se prueba una vez con skills y otra sin ellas."
            : "Las mismas skills se aplican a todas las configuraciones.";
        SelectionCount.Text = count == 1 ? "1 skill" : $"{count} skills";
        if (runs is { } baseline)
        {
            int total = baseline * (Compare ? 2 : 1);
            SelectionCount.Text += total == 1 ? " · 1 corrida" : $" · {total} corridas";
        }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => RefreshFilteredGrid();

    private void ClearSearchClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void SelectionChanged(object sender, RoutedEventArgs e) => RefreshSelection();

    private void ToggleGroup(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SkillGroup group }) SetSelection(group.Entries);
    }

    private void ToggleVisibleClick(object sender, RoutedEventArgs e) => SetSelection(visibleItems);

    private void ClearAllSelectedClick(object sender, RoutedEventArgs e) => SetSelection(items, clear: true);

    private void SetSelection(SkillItem[] entries, bool clear = false)
    {
        bool target = !clear && !entries.All(i => i.IsSelected);
        foreach (var entry in entries)
            if (entry.IsSelected != target) entry.Update(target);
        RefreshSelection();
    }

    private void ChangeFolderClick(object sender, RoutedEventArgs e) => UpdateCatalog(changeFolderCallback);
    private void ReloadClick(object sender, RoutedEventArgs e) => UpdateCatalog(reloadCallback);

    private void UpdateCatalog(Func<SkillOption[]?>? refresh)
    {
        if (refresh?.Invoke() is { } updated) LoadCatalog(updated, SelectedSkills.Select(s => s.FilePath));
    }

    private void ApplyClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void ApplyAllClick(object sender, RoutedEventArgs e)
    {
        ApplyToAll = true;
        DialogResult = true;
    }
}

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class SkillPickerDialog : Window
{
    private sealed class SkillItem(SkillOption skill, SkillCategory category, bool selected, Action changed) : INotifyPropertyChanged
    {
        public SkillOption Skill { get; } = skill;
        public SkillCategory Category { get; } = category;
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
    private SkillItem[] items = [];
    private SkillItem[] visibleItems = [];
    private SkillGroup[] groups = [];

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
        Title = DialogTitle.Text = title;
        this.existingSets = (existingSets ?? []).Select(paths => paths.ToHashSet(StringComparer.OrdinalIgnoreCase)).ToArray();
        changeFolderCallback = onChangeFolder;
        reloadCallback = onReload;
        ApplyAllButton.Visibility = allowApplyAll ? Visibility.Visible : Visibility.Collapsed;
        ChangeFolderButton.Visibility = onChangeFolder != null ? Visibility.Visible : Visibility.Collapsed;
        ReloadButton.Visibility = onReload != null ? Visibility.Visible : Visibility.Collapsed;
        LoadCatalog(available, selectedPaths);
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
        items = SkillCategory.From(available.DistinctBy(s => s.FilePath, StringComparer.OrdinalIgnoreCase))
            .SelectMany(category => category.Skills.Select(skill =>
                new SkillItem(skill, category, selected.Contains(skill.FilePath), RefreshSelection))).ToArray();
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
        visibleItems = items.Where(i => !filtering || i.Category.Matches(i.Skill, query)).ToArray();
        groups = visibleItems.GroupBy(i => i.Category)
            .Select(g => new SkillGroup(g.Key.Label, g.ToArray())).ToArray();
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
        var conflict = SkillCategory.Conflict(selected);
        RepeatedHint.Text = conflict != null ? $"Elegí una sola versión de «{conflict}»."
            : "Esta combinación ya existe. Elegí otras skills.";
        RepeatedHint.Visibility = repeated || conflict != null ? Visibility.Visible : Visibility.Collapsed;
        ApplyButton.IsEnabled = ApplyAllButton.IsEnabled = !repeated && conflict == null;
        ClearAllSelectedButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectionCount.Text = count == 1 ? "1 skill" : $"{count} skills";
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => RefreshFilteredGrid();

    private void ClearSearchClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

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

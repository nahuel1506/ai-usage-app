using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class SkillPicker : UserControl
{
    private sealed record SkillGroup(string Title, SkillCheckItem[] Items, Visibility ExclusiveAction);
    private SkillCheckItem[] items = [];
    private SkillCheckItem[] visible = [];

    public SkillPicker()
    {
        InitializeComponent();
        RefreshSelection();
    }

    public event RoutedEventHandler? Changed;

    internal SkillCheckItem[] ItemsSource
    {
        get => items;
        set
        {
            items = value;
            RefreshSelection();
        }
    }

    internal void RefreshSelection()
    {
        var query = Search.Text.Trim();
        bool Matches(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        var filtered = query.Length != 0 || OnlySelected.IsChecked == true;
        visible = items.Where(i => (OnlySelected.IsChecked != true || i.IsSelected)
            && (Matches(i.PillLabel) || Matches(i.Group) || Matches(i.Skill.SourceLabel))).ToArray();
        var groups = visible.GroupBy(i => i.Group, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var exclusive = !filtered && groups.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        Groups.ItemsSource = groups.Select(g => new SkillGroup($"{g.Key}  ·  {g.Count()}",
            g.OrderBy(i => i.PillLabel, StringComparer.CurrentCultureIgnoreCase).ToArray(), exclusive)).ToArray();
        Placeholder.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = items.Length == 0 ? "No se encontraron skills." : query.Length > 0
            ? "No hay coincidencias con estos filtros." : "Todavía no elegiste ninguna skill.";
        UpdateActions();
    }

    private void UpdateActions()
    {
        OnlySelected.Content = $"Solo elegidas ({items.Count(i => i.IsSelected)})";
        SelectVisible.IsEnabled = visible.Any(i => !i.IsSelected);
        ClearVisible.IsEnabled = visible.Any(i => i.IsSelected);
    }

    private void FitColumns(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ((UniformGrid)sender).Columns = Math.Clamp((int)(e.NewSize.Width / 222), 1, 6);
    }

    private void Filter(object sender, RoutedEventArgs e)
    {
        if (Groups is null) return;
        RefreshSelection();
        Viewport.ScrollToTop();
    }

    private void ResetSearch(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        Search.Focus();
    }

    private void ToggleItem(object sender, RoutedEventArgs e)
    {
        if (OnlySelected.IsChecked == true) RefreshSelection();
        else UpdateActions();
        Changed?.Invoke(this, e);
    }

    private void SetVisible(object sender, RoutedEventArgs e)
    {
        foreach (var item in visible) item.IsSelected = sender == SelectVisible;
        ToggleItem(sender, e);
    }

    private void SelectGroup(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SkillGroup group }) return;
        var selected = group.Items.ToHashSet();
        foreach (var item in items) item.IsSelected = selected.Contains(item);
        ToggleItem(sender, e);
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabSelectionDialog
{
    private const int SmallSkillCatalog = 12;

    // Keep every level in the same grid so the checkboxes stay aligned when columns scroll.
    private sealed record SkillRow(string Label, string Hint, bool Missing, SkillCell[] Cells, SkillRow? Parent, int Count)
    {
        public bool IsGroup => Count > 0;
        public bool IsSource => Parent == null;
        public bool Expanded { get; set; } = true;
        internal bool Visible => Parent == null || Parent.Expanded && Parent.Visible;
    }

    private void ToggleSkillGroup(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SkillRow row }) return;
        row.Expanded = !row.Expanded;
        ((ListCollectionView)Matrix.ItemsSource).Refresh();
    }

    private void SetSkillRows(SkillOption[] available, Selection[] columns, Selection[] all, Action refresh)
    {
        var categories = SkillCategory.From(available).ToArray();
        var ambiguous = available.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = all.SelectMany(c => c.Paths)
            .Except(available.Select(s => s.FilePath), StringComparer.OrdinalIgnoreCase).ToArray();
        void Changed()
        {
            foreach (SkillRow row in Matrix.Items)
                foreach (var cell in row.Cells) cell.Refresh();
            refresh();
        }

        SkillRow Row(string label, string hint, string[] paths, SkillRow? parent, bool group, bool unavailable = false)
        {
            var title = group ? hint : ambiguous.Contains(label) ? $"{label} · {parent?.Hint}" : label;
            string Name(string target) => $"{title} · {target}" + (group ? " (grupo)" : "");
            var cells = new List<SkillCell> { new(Name("Todos"), paths, unavailable, all, Changed) };
            cells.AddRange(columns.Select(c => new SkillCell(Name(c.Name), paths, unavailable, [c], Changed)));
            return new(label, hint, unavailable, [.. cells], parent, group ? paths.Length : 0);
        }

        ListCollectionView Rows(string query)
        {
            var rows = new List<SkillRow>();
            var absent = missing.Where(path => path.Contains(query, StringComparison.OrdinalIgnoreCase)
                || "No disponibles".Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (absent.Length > 0)
            {
                var header = Row("No disponibles", "No disponibles", absent, null, true, true);
                rows.Add(header);
                foreach (var path in absent)
                    rows.Add(Row($"{LabJournalItem.SkillLabel(path)} (no disponible)", path, [path], header, false, true));
            }

            var matches = categories.Select(c => c with { Skills = c.Skills.Where(s => c.Matches(s, query)).ToArray() })
                .Where(c => c.Skills.Length > 0);
            foreach (var source in matches.GroupBy(c => c.Source))
            {
                var paths = source.SelectMany(c => c.Skills).Select(s => s.FilePath).ToArray();
                var root = Row(source.Key, source.Key, paths, null, true);
                rows.Add(root);
                foreach (var category in source)
                {
                    var members = category.Skills.Select(s => s.FilePath).ToArray();
                    var group = Row(category.Name, category.Label, members, root, true);
                    group.Expanded = query.Length > 0 || categories.Length == 1 ||
                        available.Length <= SmallSkillCatalog || group.Cells[0].Value != false;
                    rows.Add(group);
                    foreach (var skill in category.Skills)
                        rows.Add(Row(skill.Name, skill.DetailHint, [skill.FilePath], group, false));
                }
            }
            return new ListCollectionView(rows) { Filter = item => ((SkillRow)item).Visible };
        }

        var unfiltered = Rows("");
        var description = Description.Text;
        filter = query =>
        {
            var view = query.Length == 0 ? unfiltered : Rows(query);
            Description.Text = query.Length == 0 ? description : "Al marcar un grupo, solo se incluyen las skills que coinciden con tu búsqueda.";
            Matrix.ItemsSource = view;
            Matrix.Visibility = view.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
            Empty.Visibility = view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
            Empty.Text = unfiltered.IsEmpty ? "No se encontraron skills." : "No hay skills que coincidan con tu búsqueda.";
            if (!view.IsEmpty) Matrix.ScrollIntoView(view.GetItemAt(0));
        };
        filter("");
    }
}

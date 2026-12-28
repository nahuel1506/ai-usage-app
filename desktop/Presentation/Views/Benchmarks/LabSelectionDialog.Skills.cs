using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabSelectionDialog
{
    private sealed class Selection(string name, string[] paths)
    {
        internal string Name { get; } = name;
        internal List<string> Paths { get; } = [.. paths];
        internal bool Removed { get; set; }
        internal bool Has(string path) => Paths.Contains(path, StringComparer.OrdinalIgnoreCase);
        internal void Set(string path, bool value)
        {
            if (!value) Paths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            else if (!Has(path)) Paths.Add(path);
        }
    }

    // A normal model is one column for all levels. Old projects can contain distinct variants
    // of the same level; expose those as separate columns until the user explicitly removes them.
    private sealed class SkillProfile(LabModelCard card, LabModelLevel[] levels, string name)
    {
        internal LabModelCard Card => card;
        internal LabModelLevel[] Levels => levels;
        internal bool Compared => levels[0].Compared;
        internal Selection[] Columns { get; } = BuildColumns(name, levels[0].Selections);

        private static Selection[] BuildColumns(string name, string[][] sets)
        {
            return sets.Select((paths, index) => new Selection(sets.Length > 1 ? $"{name} · {index + 1}" : name, paths)).ToArray();
        }

        internal string[][] Selected(bool? compare)
        {
            var sets = Columns.Where(c => !c.Removed).Select(c => c.Paths.ToArray()).ToArray();
            if (sets.Length != 1 || sets[0].Length == 0 || !(compare ?? Compared)) return sets;
            return Compared && levels[0].Sets[0].Length > 0 ? [sets[0], []] : [[], sets[0]];
        }

        internal static IEnumerable<SkillProfile> For(LabModelCard card, string name)
        {
            var levels = card.EditableLevels;
            if (levels.All(l => LabModelCard.SameSets(l.Sets, levels[0].Sets)))
                return [new(card, card.Levels, name)];
            return levels.Select(l => new SkillProfile(card, [l], $"{name} · {l.Label}"));
        }
    }

    private sealed class SkillCell(string name, string[] paths, bool missing, Selection[] targets, Action changed)
        : INotifyPropertyChanged
    {
        public string Name => name;
        public bool? Value
        {
            get
            {
                bool? state = null;
                foreach (var target in targets)
                {
                    if (target.Removed) continue;
                    foreach (var path in paths)
                    {
                        var selected = target.Has(path);
                        if (state.HasValue && state != selected) return null;
                        state = selected;
                    }
                }
                return state ?? false;
            }
            set
            {
                var current = Value;
                if (value == null || value == current) return;
                // WPF toggles an indeterminate checkbox to false. Complete a partial group first.
                var selected = !missing && (current == null || value.Value);
                foreach (var selection in targets.Where(s => !s.Removed))
                    foreach (var path in paths) selection.Set(path, selected);
                changed();
            }
        }
        public bool Enabled => !missing || Value != false;
        internal void Refresh() => PropertyChanged?.Invoke(this, new(string.Empty));
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    internal static void PickSkills(Button anchor, IReadOnlyList<LabModelCard> cards, LabModelCard? focused,
        SkillOption[] available, string[] commonSkills, Action<string[], Action> apply,
        int? runsPerLevel = null)
    {
        var profiles = cards.SelectMany(card => SkillProfile.For(card,
            cards.Any(other => other != card && other.Label.Equals(card.Label, StringComparison.OrdinalIgnoreCase))
                ? $"{card.Label} · {card.Provider}" : card.Label)).ToArray();
        var columns = profiles.SelectMany(p => p.Columns).ToArray();
        Selection[] all = columns.Length == 0 ? [new("Todos", commonSkills)] : columns;
        var custom = profiles.Length != cards.Count || profiles.Any(p => p.Columns.Length > 1);
        var dialog = new LabSelectionDialog(anchor, "Skills por modelo",
            custom ? "Marcá grupos o skills por variante. «Todos» aplica la selección a todas las columnas."
                   : "Marcá grupos o skills por modelo. «Todos» aplica la selección a todos los modelos y esfuerzos.",
            "Buscar skill, grupo u origen");
        dialog.Glyph.Data = (System.Windows.Media.Geometry)dialog.FindResource("IconBoltGeo");
        dialog.ModelScroll.Visibility = Visibility.Collapsed;
        dialog.ApplyButton.Content = "Listo";
        var catalog = available.DistinctBy(s => s.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(s => s.FilePath, StringComparer.OrdinalIgnoreCase);
        var previousCount = cards.Sum(c => c.Count);
        var compare = dialog.CompareCheck;
        compare.Visibility = custom || cards.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        compare.IsChecked = profiles.Any(p => p.Compared) ? profiles.All(p => p.Compared) ? true : null : false;
        if (compare.IsChecked == null) compare.Content = "Probar también sin skills (algunos modelos)";
        bool? Comparison() => custom ? null : compare.IsChecked;
        string[] Common() => LabModelCard.Intersection(all.Where(c => !c.Removed).Select(c => c.Paths.ToArray()));
        void Refresh()
        {
            var common = Common().Length;
            var count = profiles.Sum(p => p.Levels.Count(l => l.Selected) * p.Selected(Comparison()).Length);
            var exceeded = runsPerLevel == null && count > LabEditorController.MaxProposals && count > previousCount;
            var conflict = all.Where(c => !c.Removed)
                .Select(c => (c.Name, Skill: SkillCategory.Conflict(c.Paths.Where(catalog.ContainsKey).Select(path => catalog[path]))))
                .FirstOrDefault(pair => pair.Skill != null);
            dialog.ApplyButton.IsEnabled = !exceeded && conflict.Skill == null;
            compare.IsEnabled = all.Any(c => c.Paths.Count > 0) || compare.IsChecked == true;
            dialog.Status.Text = exceeded ? $"El proyecto admite hasta {LabEditorController.MaxProposals} ejecuciones."
                : conflict.Skill != null ? $"Elegí una sola versión de «{conflict.Skill}» para {conflict.Name}."
                : common switch { 0 => "Sin skills comunes", 1 => "1 skill común", _ => $"{common} skills comunes" };
            if (dialog.ApplyButton.IsEnabled && count > 0 && runsPerLevel != 0)
                dialog.Status.Text += $" · {BenchmarkGuideSummary.RunsLabel(count * (runsPerLevel ?? 1))}";
            dialog.Status.SetResourceReference(TextBlock.ForegroundProperty, dialog.ApplyButton.IsEnabled ? "TextMuted" : "AccentDanger");
        }
        compare.Click += (_, _) =>
        {
            compare.Content = "Probar también sin skills";
            Refresh();
        };
        dialog.AddSkillColumn("Todos", null, focused == null, null);
        foreach (var profile in profiles)
        {
            foreach (var column in profile.Columns)
            {
                dialog.AddSkillColumn(column.Name, profile.Card, focused == profile.Card,
                    profile.Columns.Length > 1 ? () =>
                    {
                        if (profile.Columns.Count(c => !c.Removed) < 2) return false;
                        column.Removed = true;
                        foreach (SkillRow row in dialog.Matrix.Items) row.Cells[0].Refresh();
                        Refresh();
                        return true;
                    } : null);
            }
        }
        dialog.Matrix.FrozenColumnCount = 1;
        dialog.SetSkillRows(catalog.Values.ToArray(), columns, all, Refresh);
        dialog.ApplyButton.Click += (_, _) =>
        {
            if (!dialog.ApplyButton.IsEnabled || dialog.layer.CurrentContent != dialog) return;
            dialog.layer.Close();
            apply(Common(), () =>
            {
                foreach (var profile in profiles)
                {
                    var sets = profile.Selected(Comparison());
                    foreach (var level in profile.Levels) level.Sets = sets;
                }
                foreach (var card in cards.Where(c => !c.Empty))
                {
                    var defaults = LabModelCard.SharedSets(card.EditableLevels);
                    foreach (var level in card.Levels.Where(l => !l.Selected)) level.Sets = defaults;
                }
            });
        };
        Refresh();
        dialog.layer.Open(anchor, dialog.Title.Text, Math.Clamp(332 + columns.Length * 100, 700, 1010), dialog,
            height: catalog.Count > SmallSkillCatalog ? 660 : null);
    }

    private void AddSkillColumn(string name, LabModelCard? card, bool focused, Func<bool>? remove)
    {
        var index = Matrix.Columns.Count - 1;
        var header = new StackPanel { VerticalAlignment = VerticalAlignment.Center, ToolTip = name };
        if (card == null) header.Children.Add(Ui.Icon("IconLayersGeo", "AccentPurple", 16, new Thickness(0, 0, 0, 3)));
        else
        {
            var logo = new Image { Width = 17, Height = 17, Margin = new Thickness(0, 0, 0, 3) };
            Ui.SetBrandMarkKey(logo, card.IconKey);
            header.Children.Add(logo);
        }
        var label = new TextBlock { Text = name, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (focused) label.SetResourceReference(TextBlock.ForegroundProperty, "AccentPrimary");
        header.Children.Add(label);
        var element = new Style(typeof(CheckBox), (Style)FindResource("SkillCheck"));
        element.Setters.Add(new Setter(IsEnabledProperty, new Binding($"Cells[{index}].Enabled")));
        element.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding($"Cells[{index}].Name")));
        var column = new DataGridCheckBoxColumn
        {
            Header = header, ElementStyle = element, Width = card == null ? new(64) : new(1, DataGridLengthUnitType.Star),
            MinWidth = card == null ? 46 : 74, Binding = new Binding($"Cells[{index}].Value")
                { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }
        };
        if (focused)
        {
            column.CellStyle = new Style(typeof(DataGridCell), (Style)FindResource(typeof(DataGridCell)));
            column.CellStyle.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("BgSurfaceAlt")));
            column.HeaderStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader), Matrix.ColumnHeaderStyle);
            column.HeaderStyle.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("BgSurfaceAlt")));
        }
        if (remove != null)
        {
            var action = new Button { Content = "×", Style = Ui.FindStyle("TextAction"), Padding = new Thickness(4, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            AutomationProperties.SetName(action, $"Quitar variante {name}");
            action.Click += (_, _) => { if (remove()) column.Visibility = Visibility.Collapsed; };
            column.Header = new Grid { Children = { header, action } };
        }
        Matrix.Columns.Add(column);
    }
}

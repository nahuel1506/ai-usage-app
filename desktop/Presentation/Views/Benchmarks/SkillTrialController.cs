using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

// This sheet only builds a selection. Library owns final validation, scheduling and execution.
internal sealed class SkillTrialController
{
    private readonly SkillTrialView view;
    private readonly bool chooseSkill;
    internal sealed record Selection(string TaskId, BenchmarkChoice[] Choices, int Rounds);
    private sealed record Test(TaskTemplate Task)
    {
        public string Id => Task.Id;
        public string Label => GuideTask.Describe(Task).Name;
    }
    private sealed record Source(SkillOption Skill)
    {
        public string Label => Skill.Group + " · #" + Skill.ContentHash[..Math.Min(8, Skill.ContentHash.Length)].ToLowerInvariant();
    }
    private readonly List<(CheckBox Check, ComboBox Efforts)> models = [];
    private Selection? selection;
    internal event Action<Selection>? Prepared;

    internal SkillTrialController(SkillTrialView view, string name, bool chooseSkill)
    {
        this.view = view;
        this.chooseSkill = chooseSkill;
        view.NameLabel.Text = name;
        view.Apply.Click += (_, _) => { if (selection != null) Prepared?.Invoke(selection); };
        view.Minus.Click += (_, _) => Step(-1);
        view.Plus.Click += (_, _) => Step(1);
    }

    internal void Populate(IEnumerable<TaskTemplate> catalog, VersusOption[] options, SkillOption[] skills,
        BenchmarkRun? previous, string? taskId = null)
    {
        var installed = skills.ToLookup(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var preferred = view.NameLabel.Text;
        if (installed.Count == 0 || !chooseSkill && !installed.Contains(preferred))
        {
            Unavailable("No se encontró esta skill en las carpetas de Biblioteca. Revisá la instalación o elegí la carpeta en Benchmarks.");
            return;
        }
        var choices = LabModelChoice.Catalog(options);
        var tests = catalog.Where(t => t.CanRunIsolated && !t.IsCustom && options.Any(o => t.Supports(o.Provider)))
            .OrderBy(t => GeneralRanking.CoreTasks.Contains(t.Id) ? 0 : t.DifficultyRank)
            .Select(t => new Test(t)).ToArray();
        if (choices.Length == 0 || tests.Length == 0)
        {
            Unavailable("No hay modelos y pruebas compatibles. Revisá los agentes y el catálogo de Benchmarks.");
            return;
        }
        void SelectVersion(string? name)
        {
            var sources = installed[name ?? ""].DistinctBy(s => s.ContentHash, StringComparer.OrdinalIgnoreCase)
                .Select(s => new Source(s)).ToArray();
            view.Origins.ItemsSource = sources;
            view.Origins.SelectedIndex = sources.Length == 1 ? 0 : -1;
            view.SourceRow.Visibility = sources.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (chooseSkill)
        {
            var names = installed.Select(group => group.Key).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            view.SkillPicker.ItemsSource = names;
            view.SkillPicker.SelectedItem = names.FirstOrDefault(name => name.Equals(preferred, StringComparison.OrdinalIgnoreCase));
            view.SkillPicker.SelectionChanged += (_, _) =>
            {
                SelectVersion(view.SkillPicker.SelectedItem as string);
                Refresh();
            };
        }
        SelectVersion(preferred);
        view.Tests.ItemsSource = tests;
        view.Tests.SelectedItem = tests.FirstOrDefault(t => t.Id == (previous?.Task ?? taskId)) ??
            tests.FirstOrDefault(t => t.Id == GeneralRanking.CoreTasks[0]) ?? tests[0];
        var prior = previous == null ? null : options.FirstOrDefault(o =>
            previous.Attempt.IsProvider(o.Provider) && previous.Protocol?.Variant == o.VariantId &&
            NormalizeEffortKey(previous.Attempt.Effort) == o.EffortRaw);
        var initial = choices.FirstOrDefault(m => prior != null && m.Options.Contains(prior)) ??
            choices.FirstOrDefault(m => !m.Default.PriceOnly) ?? choices[0];
        foreach (var model in choices)
            AddModel(model, model == initial, prior != null && model.Options.Contains(prior) ? prior : model.Default);
        view.Rounds.TextChanged += (_, _) => Refresh();
        view.Origins.SelectionChanged += (_, _) => Refresh();
        view.Tests.SelectionChanged += (_, _) => Refresh();
        view.Form.Visibility = Visibility.Visible;
        Refresh();
    }

    private void AddModel(LabModelChoice model, bool selected, VersusOption initial)
    {
        var provider = initial.Provider.DisplayName();
        var caption = new WrapPanel { Children =
        {
            new ModelMetadata { Model = model.Label, IsEmphasized = true },
            RankingTable.Text("  ·  " + provider + (initial.PriceOnly ? " · Acceso sin confirmar" : ""), 12, "TextMuted")
        }};
        var check = new CheckBox { Content = caption, VerticalAlignment = VerticalAlignment.Center, IsChecked = selected };
        AutomationProperties.SetName(check, provider + " · " + model.Label);
        var efforts = new ComboBox { ItemsSource = model.Options, DisplayMemberPath = nameof(VersusOption.EffortLabel),
            Width = 136, SelectedItem = initial };
        AutomationProperties.SetName(efforts, "Esfuerzo de " + model.Label + " · " + provider);
        var empty = RankingTable.Text("—", 13, "TextMuted");
        empty.HorizontalAlignment = HorizontalAlignment.Right;
        var cell = new Grid { Children = { empty, efforts }, Margin = new(8, 0, 0, 0), MinHeight = 33 };
        DockPanel.SetDock(cell, Dock.Right);
        var row = new Border { Child = new DockPanel { Children = { cell, check } },
            BorderThickness = new(0, 1, 0, 0), Padding = new(0, 6, 0, 6) };
        row.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        view.Models.Children.Add(row);
        models.Add((check, efforts));
        void ShowEffort(bool show)
        {
            empty.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            efforts.Visibility = show ? Visibility.Visible : Visibility.Hidden;
        }
        ShowEffort(selected);
        check.Checked += (_, _) => { ShowEffort(true); Refresh(); };
        check.Unchecked += (_, _) => { ShowEffort(false); Refresh(); };
        efforts.SelectionChanged += (_, _) => Refresh();
    }

    private void Step(int step)
    {
        BenchmarkRounds.TryParse(view.Rounds.Text, out var rounds);
        view.Rounds.Text = BenchmarkRounds.Step(rounds, step).ToString(CultureInfo.InvariantCulture);
    }

    internal void Unavailable(string message)
    {
        selection = null;
        view.Apply.IsEnabled = false;
        view.Count.Text = "";
        view.Note.Text = message;
    }

    private void Refresh()
    {
        var selected = models.Where(m => m.Check.IsChecked == true).Select(m => m.Efforts.SelectedItem).OfType<VersusOption>().ToArray();
        var valid = BenchmarkRounds.TryParse(view.Rounds.Text, out var rounds);
        view.Minus.IsEnabled = rounds > 1;
        view.Plus.IsEnabled = rounds < int.MaxValue;
        var source = (view.Origins.SelectedItem as Source)?.Skill;
        view.OriginPath.Text = source?.FilePath ?? "Hay varias versiones instaladas. Elegí cuál probar.";
        var task = (view.Tests.SelectedItem as Test)?.Task;
        var invalid = task == null ? null : selected.FirstOrDefault(o => !task.Supports(o.Provider));
        if (!valid) Unavailable(BenchmarkRounds.InvalidMessage);
        else if (chooseSkill && view.SkillPicker.SelectedIndex < 0) Unavailable("Elegí una skill para comparar la misma prueba con y sin ella.");
        else if (source == null) Unavailable("Elegí una versión de la skill.");
        else if (task == null) Unavailable("Elegí una prueba.");
        else if (selected.Length == 0) Unavailable("Seleccioná al menos un modelo.");
        else if (invalid != null) Unavailable($"Esta prueba no admite {invalid.Provider.DisplayName()}. Elegí otra prueba o modelo.");
        else
        {
            selection = new(task.Id, selected.Select(o => new BenchmarkChoice(o, [source.FilePath], Compare: true)).ToArray(), rounds);
            view.Count.Text = BenchmarkGuideSummary.RunsLabel(2L * selected.Length * rounds);
            view.Note.Text = $"{CountLabel(selected.Length, "modelo")} × 2 variantes × {CountLabel(rounds, "ronda")}";
            view.Apply.IsEnabled = true;
        }
    }
}

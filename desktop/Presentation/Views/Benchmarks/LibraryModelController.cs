using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

// The library schedules ordered slots, whereas the cards group levels by model.
// Preserve slot order, including separate skill variants created in the advanced editor.
internal sealed class LibraryModelController
{
    private readonly BenchmarkConfigurations view;
    private readonly Expander variants;
    private LabModelChoice[] catalog = [];
    private VersusOption[] available = [];
    private Dictionary<string, LabModelChoice> byOption = new(StringComparer.OrdinalIgnoreCase);
    private BenchmarkChoice[] choices = [];
    private int maximum;
    private bool locked = true;
    private string[] commonSkills = [];
    private bool compare;
    private string LimitHint => $"La biblioteca admite hasta {maximum} configuraciones.";
    private int Remaining => maximum - choices.Length;

    internal event Action<BenchmarkChoice[]>? Changed;
    internal Func<int> RunsPerLevel { get; set; } = () => 0;
    internal Func<SkillOption[]> LoadSkills { get; set; } = () => [];

    internal LibraryModelController(BenchmarkConfigurations view, Expander variants)
    {
        this.view = view;
        this.variants = variants;
        view.PickModels += PickModels;
        view.PickSkills += PickSkills;
        view.ToggleLevel += ToggleLevel;
        view.RemoveModel += Remove;
    }

    internal void Update(VersusOption[] options, BenchmarkChoice[] selected, int limit, bool locked)
    {
        var changed = !available.SequenceEqual(options);
        if (!changed && this.locked == locked && maximum == limit && choices.Length == selected.Length &&
            choices.Zip(selected).All(p => p.First.Option == p.Second.Option && p.First.Compare == p.Second.Compare &&
                p.First.Skills.SequenceEqual(p.Second.Skills, StringComparer.OrdinalIgnoreCase))) return;
        if (changed)
        {
            available = options;
            catalog = LabModelChoice.Catalog(options);
            byOption = catalog.SelectMany(m => m.Options.Select(o => (o.Key, Model: m)))
                .ToDictionary(pair => pair.Key, pair => pair.Model, StringComparer.OrdinalIgnoreCase);
        }
        this.locked = locked;
        maximum = limit;
        choices = selected;
        Refresh();
    }

    private void Refresh()
    {
        var cards = view.Cards;
        var groups = choices.Where(c => byOption.ContainsKey(c.Option.Key))
            .GroupBy(c => byOption[c.Option.Key]).ToArray();
        foreach (var card in cards.ToArray())
            if (!catalog.Contains(card.Model) || (!card.Empty && !groups.Any(g => g.Key == card.Model)))
                cards.Remove(card);
        foreach (var group in groups)
        {
            var model = group.Key;
            var runs = BenchmarkChoice.ForProject(group.ToArray());
            var selected = runs.Select(c => LabModelChoice.Candidate(c.Option, c.Skills)).ToArray();
            var existing = cards.FirstOrDefault(c => c.Model == model);
            if (existing == null) cards.Add(new(model, selected));
            else existing.Restore(selected);
        }
        var active = cards.SelectMany(c => c.Active).ToArray();
        if (active.Length > 0)
        {
            commonSkills = LabModelCard.Intersection(active.SelectMany(l => l.Selections));
            compare = active.All(l => l.Compared);
        }
        else if (cards.Count == 0)
        {
            commonSkills = [];
            compare = false;
        }
        var skills = cards.Any(c => c.EditableLevels.Any(l => l.Sets.Any(set => set.Length > 0))) ? LoadSkills() : [];
        view.RefreshCards(skills, Remaining, LimitHint, compareInOneSlot: true);
        view.RefreshActions(catalog, Remaining, commonSkills.Length, !locked && catalog.Length > 0);
        if (cards.Count == 0) view.SkillsButton.IsEnabled = false;
    }

    private void ToggleLevel(LabModelLevel level, bool selected)
    {
        if (locked || level.Option is not { } option || selected == level.Selected) return;
        // Keep an unchecked card visible so the last effort can be reselected using the keyboard.
        level.Selected = selected;
        if (!selected)
        {
            Submit(choices.Where(c => c.Option.Key != option.Key).ToArray());
            return;
        }
        var additions = BenchmarkChoice.ForLibrary(level.Sets.Select(paths => new BenchmarkChoice(option, paths)).ToArray());
        Submit([.. choices, .. additions]);
    }

    private void Remove(LabModelCard card)
    {
        if (locked) return;
        view.Cards.Remove(card);
        Submit(choices.Where(c => !card.Model.Options.Contains(c.Option)).ToArray());
    }

    private void PickModels(Button anchor, LabModelCard? current)
    {
        if (locked) return;
        var revision = choices;
        LabSelectionDialog.PickModels(anchor, catalog, view.Cards, current, view.Samples, Remaining, LimitHint, picked =>
        {
            if (locked || revision != choices) return;
            if (current == null)
            {
                Submit([.. choices, .. picked.Select(m => new BenchmarkChoice(m.Default, commonSkills, compare))]);
                return;
            }
            var model = picked.Single();
            if (current.Model == model || !view.Cards.Contains(current)) return;
            var next = current.Replace(model);
            view.Cards[view.Cards.IndexOf(current)] = next;
            var changed = new List<BenchmarkChoice>();
            foreach (var choice in choices)
            {
                if (!current.Model.Options.Contains(choice.Option)) changed.Add(choice);
                else if (model.Options.FirstOrDefault(o => o.EffortRaw == choice.Option.EffortRaw) is { } match)
                    changed.Add(choice with { Option = match });
            }
            Submit(changed.ToArray());
        });
    }

    private void PickSkills(Button anchor, LabModelCard? focused)
    {
        if (locked) return;
        // Multiple slots for a single effort can each have their own comparison baseline.
        // Only the per-slot editor can represent them without merging distinct runs.
        if (choices.GroupBy(c => c.Option.Key).Any(g => g.Count() > 1))
        {
            variants.IsExpanded = true;
            variants.BringIntoView();
            return;
        }
        var revision = choices;
        LabSelectionDialog.PickSkills(anchor, view.Cards, focused, LoadSkills(), commonSkills, (selection, apply) =>
        {
            if (locked || revision != choices) return;
            apply();
            commonSkills = selection;
            var updates = view.Cards.SelectMany(c => c.Active).ToDictionary(l => l.Option!.Key);
            Submit(choices.Select(c => updates.TryGetValue(c.Option.Key, out var level)
                ? new BenchmarkChoice(c.Option, level.Selections.Single(), level.Compared) : c).ToArray());
        }, RunsPerLevel());
    }

    private void Submit(BenchmarkChoice[] updated)
    {
        var previous = choices;
        if (updated.Length <= maximum || updated.Length < previous.Length) Changed?.Invoke(updated);
        if (previous == choices) Refresh();
    }
}

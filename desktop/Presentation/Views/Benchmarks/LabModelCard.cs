using System.ComponentModel;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

// The catalog's display model groups efforts. Antigravity may have a distinct CLI id for each.
internal sealed record LabModelChoice(string Provider, string Label, VersusOption[] Options)
{
    internal ProviderKind? Kind => ProviderKindExtensions.TryParseName(Provider, out var kind) ? kind : null;
    internal string Pool => Options.FirstOrDefault()?.QuotaPool ?? ProviderKindExtensions.UnknownPool;
    internal VersusOption Default => Options.FirstOrDefault(o => o.EffortRaw == "high")
        ?? Options.FirstOrDefault(o => o.EffortRaw == "medium") ?? Options[0];
    internal static LabModelChoice[] Catalog(VersusOption[] options) => options
        .Where(o => !string.IsNullOrWhiteSpace(o.VariantId))
        .DistinctBy(o => (o.Provider, o.VariantId, o.EffortRaw))
        .GroupBy(o => (o.Provider, o.Model.ToUpperInvariant()))
        .Select(group => new LabModelChoice(group.Key.Provider.CliName(), group.First().Model,
            group.DistinctBy(o => Formatters.NormalizeEffortKey(o.EffortRaw))
                .OrderBy(o => Formatters.EffortRank(o.EffortRaw)).ToArray()))
        .ToArray();

    internal static LabCandidate Candidate(VersusOption option, string[] skills) =>
        new(option.Provider.CliName(), option.VariantId!, option.EffortRaw, option.QuotaPool, skills);
}

internal sealed class LabModelLevel(LabCandidate original, VersusOption? option, bool selected, string[][] sets)
    : INotifyPropertyChanged
{
    public VersusOption? Option => option;
    public string Label => option?.EffortLabel ?? $"{Formatters.EffortLabel(original.Effort)} (no disponible)";
    public bool Selected { get; internal set; } = selected;
    public bool CanToggle { get; private set; }
    public string? Hint { get; private set; }
    public string AccessibleName => option == null ? $"{original.Model} · {Label}" :
        $"{option.Provider.DisplayName()} · {option.Model} · {Label}";
    internal string Effort => original.Effort;
    // More than one set comes from a comparison or a saved project with custom variants.
    internal string[][] Sets { get; set; } = sets;
    // Baselines are runs, but the skills matrix counts each compared selection once.
    internal bool Compared => Sets.Length == 2 && Sets.Count(paths => paths.Length == 0) == 1;
    internal string[][] Selections => Compared ? [Sets.Single(paths => paths.Length > 0)] : Sets;
    internal IEnumerable<LabCandidate> Candidates => Sets.Select(paths => option == null
        ? original with { Skills = paths } : LabModelChoice.Candidate(option, [.. paths]));

    internal void Refresh(int remaining, string limitHint, bool compareInOneSlot)
    {
        var cost = compareInOneSlot && Compared ? 1 : Sets.Length;
        CanToggle = Selected || option != null && cost <= remaining;
        Hint = !CanToggle && Option != null ? limitHint : null;
        PropertyChanged?.Invoke(this, new(string.Empty));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class LabModelCard : INotifyPropertyChanged
{
    internal LabModelChoice Model { get; }
    public string Label => Model.Label;
    public string Provider => Model.Kind?.DisplayName() ?? Model.Provider;
    public string? IconKey => Model.Kind is { } kind ? Ui.ModelMarkKey(Label, kind) : null;
    public string ModelName => $"Cambiar modelo · {Label}";
    public string RemoveName => $"Quitar {Label}";
    public string SkillsName => $"Skills de {Label} · {SkillsCaption}";
    public LabModelLevel[] Levels { get; }
    public LabQuotaMeter[] Quota { get; private set; } = [];
    public string QuotaCaption => Quota.Length > 0 ? "Disponible" : "Sin lectura de cuota";
    public string SkillsCaption { get; private set; } = "";
    public string SkillsHint { get; private set; } = "";
    internal IEnumerable<LabModelLevel> Active => Levels.Where(l => l.Selected);
    internal int Count => Active.Sum(l => l.Sets.Length);
    public string CountLabel => Empty ? "Elegí un nivel" : BenchmarkGuideSummary.RunsLabel(Count);
    public bool Empty => Count == 0;
    internal LabModelLevel[] EditableLevels => Empty ? Levels : Active.ToArray();

    internal LabModelCard(LabModelChoice model, LabCandidate[] restored, bool enabled = true)
    {
        Model = model;
        var groups = restored.GroupBy(c => (c.Model, c.Effort)).ToArray();
        var levels = new List<LabModelLevel>();
        foreach (var group in groups)
        {
            var option = model.Options.FirstOrDefault(o => o.VariantId == group.Key.Model && o.EffortRaw == group.Key.Effort);
            var sets = group.Select(c => (c.Skills ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()).ToArray();
            levels.Add(new(group.First(), option, enabled, sets));
        }
        var defaults = SharedSets(levels);
        foreach (var option in model.Options.Where(o => !levels.Any(l => l.Option == o)))
            levels.Add(new(LabModelChoice.Candidate(option, []), option, false, defaults));
        Levels = levels.OrderBy(l => Formatters.EffortRank(l.Effort)).ToArray();
    }

    // Update an existing card in place to preserve keyboard focus as the library recalculates its plan.
    internal void Restore(LabCandidate[] selected)
    {
        var byLevel = selected.ToLookup(c => (c.Model, c.Effort));
        foreach (var level in Levels)
        {
            var matches = byLevel[(level.Option!.VariantId!, level.Effort)].ToArray();
            level.Selected = matches.Length > 0;
            if (level.Selected) level.Sets = matches.Select(c => c.Skills ?? []).ToArray();
        }
        var defaults = SharedSets(EditableLevels);
        foreach (var level in Levels.Where(l => !l.Selected)) level.Sets = defaults;
    }

    internal static bool SameSets(string[][] left, string[][] right) =>
        left.Length == right.Length && left.Zip(right).All(pair =>
            pair.First.SequenceEqual(pair.Second, StringComparer.OrdinalIgnoreCase));

    internal static string[][] SharedSets(IReadOnlyList<LabModelLevel> levels)
    {
        var first = levels[0].Sets;
        return levels.All(l => SameSets(first, l.Sets)) ? first : [Intersection(levels.SelectMany(l => l.Sets))];
    }

    internal static string[] Intersection(IEnumerable<string[]> sets) =>
        sets.Aggregate((left, right) => left.Intersect(right, StringComparer.OrdinalIgnoreCase).ToArray());

    internal bool Compatible(LabModelChoice next)
    {
        // Replacing an ordinary model carries its skills over even if the new model has no matching level.
        var levels = EditableLevels;
        return levels.All(l => SameSets(l.Sets, levels[0].Sets)) ||
            levels.All(l => next.Options.Any(o => o.EffortRaw == l.Effort));
    }

    internal LabModelCard Replace(LabModelChoice next)
    {
        var kept = Active.SelectMany(l => next.Options.Where(o => o.EffortRaw == l.Effort)
            .SelectMany(o => l.Sets.Select(paths => LabModelChoice.Candidate(o, paths)))).ToArray();
        return kept.Length > 0 ? new(next, kept) : new(next,
            SharedSets(EditableLevels).Select(paths => LabModelChoice.Candidate(next.Default, paths)).ToArray(), false);
    }

    internal void Refresh(SkillOption[] skills, int remaining, string limitHint, bool compareInOneSlot)
    {
        foreach (var level in Levels) level.Refresh(remaining, limitHint, compareInOneSlot);
        var editable = EditableLevels;
        var sets = editable.SelectMany(l => l.Selections).ToArray();
        var names = sets.SelectMany(paths => paths).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => skills.FirstOrDefault(s => string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase))?.Name
                ?? $"{LabJournalItem.SkillLabel(path)} (no disponible)").ToArray();
        SkillsCaption = editable.All(l => l.Compared) ? "Con y sin skills"
            : editable.Any(l => l.Compared) || sets.Any(paths => !paths.SequenceEqual(sets[0], StringComparer.OrdinalIgnoreCase)) ? "Skills por variante"
            : names.Length switch { 0 => "Sin skills", 1 => names[0], _ => $"{names.Length} skills" };
        SkillsHint = names.Length > 0 ? string.Join(Environment.NewLine, names) : "Elegir skills para este modelo";
        PropertyChanged?.Invoke(this, new(string.Empty));
    }

    internal void SetQuota(QuotaSample? sample)
    {
        var meters = LabQuotaMeter.Read(sample, Model.Pool);
        if (Quota.SequenceEqual(meters)) return;
        Quota = meters;
        PropertyChanged?.Invoke(this, new(nameof(Quota)));
        PropertyChanged?.Invoke(this, new(nameof(QuotaCaption)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed record LabQuotaMeter(string Label, double Left)
{
    public string Percent => Formatters.Percent(Left);
    public string Hint => $"{Label} · {Percent} disponible";

    internal static LabQuotaMeter[] Read(QuotaSample? sample, string pool)
    {
        if (sample == null) return [];
        var meters = new List<LabQuotaMeter>();
        var group = sample.Provider == ProviderKind.Antigravity ? pool : null;
        var now = DateTimeOffset.Now;
        if (sample.Left(300, group, now) is { } shortTerm) meters.Add(new("5 h", shortTerm));
        if (sample.Left(10080, group, now) is { } weekly) meters.Add(new("Semanal", weekly));
        return meters.ToArray();
    }
}

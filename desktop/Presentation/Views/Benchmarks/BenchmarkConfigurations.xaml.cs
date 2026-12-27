using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record BenchmarkChoice(VersusOption Option, string[] Skills, bool Compare = false);

public partial class BenchmarkConfigurations : UserControl
{
    private readonly BenchmarkSkillsPanel skills = new();
    private BenchmarkChoice[] choices = [];
    private VersusOption[] available = [];
    private string[]? commonSkills = [];
    private bool project;
    private int maximum;

    // Both hosts place this control below the task or project on the right.
    public FrameworkElement SkillsPanel => skills;
    internal Button ChooseSkills => skills.ChooseSkills;
    internal bool Comparing { get; private set; }
    internal event Action<BenchmarkChoice[]>? Changed;
    internal Func<string[], bool, bool, (string[] Paths, bool Compare)?>? PickSkills { get; set; }

    public BenchmarkConfigurations()
    {
        InitializeComponent();
        IsEnabledChanged += (_, _) => UpdateSkills();
        ChooseSkills.Click += EditSkills;
    }

    internal void Update(VersusOption[] options, BenchmarkChoice[] selected, int limit, bool copies, bool locked)
    {
        choices = selected;
        maximum = limit;
        project = copies;
        IsEnabled = !locked;
        if (!available.SequenceEqual(options))
        {
            available = options;
            BuildModels();
        }
        Refresh();
    }

    // Library comparisons occupy one slot. A project needs a separate copy for each variant.
    internal static BenchmarkChoice[] ForProject(BenchmarkChoice[] entries)
    {
        var result = new List<BenchmarkChoice>();
        foreach (var entry in entries)
        {
            if (entry.Compare && entry.Skills.Length > 0) result.Add(new(entry.Option, []));
            result.Add(entry with { Compare = false });
        }
        return result.ToArray();
    }

    internal static BenchmarkChoice[] ForLibrary(BenchmarkChoice[] entries)
    {
        var result = new List<BenchmarkChoice>();
        foreach (var group in entries.GroupBy(c => c.Option.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() == 2 && !group.Any(c => c.Compare) && group.Count(c => c.Skills.Length == 0) == 1)
                result.Add(group.Single(c => c.Skills.Length > 0) with { Compare = true });
            else
                result.AddRange(group);
        }
        return result.ToArray();
    }

    private void Refresh()
    {
        var normalized = ForLibrary(choices);
        var keys = normalized.Select(c => c.Option.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var first = normalized.FirstOrDefault();
        bool custom = normalized.Length != keys.Count;
        if (first != null)
        {
            var paths = first.Skills.ToHashSet(StringComparer.OrdinalIgnoreCase);
            custom |= normalized.Any(c => c.Compare != first.Compare || !paths.SetEquals(c.Skills));
        }
        commonSkills = custom ? null : first?.Skills ?? [];
        Comparing = !custom && first?.Compare == true;
        RefreshLevels(keys, choices.Length + (project && Comparing ? 2 : 1) <= maximum);
        UpdateSkills();
    }

    private void UpdateSkills() => skills.Update(commonSkills, Comparing, IsEnabled && choices.Length > 0);

    private void ToggleLevel(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: VersusOption option, IsEnabled: true } level) return;
        // Restoring a draft also raises Checked and Unchecked. Only forward user changes.
        bool SameLevel(BenchmarkChoice c) => c.Option.Key.Equals(option.Key, StringComparison.OrdinalIgnoreCase);
        if (level.IsChecked == choices.Any(SameLevel)) return;
        var updated = choices.Where(c => !SameLevel(c)).ToList();
        if (level.IsChecked == true)
        {
            BenchmarkChoice addition = new(option, commonSkills ?? [], Comparing);
            if (project) updated.AddRange(ForProject([addition]));
            else updated.Add(addition);
        }
        Submit(updated.ToArray());
    }

    private void EditSkills(object sender, RoutedEventArgs e)
    {
        if (commonSkills == null || !IsEnabled || !ChooseSkills.IsEnabled) return;
        var distinct = choices.DistinctBy(c => c.Option.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        bool canCompare = !project || distinct.Length * 2 <= maximum;
        if (PickSkills?.Invoke(commonSkills, Comparing, canCompare) is not { } picked) return;
        bool compare = picked.Compare && picked.Paths.Length > 0;
        if (compare && !canCompare) return;
        var updated = distinct.Select(c => new BenchmarkChoice(c.Option, picked.Paths, compare)).ToArray();
        Submit(project ? ForProject(updated) : updated);
    }

    private void Submit(BenchmarkChoice[] updated)
    {
        // A selection brought over from the library may need several removals to fit.
        var previous = choices;
        if (updated.Length <= maximum || updated.Length < previous.Length) Changed?.Invoke(updated);
        if (ReferenceEquals(choices, previous)) Refresh(); // Restore controls if the host rejected the change.
    }
}

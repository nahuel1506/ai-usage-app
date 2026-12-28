using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Views.Benchmarks;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab;

public partial class MainWindow
{
    private sealed class VersusSlotState
    {
        public string? OptionKey { get; set; }
        public List<string> SkillPaths { get; } = [];
        public bool CompareAB { get; set; }
        public SkillMode SkillMode => SkillPaths.Count == 0 ? SkillMode.Without
            : CompareAB ? SkillMode.Compare : SkillMode.With;

        public string CanonicalSkillKey() => SkillPaths.Count == 0
            ? ""
            : string.Join("|", SkillPaths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));

        public void SetSkills(IEnumerable<string> paths, bool? compareAB = null)
        {
            SkillPaths.Clear();
            foreach (var p in paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
                SkillPaths.Add(p);
            if (SkillPaths.Count == 0) CompareAB = false;
            else if (compareAB.HasValue) CompareAB = compareAB.Value;
        }
    }

    private sealed record VersusProviderChoice(ProviderKind Provider, string Label, string IconKey);
    private sealed record VersusModelChoice(string Model, string Label, string IconKey);

    private readonly List<VersusSlotState> versusSlots = [];
    private readonly Dictionary<ProviderKind, BenchmarkModelOption[]> versusLiveCatalogs = [];
    private VersusOption[] versusOptions = [];
    private VersusOption[] renderedPickerOptions = [];
    private string[] renderedPickerSignatures = [];
    private bool pickersWereLocked;
    private bool pickersWereLoading;
    private bool IsVersusVisible => BenchmarksPanel.RunningTab;

    private bool AnySlotUsesSkills => versusSlots.Any(s => s.SkillPaths.Count > 0);

    private (VersusSlotState Slot, VersusOption Option)[] ConfiguredVersusSlotEntries()
    {
        var list = new List<(VersusSlotState, VersusOption)>();
        foreach (var slot in versusSlots)
        {
            var opt = versusOptions.FirstOrDefault(option =>
                option.VariantId is not null && CanRunProvider(option.Provider)
                && option.Key.Equals(slot.OptionKey, StringComparison.OrdinalIgnoreCase));
            if (opt is not null) list.Add((slot, opt));
        }
        return [.. list];
    }

    private void SelectBenchmarkTab(object sender, SelectionChangedEventArgs e)
    {
        if (MountedBenchmarks is not { } view || !ReferenceEquals(e.OriginalSource, view.BenchmarksTabControl)) return;
        if (!view.BmRunTab.IsSelected)
        {
            preparedExperiment = null;
            pendingProjectChoices = null;
        }
        UpdateBenchmarkBadge();
        if (!IsLoaded || activePage != "benchmarks") return;
        RenderBenchmarkWorkspace();
        _ = Dispatcher.InvokeAsync(RedrawActiveCharts, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private string[] resultBatchIds = [];

    private VersusOption? NextContender(VersusOption[] options)
    {
        var used = versusSlots.Where(s => s.SkillMode != SkillMode.With)
            .Select(s => s.OptionKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var models = options.Where(o => versusSlots.Any(s => o.Key == s.OptionKey))
            .Select(o => (o.Provider, o.Model)).ToHashSet();
        return options.Where(o => !used.Contains(o.Key))
            .OrderBy(o => o.PriceOnly)
            .ThenBy(o => models.Contains((o.Provider, o.Model)))
            .ThenBy(o => versusSlots.Any(s => s.OptionKey == o.Key))
            .FirstOrDefault();
    }

    private VersusOption? NextEffort(VersusSlotState source, VersusOption[] options)
    {
        var active = options.FirstOrDefault(o => o.Key == source.OptionKey);
        if (active is null) return null;
        return options.FirstOrDefault(o => o.Provider == active.Provider && o.Model == active.Model &&
            o.EffortRaw != active.EffortRaw && !versusSlots.Any(s => s.OptionKey == o.Key));
    }

    private VersusOption[] RunnableOptions() => versusOptions
        .Where(o => o.VariantId is not null && CanRunProvider(o.Provider)).ToArray();

    private void AddVersusContender(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || versusSlots.Count >= VersusEngine.SlotLetters.Length) return;
        if (NextContender(RunnableOptions()) is not { } next) return;
        versusSlots.Add(new VersusSlotState { OptionKey = next.Key });
        CommitModelSelection();
    }

    private void AddEffortVariant(int index)
    {
        if (benchmarkSuiteRunning || versusSlots.Count >= VersusEngine.SlotLetters.Length) return;
        if (index < 0 || index >= versusSlots.Count) return;
        var src = versusSlots[index];
        var clone = new VersusSlotState();
        if (NextEffort(src, RunnableOptions()) is { } effort)
        {
            clone.OptionKey = effort.Key;
            clone.SetSkills(src.SkillPaths, src.CompareAB);
        }
        else
        {
            var active = versusOptions.FirstOrDefault(o => o.Key == src.OptionKey);
            if (active == null) return;
            var existing = versusSlots.Where(s => s.OptionKey == src.OptionKey).ToArray();
            var sets = existing.Select(s => s.SkillPaths.ToArray()).ToList();
            if (existing.Any(s => s.CompareAB)) sets.Add([]);
            var paths = SkillPickerDialog.PickVariant(this, active.Model, AvailableBenchmarkSkills().Values.ToArray(), sets.ToArray());
            if (paths == null) return;
            clone.OptionKey = src.OptionKey;
            clone.SetSkills(paths);
        }
        versusSlots.Insert(index + 1, clone);
        CommitModelSelection();
    }

    private VersusOption[] BaseEffortOptions()
    {
        var first = versusSlots.FirstOrDefault()?.OptionKey;
        var main = versusOptions.FirstOrDefault(o => o.Key == first && o.VariantId is not null && CanRunProvider(o.Provider));
        if (main is null) return [];
        return versusOptions
            .Where(o => o.Provider == main.Provider && o.VariantId is not null &&
                o.FamilyKey.Equals(main.FamilyKey, StringComparison.OrdinalIgnoreCase) &&
                o.Model.Equals(main.Model, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => o.Key == main.Key)
            .DistinctBy(o => o.EffortRaw, StringComparer.OrdinalIgnoreCase)
            .Take(VersusEngine.SlotLetters.Length).ToArray();
    }

    private void SweepBaseModelEfforts(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || LoadingVersusCatalogs) return;
        var sameModelEfforts = BaseEffortOptions();
        if (sameModelEfforts.Length <= 1) return;
        var baseSkills = versusSlots.Count > 0 ? versusSlots[0].SkillPaths.ToArray() : [];
        var baseCompare = versusSlots.Count > 0 && versusSlots[0].CompareAB;
        versusSlots.Clear();
        foreach (var opt in sameModelEfforts)
        {
            var next = new VersusSlotState { OptionKey = opt.Key };
            next.SetSkills(baseSkills, baseCompare);
            versusSlots.Add(next);
        }
        CommitModelSelection();
    }

    private void ResetVersusSlots(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || versusSlots.Count <= 1) return;
        var first = versusSlots[0];
        versusSlots.Clear();
        versusSlots.Add(first);
        CommitModelSelection();
    }

    private bool CanRunProvider(ProviderKind kind) =>
        providers[kind] is { Detected: true, ReaderAvailable: true };

    private void RenderVersus()
    {
        if (RunUi.VersusPickersGrid is null || !IsVersusVisible) return;
        _ = EnsureVersusCatalogsAsync();

        // RenderBenchmarks ya obtuvo una instantánea local al entrar o cambiar el historial.
        var runs = estimateHistory;
        var analyticsMap = AnalyticsByProvider();
        versusOptions = VersusEngine.CollectOptions(analyticsMap, runs, versusLiveCatalogs);
        var available = RunnableOptions();
        if (!LoadingVersusCatalogs)
        {
            TryRestoreSavedVersusSlots(available);
            RestoreProjectChoices(available);
            ApplyPreparedExperiment(available);
        }
        var hint = RunUi.Configurations.CatalogHint;
        hint.Text = LoadingVersusCatalogs ? "" : available.Length == 0
            ? (catalogNotice.Length == 0 ? "No hay modelos disponibles. Revisá la conexión de tus agentes y actualizá el catálogo." : catalogNotice)
            : versusSlots.Any(s => !available.Any(o => o.Key.Equals(s.OptionKey, StringComparison.OrdinalIgnoreCase)))
                ? "Falta un modelo de tu selección. Actualizá el catálogo o elegí una configuración disponible."
                : catalogNotice;
        hint.Visibility = VisibleWhen(hint.Text.Length > 0);
        RenderVersusContenderPickers(available);
        UpdateBenchmarkControls();
    }
}

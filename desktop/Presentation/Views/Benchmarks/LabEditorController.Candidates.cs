using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record LabProviderChoice(ProviderKind Provider, string Label, string IconKey, LabModelChoice[] Models);
internal sealed record LabModelChoice(ProviderKind Provider, string Label, string IconKey, VersusOption[] Efforts, VersusOption Default);

internal sealed record LabAssignedSkill(string FilePath, SkillOption? Option)
{
    private string Label => Option?.Name ?? $"{FilePath} (no disponible)";
    public string Caption => $"{Label} ×";
    public string RemoveLabel => $"Quitar skill {Label}";
    public string Hint => Option?.DetailHint ?? FilePath;
}

internal sealed class LabParticipant : INotifyPropertyChanged
{
    private readonly SkillOption[] available;
    private readonly Action changed;
    private readonly LabCandidate original;
    private LabProviderChoice? selectedProvider;
    private LabModelChoice? selected;
    private VersusOption? effort;
    private string slotLetter = "A";
    private bool canCopyFromFirst;
    private bool canDuplicate = true;

    internal LabParticipant(LabProviderChoice[] providers, SkillOption[] available, LabCandidate candidate, Action changed)
    {
        Providers = providers;
        this.available = available;
        this.changed = changed;
        original = candidate;
        bool Matches(VersusOption o) => ProviderTag(o) == candidate.Provider && o.VariantId == candidate.Model && o.EffortRaw == candidate.Effort;
        selectedProvider = providers.FirstOrDefault(p => p.Models.Any(m => m.Efforts.Any(Matches))) ?? providers.FirstOrDefault();
        selected = selectedProvider?.Models.FirstOrDefault(m => m.Efforts.Any(Matches));
        effort = selected?.Efforts.FirstOrDefault(Matches);
        foreach (var path in (candidate.Skills ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
            AssignedSkills.Add(new(path, available.FirstOrDefault(s => string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase))));
        AssignedSkills.CollectionChanged += (_, _) =>
        {
            PropertyChanged?.Invoke(this, new(nameof(HasSkills)));
            PropertyChanged?.Invoke(this, new(nameof(SkillsButtonCaption)));
            PropertyChanged?.Invoke(this, new(nameof(VisibleSkills)));
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public LabProviderChoice[] Providers { get; }
    public LabModelChoice[] Models => selectedProvider?.Models ?? [];
    public SkillOption[] AvailableSkills => available;
    public ObservableCollection<LabAssignedSkill> AssignedSkills { get; } = [];
    public IEnumerable<LabAssignedSkill> VisibleSkills => AssignedSkills.Take(2);
    public bool HasSkills => AssignedSkills.Count > 0;
    public string SkillsButtonCaption => AssignedSkills.Count == 0
        ? "Elegir skills"
        : $"Skills ({AssignedSkills.Count})";

    public string SlotLetter => slotLetter;
    public bool CanCopyFromFirst => canCopyFromFirst;
    public bool CanDuplicate => canDuplicate;
    public string ProviderAutomationName => $"Proveedor de {slotLetter}";
    public string ModelAutomationName => $"Modelo de {slotLetter}";
    public string EffortAutomationName => $"Esfuerzo de {slotLetter}";
    public string SkillsAutomationName => $"Elegir skills de {slotLetter}";
    public string DuplicateAutomationName => $"Otra variante de {slotLetter}";
    public string RemoveAutomationName => $"Quitar configuración {slotLetter}";

    internal void SetSlotMeta(int index, bool allowCopyFromFirst, bool allowDuplicate)
    {
        var nextLetter = ((char)('A' + index)).ToString();
        var nextCopy = allowCopyFromFirst && index > 0 && AssignedSkills.Count == 0;
        if (slotLetter != nextLetter)
        {
            slotLetter = nextLetter;
            PropertyChanged?.Invoke(this, new(nameof(SlotLetter)));
            PropertyChanged?.Invoke(this, new(nameof(ProviderAutomationName)));
            PropertyChanged?.Invoke(this, new(nameof(ModelAutomationName)));
            PropertyChanged?.Invoke(this, new(nameof(EffortAutomationName)));
            PropertyChanged?.Invoke(this, new(nameof(SkillsAutomationName)));
            PropertyChanged?.Invoke(this, new(nameof(DuplicateAutomationName)));
            PropertyChanged?.Invoke(this, new(nameof(RemoveAutomationName)));
        }
        if (canCopyFromFirst != nextCopy)
        {
            canCopyFromFirst = nextCopy;
            PropertyChanged?.Invoke(this, new(nameof(CanCopyFromFirst)));
        }
        if (canDuplicate != allowDuplicate)
        {
            canDuplicate = allowDuplicate;
            PropertyChanged?.Invoke(this, new(nameof(CanDuplicate)));
        }
    }

    public LabProviderChoice? SelectedProvider
    {
        get => selectedProvider;
        set
        {
            if (selectedProvider == value || value is null) return;
            var priorEffort = Effort?.EffortRaw;
            selectedProvider = value;
            PropertyChanged?.Invoke(this, new(nameof(SelectedProvider)));
            PropertyChanged?.Invoke(this, new(nameof(Models)));
            var nextModel = value.Models.FirstOrDefault(m => m.Efforts.Any(o => o.EffortRaw == priorEffort))
                ?? value.Models.FirstOrDefault();
            selected = nextModel;
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
            PropertyChanged?.Invoke(this, new(nameof(Efforts)));
            effort = Efforts.FirstOrDefault(o => o.EffortRaw == priorEffort) ?? selected?.Default;
            PropertyChanged?.Invoke(this, new(nameof(Effort)));
            changed();
        }
    }

    public VersusOption[] Efforts => selected?.Efforts ?? [];
    public VersusOption? Effort
    {
        get => effort;
        set
        {
            if (effort == value) return;
            effort = value;
            PropertyChanged?.Invoke(this, new(nameof(Effort)));
            changed();
        }
    }

    public LabModelChoice? Selected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            var prior = Effort?.EffortRaw;
            selected = value;
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
            PropertyChanged?.Invoke(this, new(nameof(Efforts)));
            Effort = Efforts.FirstOrDefault(o => o.EffortRaw == prior) ?? selected?.Default;
        }
    }

    private static string ProviderTag(VersusOption option) =>
        option.Provider.CliName();

    internal static LabCandidate CandidateFor(VersusOption option) =>
        new(ProviderTag(option), option.VariantId!, option.EffortRaw, option.QuotaPool);

    internal LabCandidate Candidate => (Effort is { } option ? CandidateFor(option) : original) with
        { Skills = AssignedSkills.Select(s => s.FilePath).ToArray() };

    internal void SetSkills(IEnumerable<SkillOption> chosen)
    {
        AssignedSkills.Clear();
        foreach (var skill in chosen.DistinctBy(s => s.FilePath, StringComparer.OrdinalIgnoreCase))
            AssignedSkills.Add(new(skill.FilePath, skill));
        changed();
    }

    internal void RemoveSkill(LabAssignedSkill skill)
    {
        if (AssignedSkills.Remove(skill)) changed();
    }
}

internal sealed partial class LabEditorController
{
    private const int MaxProposals = 8;
    private readonly ObservableCollection<LabParticipant> participants = [];
    private LabProviderChoice[] providerChoices = [];
    private SkillOption[] skills = [];
    private VersusOption[] options = [];
    private bool loading, initializedRows;
    private int catalogRevision;
    private string? candidateIssue;
    private string? CandidateError => candidateIssue ?? (UseDockerMode && Session && !CodexOnly
        ? "La sesión de Codex requiere propuestas de Codex. Elegí Controlado para mezclar proveedores." : null);

    private async void Reload(object sender, RoutedEventArgs e) => await RefreshCatalog(true);

    private (string[] Paths, bool Compare)? PickComparisonSkills(string[] selected, bool compare, bool canCompare)
    {
        var revision = catalogRevision;
        var dialog = new SkillPickerDialog("Skills", skills, selected, compare: compare, canCompare: canCompare,
            runs: participants.Select(p => p.Effort?.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        if (Window.GetWindow(view) is { } owner) dialog.Owner = owner;
        if (dialog.ShowDialog() != true || revision != catalogRevision || loading || IsRunning) return null;
        return (dialog.SelectedSkills.Select(s => s.FilePath).ToArray(), dialog.Compare);
    }

    private static LabCandidate[] AsCandidates(BenchmarkChoice[] choices) =>
        choices.Select(c => LabParticipant.CandidateFor(c.Option) with { Skills = c.Skills }).ToArray();

    private void UseLibraryChoices(BenchmarkChoice[] choices)
    {
        var candidates = AsCandidates(BenchmarkConfigurations.ForProject(choices));
        if (loading || !ready) pendingCandidates = candidates;
        else RestoreCandidates(candidates);
    }

    internal BenchmarkChoice[]? LibraryChoices() =>
        !ready || loading || pendingCandidates != null || participants.Count > 0 && candidateIssue != null
            ? null : BenchmarkConfigurations.ForLibrary(CurrentChoices());

    private BenchmarkChoice[] CurrentChoices() => participants.Where(p => p.Effort != null)
        .Select(p => new BenchmarkChoice(p.Effort!, p.Candidate.Skills ?? [])).ToArray();

    private void ApplyConfigurations(BenchmarkChoice[] choices)
    {
        if (!ready || loading || IsRunning || choices.Length > MaxProposals && choices.Length >= participants.Count ||
            choices.Any(c => !options.Contains(c.Option))) return;
        RestoreCandidates(AsCandidates(choices));
    }

    private async Task RefreshProjectSkillsAsync(string? projectFolder)
    {
        if (DiscoverProjectSkills is null || loading) return;
        var revision = ++catalogRevision;
        try
        {
            var refreshed = await DiscoverProjectSkills(string.IsNullOrWhiteSpace(projectFolder) ? null : projectFolder.Trim());
            if (revision != catalogRevision ||
                !string.Equals(view.SourceBox.Text.Trim(), (projectFolder ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                return;
            skills = refreshed;
            if (ready && participants.Count > 0)
                RestoreCandidates(participants.Select(p => p.Candidate).ToArray());
        }
        catch { /* non-blocking skill refresh */ }
    }

    private async Task RefreshCatalog(bool reload)
    {
        if (loading || IsRunning) return;
        loading = true;
        view.CatalogHint.Visibility = Visibility.Visible;
        view.CatalogHint.Text = "Buscando modelos disponibles…";
        view.StartButton.IsEnabled = view.SaveButton.IsEnabled = view.ModelsHeading.RefreshButton.IsEnabled = view.AddButton.IsEnabled = false;
        view.Configurations.IsEnabled = view.CandidatesPanel.IsEnabled = view.LoadButton.IsEnabled = false;
        try
        {
            // A provider sign-in or choosing a different folder can finish before the CLI responds.
            (VersusOption[] Options, SkillOption[] Skills, string Notice) catalog;
            while (true)
            {
                var revision = ++catalogRevision;
                var projectFolder = view.SourceBox.Text.Trim();
                catalog = await LoadCatalog(reload, projectFolder.Length > 0 ? projectFolder : null);
                if (revision == catalogRevision &&
                    string.Equals(projectFolder, view.SourceBox.Text.Trim(), StringComparison.OrdinalIgnoreCase)) break;
                reload = false;
            }
            options = catalog.Options;
            providerChoices = options
                .GroupBy(o => o.Provider)
                .OrderBy(g => g.Key switch { ProviderKind.Codex => 0, ProviderKind.ClaudeCode => 1, ProviderKind.Antigravity => 2, _ => 3 })
                .Select(pg =>
                {
                    var providerModels = pg
                        .GroupBy(o => o.Model, StringComparer.OrdinalIgnoreCase)
                        .Select(mg =>
                        {
                            var efforts = mg.OrderBy(o => Formatters.EffortRank(o.EffortRaw)).ToArray();
                            return new LabModelChoice(pg.Key, mg.First().Model, Ui.ModelMarkKey(mg.First().Model, pg.Key), efforts, mg.First());
                        })
                        .ToArray();
                    return new LabProviderChoice(pg.Key, pg.Key.DisplayName(), Ui.ProviderMarkKey(pg.Key), providerModels);
                })
                .ToArray();
            skills = catalog.Skills;
            ready = options.Length > 0;
            view.CandidatesPanel.ItemsSource = participants;
            if (pendingCandidates is { } imported && ready)
            {
                pendingCandidates = null;
                RestoreCandidates(imported);
            }
            else if (!initializedRows && ready)
            {
                AddParticipant();
                if (options.Length > 1) AddParticipant();
            }
            else RestoreCandidates(participants.Select(p => p.Candidate).ToArray());
            initializedRows |= ready;
            view.CatalogHint.Text = !ready && catalog.Notice.Length == 0
                ? "No hay modelos disponibles. Revisá la conexión del proveedor y actualizá los modelos." : catalog.Notice;
            view.CatalogHint.Visibility = view.CatalogHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            ready = false;
            view.CatalogHint.Text = $"No se pudo cargar el catálogo. {ex.Message}";
        }
        finally
        {
            loading = false;
            view.CandidatesPanel.IsEnabled = view.ModelsHeading.RefreshButton.IsEnabled = view.LoadButton.IsEnabled = true;
            UpdateParticipants();
        }
    }

    private void RestoreCandidates(LabCandidate[] candidates)
    {
        participants.Clear();
        foreach (var candidate in candidates) participants.Add(new(providerChoices, skills, candidate, UpdateParticipants));
        UpdateParticipants();
    }

    private void AddCandidate(object sender, RoutedEventArgs e) => AddParticipant();

    private VersusOption? NextParticipant() => options
        .Where(o => !participants.Any(p => p.Effort == o && !p.HasSkills))
        .OrderBy(o => o.PriceOnly)
        .ThenBy(o => participants.Any(p => p.Effort?.Provider == o.Provider && p.Effort.Model == o.Model))
        .ThenBy(o => participants.Any(p => p.Effort == o))
        .FirstOrDefault();

    private void AddParticipant()
    {
        if (participants.Count >= MaxProposals || NextParticipant() is not { } next) return;
        participants.Add(new(providerChoices, skills, LabParticipant.CandidateFor(next), UpdateParticipants));
        UpdateParticipants();
    }

    private VersusOption? NextEffort(LabParticipant row) => row.Efforts.FirstOrDefault(o =>
        o != row.Effort && !participants.Any(p => p.Effort == o && p.AssignedSkills.Select(s => s.FilePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(row.AssignedSkills.Select(s => s.FilePath))));

    private void DuplicateCandidate(object sender, RoutedEventArgs e)
    {
        if (participants.Count >= MaxProposals || sender is not FrameworkElement { DataContext: LabParticipant row }) return;
        var idx = participants.IndexOf(row);
        if (idx < 0 || row.Effort == null) return;
        LabCandidate variant;
        if (NextEffort(row) is { } effort)
            variant = LabParticipant.CandidateFor(effort) with { Skills = row.Candidate.Skills };
        else
        {
            var sets = participants.Where(p => p.Effort == row.Effort).Select(p => p.Candidate.Skills ?? []).ToArray();
            var paths = SkillPickerDialog.PickVariant(Window.GetWindow(view), row.Effort.Model, skills, sets);
            if (paths == null) return;
            variant = row.Candidate with { Skills = paths };
        }
        participants.Insert(idx + 1, new(providerChoices, skills, variant, UpdateParticipants));
        UpdateParticipants();
    }

    private void CopySkillsFromFirst(object sender, RoutedEventArgs e)
    {
        if (participants.Count == 0 || sender is not FrameworkElement { DataContext: LabParticipant row }) return;
        var firstSkills = participants[0].AssignedSkills.Select(s => s.Option).OfType<SkillOption>().ToArray();
        if (firstSkills.Length == 0) return;
        row.SetSkills(firstSkills);
        UpdateParticipants();
    }

    private void RemoveCandidate(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LabParticipant row }) return;
        participants.Remove(row);
        UpdateParticipants();
    }

    private void ApplySkillsToAll(string[] skillPaths)
    {
        var chosen = skillPaths
            .Select(p => skills.FirstOrDefault(s => string.Equals(s.FilePath, p, StringComparison.OrdinalIgnoreCase)))
            .OfType<SkillOption>()
            .ToArray();
        foreach (var participant in participants)
            participant.SetSkills(chosen);
        UpdateParticipants();
    }

    private string? CandidateIssue()
    {
        if (participants.Count == 0) return "Marcá un nivel para elegir un modelo.";
        if (participants.Count > MaxProposals) return $"El proyecto admite hasta {MaxProposals} copias. Quitá una combinación o desactivá la comparación de skills.";
        if (participants.FirstOrDefault(p => p.Effort is null) is { } missing)
            return $"La configuración {missing.SlotLetter} no está disponible. Elegí otro modelo y esfuerzo en las opciones avanzadas.";
        if (participants.Any(p => p.AssignedSkills.Any(s => s.Option is null)))
            return "Hay skills que ya no están disponibles. Quitalas de sus filas o actualizá el catálogo.";
        var candidates = participants.Select(p => p.Candidate).ToArray();
        for (var i = 1; i < candidates.Length; i++)
        {
            var candidate = candidates[i];
            var paths = candidate.Skills!.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (candidates.Take(i).Any(c => c.Provider == candidate.Provider && c.Model == candidate.Model &&
                    c.Effort == candidate.Effort && paths.SetEquals(c.Skills!)))
                return "Hay dos configuraciones idénticas. Cambiá el modelo, el esfuerzo o las skills.";
        }
        return null;
    }

    private void UpdateParticipants()
    {
        var choices = CurrentChoices();
        view.Configurations.Update(options, choices, MaxProposals, copies: true,
            locked: !ready || loading || IsRunning || choices.Length != participants.Count);
        var firstHasSkills = participants.Count > 0 && participants[0].HasSkills;
        var canDup = ready && !loading && participants.Count < MaxProposals;
        for (var i = 0; i < participants.Count; i++)
            participants[i].SetSlotMeta(i, firstHasSkills, canDup && (skills.Length > 0 || NextEffort(participants[i]) is not null));
        candidateIssue = CandidateIssue();
        if (ready && participants.Count > 0 && candidateIssue != null) view.AdvancedConfigurations.IsExpanded = true;
        view.AddButton.IsEnabled = canDup && NextParticipant() is not null;
        view.SaveButton.IsEnabled = ready && !loading && participants.Count is > 0 and <= MaxProposals;
        UpdateSummary();
    }

    private LabCandidate[] ReadCandidates()
    {
        if (CandidateError is { } error) throw new InvalidOperationException(error);
        return participants.Select(p => p.Candidate).ToArray();
    }
}

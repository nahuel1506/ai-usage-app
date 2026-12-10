using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Charts;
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
    public bool IsProject => Option?.SourceLabel.StartsWith("Proyecto", StringComparison.Ordinal) == true;
}

internal sealed class LabParticipant : INotifyPropertyChanged
{
    private static readonly string[] SlotLetters = ["A", "B", "C", "D", "E", "F", "G", "H"];

    private readonly SkillOption[] available;
    private readonly Action changed;
    private readonly LabCandidate original;
    private LabProviderChoice? selectedProvider;
    private LabModelChoice? selected;
    private VersusOption? effort;
    private string slotLetter = "A";
    private string badgeForegroundKey = ChartRenderer.SeriesColorKey(0);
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
        selected = selectedProvider?.Models.FirstOrDefault(m => m.Efforts.Any(Matches)) ?? selectedProvider?.Models.FirstOrDefault();
        effort = selected?.Efforts.FirstOrDefault(Matches) ?? selected?.Default;
        foreach (var path in (candidate.Skills ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
            AssignedSkills.Add(new(path, available.FirstOrDefault(s => string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase))));
        AssignedSkills.CollectionChanged += (_, _) =>
        {
            PropertyChanged?.Invoke(this, new(nameof(HasSkills)));
            PropertyChanged?.Invoke(this, new(nameof(SkillsButtonCaption)));
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public LabProviderChoice[] Providers { get; }
    public LabModelChoice[] Models => selectedProvider?.Models ?? [];
    public SkillOption[] AvailableSkills => available;
    public ObservableCollection<LabAssignedSkill> AssignedSkills { get; } = [];
    public bool HasSkills => AssignedSkills.Count > 0;
    public string SkillsButtonCaption => AssignedSkills.Count == 0
        ? "Elegir skills…"
        : $"Skills ({AssignedSkills.Count})";

    public string SlotLetter => slotLetter;
    public string BadgeForegroundKey => badgeForegroundKey;
    public bool CanCopyFromFirst => canCopyFromFirst;
    public bool CanDuplicate => canDuplicate;
    public string ProviderAutomationName => $"Proveedor de {slotLetter}";
    public string ModelAutomationName => $"Modelo de {slotLetter}";
    public string EffortAutomationName => $"Esfuerzo de {slotLetter}";
    public string SkillsAutomationName => $"Elegir skills de {slotLetter}";
    public string DuplicateAutomationName => $"Duplicar configuración {slotLetter}";
    public string RemoveAutomationName => $"Quitar configuración {slotLetter}";

    internal void SetSlotMeta(int index, bool allowCopyFromFirst, bool allowDuplicate)
    {
        var nextLetter = SlotLetters[Math.Clamp(index, 0, SlotLetters.Length - 1)];
        var nextColor = ChartRenderer.SeriesColorKey(index);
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
        if (badgeForegroundKey != nextColor)
        {
            badgeForegroundKey = nextColor;
            PropertyChanged?.Invoke(this, new(nameof(BadgeForegroundKey)));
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
        option.Provider == ProviderKind.ClaudeCode ? "Claude" : option.Provider.ToString();

    internal static LabCandidate CandidateFor(VersusOption option) =>
        new(ProviderTag(option), option.VariantId!, option.EffortRaw, option.QuotaPool);

    internal LabCandidate Candidate => (Effort is { } option ? CandidateFor(option) : original) with
        { Skills = AssignedSkills.Select(s => s.FilePath).ToArray() };

    internal SkillOption[] FindSkills(string query)
    {
        var selectedPaths = AssignedSkills.Select(s => s.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return available.Where(s => !selectedPaths.Contains(s.FilePath) && (s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            s.Group.Contains(query, StringComparison.OrdinalIgnoreCase) || s.SourceLabel.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    internal void AddSkill(SkillOption skill)
    {
        if (AssignedSkills.Any(s => string.Equals(s.FilePath, skill.FilePath, StringComparison.OrdinalIgnoreCase))) return;
        AssignedSkills.Add(new(skill.FilePath, skill));
        changed();
    }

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
    private string? candidateIssue;
    private string? CandidateError => candidateIssue ?? (UseDockerMode && Session && !CodexOnly
        ? "La sesión de Codex requiere propuestas de Codex. Elegí Controlado para mezclar proveedores." : null);

    private async void Reload(object sender, RoutedEventArgs e) => await RefreshCatalog(true);

    private async Task RefreshProjectSkillsAsync(string? projectFolder)
    {
        if (DiscoverProjectSkills is null || loading) return;
        try
        {
            var refreshed = await DiscoverProjectSkills(string.IsNullOrWhiteSpace(projectFolder) ? null : projectFolder.Trim());
            if (!string.Equals(view.SourceBox.Text.Trim(), (projectFolder ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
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
        view.StartButton.IsEnabled = view.SaveButton.IsEnabled = view.ReloadButton.IsEnabled = view.AddButton.IsEnabled = false;
        view.CandidatesPanel.IsEnabled = view.LoadButton.IsEnabled = false;
        try
        {
            var projectFolder = view.SourceBox.Text.Trim();
            var catalog = await LoadCatalog(reload, projectFolder.Length > 0 ? projectFolder : null);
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
            view.CatalogHint.Text = ready ? "" : "No hay modelos disponibles. Revisá la conexión del proveedor y actualizá los modelos.";
            view.CatalogHint.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            ready = false;
            view.CatalogHint.Text = $"No se pudo cargar el catálogo. {ex.Message}";
        }
        finally
        {
            loading = false;
            view.CandidatesPanel.IsEnabled = view.ReloadButton.IsEnabled = view.LoadButton.IsEnabled = true;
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

    private void AddParticipant()
    {
        if (options.Length == 0 || participants.Count >= MaxProposals) return;
        var next = options.FirstOrDefault(o => participants.All(p => p.Effort?.Provider != o.Provider || p.Effort.Model != o.Model))
            ?? options.FirstOrDefault(o => participants.All(p => p.Effort != o)) ?? options[0];
        participants.Add(new(providerChoices, skills, LabParticipant.CandidateFor(next), UpdateParticipants));
        UpdateParticipants();
    }

    private void DuplicateCandidate(object sender, RoutedEventArgs e)
    {
        if (participants.Count >= MaxProposals || sender is not FrameworkElement { DataContext: LabParticipant row }) return;
        var idx = participants.IndexOf(row);
        if (idx < 0) return;
        participants.Insert(idx + 1, new(providerChoices, skills, row.Candidate, UpdateParticipants));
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
        if (participants.Count is 0 or > MaxProposals) return $"Elegí entre 1 y {MaxProposals} configuraciones.";
        if (participants.Any(p => p.Effort is null)) return "Elegí un modelo y esfuerzo disponibles para cada fila.";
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
        var firstHasSkills = participants.Count > 0 && participants[0].HasSkills;
        var canDup = ready && !loading && participants.Count < MaxProposals;
        for (var i = 0; i < participants.Count; i++)
            participants[i].SetSlotMeta(i, firstHasSkills, canDup);
        view.ModelsCountText.Text = $"{participants.Count} de {MaxProposals}";
        candidateIssue = CandidateIssue();
        view.AddButton.IsEnabled = canDup;
        view.SaveButton.IsEnabled = ready && !loading;
        UpdateSummary();
    }

    private LabCandidate[] ReadCandidates()
    {
        if (CandidateError is { } error) throw new InvalidOperationException(error);
        return participants.Select(p => p.Candidate).ToArray();
    }
}

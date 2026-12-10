using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record LabModelChoice(string Label, VersusOption[] Efforts, VersusOption Default);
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
    private LabModelChoice? selected;
    private VersusOption? effort;

    internal LabParticipant(LabModelChoice[] models, SkillOption[] available, LabCandidate candidate, Action changed)
    {
        Models = models;
        this.available = available;
        this.changed = changed;
        original = candidate;
        bool Matches(VersusOption o) => Provider(o) == candidate.Provider && o.VariantId == candidate.Model && o.EffortRaw == candidate.Effort;
        selected = models.FirstOrDefault(m => m.Efforts.Any(Matches));
        effort = selected?.Efforts.FirstOrDefault(Matches);
        foreach (var path in (candidate.Skills ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
            AssignedSkills.Add(new(path, available.FirstOrDefault(s => string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase))));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public LabModelChoice[] Models { get; }
    public ObservableCollection<LabAssignedSkill> AssignedSkills { get; } = [];
    public VersusOption[] Efforts => selected?.Efforts ?? [];
    public VersusOption? Effort
    {
        get => effort;
        set
        {
            if (effort == value) return;
            effort = value;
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
            PropertyChanged?.Invoke(this, new(nameof(Efforts)));
            Effort = Efforts.FirstOrDefault(o => o.EffortRaw == prior) ?? selected?.Default;
            PropertyChanged?.Invoke(this, new(nameof(Effort)));
        }
    }

    private static string Provider(VersusOption option) =>
        option.Provider == ProviderKind.ClaudeCode ? "Claude" : option.Provider.ToString();

    internal static LabCandidate CandidateFor(VersusOption option) =>
        new(Provider(option), option.VariantId!, option.EffortRaw, option.QuotaPool);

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

    internal void RemoveSkill(LabAssignedSkill skill)
    {
        if (AssignedSkills.Remove(skill)) changed();
    }
}

internal sealed partial class LabEditorController
{
    private const int MaxProposals = 8;
    private readonly ObservableCollection<LabParticipant> participants = [];
    private LabModelChoice[] models = [];
    private SkillOption[] skills = [];
    private VersusOption[] options = [];
    private bool loading, initializedRows;
    private string? candidateIssue;
    private string? CandidateError => candidateIssue ?? (Session && !CodexOnly
        ? "La sesión de Codex requiere propuestas de Codex. Elegí Controlado para mezclar proveedores." : null);

    private async void Reload(object sender, RoutedEventArgs e) => await RefreshCatalog(true);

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
            var catalog = await LoadCatalog(reload);
            options = catalog.Options;
            models = options.GroupBy(o => (o.Provider, o.Model))
                .Select(g => new LabModelChoice($"{g.Key.Provider.DisplayName()} · {g.Key.Model}",
                    g.OrderBy(o => Formatters.EffortRank(o.EffortRaw)).ToArray(), g.First())).ToArray();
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
        foreach (var candidate in candidates) participants.Add(new(models, skills, candidate, UpdateParticipants));
        UpdateParticipants();
    }

    private void AddCandidate(object sender, RoutedEventArgs e) => AddParticipant();

    private void AddParticipant()
    {
        if (options.Length == 0 || participants.Count >= MaxProposals) return;
        var next = options.FirstOrDefault(o => participants.All(p => p.Effort?.Provider != o.Provider || p.Effort.Model != o.Model))
            ?? options.FirstOrDefault(o => participants.All(p => p.Effort != o)) ?? options[0];
        participants.Add(new(models, skills, LabParticipant.CandidateFor(next), UpdateParticipants));
        UpdateParticipants();
    }

    private void RemoveCandidate(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LabParticipant row }) return;
        participants.Remove(row);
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
        candidateIssue = CandidateIssue();
        view.AddButton.IsEnabled = ready && !loading && participants.Count < MaxProposals;
        view.SaveButton.IsEnabled = ready && !loading;
        UpdateSummary();
    }

    private LabCandidate[] ReadCandidates()
    {
        if (!ready || loading) throw new InvalidOperationException("Actualizá los modelos disponibles.");
        if (CandidateError is { } reason) throw new InvalidOperationException(reason);
        return participants.Select(p => p.Candidate).ToArray();
    }
}

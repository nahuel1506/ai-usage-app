using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private sealed record LabModelChoice(string Label, VersusOption[] Efforts);

    private sealed class Participant(LabModelChoice[] models, VersusOption? option, int mode, Action update) : INotifyPropertyChanged
    {
        private LabModelChoice? selected = models.FirstOrDefault(m => option is not null && m.Efforts.Contains(option));
        private int skillMode = mode;

        public event PropertyChangedEventHandler? PropertyChanged;
        public LabModelChoice[] Models => models;
        public VersusOption? Effort
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                update();
            }
        } = option;
        public VersusOption[] Efforts => Selected?.Efforts ?? [];
        public LabModelChoice? Selected
        {
            get => selected;
            set
            {
                if (selected == value) return;
                var previous = Effort?.EffortRaw;
                selected = value;
                PropertyChanged?.Invoke(this, new(nameof(Efforts)));
                Effort = Efforts.FirstOrDefault(o => o.EffortRaw == previous) ?? Efforts.FirstOrDefault();
                PropertyChanged?.Invoke(this, new(nameof(Effort)));
            }
        }

        public int SkillMode
        {
            get => skillMode;
            set
            {
                if (skillMode == value || value < 0) return;
                skillMode = value;
                update();
            }
        }
    }

    private const int MaxProposals = 8;
    private readonly ObservableCollection<Participant> participants = [];
    private LabModelChoice[] models = [];
    private SkillCheckItem[] skills = [];
    private VersusOption[] options = [];
    private bool loading;
    private int CountProposals => participants.Sum(p => p.SkillMode == 2 ? 2 : 1);

    private static string Provider(VersusOption option) =>
        option.Provider == ProviderKind.ClaudeCode ? "Claude" : option.Provider.ToString();

    private async void Reload(object sender, RoutedEventArgs e) => await RefreshCatalog(true);

    private async Task RefreshCatalog(bool reload)
    {
        if (loading || IsRunning) return;
        loading = true;
        view.CatalogHint.Visibility = Visibility.Visible;
        view.CatalogHint.Text = "Buscando modelos disponibles…";
        view.StartButton.IsEnabled = view.SaveButton.IsEnabled = view.ReloadButton.IsEnabled = view.AddButton.IsEnabled = false;
        view.CandidatesPanel.IsEnabled = view.SkillsPanel.IsEnabled = view.LoadButton.IsEnabled = false;
        try
        {
            var catalog = await LoadCatalog(reload);
            options = catalog.Options;
            models = options.GroupBy(o => (o.Provider, o.Model))
                .Select(group => new LabModelChoice($"{group.Key.Provider.DisplayName()} · {group.Key.Model}", [.. group]))
                .ToArray();
            var chosen = skills.Where(s => s.IsSelected).Select(s => s.Skill.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            skills = catalog.Skills.Select(s => new SkillCheckItem(s, chosen.Contains(s.FilePath))).ToArray();
            view.SkillsList.ItemsSource = skills;
            var prior = participants.Select(p => (p.Effort, p.SkillMode)).ToArray();
            participants.Clear();
            view.CandidatesPanel.ItemsSource = participants;
            foreach (var (option, mode) in prior)
                participants.Add(new(models, options.FirstOrDefault(o => o.Key == option?.Key && o.VariantId == option.VariantId), mode, UpdateParticipants));
            if (participants.Count == 0 && options.Length > 0)
            {
                AddParticipant();
                if (options.Length > 1) AddParticipant();
            }
            ready = options.Length > 0;
            view.CatalogHint.Text = ready ? "" : "No hay modelos disponibles. Revisá la conexión del proveedor y actualizá los modelos.";
            view.CatalogHint.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
            if (participants.Any(p => p.Effort is null) || chosen.Count != skills.Count(s => s.IsSelected))
                ShowMessage("Cambió el catálogo. Revisá los modelos y las skills antes de continuar.", true);
        }
        catch (Exception ex)
        {
            ready = false;
            view.CatalogHint.Text = $"No se pudo cargar el catálogo. {ex.Message}";
        }
        finally
        {
            loading = false;
            view.CandidatesPanel.IsEnabled = view.SkillsPanel.IsEnabled = view.ReloadButton.IsEnabled = view.LoadButton.IsEnabled = true;
            UpdateParticipants();
            if (pendingCandidates is { } candidates && ready)
            {
                pendingCandidates = null;
                RestoreCandidates(candidates);
            }
        }
    }

    private void RestoreCandidates(LabCandidate[] candidates)
    {
        var selected = candidates.SelectMany(c => c.Skills ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in skills) item.IsSelected = selected.Contains(item.Skill.FilePath);
        view.SkillsList.RefreshSelection();
        participants.Clear();
        foreach (var c in candidates)
        {
            var option = options.FirstOrDefault(o => Provider(o) == c.Provider && o.VariantId == c.Model && o.EffortRaw == c.Effort);
            participants.Add(new(models, option, c.Skills is { Length: > 0 } ? 1 : 0, UpdateParticipants));
        }
        if (participants.Any(p => p.Effort is null) || selected.Count != skills.Count(s => s.IsSelected))
            ShowMessage("Hay modelos o skills que ya no están disponibles. Revisá los competidores antes de ejecutar.", true);
        UpdateParticipants();
    }

    private void AddCandidate(object sender, RoutedEventArgs e) => AddParticipant();

    private void AddParticipant()
    {
        if (options.Length == 0 || CountProposals >= MaxProposals) return;
        var used = participants.Select(p => p.Effort).ToHashSet();
        var next = options.FirstOrDefault(o => !used.Contains(o)) ?? options[0];
        participants.Add(new(models, next, used.Contains(next) ? 1 : 0, UpdateParticipants));
        UpdateParticipants();
    }

    private void RemoveCandidate(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Participant p }) return;
        if (participants.Count <= 1) { ShowMessage("El experimento necesita al menos un modelo."); return; }
        participants.Remove(p);
        UpdateParticipants();
    }

    private void SkillsChanged(object sender, RoutedEventArgs e) => UpdateParticipants();

    private void UpdateParticipants()
    {
        UpdateSummary();
        var useSkills = participants.Any(p => p.SkillMode > 0);
        view.SkillsPanel.Visibility = useSkills ? Visibility.Visible : Visibility.Collapsed;
        view.SkillsList.Visibility = skills.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        view.SkillsTitle.Text = skills.Length > 0
            ? $"Skills compartidas · {skills.Count(s => s.IsSelected)} de {skills.Length}"
            : "No se encontraron skills instaladas";
        view.AddButton.IsEnabled = ready && !loading && CountProposals < MaxProposals;
        view.SaveButton.IsEnabled = ready && !loading;
        view.StartButton.IsEnabled = CanStart;
        view.StartButton.Content = CountProposals > 1 ? $"Iniciar · {CountProposals} propuestas" : "Iniciar experimento";
    }

    private LabCandidate[] ReadCandidates()
    {
        if (!ready || participants.Count == 0 || CountProposals > MaxProposals)
            throw new InvalidOperationException($"Elegí entre 1 y {MaxProposals} propuestas, incluyendo los pares A/B.");
        if (Session && !CodexOnly) throw new InvalidOperationException("La sesión de Codex requiere propuestas de Codex. Elegí Controlado para mezclar proveedores.");
        var selected = skills.Where(s => s.IsSelected).Select(s => s.Skill.FilePath).ToArray();
        var slots = participants.Select(p => (p.Effort ?? throw new InvalidOperationException("Elegí un modelo y esfuerzo para cada competidor."),
                                              (BenchmarkSkillMode)p.SkillMode)).ToArray();
        var trials = VersusEngine.BuildSchedule(slots, 1);
        if (trials.Any(t => t.WithSkills) && selected.Length == 0)
            throw new InvalidOperationException("Seleccioná al menos una skill o elegí «Sin skills».");
        if (trials.DistinctBy(t => (t.Option.Provider, t.Option.VariantId, t.Option.EffortRaw, t.WithSkills)).Count() != trials.Length)
            throw new InvalidOperationException("Hay dos propuestas idénticas. Cambiá el modelo, el esfuerzo o las skills.");
        return trials.Select(t => new LabCandidate(Provider(t.Option), t.Option.VariantId!, t.Option.EffortRaw,
            t.Option.QuotaPool, t.WithSkills ? selected : [])).ToArray();
    }
}

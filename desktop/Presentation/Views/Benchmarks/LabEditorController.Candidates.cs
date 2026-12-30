using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private ObservableCollection<LabModelCard> cards => view.Models.Cards;
    private LabModelChoice[] catalogModels = [];
    private SkillOption[] skills = [];
    private string[] commonSkills = [];
    private bool loading, refreshingSkills, initializedRows;
    private int catalogRevision;
    private string? skillsError;

    internal int ModelCount => cards.Count;
    private int Configurations { get; set; }
    internal long ExecutionCount => (long)Configurations * Rounds;
    internal int CommonSkillCount => commonSkills.Length;
    internal string? CandidateError { get; private set; }

    private IEnumerable<LabModelLevel> ActiveLevels => cards.SelectMany(c => c.Active);
    private bool CanEditModels => ready && !loading && !refreshingSkills && !IsRunning;

    private void InitializeCandidates()
    {
        view.Models.PickModels += PickModels;
        view.Models.PickSkills += PickSkills;
        view.Models.RemoveModel += card =>
        {
            if (!CanEditModels) return;
            cards.Remove(card);
            UpdateParticipants();
        };
        view.Models.ToggleLevel += (level, selected) =>
        {
            if (!CanEditModels) return;
            level.Selected = selected;
            UpdateParticipants();
        };
        view.Models.RefreshButton.Click += async (_, _) => await RefreshCatalog(true);
        view.Models.AddButton.IsEnabled = view.Models.SkillsButton.IsEnabled = false;
    }

    internal void SetQuota(QuotaSample? sample, ProviderKind provider) => view.Models.SetQuota(sample, provider);

    internal void UseLibraryChoices(BenchmarkChoice[] choices)
    {
        var candidates = BenchmarkChoice.ForProject(choices)
            .Select(c => LabModelChoice.Candidate(c.Option, c.Skills)).ToArray();
        if (loading || !ready) pendingCandidates = candidates;
        else RestoreCandidates(candidates);
    }

    internal BenchmarkChoice[]? LibraryChoices() =>
        !ready || loading || pendingCandidates != null || ModelCount > 0 && CandidateError != null
            ? null : BenchmarkChoice.ForLibrary(CurrentChoices());

    internal BenchmarkChoice[] CurrentChoices() => ActiveLevels.Where(l => l.Option != null)
        .SelectMany(l => l.Sets.Select(paths => new BenchmarkChoice(l.Option!, [.. paths]))).ToArray();

    internal LabCandidate[] ReadCandidates()
    {
        if (CandidateError is { } error) throw new InvalidOperationException(error);
        return ActiveLevels.SelectMany(l => l.Candidates).ToArray();
    }

    private async Task RefreshProjectSkillsAsync(string? projectFolder)
    {
        if (DiscoverProjectSkills is null || loading) return;
        var revision = ++catalogRevision;
        refreshingSkills = true;
        skillsError = null;
        if (ready) UpdateParticipants();
        try
        {
            var refreshed = await DiscoverProjectSkills(string.IsNullOrWhiteSpace(projectFolder) ? null : projectFolder.Trim());
            if (revision == catalogRevision) skills = refreshed;
        }
        catch (Exception ex)
        {
            if (revision != catalogRevision) return;
            skills = [];
            skillsError = $"No se pudieron cargar las skills de la carpeta. Actualizá el catálogo. {ex.Message}";
            ShowMessage(skillsError, true);
        }
        finally
        {
            if (revision == catalogRevision)
            {
                refreshingSkills = false;
                if (ready) UpdateParticipants();
            }
        }
    }

    private async Task RefreshCatalog(bool reload)
    {
        if (loading || IsRunning) return;
        if (skillsError != null && view.Message.Text == skillsError) ShowMessage();
        loading = true;
        refreshingSkills = false;
        skillsError = null;
        view.Models.CatalogHint.Visibility = Visibility.Visible;
        view.Models.CatalogHint.Text = "Buscando modelos disponibles…";
        view.StartButton.IsEnabled = view.SaveButton.IsEnabled = view.Models.RefreshButton.IsEnabled = view.Models.AddButton.IsEnabled = false;
        view.Models.SkillsButton.IsEnabled = view.Models.CandidatesPanel.IsEnabled = view.LoadButton.IsEnabled = false;
        UpdateExecutionPicker();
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
            catalogModels = LabModelChoice.Catalog(catalog.Options);
            skills = catalog.Skills;
            ready = catalogModels.Length > 0;
            if (pendingCandidates is { } imported && ready)
            {
                pendingCandidates = null;
                RestoreCandidates(imported);
            }
            else if (!initializedRows && ready)
            {
                var first = catalogModels.OrderBy(m => m.Default.PriceOnly).First();
                var second = catalogModels.Where(m => m != first)
                    .OrderBy(m => m.Default.PriceOnly).ThenBy(m => m.Provider == first.Provider).FirstOrDefault();
                AddModel(first);
                if (second != null) AddModel(second);
            }
            else RefreshCards();
            initializedRows |= ready;
            view.Models.CatalogHint.Text = !ready && catalog.Notice.Length == 0
                ? "No hay modelos disponibles. Revisá la conexión del proveedor y actualizá los modelos." : catalog.Notice;
            view.Models.CatalogHint.Visibility = view.Models.CatalogHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            ready = false;
            view.Models.CatalogHint.Text = $"No se pudo cargar el catálogo. {ex.Message}";
        }
        finally
        {
            loading = false;
            view.Models.RefreshButton.IsEnabled = view.LoadButton.IsEnabled = true;
            UpdateParticipants();
        }
    }

    private LabModelChoice? FindModel(LabCandidate candidate)
    {
        if (!ProviderKindExtensions.TryParseName(candidate.Provider, out var kind)) return null;
        var provider = catalogModels.Where(m => m.Kind == kind);
        return provider.FirstOrDefault(m => m.Options.Any(o => o.VariantId == candidate.Model && o.EffortRaw == candidate.Effort))
            ?? provider.FirstOrDefault(m => m.Options.Any(o => o.VariantId == candidate.Model));
    }

    private void RestoreCandidates(LabCandidate[] candidates)
    {
        cards.Clear();
        commonSkills = [];
        var missing = new Dictionary<(string, string), LabModelChoice>();
        LabModelChoice Resolve(LabCandidate c)
        {
            if (FindModel(c) is { } found) return found;
            var key = (c.Provider, c.Model);
            if (!missing.TryGetValue(key, out var model)) missing[key] = model = new(c.Provider, c.Model, []);
            return model;
        }
        foreach (var group in candidates.GroupBy(Resolve)) cards.Add(new(group.Key, group.ToArray()));
        if (!loading) UpdateParticipants();
    }

    private void RefreshCards()
    {
        // One unavailable provider may have left several distinct CLI ids ungrouped.
        // Rejoin them when the catalog knows their model again, without reactivating empty cards.
        var previous = cards.Select(card =>
        {
            var saved = card.EditableLevels.SelectMany(l => l.Candidates).ToArray();
            var model = saved.Select(FindModel).FirstOrDefault(m => m != null)
                ?? card.Model with { Options = [] };
            return (Model: model, Saved: saved, card.Empty);
        }).ToArray();
        cards.Clear();
        foreach (var group in previous.GroupBy(entry => entry.Model))
        {
            bool empty = group.All(entry => entry.Empty);
            var saved = group.Where(entry => entry.Empty == empty).SelectMany(entry => entry.Saved).ToArray();
            cards.Add(new(group.Key, saved, !empty));
        }
    }

    private void AddModel(LabModelChoice model) =>
        cards.Add(new(model, [LabModelChoice.Candidate(model.Default, commonSkills)]));

    private void PickModels(Button anchor, LabModelCard? current = null)
    {
        if (!CanEditModels || !anchor.IsEnabled) return;
        var revision = catalogRevision;
        LabSelectionDialog.PickModels(anchor, catalogModels, cards, current, view.Models.Samples, selected =>
        {
            if (revision != catalogRevision || !CanEditModels) return;
            if (current != null)
            {
                if (!cards.Contains(current) || selected.Length != 1 || cards.Any(c => c.Model == selected[0]) ||
                    !current.Compatible(selected[0])) return;
                cards[cards.IndexOf(current)] = current.Replace(selected[0]);
            }
            else
            {
                foreach (var model in selected)
                    if (!cards.Any(c => c.Model == model)) AddModel(model);
            }
            UpdateParticipants();
        });
    }

    private void PickSkills(Button anchor, LabModelCard? focused = null)
    {
        if (!CanEditModels) return;
        var revision = catalogRevision;
        LabSelectionDialog.PickSkills(anchor, cards, focused, skills, commonSkills, (selection, apply) =>
        {
            if (revision != catalogRevision || !CanEditModels) return;
            apply();
            commonSkills = selection;
            UpdateParticipants();
        }, runsPerLevel: Rounds);
    }

    private string? CandidateIssue()
    {
        if (refreshingSkills) return "Buscando las skills de esta carpeta…";
        if (ModelCount == 0) return "Elegí al menos un modelo.";
        foreach (var card in cards)
        {
            if (card.Empty) return $"Marcá al menos un nivel de esfuerzo para {card.Label} o quitá el modelo.";
            if (card.Active.Any(l => l.Option == null))
                return $"{card.Label} tiene un nivel que ya no está disponible. Cambiá el modelo o desmarcá ese nivel.";
        }
        if (ActiveLevels.SelectMany(l => l.Sets).SelectMany(paths => paths)
            .Except(skills.Select(s => s.FilePath), StringComparer.OrdinalIgnoreCase).Any())
            return "Hay skills que ya no están disponibles. Quitalas en Skills comunes o actualizá el catálogo.";
        var configurations = ActiveLevels.SelectMany(l => l.Candidates).GroupBy(c => (c.Provider, c.Model, c.Effort));
        foreach (var variants in configurations.Where(group => group.Count() > 1))
        {
            var seen = new List<HashSet<string>>();
            foreach (var variant in variants)
            {
                var paths = variant.Skills!.ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (seen.Any(paths.SetEquals))
                    return "Hay dos configuraciones idénticas. Cambiá las skills de una variante o quitá la repetida.";
                seen.Add(paths);
            }
        }
        return null;
    }

    private void UpdateExecutionPicker()
    {
        var sharesQuota = ActiveLevels.Any(level => level.Sets.Length > 1) ||
            BenchmarkExecutionPicker.SharesQuota(ActiveLevels.Select(level => level.Option).OfType<VersusOption>());
        view.ExecutionPicker.Update(Configurations, CanEditModels, sharesQuota);
    }

    private void UpdateParticipants()
    {
        Configurations = cards.Sum(c => c.Count);
        if (ModelCount > 0)
            commonSkills = LabModelCard.Intersection(cards.SelectMany(c => c.EditableLevels).SelectMany(l => l.Selections));
        view.Models.RefreshCards(skills);
        CandidateError = CandidateIssue();
        UpdateExecutionPicker();
        view.Models.RefreshActions(catalogModels, CommonSkillCount, CanEditModels);
        UpdateSummary();
    }
}

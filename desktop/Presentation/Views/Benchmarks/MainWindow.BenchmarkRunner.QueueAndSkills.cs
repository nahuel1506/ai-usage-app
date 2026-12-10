using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

/// <summary>
/// Task queue grouping and selection, and per-run skills discovery.
/// </summary>
public partial class MainWindow
{
    private sealed class QueuedTaskItem(TaskTemplate task, bool selected, Action changed) : INotifyPropertyChanged
    {
        public TaskTemplate Task { get; } = task;
        public bool Frontier => !Task.UsesDocker && Task.DifficultyRank == 1;
        public string Category => Frontier ? "Frontera · Nativo" : Task.UsesDocker ? "Docker · Harbor" : "Extrema · Nativo";
        public string ShortLabel => Task.QueueLabel ?? Task.Label;
        public string Tooltip { get; } = $"{task.Label}\n{task.TooltipText}";

        public bool IsSelected
        {
            get => selected;
            set
            {
                if (selected == value) return;
                selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                changed();
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private QueuedTaskItem[] benchmarkQueueItems = [];
    private readonly ReentrancyGuard queueBatch = new();

    internal void SyncBenchmarkQueueList(TaskTemplate[] isolatedTasks)
    {
        var eligible = isolatedTasks.Where(t => !t.IsCustom).ToArray();
        if (benchmarkQueueItems.Select(i => i.Task).SequenceEqual(eligible)) return;
        var initial = benchmarkQueueItems.Length == 0;
        var previous = initial
            ? AppSettings.Load().Benchmarks.QueuedTaskIds ?? []
            : benchmarkQueueItems.Where(i => i.IsSelected).Select(i => i.Task.Id).ToArray();
        var selected = previous.ToHashSet(StringComparer.OrdinalIgnoreCase);
        benchmarkQueueItems = eligible.Select(t => new QueuedTaskItem(t, selected.Contains(t.Id), OnQueueSelectionChanged)).ToArray();
        if (initial || eligible.Length == 0)
            RunUi.TaskMode.SelectedIndex = benchmarkQueueItems.Any(i => i.IsSelected) ? 1 : 0;
        FilterTaskQueue();
    }

    private void OnQueueSelectionChanged()
    {
        if (queueBatch.IsActive) return;
        if (RunUi.QueueOnlySelected.IsChecked == true) FilterTaskQueue();
        else UpdateQueueHeader();
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    internal TaskTemplate[] SelectedExecutionTasks()
    {
        if (RunUi.MultipleTasks)
            return benchmarkQueueItems.Where(i => i.IsSelected).Select(i => i.Task).ToArray();
        return RunUi.BenchmarkTaskPicker?.SelectedItem is TaskTemplate single ? [single] : [];
    }

    private QueuedTaskItem[] visibleQueueItems = [];
    private void FilterTaskQueue()
    {
        var query = RunUi.QueueSearch.Text.Trim();
        var selectedOnly = RunUi.QueueOnlySelected.IsChecked == true;
        RunUi.QueuePlaceholder.Visibility = VisibleWhen(RunUi.QueueSearch.Text.Length == 0);
        RunUi.ClearQueueSearch.Visibility = VisibleWhen(RunUi.QueueSearch.Text.Length > 0);
        RunUi.QueuePresets.Visibility = VisibleWhen(query.Length == 0 && !selectedOnly);
        visibleQueueItems = benchmarkQueueItems.Where(i => (!selectedOnly || i.IsSelected)
            && (GuideTask.Matches(i.Task, query) || i.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase))).ToArray();
        RunUi.BenchmarkQueueGroupsPanel.ItemsSource = visibleQueueItems.GroupBy(i => i.Category)
            .Select(g => new { Caption = $"{g.Key} ({g.Count()})", Items = g.ToArray() }).ToArray();
        UpdateQueueHeader();
    }

    private void UpdateQueueHeader()
    {
        var count = benchmarkQueueItems.Count(i => i.IsSelected);
        RunUi.BenchmarkQueuePanel.Visibility = VisibleWhen(RunUi.MultipleTasks);
        RunUi.SingleTaskPanel.Visibility = VisibleWhen(!RunUi.MultipleTasks);
        RunUi.ClearQueueButton.IsEnabled = count > 0;
        var total = count == 1 ? "1 tarea marcada" : $"{count} tareas marcadas";
        var hidden = count - visibleQueueItems.Count(i => i.IsSelected);
        var visible = visibleQueueItems.Length switch
        {
            0 when RunUi.QueueOnlySelected.IsChecked == true && count == 0 => "Desactivá «Solo marcadas» para elegir tareas",
            0 => "Sin coincidencias",
            1 => "1 tarea visible",
            _ => $"{visibleQueueItems.Length} tareas visibles",
        };
        var extra = hidden switch
        {
            0 => "",
            1 => " · 1 marcada queda fuera de la búsqueda y también se ejecutará",
            _ => $" · {hidden} marcadas quedan fuera de la búsqueda y también se ejecutarán",
        };
        RunUi.BenchmarkQueueSummary.Text = $"{total} · {visible}{extra}";
    }

    private void ApplyQueueSelection(Func<QueuedTaskItem, bool> include)
    {
        // A bulk edit must only calculate the run estimate and save preferences once.
        using (queueBatch.Enter())
            foreach (var item in benchmarkQueueItems) item.IsSelected = include(item);
        OnQueueSelectionChanged();
    }

    private void QueueFrontierTasks(object sender, RoutedEventArgs e) => ApplyQueueSelection(item => item.Frontier);

    private void QueueAllNativeTasks(object sender, RoutedEventArgs e) => ApplyQueueSelection(item => !item.Task.UsesDocker);

    private void ClearTaskQueue(object sender, RoutedEventArgs e) => ApplyQueueSelection(_ => false);

    private SkillOption[] AvailableBenchmarkSkills()
    {
        if (benchmarkSkillItems.Length == 0) LoadBenchmarkSkills();
        return benchmarkSkillItems.Select(item => item.Skill).ToArray();
    }

    private SkillOption[] ResolveSlotSkills(VersusSlotState slot)
    {
        if (slot.SkillPaths.Count == 0) return [];
        var byPath = AvailableBenchmarkSkills().ToDictionary(s => s.FilePath, StringComparer.OrdinalIgnoreCase);
        var list = new List<SkillOption>(slot.SkillPaths.Count);
        foreach (var path in slot.SkillPaths)
            if (byPath.TryGetValue(path, out var skill)) list.Add(skill);
        return [.. list];
    }

    private SkillOption[] ResolveSkillPaths(IEnumerable<string> paths)
    {
        var pathList = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (pathList.Length == 0) return [];
        var byPath = AvailableBenchmarkSkills().ToDictionary(s => s.FilePath, StringComparer.OrdinalIgnoreCase);
        var list = new List<SkillOption>(pathList.Length);
        foreach (var path in pathList)
            if (byPath.TryGetValue(path, out var skill)) list.Add(skill);
        return [.. list];
    }

    private void ReloadBenchmarkSkills(object sender, RoutedEventArgs e)
    {
        LoadBenchmarkSkills();
        RenderVersus();
    }

    private void SelectBenchmarkSkillsFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Elegí la carpeta raíz donde están tus skills (archivos SKILL.md)",
        };
        if (dialog.ShowDialog(this) == true && Directory.Exists(dialog.FolderName))
        {
            benchmarkSkillsFolder = dialog.FolderName;
            LoadBenchmarkSkills();
            RenderVersus();
        }
    }

    private void OpenSlotSkillsPicker(int slotIndex)
    {
        if (benchmarkSuiteRunning || slotIndex < 0 || slotIndex >= versusSlots.Count) return;
        var slot = versusSlots[slotIndex];
        var letter = VersusEngine.SlotLetters[Math.Clamp(slotIndex, 0, VersusEngine.SlotLetters.Length - 1)];
        var available = AvailableBenchmarkSkills();
        var dialog = new SkillPickerDialog(
            $"Elegir skills para Modelo {letter}",
            available,
            slot.SkillPaths,
            allowApplyAll: versusSlots.Count > 1,
            onChangeFolder: () =>
            {
                var folderDialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Elegí la carpeta raíz donde están tus skills (archivos SKILL.md)",
                };
                if (folderDialog.ShowDialog(this) != true || !Directory.Exists(folderDialog.FolderName)) return null;
                benchmarkSkillsFolder = folderDialog.FolderName;
                var refreshed = BenchmarkStore.DiscoverSkills(benchmarkSkillsFolder);
                benchmarkSkillItems = refreshed.Select(s => new SkillCheckItem(s, false)).ToArray();
                return refreshed;
            },
            onReload: () =>
            {
                var refreshed = BenchmarkStore.DiscoverSkills(benchmarkSkillsFolder);
                benchmarkSkillItems = refreshed.Select(s => new SkillCheckItem(s, false)).ToArray();
                return refreshed;
            })
        {
            Owner = this,
        };
        if (dialog.ShowDialog() != true) return;
        var chosenPaths = dialog.SelectedSkills.Select(s => s.FilePath).ToArray();
        if (dialog.ApplyToAll)
        {
            foreach (var target in versusSlots)
                target.SetSkills(chosenPaths);
        }
        else
        {
            slot.SetSkills(chosenPaths);
        }
        SaveBenchmarkPreferences();
        RenderVersus();
    }

    private void LoadBenchmarkSkills()
    {
        var skills = BenchmarkStore.DiscoverSkills(benchmarkSkillsFolder);
        benchmarkSkillItems = skills.Select(s => new SkillCheckItem(s, false)).ToArray();
        var validPaths = new HashSet<string>(skills.Select(s => s.FilePath), StringComparer.OrdinalIgnoreCase);
        foreach (var slot in versusSlots)
        {
            if (slot.SkillPaths.Count == 0) continue;
            var filtered = slot.SkillPaths.Where(validPaths.Contains).ToArray();
            if (filtered.Length != slot.SkillPaths.Count)
                slot.SetSkills(filtered);
        }
    }
}

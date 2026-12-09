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
        RunUi.TaskMode.Visibility = VisibleWhen(eligible.Length > 0);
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
        RunUi.SingleSearchEmpty.Visibility = VisibleWhen(query.Length > 0 &&
            !RunUi.BenchmarkTaskPicker.Items.OfType<TaskTemplate>().Any(t => GuideTask.Matches(t, query)));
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

    private SkillOption[] GetSelectedBenchmarkSkills() =>
        benchmarkSkillItems.Where(item => item.IsSelected).Select(item => item.Skill).ToArray();

    private void ToggleBenchmarkSkillCheck(object sender, RoutedEventArgs e)
    {
        UpdateBenchmarkControls();
    }

    private void ReloadBenchmarkSkills(object sender, RoutedEventArgs e) => LoadBenchmarkSkills();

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
        }
    }

    private void LoadBenchmarkSkills()
    {
        if (RunUi.BenchmarkSkillsList is null) return;
        var prevSelected = new HashSet<string>(
            benchmarkSkillItems.Where(i => i.IsSelected).Select(i => i.Skill.FilePath),
            StringComparer.OrdinalIgnoreCase);
        var skills = BenchmarkStore.DiscoverSkills(benchmarkSkillsFolder);
        var hasPrev = benchmarkSkillItems.Length > 0;
        var hasIngenieria = skills.Any(s => string.Equals(s.Group, "ingenieria", StringComparison.OrdinalIgnoreCase));
        benchmarkSkillItems = skills.Select(s => new SkillCheckItem(
            s,
            hasPrev ? prevSelected.Contains(s.FilePath)
                : hasIngenieria ? string.Equals(s.Group, "ingenieria", StringComparison.OrdinalIgnoreCase) : true
        )).ToArray();

        RunUi.BenchmarkSkillsList.ItemsSource = benchmarkSkillItems;
        UpdateBenchmarkControls();
    }
}

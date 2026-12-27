using System.IO;
using System.Windows;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;

namespace QuotaLab;

/// <summary>
/// Keep the queue and the selected skills consistent with the active configuration.
/// </summary>
public partial class MainWindow
{
    internal void SyncBenchmarkQueueList(TaskTemplate[] tasks)
    {
        var library = RunUi.BenchmarkQueuePanel;
        if (library.Catalog.SequenceEqual(tasks)) return;
        var settings = AppSettings.Load().Benchmarks;
        library.SetCatalog(tasks, settings.QueuedTaskIds, settings.LastTaskId);
        BenchmarksUi.Library.Ranking.SetTasks(tasks);
        SyncTaskSource();
    }

    private void OnQueueSelectionChanged()
    {
        if (updatingBenchmarkFilters) return;
        SyncTaskSource();
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private void SyncTaskSource()
    {
        var custom = RunUi.BenchmarkQueuePanel.CustomSelected;
        RunUi.BenchmarkQueuePanel.Visibility = VisibleWhen(!custom);
        RunUi.BenchmarkCustomPanel.Visibility = VisibleWhen(custom);
    }

    internal TaskTemplate[] SelectedExecutionTasks() => RunUi.BenchmarkQueuePanel.SelectedTasks();

    // Null means not loaded. An empty folder is still a valid cached result.
    private Dictionary<string, SkillOption> AvailableBenchmarkSkills() => benchmarkSkillsByPath ??=
        DiscoverBenchmarkSkills(benchmarkSkillsFolder).ToDictionary(s => s.FilePath, StringComparer.OrdinalIgnoreCase);

    private static SkillOption[] DiscoverBenchmarkSkills(string? folder, string? project = null)
    {
        var standard = BenchmarkStore.DiscoverSkills(null, project);
        return string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)
            ? standard
            : standard.Concat(BenchmarkStore.DiscoverSkills(folder))
                .DistinctBy(skill => skill.FilePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private SkillOption[] ResolveSlotSkills(VersusSlotState slot)
    {
        var catalog = AvailableBenchmarkSkills();
        return slot.SkillPaths.Where(catalog.ContainsKey).Select(path => catalog[path]).ToArray();
    }

    private void OpenSlotSkillsPicker(int slotIndex)
    {
        if (benchmarkSuiteRunning || slotIndex < 0 || slotIndex >= versusSlots.Count) return;
        var slot = versusSlots[slotIndex];
        var letter = VersusEngine.SlotLetters[Math.Clamp(slotIndex, 0, VersusEngine.SlotLetters.Length - 1)];
        if (PickBenchmarkSkills($"Elegir skills para Modelo {letter}", slot.SkillPaths, versusSlots.Count > 1) is not { } result)
            return;
        if (result.ApplyToAll)
        {
            foreach (var target in versusSlots) target.SetSkills(result.Paths);
        }
        else slot.SetSkills(result.Paths);
        CommitModelSelection();
    }

    private (string[] Paths, bool ApplyToAll, bool Compare)? PickBenchmarkSkills(string title,
        IEnumerable<string> selected, bool allowAll, bool? compare = null, bool canCompare = true, int? runs = null)
    {
        var available = AvailableBenchmarkSkills().Values.ToArray();
        var folder = benchmarkSkillsFolder;
        SkillOption[]? refreshed = null;
        SkillOption[] Refresh() => refreshed = DiscoverBenchmarkSkills(folder);
        var dialog = new SkillPickerDialog(
            title, available, selected, allowApplyAll: allowAll,
            onChangeFolder: () =>
            {
                var folderDialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Elegí la carpeta raíz donde están tus skills (archivos SKILL.md)",
                };
                if (folderDialog.ShowDialog() != true || !Directory.Exists(folderDialog.FolderName)) return null;
                folder = folderDialog.FolderName;
                return Refresh();
            },
            onReload: Refresh, compare: compare, canCompare: canCompare, runs: runs)
        {
            Owner = this,
        };
        if (dialog.ShowDialog() != true || benchmarkSuiteRunning) return null;
        if (refreshed is not null)
        {
            benchmarkSkillsFolder = folder;
            AppSettings.Update(s => s.Benchmarks.SkillsFolder = folder);
            benchmarkSkillsByPath = refreshed.ToDictionary(s => s.FilePath, StringComparer.OrdinalIgnoreCase);
            renderedPickerSignatures = [];
            labEditor?.InvalidateCatalog();
        }
        return (dialog.SelectedSkills.Select(s => s.FilePath).ToArray(), dialog.ApplyToAll, dialog.Compare);
    }
}

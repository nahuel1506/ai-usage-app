using System.IO;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

/// <summary>
/// Multi-task benchmark queue grouping/selection and per-run skills discovery/filtering drawer.
/// </summary>
public partial class MainWindow
{
    private void SyncBenchmarkQueueList(TaskTemplate[] isolatedTasks)
    {
        if (RunUi.BenchmarkQueueGroupsPanel is null) return;
        var queueEligible = isolatedTasks.Where(t => !t.IsCustom).ToArray();
        var prevChecked = new HashSet<string>(
            benchmarkQueueItems.Where(i => i.IsSelected).Select(i => i.Task.Id),
            StringComparer.OrdinalIgnoreCase);
        if (benchmarkQueueItems.Length == 0 && AppSettings.Load().Benchmarks.QueuedTaskIds is { Length: > 0 } savedQueue)
        {
            foreach (var id in savedQueue) prevChecked.Add(id);
        }
        if (benchmarkQueueItems.Length == queueEligible.Length &&
            benchmarkQueueItems.Select(i => i.Task.Id).SequenceEqual(queueEligible.Select(t => t.Id), StringComparer.OrdinalIgnoreCase))
        {
            UpdateQueueExpanderHeader();
            return;
        }
        benchmarkQueueItems = queueEligible.Select(t => new QueuedTaskItem(t, prevChecked.Contains(t.Id))).ToArray();
        RenderBenchmarkQueueGroups();
        UpdateQueueExpanderHeader();
    }

    private void RenderBenchmarkQueueGroups()
    {
        if (RunUi.BenchmarkQueueGroupsPanel is null) return;
        RunUi.BenchmarkQueueGroupsPanel.Children.Clear();

        var groupOrder = new[] { "Frontera · Nativo", "Extrema · Nativo", "Docker · Harbor" };
        foreach (var category in groupOrder)
        {
            var items = benchmarkQueueItems.Where(i => i.Category == category).ToArray();
            if (items.Length == 0) continue;

            var section = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var title = new TextBlock
            {
                Text = $"{category} ({items.Length})",
                FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 4),
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            section.Children.Add(title);

            var wrap = new WrapPanel();
            foreach (var item in items)
            {
                var captured = item;
                var cb = new CheckBox
                {
                    Content = captured.ShortLabel,
                    IsChecked = captured.IsSelected,
                    FontSize = 11.5,
                    VerticalContentAlignment = VerticalAlignment.Center,
                };
                cb.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimary");
                captured.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(QueuedTaskItem.IsSelected) && cb.IsChecked != captured.IsSelected)
                        cb.IsChecked = captured.IsSelected;
                };
                cb.Checked += (_, _) => { captured.IsSelected = true; OnQueueSelectionChanged(); };
                cb.Unchecked += (_, _) => { captured.IsSelected = false; OnQueueSelectionChanged(); };

                var chip = new Border
                {
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 0, 6, 5),
                    ToolTip = captured.Tooltip,
                    Child = cb,
                };
                chip.SetResourceReference(Border.BackgroundProperty, "BgSurface");
                chip.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
                wrap.Children.Add(chip);
            }
            section.Children.Add(wrap);
            RunUi.BenchmarkQueueGroupsPanel.Children.Add(section);
        }
    }

    private void OnQueueSelectionChanged()
    {
        UpdateQueueExpanderHeader();
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private TaskTemplate[] SelectedExecutionTasks()
    {
        var queued = benchmarkQueueItems.Where(i => i.IsSelected).Select(i => i.Task).ToArray();
        if (queued.Length > 0) return queued;
        return RunUi.BenchmarkTaskPicker?.SelectedItem is TaskTemplate single ? [single] : [];
    }

    private void UpdateQueueExpanderHeader()
    {
        if (RunUi.BenchmarkQueueHeaderText is null) return;
        var count = benchmarkQueueItems.Count(i => i.IsSelected);
        RunUi.BenchmarkQueueHeaderText.Text = count switch
        {
            0 => "Cola multi-tarea · Solo tarea seleccionada",
            1 => $"Cola multi-tarea · 1 tarea en cola ({VersusEngine.ShortTaskName(benchmarkQueueItems.First(i => i.IsSelected).Task.Id)})",
            _ => $"Cola multi-tarea · {count} tareas en cola",
        };
    }

    private void QueueFrontierTasks(object sender, RoutedEventArgs e)
    {
        foreach (var item in benchmarkQueueItems)
            item.IsSelected = item.Task.Label.StartsWith("[Frontera", StringComparison.OrdinalIgnoreCase);
        OnQueueSelectionChanged();
    }

    private void QueueAllNativeTasks(object sender, RoutedEventArgs e)
    {
        foreach (var item in benchmarkQueueItems)
            item.IsSelected = !item.Task.UsesDocker && !item.Task.IsCustom;
        OnQueueSelectionChanged();
    }

    private void ClearTaskQueue(object sender, RoutedEventArgs e)
    {
        foreach (var item in benchmarkQueueItems) item.IsSelected = false;
        OnQueueSelectionChanged();
    }

    private SkillOption[] GetSelectedBenchmarkSkills() =>
        benchmarkSkillItems.Where(item => item.IsSelected).Select(item => item.Skill).ToArray();

    private void ToggleBenchmarkSkillsDrawer(object sender, RoutedEventArgs e)
    {
        benchmarkSkillsDrawerOpen = !benchmarkSkillsDrawerOpen;
        if (benchmarkSkillsDrawerOpen && benchmarkSkillItems.Length == 0)
            LoadBenchmarkSkills();
        RunUi.BenchmarkSkillsDrawer.Visibility = VisibleWhen(benchmarkSkillsDrawerOpen);
        if (benchmarkSkillsDrawerOpen) Motion.RevealDrawer(RunUi.BenchmarkSkillsDrawer);
        UpdateBenchmarkSkillSummary();
    }

    private void FilterBenchmarkSkills(object sender, TextChangedEventArgs e) => ApplyBenchmarkSkillFilter();

    private void ApplyBenchmarkSkillFilter()
    {
        if (RunUi.BenchmarkSkillsList is null) return;
        var query = RunUi.BenchmarkSkillSearchBox?.Text?.Trim() ?? "";
        RunUi.BenchmarkSkillsList.ItemsSource = string.IsNullOrEmpty(query)
            ? benchmarkSkillItems
            : benchmarkSkillItems.Where(i =>
                i.PillLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Group.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private void ToggleBenchmarkSkillCheck(object sender, RoutedEventArgs e)
    {
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void SelectAllBenchmarkSkills(object sender, RoutedEventArgs e)
    {
        foreach (var item in benchmarkSkillItems) item.IsSelected = true;
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void ClearBenchmarkSkills(object sender, RoutedEventArgs e)
    {
        foreach (var item in benchmarkSkillItems) item.IsSelected = false;
        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void SelectBenchmarkSkillGroup(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSkillGroupPicker || RunUi.BenchmarkSkillGroupPicker.SelectedItem is not string chosen) return;
        if (chosen == "Elegir grupo…") return;
        var groupName = chosen.Split(" (")[0];
        foreach (var item in benchmarkSkillItems)
            item.IsSelected = string.Equals(item.Group, groupName, StringComparison.OrdinalIgnoreCase);
        UpdateBenchmarkSkillSummary();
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

        ApplyBenchmarkSkillFilter();

        updatingSkillGroupPicker = true;
        try
        {
            var groups = new List<string> { "Elegir grupo…" };
            groups.AddRange(skills
                .GroupBy(s => s.Group, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, TextOrder)
                .Select(g => $"{g.Key} ({g.Count()})"));
            RunUi.BenchmarkSkillGroupPicker.ItemsSource = groups.ToArray();
            RunUi.BenchmarkSkillGroupPicker.SelectedIndex = 0;
        }
        finally { updatingSkillGroupPicker = false; }

        UpdateBenchmarkSkillSummary();
        UpdateBenchmarkControls();
    }

    private void UpdateBenchmarkSkillSummary()
    {
        var allCount = benchmarkSkillItems.Length;
        var chosenCount = benchmarkSkillItems.Count(i => i.IsSelected);
        if (RunUi.ToggleSkillsDrawerBtn is not null)
        {
            var arrow = benchmarkSkillsDrawerOpen ? "▴" : "▾";
            RunUi.ToggleSkillsDrawerBtn.Content = allCount > 0
                ? $"Elegir skills ({chosenCount}/{allCount}) {arrow}"
                : $"Elegir skills {arrow}";
        }
        if (RunUi.BenchmarkSkillStatus is not null)
        {
            if (!AnySlotUsesSkills)
                RunUi.BenchmarkSkillStatus.Text = "";
            else if (allCount == 0)
                RunUi.BenchmarkSkillStatus.Text = "Sin archivos SKILL.md · abrí «Elegir skills» para seleccionar carpeta";
            else if (chosenCount == 0)
                RunUi.BenchmarkSkillStatus.Text = "Marcá al menos una skill en «Elegir skills»";
            else
                RunUi.BenchmarkSkillStatus.Text = $"{chosenCount} de {allCount} activas";
        }
    }
}

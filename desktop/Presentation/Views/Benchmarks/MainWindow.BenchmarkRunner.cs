using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab;

/// <summary>
/// Thin WPF presentation layer for configuring and monitoring benchmark runs,
/// grouped multi-task suite queues, per-model skills, quota-aware auto-pause,
/// live trial progress, and persisted benchmark settings.
/// </summary>
public partial class MainWindow
{
    private sealed class QueuedTaskItem(TaskTemplate task, bool isSelected) : INotifyPropertyChanged
    {
        private bool isSelected = isSelected;
        public TaskTemplate Task { get; } = task;
        public string Category { get; } = task.Label.StartsWith("[Frontera", StringComparison.OrdinalIgnoreCase)
            ? "Frontera · Nativo"
            : task.UsesDocker ? "Docker · Harbor" : "Extrema · Nativo";
        public string ShortLabel { get; } = VersusEngine.ShortTaskName(task.Id);
        public string Tooltip { get; } = task.TooltipText;
        public bool IsSelected
        {
            get => isSelected;
            set
            {
                if (isSelected == value) return;
                isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class LiveTrialTracker(int index, string letter, string model, string effort, bool withSkills)
    {
        public int Index { get; } = index;
        public string Letter { get; } = letter;
        public string Model { get; } = model;
        public string Effort { get; } = effort;
        public bool WithSkills { get; } = withSkills;
        public string State { get; set; } = "pending"; // pending | running | paused | passed | failed | timeout | other
        public string ScoreText { get; set; } = "";
        public volatile bool PausedByUser;
        public string? PauseFlagPath { get; set; }
        public bool SupportsMidRunPause { get; set; } = true;
    }

    private bool benchmarkSuiteRunning;
    private bool stopBenchmarkSuite;
    private volatile bool benchmarkAllPaused;
    private CancellationTokenSource? benchmarkCancelCts;
    private TaskCompletionSource? resumeQuotaWaitTcs;
    private string? benchmarkSkillsFolder;
    private SkillCheckItem[] benchmarkSkillItems = [];
    private QueuedTaskItem[] benchmarkQueueItems = [];
    private bool benchmarkSkillsDrawerOpen;
    private bool updatingSkillGroupPicker;
    private bool restoringBenchmarkPrefs;
    private bool benchmarkPrefsRestored;
    private bool versusSlotsRestored;
    private int benchmarkRoundsValue = 1;
    private int benchmarkTimeoutMinutesValue = 60;
    private int benchmarkTotalPlanned;
    private int benchmarkDoneCount;
    private int benchmarkPassedCount;
    private int benchmarkFailedCount;
    private LiveTrialTracker[] liveTrialTrackers = [];
    private readonly Queue<string> benchmarkLogLines = new();
    private System.Windows.Threading.DispatcherTimer? benchmarkElapsedTimer;
    private DateTimeOffset benchmarkRunStartedAt;
    private volatile string benchmarkLivePhase = "";

    private void RestoreBenchmarkPreferences()
    {
        if (benchmarkPrefsRestored) return;
        benchmarkPrefsRestored = true;
        var bm = AppSettings.Load().Benchmarks;
        restoringBenchmarkPrefs = true;
        try
        {
            if (bm.Rounds is >= 1 and <= 20) benchmarkRoundsValue = bm.Rounds.Value;
            if (RunUi.BenchmarkRoundsInput is not null)
                RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);

            if (bm.NativeTimeoutSeconds is 0)
            {
                SelectTimeoutPresetByTag("0");
            }
            else if (bm.NativeTimeoutSeconds is >= 300 and <= 21600)
            {
                benchmarkTimeoutMinutesValue = Math.Clamp(bm.NativeTimeoutSeconds.Value / 60, 5, 360);
                if (!SelectTimeoutPresetByTag(bm.NativeTimeoutSeconds.Value.ToString(CultureInfo.InvariantCulture)))
                {
                    SelectTimeoutPresetByTag("custom");
                    if (RunUi.BenchmarkTimeoutInput is not null)
                        RunUi.BenchmarkTimeoutInput.Text = benchmarkTimeoutMinutesValue.ToString(CultureInfo.InvariantCulture);
                }
            }
            else
            {
                benchmarkTimeoutMinutesValue = Math.Clamp(AppConfig.Current.Benchmarks.NativeAgentTimeoutSeconds / 60, 5, 360);
                SelectTimeoutPresetByTag((benchmarkTimeoutMinutesValue * 60).ToString(CultureInfo.InvariantCulture));
            }

            if (bm.SkillModeIndex is >= 0 and <= 2)
            {
                var sm = (SkillMode)bm.SkillModeIndex.Value;
                globalSkillsMode = sm switch { SkillMode.With => "on", SkillMode.Compare => "ab", _ => "off" };
                if (versusSlots.Count == 1) versusSlots[0].SkillMode = sm;
            }

            if (RunUi.BenchmarkQuotaPauseCheck is not null)
                RunUi.BenchmarkQuotaPauseCheck.IsChecked = bm.QuotaPauseEnabled;

            if (RunUi.BenchmarkQuotaPausePct is not null)
            {
                foreach (var item in RunUi.BenchmarkQuotaPausePct.Items.OfType<ComboBoxItem>())
                {
                    if (item.Tag is string raw && int.TryParse(raw, out var pct) && pct == bm.QuotaPauseThresholdPct)
                    {
                        RunUi.BenchmarkQuotaPausePct.SelectedItem = item;
                        break;
                    }
                }
            }

            if (bm.LeaderboardSkillIndex is >= 0 and <= 2 && ResultsUi.BenchmarkFilterSkill is not null)
                ResultsUi.BenchmarkFilterSkill.SelectedIndex = bm.LeaderboardSkillIndex.Value;
            if (bm.LeaderboardMinRunsIndex is >= 0 and <= 1 && ResultsUi.BenchmarkFilterMinRuns is not null)
                ResultsUi.BenchmarkFilterMinRuns.SelectedIndex = bm.LeaderboardMinRunsIndex.Value;
            if (bm.LeaderboardAxis is "5h" or "week" or "api")
            {
                benchmarkAxisMode = bm.LeaderboardAxis;
                if (benchmarkAxisMode is "5h" or "week") lastBenchmarkQuotaWindow = benchmarkAxisMode;
                UpdateBenchmarkAxisButtons();
            }
            if (bm.LeaderboardPareto.HasValue && ResultsUi.BmParetoCheck is not null)
            {
                benchmarkShowPareto = bm.LeaderboardPareto.Value;
                ResultsUi.BmParetoCheck.IsChecked = benchmarkShowPareto;
            }
        }
        finally
        {
            restoringBenchmarkPrefs = false;
        }
    }

    private void SaveBenchmarkPreferences()
    {
        if (restoringBenchmarkPrefs || !IsLoaded) return;
        var taskId = (RunUi.BenchmarkTaskPicker?.SelectedItem as TaskTemplate)?.Id;
        var queuedIds = benchmarkQueueItems.Where(i => i.IsSelected).Select(i => i.Task.Id).ToArray();
        var timeoutSec = SelectedNativeTimeoutSeconds();
        var rounds = SelectedRounds();
        var skillIdx = versusSlots.Count > 0 ? (int)versusSlots[0].SkillMode : 0;
        var qpEnabled = RunUi.BenchmarkQuotaPauseCheck?.IsChecked == true;
        var qpThreshold = SelectedQuotaPauseThresholdPct();
        var savedSlots = ConfiguredVersusSlots(includeHistory: true)
            .Select(s => new AppSettings.SavedVersusSlot(s.Option.Provider.ToString(), s.Option.Model, s.Option.EffortRaw, (int)s.SkillMode))
            .ToArray();
        var lbTask = ResultsUi.BenchmarkFilterTask?.SelectedItem as string;
        var lbSkill = ResultsUi.BenchmarkFilterSkill?.SelectedIndex ?? 0;
        var lbMin = ResultsUi.BenchmarkFilterMinRuns?.SelectedIndex ?? 0;

        AppSettings.Update(s =>
        {
            s.Benchmarks.LastTaskId = taskId;
            s.Benchmarks.QueuedTaskIds = queuedIds.Length > 0 ? queuedIds : null;
            s.Benchmarks.NativeTimeoutSeconds = timeoutSec;
            s.Benchmarks.Rounds = rounds;
            s.Benchmarks.SkillModeIndex = skillIdx;
            s.Benchmarks.QuotaPauseEnabled = qpEnabled;
            s.Benchmarks.QuotaPauseThresholdPct = qpThreshold;
            if (savedSlots.Length > 0) s.Benchmarks.VersusSlots = savedSlots;
            s.Benchmarks.LeaderboardTask = lbTask;
            s.Benchmarks.LeaderboardSkillIndex = lbSkill;
            s.Benchmarks.LeaderboardMinRunsIndex = lbMin;
            s.Benchmarks.LeaderboardAxis = benchmarkAxisMode;
            s.Benchmarks.LeaderboardPareto = benchmarkShowPareto;
        });
    }

    private void TryRestoreSavedVersusSlots(VersusOption[] available)
    {
        if (versusSlotsRestored || available.Length == 0) return;
        versusSlotsRestored = true;
        var bm = AppSettings.Load().Benchmarks;
        var saved = bm.VersusSlots;
        if (saved is not { Length: > 0 }) return;
        var defaultSkill = bm.SkillModeIndex is >= 0 and <= 2 ? (SkillMode)bm.SkillModeIndex.Value : SkillMode.Without;
        var matched = new List<VersusSlotState>();
        foreach (var entry in saved)
        {
            var key = $"{entry.Provider}|{entry.ModelId}|{NormalizeEffortKey(entry.EffortRaw)}";
            var opt = available.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (opt is not null && matched.All(m => !string.Equals(m.OptionKey, opt.Key, StringComparison.OrdinalIgnoreCase)))
            {
                var mode = entry.SkillMode is >= 0 and <= 2 ? (SkillMode)entry.SkillMode.Value : defaultSkill;
                matched.Add(new VersusSlotState { OptionKey = opt.Key, SkillMode = mode });
            }
        }
        if (matched.Count > 0)
        {
            versusSlots.Clear();
            versusSlots.AddRange(matched);
            var distinctModes = matched.Select(m => m.SkillMode).Distinct().ToArray();
            globalSkillsMode = distinctModes.Length > 1
                ? "per_model"
                : distinctModes[0] switch { SkillMode.With => "on", SkillMode.Compare => "ab", _ => "off" };
        }
    }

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
        if (RunUi.BenchmarkQueueExpander is null) return;
        var count = benchmarkQueueItems.Count(i => i.IsSelected);
        RunUi.BenchmarkQueueExpander.Header = count switch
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

    private void ToggleBenchmarkQuotaPause(object sender, RoutedEventArgs e)
    {
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private void SelectBenchmarkQuotaPausePct(object sender, SelectionChangedEventArgs e)
    {
        if (restoringBenchmarkPrefs) return;
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private void ResumeBenchmarkQuotaWait(object sender, RoutedEventArgs e)
    {
        resumeQuotaWaitTcs?.TrySetResult();
    }

    private int SelectedQuotaPauseThresholdPct()
    {
        if (RunUi.BenchmarkQuotaPausePct?.SelectedItem is ComboBoxItem { Tag: string raw }
            && int.TryParse(raw, out var pct) && pct is >= 5 and <= 50)
            return pct;
        return 15;
    }

    private async void ReloadBenchmarkModels(object sender, RoutedEventArgs e)
    {
        try { await EnsureVersusCatalogsAsync(reload: true); }
        catch (Exception error)
        {
            App.LogCrash("ReloadBenchmarkModels", error);
            NotifyRecoverableError(error);
        }
    }

    private int SelectedRounds()
    {
        if (int.TryParse(RunUi.BenchmarkRoundsInput?.Text?.Trim(), out var parsed))
            return Math.Clamp(parsed, 1, 20);
        return Math.Clamp(benchmarkRoundsValue, 1, 20);
    }

    private void StepBenchmarkRounds(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning || sender is not Button { Tag: string raw } || !int.TryParse(raw, out var delta)) return;
        benchmarkRoundsValue = Math.Clamp(SelectedRounds() + delta, 1, 20);
        RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private void EditBenchmarkRounds(object sender, TextChangedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkRoundsInput is null) return;
        if (int.TryParse(RunUi.BenchmarkRoundsInput.Text.Trim(), out var parsed) && parsed is >= 1 and <= 20)
            benchmarkRoundsValue = parsed;
        UpdateBenchmarkControls();
    }

    private void CommitBenchmarkRounds(object sender, RoutedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkRoundsInput is null) return;
        benchmarkRoundsValue = SelectedRounds();
        RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private bool SelectTimeoutPresetByTag(string tag)
    {
        if (RunUi.BenchmarkTimeoutPreset is null) return false;
        foreach (var item in RunUi.BenchmarkTimeoutPreset.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                RunUi.BenchmarkTimeoutPreset.SelectedItem = item;
                if (RunUi.BenchmarkTimeoutCustomBox is not null)
                    RunUi.BenchmarkTimeoutCustomBox.Visibility = VisibleWhen(tag == "custom");
                return true;
            }
        }
        return false;
    }

    private void SelectBenchmarkTimeoutPreset(object sender, SelectionChangedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkTimeoutPreset?.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString() ?? "3600";
        var isCustom = tag == "custom";
        if (RunUi.BenchmarkTimeoutCustomBox is not null)
            RunUi.BenchmarkTimeoutCustomBox.Visibility = VisibleWhen(isCustom);
        if (isCustom && RunUi.BenchmarkTimeoutInput is not null)
        {
            RunUi.BenchmarkTimeoutInput.Text = benchmarkTimeoutMinutesValue.ToString(CultureInfo.InvariantCulture);
            RunUi.BenchmarkTimeoutInput.Focus();
            RunUi.BenchmarkTimeoutInput.SelectAll();
        }
        else if (int.TryParse(tag, out var sec) && sec >= 300)
        {
            benchmarkTimeoutMinutesValue = sec / 60;
        }
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private int SelectedNativeTimeoutSeconds()
    {
        var tag = (RunUi.BenchmarkTimeoutPreset?.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (tag == "0") return 0;
        if (tag != "custom" && int.TryParse(tag, out var presetSec) && presetSec >= 300)
            return presetSec;
        if (int.TryParse(RunUi.BenchmarkTimeoutInput?.Text?.Trim(), out var mins))
            return Math.Clamp(mins, 5, 360) * 60;
        return Math.Clamp(benchmarkTimeoutMinutesValue, 5, 360) * 60;
    }

    private void EditBenchmarkTimeout(object sender, TextChangedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkTimeoutInput is null) return;
        if (int.TryParse(RunUi.BenchmarkTimeoutInput.Text.Trim(), out var mins) && mins is >= 5 and <= 360)
            benchmarkTimeoutMinutesValue = mins;
        UpdateBenchmarkControls();
    }

    private void CommitBenchmarkTimeout(object sender, RoutedEventArgs e)
    {
        if (restoringBenchmarkPrefs || RunUi.BenchmarkTimeoutInput is null) return;
        benchmarkTimeoutMinutesValue = Math.Clamp(SelectedNativeTimeoutSeconds() / 60, 5, 360);
        RunUi.BenchmarkTimeoutInput.Text = benchmarkTimeoutMinutesValue.ToString(CultureInfo.InvariantCulture);
        UpdateBenchmarkControls();
        SaveBenchmarkPreferences();
    }

    private void ToggleBenchmarkParallel(object sender, RoutedEventArgs e)
    {
        UpdateBenchmarkControls();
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

    private void UpdateBenchmarkControls()
    {
        UpdateAppUpdateButton();
        if (RunUi.BenchmarkRunButton is null || RunUi.BenchmarkPlanText is null || RunUi.VersusParallelCheck is null) return;
        var tasks = SelectedExecutionTasks();
        var primaryTask = tasks.FirstOrDefault();
        var anyDocker = tasks.Any(t => t.UsesDocker);
        var allDocker = tasks.Length > 0 && tasks.All(t => t.UsesDocker);
        var slots = ConfiguredVersusSlots();
        var options = slots.Select(s => s.Option).ToArray();
        var ready = slots.Length == versusSlots.Count && options.All(option => CanRunProvider(option.Provider));
        var unique = options.DistinctBy(option => option.Key, StringComparer.OrdinalIgnoreCase).Count() == options.Length;
        var includesAntigravity = options.Any(o => o.Provider == ProviderKind.Antigravity);
        var includesClaude = options.Any(o => o.Provider == ProviderKind.ClaudeCode);
        var supportsModels = tasks.All(t =>
            (!includesAntigravity || t.SupportsAntigravity) &&
            (!includesClaude || !t.UsesDocker));
        var needsSkills = slots.Any(s => s.SkillMode != SkillMode.Without);
        var hasSkills = !needsSkills || GetSelectedBenchmarkSkills().Length > 0;
        var rounds = SelectedRounds();
        var perTaskCount = slots.Sum(s => s.SkillMode == SkillMode.Compare ? 2 : 1) * rounds;
        var totalCount = perTaskCount * Math.Max(1, tasks.Length);

        if (RunUi.VersusContenderCountText is not null)
            RunUi.VersusContenderCountText.Text = versusSlots.Count == 1
                ? "1 modelo"
                : $"{versusSlots.Count} competidores";
        RunUi.BenchmarkReload.IsEnabled = !loadingVersusCatalogs && !benchmarkSuiteRunning;
        if (RunUi.BenchmarkTimeoutPreset is not null)
        {
            RunUi.BenchmarkTimeoutPreset.IsEnabled = !benchmarkSuiteRunning && !allDocker;
            RunUi.BenchmarkTimeoutPreset.ToolTip = allDocker
                ? $"Las tareas Docker usan su propio límite local de {AppConfig.Current.Benchmarks.HarborAttemptTimeout.TotalHours:0.#} h."
                : "Tiempo máximo por corrida nativa. Elegí un preset, Sin límite o Personalizado.";
        }
        if (RunUi.BenchmarkTimeoutInput is not null)
            RunUi.BenchmarkTimeoutInput.IsEnabled = !benchmarkSuiteRunning && !allDocker;
        var timeoutSec = SelectedNativeTimeoutSeconds();
        var timeoutLabel = timeoutSec == 0 ? "Sin límite de tiempo" : $"Límite {Math.Max(5, timeoutSec / 60)} min";
        var independentPools = options.Select(option => (option.Provider, option.QuotaPool.ToLowerInvariant())).Distinct().Count();
        var canParallel = !anyDocker && independentPools > 1;
        RunUi.VersusParallelCheck.Visibility = canParallel ? Visibility.Visible : Visibility.Collapsed;
        RunUi.VersusParallelCheck.IsEnabled = !benchmarkSuiteRunning;
        if (RunUi.BenchmarkQuotaPauseCheck is not null)
            RunUi.BenchmarkQuotaPauseCheck.IsEnabled = !benchmarkSuiteRunning;
        if (RunUi.BenchmarkQuotaPausePct is not null)
            RunUi.BenchmarkQuotaPausePct.IsEnabled = !benchmarkSuiteRunning && RunUi.BenchmarkQuotaPauseCheck?.IsChecked == true;

        RunUi.BenchmarkRunButton.IsEnabled = !benchmarkSuiteRunning && !loadingVersusCatalogs && !applyingUpdate && !closing
            && tasks.Length > 0 && tasks.All(t => t.CanRunIsolated) && ready && unique && supportsModels && hasSkills;
        RunUi.BenchmarkRunButton.Content = tasks.Length > 1 && ready && unique
            ? $"Ejecutar {totalCount} corridas ({tasks.Length} tareas)"
            : totalCount > 1 && ready && unique
                ? $"Ejecutar {totalCount} corridas"
                : "Ejecutar prueba";

        var pauseHint = RunUi.BenchmarkQuotaPauseCheck?.IsChecked == true
            ? $" · pausa si 5 h < {SelectedQuotaPauseThresholdPct()} %"
            : "";

        RunUi.BenchmarkPlanText.Text = loadingVersusCatalogs ? "Buscando modelos disponibles…"
            : !agyAvailable && providers[ProviderKind.Antigravity].Detected && !providers[ProviderKind.Codex].Detected && !providers[ProviderKind.ClaudeCode].Detected
                ? "Instalá el lector de Antigravity desde Resumen para ejecutar pruebas."
            : !ready ? "Elegí un modelo disponible por configuración. Si falta, actualizá los modelos."
            : !unique ? "Elegí un modelo o esfuerzo distinto para cada competidor."
            : !supportsModels ? (includesClaude && anyDocker ? "Claude Code requiere tareas [Nativo] o [Personalizado] (sin Docker)." : "Esta tarea requiere Codex.")
            : !hasSkills ? "Marcá al menos una skill en «Elegir skills»."
            : primaryTask?.UsesDocker == true && tasks.Length == 1 && includesAntigravity
                ? options.Any(option => option.Provider == ProviderKind.Codex)
                    ? "Docker · Antigravity entrega código en una respuesta. Codex trabaja en el contenedor."
                    : "Docker · Antigravity entrega código en una respuesta."
            : allDocker ? $"Docker · límite local de {AppConfig.Current.Benchmarks.HarborAttemptTimeout.TotalHours:0.#} h por corrida"
            : totalCount > 1 ? canParallel && RunUi.VersusParallelCheck.IsChecked == true
                ? $"{timeoutLabel} · en serie dentro de cada grupo de cuota{pauseHint}."
                : $"{timeoutLabel} · en serie para aislar las lecturas de cuota{pauseHint}."
            : $"{timeoutLabel} por corrida{pauseHint}.";
    }

    private void RenderLiveProgressStrip()
    {
        if (RunUi.BenchmarkLiveProgressPanel is null) return;
        var total = Math.Max(1, benchmarkTotalPlanned);
        var done = Volatile.Read(ref benchmarkDoneCount);
        var passed = Volatile.Read(ref benchmarkPassedCount);
        var failed = Volatile.Read(ref benchmarkFailedCount);

        RunUi.BenchmarkRunProgress.IsIndeterminate = benchmarkSuiteRunning && done == 0;
        if (!RunUi.BenchmarkRunProgress.IsIndeterminate)
            Motion.AnimateProgress(RunUi.BenchmarkRunProgress, done * 100.0 / total);

        RunUi.BenchmarkLiveHeadline.Text = !benchmarkSuiteRunning
            ? $"Finalizado · {done} de {total} {(done == 1 ? "corrida" : "corridas")}"
            : benchmarkAllPaused
                ? $"En pausa · {done} de {total} completadas"
                : $"En ejecución · corrida {Math.Min(done + 1, total)} de {total}";
        RunUi.BenchmarkLiveCounters.Text = $"✓ {passed} aprob. · ✗ {failed} fall.";

        if (RunUi.BenchmarkPauseAllButton is not null)
        {
            RunUi.BenchmarkPauseAllButton.Content = benchmarkAllPaused ? "Reanudar todo" : "Pausar todo";
            RunUi.BenchmarkPauseAllButton.Style = Ui.FindStyle(benchmarkAllPaused ? "SuccessButton" : "WarningButton");
            RunUi.BenchmarkPauseAllButton.ToolTip = benchmarkAllPaused
                ? "Reanuda todas las corridas pausadas desde el estado guardado en disco."
                : "Pausa las corridas en curso guardando el avance en disco, y detiene el inicio de las pendientes hasta reanudar.";
        }

        RunUi.BenchmarkLiveTrialsPanel.Children.Clear();
        foreach (var t in liveTrialTrackers)
        {
            var isPaused = t.State == "paused" || (t.State is "running" or "pending" && (benchmarkAllPaused || t.PausedByUser));
            var effectiveState = isPaused && t.State is "running" or "pending" or "paused" ? "paused" : t.State;
            var (glyph, bgKey, borderKey, fgKey) = effectiveState switch
            {
                "passed" => ("✓", "BgSuccessTint", "BorderSuccess", "AccentSuccess"),
                "failed" => ("✗", "BgDangerTint", "BorderDanger", "AccentDanger"),
                "timeout" => ("⏱", "BgWarningTint", "AccentAmber", "AccentAmber"),
                "paused" => ("⏸", "BgWarningTint", "AccentAmber", "AccentAmber"),
                "running" => ("●", "BgSurfaceTint", "AccentPrimary", "AccentPrimary"),
                _ => ("○", "BgSurface", "BorderSubtle", "TextMuted"),
            };
            var skillShort = t.WithSkills ? " +sk" : "";
            var scorePart = effectiveState == "paused"
                ? " · pausado"
                : string.IsNullOrEmpty(t.ScoreText) ? "" : $" · {t.ScoreText}";

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock
            {
                Text = $"{glyph} {t.Letter} · {t.Model} ({t.Effort}{skillShort}){scorePart}",
                FontSize = 11,
                FontWeight = effectiveState is "running" or "paused" ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            row.Children.Add(label);

            if (benchmarkSuiteRunning && t.State is "running" or "pending" or "paused")
            {
                var captured = t;
                var pauseBtn = new Button
                {
                    Content = isPaused ? "▶" : "⏸",
                    FontSize = 10,
                    Padding = new Thickness(5, 0, 5, 0),
                    MinHeight = 18,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = isPaused
                        ? $"Reanudar {captured.Letter} · {captured.Model}"
                        : captured.SupportsMidRunPause
                            ? $"Pausar {captured.Letter} · {captured.Model} (guarda el avance en disco)"
                            : $"Pausar {captured.Letter} antes de iniciarse",
                };
                pauseBtn.Click += (_, _) => ToggleSingleTrialPause(captured);
                row.Children.Add(pauseBtn);
            }

            var pill = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 6, 3),
                Margin = new Thickness(0, 0, 6, 5),
                ToolTip = $"{t.Letter} · {t.Model} ({t.Effort})" + (t.WithSkills ? " · Con skills" : " · Sin skills"),
                Child = row,
            };
            pill.SetResourceReference(Border.BackgroundProperty, bgKey);
            pill.SetResourceReference(Border.BorderBrushProperty, borderKey);
            RunUi.BenchmarkLiveTrialsPanel.Children.Add(pill);
        }
    }

    private static void SyncTrialPauseFlag(LiveTrialTracker tracker, bool shouldPause)
    {
        var path = tracker.PauseFlagPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (shouldPause)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (!File.Exists(path)) File.WriteAllText(path, "paused");
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void TogglePauseAllBenchmarks(object sender, RoutedEventArgs e)
    {
        if (!benchmarkSuiteRunning) return;
        benchmarkAllPaused = !benchmarkAllPaused;
        foreach (var t in liveTrialTrackers)
        {
            if (t.State is not ("running" or "pending" or "paused")) continue;
            t.PausedByUser = benchmarkAllPaused;
            SyncTrialPauseFlag(t, benchmarkAllPaused);
            if (benchmarkAllPaused && t.State == "running") t.State = "paused";
            else if (!benchmarkAllPaused && t.State == "paused") t.State = "running";
        }
        AppendBenchmarkLog(benchmarkAllPaused
            ? "[PAUSA] Se solicitó pausar todas las corridas (el avance en disco se conserva)."
            : "[PAUSA] Reanudando todas las corridas pausadas…");
        RenderLiveProgressStrip();
    }

    private void ToggleSingleTrialPause(LiveTrialTracker tracker)
    {
        if (!benchmarkSuiteRunning || tracker.State is not ("running" or "pending" or "paused")) return;
        var nextPaused = !(tracker.PausedByUser || benchmarkAllPaused);
        if (!nextPaused) benchmarkAllPaused = false;
        tracker.PausedByUser = nextPaused;
        SyncTrialPauseFlag(tracker, nextPaused);
        if (nextPaused && tracker.State == "running") tracker.State = "paused";
        else if (!nextPaused && tracker.State == "paused") tracker.State = "running";
        AppendBenchmarkLog(
            nextPaused
                ? $"[PAUSA] Pausa solicitada para {tracker.Letter} · {tracker.Model} ({tracker.Effort})."
                : $"[PAUSA] Reanudando {tracker.Letter} · {tracker.Model} ({tracker.Effort})…",
            $"[{tracker.Letter}]");
        RenderLiveProgressStrip();
    }

    private async Task WaitWhileTrialPausedAsync(LiveTrialTracker tracker, string stepTag, CancellationToken token)
    {
        if (!benchmarkAllPaused && !tracker.PausedByUser) return;
        tracker.State = "paused";
        await Dispatcher.InvokeAsync(RenderLiveProgressStrip);
        SetBenchmarkLivePhase($"[PAUSA] En pausa ({stepTag}) · esperando reanudación…");
        while ((benchmarkAllPaused || tracker.PausedByUser) && !stopBenchmarkSuite && !token.IsCancellationRequested)
            await Task.Delay(350, token).ConfigureAwait(false);
    }

    private void StartBenchmarkClock(string initialPhase)
    {
        benchmarkRunStartedAt = DateTimeOffset.UtcNow;
        benchmarkLivePhase = initialPhase;
        benchmarkElapsedTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        benchmarkElapsedTimer.Tick -= UpdateBenchmarkClockTick;
        benchmarkElapsedTimer.Tick += UpdateBenchmarkClockTick;
        benchmarkElapsedTimer.Start();
        UpdateBenchmarkClockTick(null, EventArgs.Empty);
    }

    private void StopBenchmarkClock() => benchmarkElapsedTimer?.Stop();

    private void SetBenchmarkLivePhase(string phase)
    {
        benchmarkLivePhase = phase;
        Dispatcher.InvokeAsync(() => UpdateBenchmarkClockTick(null, EventArgs.Empty));
    }

    private void UpdateBenchmarkClockTick(object? sender, EventArgs e)
    {
        if (!benchmarkSuiteRunning) return;
        var elapsed = DateTimeOffset.UtcNow - benchmarkRunStartedAt;
        var time = elapsed.ToString(elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");
        if (RunUi.BenchmarkLiveClock is not null) RunUi.BenchmarkLiveClock.Text = time;
        RunUi.BenchmarkRunStatus.Text = benchmarkLivePhase;
    }

    private System.Windows.Threading.DispatcherTimer? benchmarkLogFlushTimer;
    private bool benchmarkLogDirty;

    private void FlushBenchmarkLogUi()
    {
        benchmarkLogFlushTimer?.Stop();
        if (!benchmarkLogDirty || RunUi.BenchmarkLogBox is null) return;
        if (!RunUi.BenchmarkLogBox.IsVisible) return;
        benchmarkLogDirty = false;
        RunUi.BenchmarkLogBox.Text = string.Join("\n", benchmarkLogLines);
        RunUi.BenchmarkLogBox.ScrollToEnd();
    }

    private void AppendBenchmarkLog(string line, string? prefix = null)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var trimmed = line.TrimEnd();
        var isPhase = trimmed.StartsWith("[FASE]", StringComparison.Ordinal)
            || trimmed.StartsWith("[PASO", StringComparison.Ordinal)
            || trimmed.StartsWith("[TURNO", StringComparison.Ordinal)
            || trimmed.StartsWith("[EVAL]", StringComparison.Ordinal)
            || trimmed.StartsWith("[SKILL]", StringComparison.Ordinal)
            || trimmed.StartsWith("[PAUSA]", StringComparison.Ordinal)
            || trimmed.StartsWith("[CUOTA]", StringComparison.Ordinal);
        var display = string.IsNullOrEmpty(prefix) ? trimmed : $"{prefix} {trimmed}";
        if (isPhase) benchmarkLivePhase = display;
        var stamped = $"[{DateTime.Now:HH:mm:ss}] {display}";
        Dispatcher.InvokeAsync(() =>
        {
            benchmarkLogLines.Enqueue(stamped);
            while (benchmarkLogLines.Count > 180) benchmarkLogLines.Dequeue();
            benchmarkLogDirty = true;
            if (isPhase) UpdateBenchmarkClockTick(null, EventArgs.Empty);
            if (RunUi.BenchmarkLogBox is not null && RunUi.BenchmarkLogBox.IsVisible)
            {
                benchmarkLogFlushTimer ??= CreateBenchmarkLogFlushTimer();
                if (!benchmarkLogFlushTimer.IsEnabled) benchmarkLogFlushTimer.Start();
            }
        });
    }

    private System.Windows.Threading.DispatcherTimer CreateBenchmarkLogFlushTimer()
    {
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        t.Tick += (_, _) => FlushBenchmarkLogUi();
        if (RunUi.BenchmarkLogBox is not null)
            RunUi.BenchmarkLogBox.IsVisibleChanged += (_, _) => { if (RunUi.BenchmarkLogBox.IsVisible) FlushBenchmarkLogUi(); };
        return t;
    }

    private void ClearBenchmarkLog()
    {
        benchmarkLogLines.Clear();
        benchmarkLogDirty = false;
        benchmarkLogFlushTimer?.Stop();
        RunUi.BenchmarkLogBox.Text = "";
    }

    private BenchmarkRunHooks CreateBenchmarkHooks() => new(
        OnLog: AppendBenchmarkLog,
        OnPhase: SetBenchmarkLivePhase,
        OnAttemptStarted: () => Dispatcher.InvokeAsync(() =>
        {
            if (activePage == "benchmarks") RenderBenchmarks();
            if (IsVersusVisible) RenderVersus();
        }),
        OnFreshQuota: ApplyFreshQuotaAfterBenchmark,
        HasConcurrentActivity: HasConcurrentLocalActivity,
        GetCollector: GetOrCreateCollector);

    private Collector GetOrCreateCollector(ProviderKind provider) =>
        providers[provider].Collector ?? new Collector(provider);

    private void ApplyFreshQuotaAfterBenchmark(ProviderKind provider, QuotaSample sample)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!providers.TryGetValue(provider, out var state)) return;
            UpdateProviderLiveBadges(state, sample);
            RenderOverviewProvider(state, sample);
            ProcessQuotaAlertsAndTray(sample);
            if (state.Recording && state.Active is { } proc && !state.Stopping && !state.ManualRefreshPending)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await proc.StandardInput.WriteLineAsync("sample");
                        await proc.StandardInput.FlushAsync();
                    }
                    catch { }
                });
            }
        });
    }

    private async Task WaitForQuotaIfNeededAsync(
        ProviderKind provider,
        string pool,
        int thresholdPct,
        string stepTag,
        string logPrefix,
        CancellationToken token)
    {
        var sample = await BenchmarkExecutionService.ReadQuotaAsync(provider, GetOrCreateCollector).ConfigureAwait(false)
            ?? providers[provider].LatestSample;
        if (sample is null) return;
        var left5h = sample.Left(300, pool);
        var resetAt = sample.Window(300, pool).Date("resetsAt");
        if (!left5h.HasValue || left5h.Value >= thresholdPct) return;
        if (!resetAt.HasValue) return;

        var waitDuration = resetAt.Value - DateTimeOffset.UtcNow;
        if (waitDuration <= TimeSpan.Zero || waitDuration > TimeSpan.FromHours(6)) return;

        var resumeAt = resetAt.Value.AddSeconds(15);
        AppendBenchmarkLog(
            $"[CUOTA] {provider.DisplayName()} en {Percent(left5h)} (< {thresholdPct} %). Pausando cola hasta reinicio ({LocalTime(resumeAt)})…",
            logPrefix);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        resumeQuotaWaitTcs = tcs;
        await Dispatcher.InvokeAsync(() => RunUi.BenchmarkResumeWaitButton.Visibility = Visibility.Visible);
        try
        {
            while (!stopBenchmarkSuite && !token.IsCancellationRequested && !tcs.Task.IsCompleted)
            {
                var remaining = resumeAt - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero) break;
                var countdown = remaining.TotalHours >= 1
                    ? $"{(int)remaining.TotalHours} h {remaining.Minutes} m"
                    : $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))} m";
                SetBenchmarkLivePhase($"[CUOTA] Pausado ({provider.DisplayName()} {Percent(left5h)} < {thresholdPct}%) · reinicia en {countdown} ({stepTag})");
                var delay = Task.Delay(TimeSpan.FromSeconds(Math.Min(15, Math.Max(1, remaining.TotalSeconds))), token);
                await Task.WhenAny(delay, tcs.Task).ConfigureAwait(false);
            }
        }
        finally
        {
            resumeQuotaWaitTcs = null;
            await Dispatcher.InvokeAsync(() => RunUi.BenchmarkResumeWaitButton.Visibility = Visibility.Collapsed);
        }

        if (!stopBenchmarkSuite && !token.IsCancellationRequested)
            AppendBenchmarkLog("[CUOTA] Espera finalizada. Reanudando cola de benchmarks…", logPrefix);
    }

    private async void RunBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        var tasksToRun = SelectedExecutionTasks();
        if (!RunUi.BenchmarkRunButton.IsEnabled || tasksToRun.Length == 0) return;

        CustomBenchmarkSpec? customSpec = null;
        if (tasksToRun.Length == 1 && tasksToRun[0].IsCustom)
        {
            try { customSpec = ReadCustomBenchmarkSpec(); }
            catch (InvalidOperationException error)
            {
                RunUi.BenchmarkLiveProgressPanel.Visibility = Visibility.Visible;
                RunUi.BenchmarkRunStatus.Text = error.Message;
                return;
            }
        }

        SaveBenchmarkPreferences();
        var slots = ConfiguredVersusSlots();
        var anyUsesSkills = slots.Any(s => s.SkillMode != SkillMode.Without);
        var selectedSkills = anyUsesSkills ? GetSelectedBenchmarkSkills() : [];
        var rounds = SelectedRounds();
        var nativeTimeoutSeconds = SelectedNativeTimeoutSeconds();
        var quotaPauseEnabled = RunUi.BenchmarkQuotaPauseCheck?.IsChecked == true;
        var quotaPauseThreshold = SelectedQuotaPauseThresholdPct();
        var schedule = VersusEngine.BuildSchedule(slots, rounds);
        var parallel = tasksToRun.All(t => !t.UsesDocker) && RunUi.VersusParallelCheck.IsChecked == true;

        var queueId = "q-" + Guid.NewGuid().ToString("N");
        var queueItems = new List<PersistedQueueItem>(schedule.Length * tasksToRun.Length);
        foreach (var template in tasksToRun)
        {
            var batchId = "bm-" + Guid.NewGuid().ToString("N");
            for (var idx = 0; idx < schedule.Length; idx++)
            {
                var trial = schedule[idx];
                queueItems.Add(new PersistedQueueItem(
                    ItemId: $"{template.Id}|{idx}|{Guid.NewGuid():N}",
                    TaskId: template.Id,
                    BatchId: batchId,
                    Slot: trial.Slot,
                    Round: trial.Round,
                    Provider: trial.Option.Provider.ToString(),
                    QuotaPool: trial.Option.QuotaPool,
                    Model: trial.Option.Model,
                    EffortRaw: trial.Option.EffortRaw,
                    EffortLabel: trial.Option.EffortLabel,
                    VariantId: trial.Option.VariantId!,
                    WithSkills: trial.WithSkills,
                    SlotComparesSkills: slots[trial.Slot].SkillMode == SkillMode.Compare,
                    Status: "pending"));
            }
        }

        var persistedQueue = new PersistedBenchmarkQueue(
            QueueId: queueId,
            CreatedAt: DateTimeOffset.UtcNow,
            Rounds: rounds,
            NativeTimeoutSeconds: nativeTimeoutSeconds,
            QuotaPauseEnabled: quotaPauseEnabled,
            QuotaPauseThresholdPct: quotaPauseThreshold,
            Parallel: parallel,
            SelectedSkillPaths: selectedSkills.Select(s => s.FilePath).ToArray(),
            Items: queueItems.ToArray());

        if (customSpec is null)
            BenchmarkQueueStore.Save(persistedQueue);

        await ExecutePersistedQueueAsync(persistedQueue, customSpec, selectedSkills);
    }

    private void RefreshPendingQueueBanner()
    {
        if (RunUi.PendingQueueBanner is null) return;
        if (benchmarkSuiteRunning)
        {
            RunUi.PendingQueueBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var pending = BenchmarkQueueStore.LoadPending();
        if (pending is null || pending.PendingCount == 0)
        {
            RunUi.PendingQueueBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var pendingTasks = pending.Items
            .Where(i => string.Equals(i.Status, "pending", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.TaskId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        RunUi.PendingQueueSummaryText.Text =
            $"{pending.PendingCount} de {pending.Items.Length} corridas pendientes ({pendingTasks} {(pendingTasks == 1 ? "tarea" : "tareas")} · creada {LocalTime(pending.CreatedAt)}).";
        RunUi.PendingQueueBanner.Visibility = Visibility.Visible;
    }

    private void DiscardPendingQueue(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        BenchmarkQueueStore.Clear();
        RefreshPendingQueueBanner();
    }

    private async void ResumePendingQueue(object sender, RoutedEventArgs e)
    {
        if (benchmarkSuiteRunning) return;
        var pending = BenchmarkQueueStore.LoadPending();
        if (pending is null || pending.PendingCount == 0)
        {
            RefreshPendingQueueBanner();
            return;
        }
        if (pending.SelectedSkillPaths.Length > 0 && benchmarkSkillItems.Length == 0)
            LoadBenchmarkSkills();
        var pathSet = new HashSet<string>(pending.SelectedSkillPaths, StringComparer.OrdinalIgnoreCase);
        var selectedSkills = benchmarkSkillItems
            .Select(i => i.Skill)
            .Where(s => pathSet.Contains(s.FilePath))
            .ToArray();
        await ExecutePersistedQueueAsync(pending, customSpec: null, selectedSkills);
    }

    private async Task ExecutePersistedQueueAsync(
        PersistedBenchmarkQueue queue,
        CustomBenchmarkSpec? customSpec,
        SkillOption[] selectedSkills)
    {
        var pendingItems = queue.Items
            .Where(i => string.Equals(i.Status, "pending", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (pendingItems.Length == 0)
        {
            BenchmarkQueueStore.Clear();
            RefreshPendingQueueBanner();
            return;
        }

        var taskGroups = pendingItems.GroupBy(i => (i.TaskId, i.BatchId)).ToArray();
        var allCatalog = BenchmarkCatalog.Tasks;
        var hooks = CreateBenchmarkHooks();
        var persistUpdates = customSpec is null;
        var totalPlanned = pendingItems.Length;

        benchmarkTotalPlanned = totalPlanned;
        benchmarkDoneCount = 0;
        benchmarkPassedCount = 0;
        benchmarkFailedCount = 0;
        benchmarkAllPaused = false;

        stopBenchmarkSuite = false;
        benchmarkCancelCts = new CancellationTokenSource();
        var token = benchmarkCancelCts.Token;
        var stagedRoot = Path.Combine(Path.GetTempPath(), "quotalab-benchmark-" + Guid.NewGuid().ToString("N"));
        versusScopeMode = "race";
        ClearBenchmarkLog();
        RunUi.PendingQueueBanner.Visibility = Visibility.Collapsed;
        RunUi.BenchmarkLiveProgressPanel.Visibility = Visibility.Visible;
        SetBenchmarkRunnerState(true);
        StartBenchmarkClock(taskGroups.Length > 1
            ? $"Preparando cola de {taskGroups.Length} tareas ({totalPlanned} corridas)…"
            : $"Preparando {totalPlanned} {(totalPlanned == 1 ? "corrida" : "corridas")}…");

        try
        {
            Directory.CreateDirectory(stagedRoot);
            string? skillsDir = null, skillsLabel = null, skillsHash = null;
            if (selectedSkills.Length > 0)
            {
                var staged = BenchmarkStore.StageSkillsBundle(selectedSkills, Path.Combine(stagedRoot, "skills-bundle"),
                    benchmarkSkillItems.Select(i => i.Skill).ToArray());
                skillsDir = staged.BundleDir;
                skillsLabel = staged.SkillsLabel;
                skillsHash = staged.SkillsHash;
                AppendBenchmarkLog($"Skills seleccionadas: {skillsLabel} (#{skillsHash})");
            }

            var needsCodex = pendingItems.Any(i => i.Provider.Equals("Codex", StringComparison.OrdinalIgnoreCase));
            var needsAgy = pendingItems.Any(i => i.Provider.Equals("Antigravity", StringComparison.OrdinalIgnoreCase));
            var needsClaude = pendingItems.Any(i => i.Provider.Equals("ClaudeCode", StringComparison.OrdinalIgnoreCase));
            var distinctModelCount = pendingItems.Select(i => $"{i.Provider}|{i.Model}|{i.EffortRaw}").Distinct(StringComparer.OrdinalIgnoreCase).Count();

            for (var taskIdx = 0; taskIdx < taskGroups.Length; taskIdx++)
            {
                token.ThrowIfCancellationRequested();
                if (stopBenchmarkSuite) break;

                var group = taskGroups[taskIdx];
                var template = allCatalog.FirstOrDefault(t => string.Equals(t.Id, group.Key.TaskId, StringComparison.OrdinalIgnoreCase));
                if (template is null)
                {
                    AppendBenchmarkLog($"Tarea no encontrada en el catálogo: {group.Key.TaskId}. Omitida.");
                    foreach (var skip in group)
                        if (persistUpdates) BenchmarkQueueStore.MarkItemStatus(queue.QueueId, skip.ItemId, "failed");
                    continue;
                }

                var itemsForTask = group.ToArray();
                liveTrialTrackers = itemsForTask.Select((it, idx) => new LiveTrialTracker(
                    idx,
                    VersusEngine.SlotLetters[Math.Clamp(it.Slot, 0, VersusEngine.SlotLetters.Length - 1)],
                    it.Model,
                    it.EffortLabel,
                    it.WithSkills)).ToArray();
                await Dispatcher.InvokeAsync(RenderLiveProgressStrip);

                var taskCustomSpec = template.IsCustom ? customSpec : null;
                var batchId = group.Key.BatchId;
                plannedBatchId = selectedVersusBatchId = batchId;
                plannedTrials = itemsForTask.Select(it =>
                {
                    var pk = ProviderKindExtensions.TryParseName(it.Provider, out var parsed) ? parsed : ProviderKind.Codex;
                    var opt = versusOptions.FirstOrDefault(o =>
                            o.Provider == pk
                            && o.Model.Equals(it.Model, StringComparison.OrdinalIgnoreCase)
                            && o.EffortRaw.Equals(it.EffortRaw, StringComparison.OrdinalIgnoreCase))
                        ?? new VersusOption($"{pk}|{it.Model}|{it.EffortRaw}", pk, pk.Tag(), pk.DisplayName(),
                            it.Model, it.EffortRaw, it.EffortLabel, it.VariantId, it.QuotaPool);
                    return new PlannedTrial(opt, it.Slot, it.Round, it.WithSkills);
                }).ToArray();
                var taskPrefix = taskGroups.Length > 1 ? $"Tarea {taskIdx + 1}/{taskGroups.Length} ({VersusEngine.ShortTaskName(template.Id)}) · " : "";

                var indexedItems = itemsForTask.Select((it, idx) => (Item: it, Index: idx)).ToArray();
                var lanes = indexedItems.GroupBy(x => (x.Item.Provider.ToLowerInvariant(), x.Item.QuotaPool.ToLowerInvariant())).ToArray();
                var parallel = !template.UsesDocker && queue.Parallel && lanes.Length > 1;

                AppendBenchmarkLog($"{taskPrefix}{taskCustomSpec?.TaskId ?? template.Id} · {itemsForTask.Length} corridas · "
                    + (parallel ? $"{lanes.Length} grupos de cuota en paralelo" : "Ejecución en serie"));

                var taskStage = Path.Combine(stagedRoot, $"task-{taskIdx}");
                Directory.CreateDirectory(taskStage);
                foreach (var tr in liveTrialTrackers)
                {
                    tr.SupportsMidRunPause = !template.UsesDocker;
                    tr.PauseFlagPath = template.UsesDocker ? null : Path.Combine(taskStage, $"pause-{tr.Index}.flag");
                    SyncTrialPauseFlag(tr, benchmarkAllPaused || tr.PausedByUser);
                }
                var prereqs = await BenchmarkExecutionService.PreparePrereqsAsync(
                    needsCodex, needsAgy, needsClaude, template, taskStage, hooks, token);

                async Task RunLaneAsync(IEnumerable<(PersistedQueueItem Item, int Index)> lane)
                {
                    try
                    {
                        foreach (var (item, trialIndex) in lane)
                        {
                            token.ThrowIfCancellationRequested();
                            if (stopBenchmarkSuite) return;
                            var provKind = ProviderKindExtensions.TryParseName(item.Provider, out var parsed) ? parsed : ProviderKind.Codex;
                            var tracker = liveTrialTrackers[trialIndex];
                            var letter = VersusEngine.SlotLetters[Math.Clamp(item.Slot, 0, VersusEngine.SlotLetters.Length - 1)];
                            var stepTag = $"{taskPrefix}Ronda {item.Round}/{queue.Rounds} · {letter} · {item.Model} ({item.EffortLabel})";
                            var skillTag = item.WithSkills ? "Con skills" : "Sin skills";
                            var logPrefix = $"[{letter} · {skillTag}]";

                            await WaitWhileTrialPausedAsync(tracker, stepTag, token);
                            token.ThrowIfCancellationRequested();
                            if (stopBenchmarkSuite) return;

                            if (queue.QuotaPauseEnabled)
                            {
                                await WaitForQuotaIfNeededAsync(provKind, item.QuotaPool, queue.QuotaPauseThresholdPct, stepTag, logPrefix, token);
                                token.ThrowIfCancellationRequested();
                                if (stopBenchmarkSuite) return;
                            }

                            tracker.State = "running";
                            await Dispatcher.InvokeAsync(RenderLiveProgressStrip);

                            var ctx = new BenchmarkAttemptContext(
                                provKind, item.QuotaPool, item.Model, item.EffortRaw, item.EffortLabel, item.VariantId,
                                distinctModelCount == 1 ? "Suite" : "Versus",
                                template, taskCustomSpec, item.WithSkills ? skillsDir : null,
                                item.WithSkills ? skillsLabel ?? skillTag : skillTag, item.WithSkills ? skillsHash : null,
                                $"bm-{Guid.NewGuid():N}", $"{stepTag} · {skillTag}", taskStage,
                                prereqs.HarborTaskDir, prereqs.HarborTaskRef, prereqs.UvxPath,
                                prereqs.CodexBinary, prereqs.CodexAuthPath, prereqs.AgyBinary, prereqs.AgyVersion, prereqs.ClaudeBinary,
                                batchId, logPrefix, new BenchmarkTrial(item.Slot, item.Round, queue.Rounds, item.SlotComparesSkills),
                                queue.NativeTimeoutSeconds, tracker.PauseFlagPath);

                            var result = await BenchmarkExecutionService.ExecuteSingleAttemptAsync(ctx, hooks, token);
                            if (persistUpdates)
                                BenchmarkQueueStore.MarkItemStatus(queue.QueueId, item.ItemId, result.Passed == true ? "completed" : "failed");

                            Interlocked.Increment(ref benchmarkDoneCount);
                            if (result.Passed == true) Interlocked.Increment(ref benchmarkPassedCount);
                            else if (result.Passed == false) Interlocked.Increment(ref benchmarkFailedCount);

                            var isTimeout = Ui.IsTimeoutRun(result);
                            liveTrialTrackers[trialIndex].State = result.Passed == true ? "passed"
                                : isTimeout ? "timeout"
                                : result.Passed == false ? "failed"
                                : "other";
                            liveTrialTrackers[trialIndex].ScoreText = result.Evaluation is { Completed: { } completed, Total: > 0 }
                                ? $"{completed}/{result.Evaluation.Total}"
                                : isTimeout ? "tiempo" : "";

                            var outcome = result.Passed switch
                            {
                                true => "Aprobada",
                                false => isTimeout ? "Tiempo agotado" : "Falló",
                                _ => result.RunStatus ?? "Sin evaluar",
                            };
                            var score = result.Evaluation is { Completed: { } comp, Total: > 0 }
                                ? $" · {comp}/{result.Evaluation.Total} tests" : "";
                            var usage = FormatBenchmarkQuota(result.Attempt);
                            AppendBenchmarkLog($"{stepTag} · {outcome}{score}" + (usage.Length > 0 ? $" · {usage}" : ""),
                                ctx.LogPrefix);
                            await Dispatcher.InvokeAsync(() =>
                            {
                                RenderLiveProgressStrip();
                                if (IsVersusVisible) RenderVersus();
                            });
                        }
                    }
                    catch
                    {
                        stopBenchmarkSuite = true;
                        throw;
                    }
                }

                if (parallel) await Task.WhenAll(lanes.Select(RunLaneAsync));
                else await RunLaneAsync(indexedItems);
            }

            StopBenchmarkClock();
            var done = Volatile.Read(ref benchmarkDoneCount);
            var passed = Volatile.Read(ref benchmarkPassedCount);
            RunUi.BenchmarkRunStatus.Text = stopBenchmarkSuite && done < totalPlanned
                ? $"Prueba detenida. {done} de {totalPlanned} corridas guardadas (cola restante conservada para reanudar)."
                : $"{done} de {totalPlanned} {(done == 1 ? "corrida guardada" : "corridas guardadas")}.";
            NotifyBenchmarkSuiteFinished(done, totalPlanned, passed, stopBenchmarkSuite && done < totalPlanned);
        }
        catch (OperationCanceledException)
        {
            StopBenchmarkClock();
            var done = Volatile.Read(ref benchmarkDoneCount);
            var passed = Volatile.Read(ref benchmarkPassedCount);
            var reason = token.IsCancellationRequested ? "Prueba cancelada." : "El intento agotó el tiempo.";
            AppendBenchmarkLog(reason);
            RunUi.BenchmarkRunStatus.Text = $"{reason} {done} de {totalPlanned} corridas completadas.";
            NotifyBenchmarkSuiteFinished(done, totalPlanned, passed, cancelled: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException or JsonException)
        {
            StopBenchmarkClock();
            AppendBenchmarkLog("Error: " + error.Message);
            RunUi.BenchmarkRunStatus.Text = error.Message;
        }
        catch (Exception error)
        {
            StopBenchmarkClock();
            App.LogCrash("RunBenchmarkSuite", error);
            AppendBenchmarkLog("Error inesperado: " + error.Message);
            RunUi.BenchmarkRunStatus.Text = "Error inesperado al ejecutar la prueba (detalle guardado en crash.log).";
        }
        finally
        {
            StopBenchmarkClock();
            benchmarkAllPaused = false;
            foreach (var tr in liveTrialTrackers) { tr.PausedByUser = false; SyncTrialPauseFlag(tr, false); }
            resumeQuotaWaitTcs?.TrySetCanceled();
            resumeQuotaWaitTcs = null;
            RunUi.BenchmarkResumeWaitButton.Visibility = Visibility.Collapsed;
            try { if (Directory.Exists(stagedRoot)) Directory.Delete(stagedRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            benchmarkCancelCts.Dispose();
            benchmarkCancelCts = null;
            SetBenchmarkRunnerState(false);
            RenderLiveProgressStrip();
            RefreshPendingQueueBanner();
            if (activePage == "benchmarks") RenderBenchmarks();
        }
    }

    private bool HasConcurrentLocalActivity(ProviderKind provider, DateTimeOffset from, DateTimeOffset to)
    {
        var state = providers[provider];
        if (state.CurrentInteractions.ValueKind != JsonValueKind.Object) return false;
        foreach (var turn in state.CurrentInteractions.Rows("turns"))
        {
            var start = turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("firstRequestAt");
            var end = turn.Date("endedAt") ?? turn.Date("lastRequestAt") ?? DateTimeOffset.UtcNow;
            if (start is null) continue;
            if (start.Value < to && end > from) return true;
        }
        return false;
    }

    private void SetBenchmarkRunnerState(bool running)
    {
        benchmarkSuiteRunning = running;
        RunUi.BenchmarkTaskPicker.IsEnabled = RunUi.BenchmarkRoundsInput.IsEnabled = RunUi.BenchmarkRoundsDecBtn.IsEnabled =
            RunUi.BenchmarkRoundsIncBtn.IsEnabled = RunUi.BenchmarkCustomPanel.IsEnabled = !running;
        if (RunUi.BenchmarkQueueExpander is not null) RunUi.BenchmarkQueueExpander.IsEnabled = !running;
        if (RunUi.BenchmarkTimeoutPreset is not null)
            RunUi.BenchmarkTimeoutPreset.IsEnabled = !running && !SelectedExecutionTasks().All(t => t.UsesDocker);
        if (RunUi.BenchmarkTimeoutInput is not null)
            RunUi.BenchmarkTimeoutInput.IsEnabled = !running && !SelectedExecutionTasks().All(t => t.UsesDocker);
        RunUi.BenchmarkSkillsDrawer.IsEnabled = !running;
        ActivityUi.ActProvCodexBtn.IsEnabled = ActivityUi.ActProvAgBtn.IsEnabled = !running;
        if (ActivityUi.ActProvClaudeBtn is not null) ActivityUi.ActProvClaudeBtn.IsEnabled = !running;
        RunUi.BenchmarkPauseAllButton.IsEnabled = RunUi.BenchmarkStopButton.IsEnabled = RunUi.BenchmarkCancelButton.IsEnabled = running;
        RunUi.BenchmarkPauseAllButton.Visibility = RunUi.BenchmarkStopButton.Visibility = RunUi.BenchmarkCancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (BenchmarkNavBadge is not null)
        {
            BenchmarkNavBadge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            Motion.SetPulse(BenchmarkNavBadge, running);
        }
        if (IsVersusVisible) RenderVersus();
        else UpdateBenchmarkControls();
    }

    private void StopBenchmarkSuite(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        resumeQuotaWaitTcs?.TrySetResult();
        RunUi.BenchmarkStopButton.IsEnabled = false;
        RunUi.BenchmarkRunStatus.Text = "La serie se detendrá al terminar y guardar el intento actual.";
    }

    private void CancelBenchmarkAttempt(object sender, RoutedEventArgs e)
    {
        stopBenchmarkSuite = true;
        benchmarkAllPaused = false;
        foreach (var tr in liveTrialTrackers) { tr.PausedByUser = false; SyncTrialPauseFlag(tr, false); }
        resumeQuotaWaitTcs?.TrySetResult();
        RunUi.BenchmarkPauseAllButton.IsEnabled = RunUi.BenchmarkStopButton.IsEnabled = RunUi.BenchmarkCancelButton.IsEnabled = false;
        RunUi.BenchmarkRunStatus.Text = "Cancelando intento en curso y cerrando subprocesos…";
        try { benchmarkCancelCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}

using System.Globalization;
using System.Windows;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Views.Benchmarks;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab;

public partial class MainWindow
{
    private sealed record DraftSlot(string Provider, string Model, string Effort, SkillMode Mode, string? SkillsHash, string? Variant = null);
    private sealed record ExperimentDraft(string TaskId, DraftSlot[] Slots, int Rounds, int? Timeout);
    private ExperimentDraft? preparedExperiment;

    private void RepeatExperiment(JournalEntry entry)
    {
        if (entry.Runs.Length == 0 || benchmarkSuiteRunning) return;
        var slots = entry.Runs.GroupBy(r => (r.Trial?.Slot, r.Attempt.Provider, r.Attempt.Model, r.Protocol?.Variant,
                Effort: VersusEngine.NormalizeEffortKey(r.Attempt.Effort)))
            .OrderBy(g => g.Key.Slot)
            .Select(group =>
            {
                var with = group.FirstOrDefault(r => r.Attempt.HasSkills);
                var ab = group.Any(r => r.Trial?.ComparesSkills == true) || with != null && group.Any(r => !r.Attempt.HasSkills);
                return new DraftSlot(group.Key.Provider, group.Key.Model, group.Key.Effort,
                    ab ? SkillMode.Compare : with == null ? SkillMode.Without : SkillMode.With, with?.Attempt.SkillsHash, group.Key.Variant);
            }).ToArray();
        var rounds = entry.Runs.Max(r => r.Trial?.Rounds ?? 1);
        StartDraft(new(entry.Runs[0].Task, slots, rounds, entry.Runs[0].Protocol?.TimeoutSeconds));
    }

    private void PrepareMatrixRun(string taskId, string provider, string model, string effort, string? skillsHash)
    {
        var mode = string.IsNullOrWhiteSpace(skillsHash) ? SkillMode.Without : SkillMode.With;
        StartDraft(new(taskId, [new(provider, model, effort, mode, skillsHash)], 1, null));
    }

    private void StartDraft(ExperimentDraft draft)
    {
        if (benchmarkSuiteRunning) { OpenTracking(); return; }
        BeginCatalogBenchmark();
        var task = RunUi.BenchmarkTaskPicker.Items.OfType<TaskTemplate>().FirstOrDefault(t => t.Id == draft.TaskId);
        if (task is not { CanRunIsolated: true, IsCustom: false })
        {
            DraftNotice("Esta tarea ya no está disponible en el catálogo para los agentes instalados.");
            return;
        }
        RunUi.QueueSearch.Clear();
        RunUi.TaskMode.SelectedIndex = 0;
        RunUi.BenchmarkTaskPicker.SelectedItem = task;
        RunUi.ShowStep(1);
        preparedExperiment = draft;
        RenderVersus();
    }

    // Called after the provider catalogs have loaded. Leaving the editor cancels the request.
    private void ApplyPreparedExperiment(VersusOption[] available)
    {
        if (preparedExperiment is not { } draft) return;
        preparedExperiment = null;
        if (benchmarkSuiteRunning || RunUi.BenchmarkTaskPicker.SelectedItem is not TaskTemplate task || task.Id != draft.TaskId) return;
        var restored = new List<VersusSlotState>();
        foreach (var slot in draft.Slots)
        {
            var option = available.FirstOrDefault(o => o.Provider.ToString().Equals(slot.Provider, StringComparison.OrdinalIgnoreCase)
                && (slot.Variant is { Length: > 0 } variant
                    ? string.Equals(o.VariantId, variant, StringComparison.OrdinalIgnoreCase)
                    : o.Model.Equals(slot.Model, StringComparison.OrdinalIgnoreCase) || string.Equals(o.VariantId, slot.Model, StringComparison.OrdinalIgnoreCase))
                && o.EffortRaw == VersusEngine.NormalizeEffortKey(slot.Effort));
            if (option == null || restored.Count >= VersusEngine.SlotLetters.Length || restored.Any(s => s.OptionKey == option.Key))
            {
                DraftNotice($"Revisá los modelos. No se pudo recuperar la configuración de {slot.Model} ({slot.Effort}).");
                return;
            }
            restored.Add(new() { OptionKey = option.Key, SkillMode = slot.Mode });
        }

        var needsSkills = draft.Slots.Where(s => s.Mode != SkillMode.Without).ToArray();
        if (needsSkills.Length > 0) LoadBenchmarkSkills();
        var digest = needsSkills.Length > 0 ? BenchmarkStore.SkillsDigest(GetSelectedBenchmarkSkills()) : null;
        var reviewSkills = needsSkills.Any(s => string.IsNullOrWhiteSpace(s.SkillsHash)
            || !string.Equals(s.SkillsHash, digest, StringComparison.OrdinalIgnoreCase));
        versusSlotsRestored = true;
        versusSlots.Clear();
        versusSlots.AddRange(restored);
        globalSkillsMode = restored.Select(s => s.SkillMode).Distinct().Count() > 1 ? "per_model"
            : restored[0].SkillMode switch { SkillMode.With => "on", SkillMode.Compare => "ab", _ => "off" };
        benchmarkRoundsValue = Math.Clamp(draft.Rounds, 1, 20);
        RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);
        if (!task.UsesDocker && draft.Timeout is int seconds && seconds is 0 or >= 300 and <= 21600 && seconds % 60 == 0)
        {
            if (!SelectTimeoutPresetByTag(seconds.ToString(CultureInfo.InvariantCulture)))
            {
                SelectTimeoutPresetByTag("custom");
                benchmarkTimeoutMinutesValue = seconds / 60;
                RunUi.BenchmarkTimeoutInput.Text = benchmarkTimeoutMinutesValue.ToString(CultureInfo.InvariantCulture);
            }
        }
        RunUi.VersusParallelCheck.IsChecked = false;
        if (reviewSkills)
            DraftNotice("Se recuperaron los modelos. Las skills actuales no coinciden con las de la prueba. Revisá la selección antes de continuar.");
        else
        {
            RunUi.ShowStep(2);
            if (!task.UsesDocker && draft.Timeout is int limit && limit != SelectedNativeTimeoutSeconds())
                DraftNotice("El tiempo del intento anterior difiere del límite actual. Revisalo antes de ejecutar.");
        }
        SaveBenchmarkPreferences();
    }

    private void DraftNotice(string message)
    {
        RunUi.BenchmarkSetupError.Text = message;
        RunUi.BenchmarkSetupError.Visibility = Visibility.Visible;
    }
}

using System.Globalization;
using System.Windows;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Views.Benchmarks;
using static QuotaLab.Core.Formatting.Formatters;
using SkillMode = QuotaLab.Modules.Benchmarks.Domain.BenchmarkSkillMode;

namespace QuotaLab;

public partial class MainWindow
{
    private sealed record DraftSlot(string Provider, string Model, string Effort, SkillMode Mode, string? SkillsHash,
        string? Variant = null, string[]? Skills = null, string? Label = null);

    private sealed record ExperimentDraft(string[] TaskIds, DraftSlot[] Slots, int Rounds, int? Timeout, int Parallelism);
    private ExperimentDraft? preparedExperiment;

    private static DraftSlot RecoverSlot(BenchmarkRun run, bool compare)
    {
        var attempt = run.Attempt;
        return new(attempt.Provider, attempt.Model, attempt.Effort,
            compare ? SkillMode.Compare : attempt.HasSkills ? SkillMode.With : SkillMode.Without,
            run.Protocol?.SkillsDigest ?? attempt.SkillsHash, run.Protocol?.Variant, run.Trial?.SkillNames, attempt.SkillsLabel);
    }

    private void RepeatExperiment(JournalEntry entry)
    {
        if (entry.Runs.Length == 0) return;
        var suite = BenchmarkBatch.ForAttempt(entry.Runs[0], estimateHistory);
        if (BenchmarkBatch.IncompleteReason(suite) == null)
            RepeatSuite(BenchmarkBatch.Latest(entry.Runs));
    }

    private void RepeatSuite(BenchmarkRun[] runs)
    {
        if (runs.Length == 0 || benchmarkSuiteRunning) return;
        var slots = runs.GroupBy(r => (r.Trial?.Slot, r.Attempt.Provider, r.Attempt.Model, r.Protocol?.Variant,
                Effort: NormalizeEffortKey(r.Attempt.Effort)))
            .OrderBy(g => g.Key.Slot)
            .Select(group =>
            {
                var with = group.FirstOrDefault(r => r.Attempt.HasSkills);
                bool compare = group.Any(r => r.Trial?.ComparesSkills == true) || with != null && group.Any(r => !r.Attempt.HasSkills);
                return RecoverSlot(with ?? group.First(), compare);
            }).ToArray();
        var rounds = runs.Max(r => r.Trial?.Rounds ?? 1);
        StartDraft(new(runs.Select(r => r.Task).Distinct().ToArray(), slots, rounds, runs[0].Protocol?.TimeoutSeconds,
            runs[0].Trial?.Parallelism ?? 1));
    }

    // Desde el ranking se completa solo la configuración que originó esa fila.
    private void PrepareHistoricConfiguration(BenchmarkRun run, string[] tasks) =>
        StartDraft(new(tasks, [RecoverSlot(run, compare: false)], 1, run.Protocol?.TimeoutSeconds, run.Trial?.Parallelism ?? 1));

    private bool unresolvedDraft;

    private void InvalidateDraft(string message)
    {
        unresolvedDraft = true;
        versusSlotsRestored = true;
        versusSlots.Clear();
        renderedPickerSignatures = [];
        DraftNotice(message);
    }

    private void StartDraft(ExperimentDraft draft)
    {
        if (!PrepareTasks(draft.TaskIds)) return;
        preparedExperiment = draft;
        RenderVersus();
    }

    // Called after the provider catalogs have loaded. Leaving the editor cancels the request.
    private void ApplyPreparedExperiment(VersusOption[] available)
    {
        if (preparedExperiment is not { } draft) return;
        preparedExperiment = null;
        var selected = SelectedExecutionTasks();
        if (benchmarkSuiteRunning || !draft.TaskIds.ToHashSet().SetEquals(selected.Select(t => t.Id))) return;
        var native = selected.Any(t => !t.UsesDocker);
        var needsSkills = draft.Slots.Any(s => s.Mode != SkillMode.Without);
        var availableSkills = needsSkills ? AvailableBenchmarkSkills().Values.ToArray() : [];
        var restored = new List<VersusSlotState>();
        foreach (var slot in draft.Slots)
        {
            var option = available.FirstOrDefault(o => o.Provider.ToString().Equals(slot.Provider, StringComparison.OrdinalIgnoreCase)
                && (slot.Variant is { Length: > 0 } variant
                    ? string.Equals(o.VariantId, variant, StringComparison.OrdinalIgnoreCase)
                    : o.Model.Equals(slot.Model, StringComparison.OrdinalIgnoreCase) || string.Equals(o.VariantId, slot.Model, StringComparison.OrdinalIgnoreCase))
                && o.EffortRaw == NormalizeEffortKey(slot.Effort));
            if (option == null)
            {
                InvalidateDraft($"Revisá los modelos. No se pudo recuperar la configuración de {slot.Model} ({slot.Effort}).");
                return;
            }
            var entry = new VersusSlotState { OptionKey = option.Key };
            if (slot.Mode != SkillMode.Without)
            {
                var paths = BenchmarkStore.MatchPreviousSkills(availableSkills, slot.Skills, slot.Label, slot.SkillsHash);
                if (paths != null) entry.SetSkills(paths, compareAB: slot.Mode == SkillMode.Compare);
                else
                {
                    InvalidateDraft($"No pudimos verificar las skills de {slot.Model}. Elegí la configuración para repetir la prueba.");
                    return;
                }
            }
            restored.Add(entry);
        }

        keepProjectSelection = false;
        unresolvedDraft = false;
        renderedPickerSignatures = [];
        versusSlotsRestored = true;
        versusSlots.Clear();
        versusSlots.AddRange(restored);
        benchmarkRoundsValue = Math.Max(draft.Rounds, 1);
        RunUi.BenchmarkRoundsInput.Text = benchmarkRoundsValue.ToString(CultureInfo.InvariantCulture);
        if (native && draft.Timeout is int seconds && seconds is 0 or >= 300 and <= 21600 && seconds % 60 == 0)
        {
            if (!SelectTimeoutPresetByTag(seconds.ToString(CultureInfo.InvariantCulture)))
            {
                SelectTimeoutPresetByTag("custom");
                benchmarkTimeoutMinutesValue = seconds / 60;
                RunUi.BenchmarkTimeoutInput.Text = benchmarkTimeoutMinutesValue.ToString(CultureInfo.InvariantCulture);
            }
        }
        RunUi.ExecutionPicker.Parallelism = draft.Parallelism;
        if (native && draft.Timeout is int limit && limit != SelectedNativeTimeoutSeconds())
            DraftNotice("El tiempo del intento anterior difiere del límite actual. Revisalo antes de ejecutar.");
        SaveBenchmarkPreferences();
    }

    private void DraftNotice(string message)
    {
        RunUi.BenchmarkSetupError.Text = message;
        RunUi.BenchmarkSetupError.Visibility = Visibility.Visible;
    }
}

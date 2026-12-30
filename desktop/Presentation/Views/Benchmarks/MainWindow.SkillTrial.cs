using System.Globalization;
using System.IO;
using System.Windows;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;

namespace QuotaLab;

public partial class MainWindow
{
    private void OpenSkillTrial(FrameworkElement anchor, string? skill, string? task = null)
    {
        var form = new SkillTrialView(skill ?? "", chooseSkill: true);
        ActivityDialogs.Open(anchor, "Probar una skill", 720, form);
        LoadSkillTrial(form, () => ActivityDialogs.CurrentContent == form, task: task);
    }

    private void OpenSkillTrial(SkillCardView card, string name, BenchmarkRun? previous)
    {
        var original = card.Content;
        var form = new SkillTrialView(name);
        form.Back.Click += (_, _) =>
        {
            card.Content = original;
            card.ActivityTab.Focus();
        };
        card.Content = form;
        form.Back.Focus();
        LoadSkillTrial(form, () => ActivityDialogs.CurrentContent == card && card.Content == form, previous);
    }

    private async void LoadSkillTrial(SkillTrialView form, Func<bool> current, BenchmarkRun? previous = null, string? task = null)
    {
        bool Active() => !closing && current();
        form.Close.Click += (_, _) => ActivityDialogs.Close();
        if (benchmarkSuiteRunning)
        {
            form.Controller.Unavailable("Ya hay una prueba en curso. Esperá a que termine para preparar otra.");
            return;
        }
        try
        {
            var folder = benchmarkSkillsFolder ?? AppSettings.Load().Benchmarks.SkillsFolder;
            var discover = Task.Run(() => DiscoverBenchmarkSkills(folder));
            await Task.WhenAll(discover, EnsureVersusCatalogsAsync()).ConfigureAwait(false);
            var skills = await discover.ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (!Active()) return;
                form.Controller.Populate(BenchmarkCatalog.Tasks, AvailableEditorModels(), skills, previous, task);
                form.Controller.Prepared += selection =>
                {
                    if (Active()) PrepareSkillTrial(form, selection, skills);
                };
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (!Active()) return;
                App.LogCrash("OpenSkillTrial", ex);
                form.Controller.Unavailable("No se pudo cargar el catálogo. Revisá los agentes y las carpetas de skills.");
            });
        }
    }

    private void PrepareSkillTrial(SkillTrialView form, SkillTrialController.Selection selection, SkillOption[] skills)
    {
        var available = AvailableEditorModels();
        if (benchmarkSuiteRunning || LoadingVersusCatalogs || selection.Choices.Any(c => !available.Contains(c.Option)))
        {
            form.Controller.Unavailable("Cambió la disponibilidad de los modelos. Volvé a abrir la prueba.");
            return;
        }
        if (!File.Exists(selection.Choices[0].Skills[0]))
        {
            form.Controller.Unavailable("La skill ya no está disponible. Volvé a abrir la prueba.");
            return;
        }
        ActivityDialogs.Close();
        benchmarkSkillsByPath = skills.ToDictionary(s => s.FilePath, StringComparer.OrdinalIgnoreCase);
        renderedPickerSignatures = [];
        SelectPage("benchmarks");
        if (!PrepareTasks([selection.TaskId])) return;
        RunUi.ExecutionPicker.Parallelism = 1;
        RunUi.ExecutionPicker.RoundsInput.Text = selection.Rounds.ToString(CultureInfo.InvariantCulture);
        SetConfigurations(selection.Choices);
        RenderVersus();
    }
}

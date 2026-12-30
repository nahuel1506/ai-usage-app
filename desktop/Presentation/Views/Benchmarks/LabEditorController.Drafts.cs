using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private string? draftName;
    private readonly List<string> recentFolders = [];

    private void SetDraft(string? name)
    {
        draftName = name;
        view.SaveButton.Content = name == null ? "Guardar borrador" : "Guardar cambios";
        view.SaveButton.ToolTip = name;
        if (name != null && !view.Embedded) view.LoadButton.Visibility = Visibility.Visible;
    }

    private void CheckDrafts() => TryEdit(() =>
        view.LoadButton.Visibility = !view.Embedded && service.Templates().Count > 0 ? Visibility.Visible : Visibility.Collapsed);

    private void SaveDraft() => SaveDraft(ReadSpec(), draftName);

    private void SaveDraft(LabSpec spec, string? previousName)
    {
        service.SaveTemplate(spec, previousName);
        view.LegacyNotice.Visibility = Visibility.Collapsed;
        SetDraft(spec.Name);
        ExperimentName = spec.Name;
        ShowMessage($"Borrador guardado en este equipo · {spec.Name}");
    }

    private void SaveAs()
    {
        var name = new TextBox { Text = ExperimentName, MaxLength = 120 };
        System.Windows.Automation.AutomationProperties.SetName(name, "Nombre del borrador");
        var sheet = new LabProjectSheet(view.LoadButton, "IconTaskGeo", "Guardar como",
            "Elegí un nombre para esta prueba.", name);
        sheet.CancelButton.Visibility = Visibility.Visible;
        sheet.ConfirmButton.Content = "Guardar";
        bool Save(bool copy)
        {
            var title = name.Text.Trim();
            if (title.Length == 0) { sheet.Notify("Escribí un nombre para el borrador."); return false; }
            if (copy && title.Equals(draftName, StringComparison.OrdinalIgnoreCase))
                title = $"{title} (copia)";
            SaveDraft(ReadSpec() with { Name = title }, copy ? null : draftName);
            return true;
        }
        if (draftName != null)
            sheet.AddAction("Guardar una copia", () =>
            {
                try { if (Save(true)) sheet.Close(); }
                catch (Exception ex) when (LabRulesPanel.IsStorageError(ex)) { sheet.Notify(ex.Message); }
            }, "IconCopyGeo");
        sheet.Apply = () => Save(false);
        sheet.Show(480);
        name.Focus();
        name.SelectAll();
    }

    private void OpenDrafts()
    {
        var saved = service.Templates();
        if (saved.Count == 0)
        {
            view.LoadButton.Visibility = Visibility.Collapsed;
            ShowMessage("Ya no hay borradores en este equipo.");
            return;
        }
        var list = new LabSavedList();
        var sheet = new LabProjectSheet(view.LoadButton, "IconOpenHistoryGeo", "Borradores",
            "Elegí uno para reemplazar la prueba en edición y cargar las reglas actuales de su carpeta.", list);
        var icon = (Geometry)view.FindResource("IconTaskGeo");
        list.Entries.ItemsSource = saved.Select(spec =>
        {
            var runs = BenchmarkGuideSummary.RunsLabel(spec.AttemptCount);
            if (spec.Rounds > 1) runs += $" en {spec.Rounds} rondas";
            runs += $" · {BenchmarkExecutionPicker.Summary(spec.Parallelism, spec.Candidates.Length)}";
            var timeout = spec.Timeout == 0 ? "Ilimitado" : $"{spec.Timeout:N0} s por ejecución";
            return new LabSavedEntry(spec.Name, spec.Source, $"{runs} · {timeout}", icon,
                () => { sheet.Close(); Edit(spec, fromDraft: true); });
        }).ToArray();
        sheet.ConfirmButton.Visibility = Visibility.Collapsed;
        sheet.AddAction("Nueva prueba", () =>
        {
            sheet.Close();
            TryEdit(() => ChooseProject(newTest: true));
        }, "IconLabGeo");
        if (view.SaveButton.IsEnabled && view.SourceBox.Text.Length > 0 && !string.IsNullOrWhiteSpace(view.Prompt.Text))
            sheet.AddAction("Guardar como…", () => { sheet.Close(); SaveAs(); }, "IconCopyGeo");
        sheet.Show();
    }

    internal void NewProject(string folder, string name = "", string prompt = "")
    {
        if (IsRunning) return;
        copiesDirectory = DefaultDestination;
        SetDraft(null);
        category = "";
        criteria = [];
        view.Blind.IsChecked = false;
        view.ExecutionPicker.Parallelism = 1;
        view.ExecutionPicker.RoundsInput.Text = "1";
        view.LegacyNotice.Visibility = Visibility.Collapsed;
        view.ExecutionPicker.TimeoutBox.Text = "0";
        view.Prompt.Text = prompt.Trim();
        ChangeProject(folder);
        ExperimentName = name;
    }

    private void ChooseProject(bool newTest = false)
    {
        var source = view.SourceBox.Text;
        var known = view.RulesPanel.Rules.OtherProjects;
        var choices = recentFolders.Prepend(source).Concat(known.Select(t => t.Source))
            .Concat(service.Templates().Select(t => t.Source))
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists).Take(12).ToArray();
        void Select(string folder)
        {
            if (newTest)
            {
                NewProject(folder);
                view.Prompt.Focus();
            }
            else ChangeProject(folder);
        }
        bool Browse()
        {
            if (SelectFolder("Elegí el proyecto o creá una carpeta vacía") is not { } folder) return false;
            Select(folder);
            return true;
        }
        if (choices.Length == 0) { Browse(); return; }
        var list = new LabSavedList();
        var sheet = new LabProjectSheet(view.ProjectButton, "IconFolderGeo",
            newTest ? "Nueva prueba" : "Carpeta de origen",
            newTest ? "Elegí dónde empezar. Conservás los modelos y empezás con una consigna en blanco."
                    : "Conservás la consigna y los modelos. Se cargan las reglas de la carpeta que elijas.", list);
        var mark = (Geometry)view.FindResource("IconFolderGeo");
        list.Entries.ItemsSource = choices.Select(path =>
        {
            var active = string.Equals(path, source, StringComparison.OrdinalIgnoreCase);
            var count = active ? view.RulesPanel.Rules.Project.Length :
                known.FirstOrDefault(item => item.Source.Equals(path, StringComparison.OrdinalIgnoreCase))?.Rules.Length ?? 0;
            var label = count == 1 ? "1 regla propia" : $"{count} reglas propias";
            return new LabSavedEntry(ProjectName(path), path, active ? $"Actual · {label}" : label, mark,
                () => { sheet.Close(); Select(path); });
        }).ToArray();
        sheet.ConfirmButton.Content = "Explorar carpetas";
        sheet.Apply = Browse;
        sheet.AddAction("Crear carpeta vacía", () =>
        {
            if (SelectFolder("Usá Nueva carpeta para crear una carpeta vacía y elegila") is not { } path) return;
            try
            {
                if (Directory.EnumerateFileSystemEntries(path).Any())
                {
                    sheet.Notify("La carpeta tiene archivos. Elegí una vacía o usá Explorar carpetas.");
                    return;
                }
                sheet.Close();
                Select(path);
            }
            catch (Exception ex) when (LabRulesPanel.IsStorageError(ex)) { sheet.Notify(ex.Message); }
        }, "IconFolderGeo");
        sheet.Show(560);
    }
}

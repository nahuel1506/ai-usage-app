using System.Windows;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private sealed record RubricChoice(string Title, LabCriterion[] Criteria, string SavedName = "");

    private void RefreshRubrics(string? selected = null)
    {
        try
        {
            var choices = service.Rubrics().Select(r => new RubricChoice(r.Name, r.Criteria, r.Name))
                .Append(new("Predeterminados", Defaults))
                .Concat(view.TemplatePicker.Items.OfType<LabSpec>().Where(t => t.Criteria.Length > 0)
                    .Select(t => new RubricChoice($"Plantilla · {t.Name}", t.Criteria))).ToList();
            view.RubricPicker.ItemsSource = choices;
            view.RubricPicker.SelectedItem = choices.FirstOrDefault(r => r.SavedName == selected) ?? choices[0];
            RefreshRubricButton();
        }
        catch (Exception ex) { ShowMessage($"No se pudieron leer los criterios. {ex.Message}", true); }
    }

    private void RefreshRubricButton()
    {
        var name = view.RubricName.Text.Trim();
        view.SaveRubric.Content = name.Length > 0 && view.RubricPicker.Items.OfType<RubricChoice>()
            .Any(r => r.SavedName.Equals(name, StringComparison.OrdinalIgnoreCase)) ? "Actualizar" : "Guardar";
    }

    private void SaveRubric(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = Required(view.RubricName, "Dale un nombre a los criterios.");
            var rubric = new LabRubric(name, ReadCriteria(normalize: false));
            service.SaveRubric(rubric, view.SourceBox.Text.Trim(), view.HiddenFolder.Text.Trim());
            RefreshRubrics(name);
            ShowMessage("Criterios y pesos guardados en este equipo.");
        }
        catch (Exception ex) { ShowMessage(ex.Message, true); }
    }

    private void ApplyRubric(object sender, RoutedEventArgs e)
    {
        if (view.RubricPicker.SelectedItem is not RubricChoice choice) return;
        SetCriteria(choice.Criteria);
        view.RubricName.Text = choice.SavedName;
        ShowMessage("Se aplicaron los criterios y sus pesos.");
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabRulesDialog
{
    private sealed record Choice(LabRuleSet Set, bool ShowPath = false)
    {
        public string Name => Set.Name;
        public string Source => Set.Source;
        public string Description => Set.Source.Length == 0 ? Name : Source;
        public string Count => RuleCount(Set.Rules.Length);
    }

    private sealed class SelectionRow(string text, bool available, Action changed)
    {
        public string Text => text;
        public bool Available => available;
        public bool Chosen
        {
            get;
            set
            {
                field = value;
                changed();
            }
        } = true;
    }

    private static string RuleCount(int count) => count == 1 ? "1 regla" : $"{count} reglas";

    internal static void Import(LabRulesPanel panel, Button anchor)
    {
        var dialog = new LabRulesDialog(panel, $"Traer reglas a {panel.ProjectName}", "IconCopyGeo",
            "Elegí de dónde copiarlas. Después podés marcar las que te sirven.");
        var rules = panel.Rules;
        if (rules.Templates.Length != 0)
        {
            dialog.Library.Visibility = Visibility.Visible;
            dialog.Templates.ItemsSource = rules.Templates.Select(set => new Choice(set));
        }
        if (rules.OtherProjects.Length != 0)
        {
            dialog.OtherFolders.Visibility = Visibility.Visible;
            var repeated = rules.OtherProjects.GroupBy(set => set.Name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            dialog.Projects.ItemsSource = rules.OtherProjects.Select(set => new Choice(set, repeated.Contains(set.Name)));
        }
        if (rules.Templates.Length == 0 && rules.OtherProjects.Length == 0)
            dialog.NoSources.Visibility = Visibility.Visible;
        if (rules.Project.Length > 0)
            dialog.Alternative($"Crear plantilla con las reglas de {panel.ProjectName}", "IconTaskGeo", dialog.SaveAsTemplate);
        dialog.Show(anchor, width: 520);
    }

    private void OpenChoice(object sender, RoutedEventArgs e)
    {
        var anchor = (Button)sender;
        var choice = (Choice)anchor.DataContext;
        if (draft != null) EditTemplate(anchor, choice.Set);
        else Preview(anchor, choice.Set);
    }

    private void Preview(Button anchor, LabRuleSet choice)
    {
        var dialog = new LabRulesDialog(panel, choice.Name, "IconListGeo",
            $"Marcá las reglas que querés sumar solo a {panel.ProjectName}. Las que ya tenés se conservan.");
        var rules = panel.Rules;
        var existing = rules.Common.Concat(rules.Project).Select(LabRules.Key).ToHashSet();
        var rows = new List<SelectionRow>();
        IEnumerable<string> Selected() => rows.Where(row => row.Available && row.Chosen).Select(row => row.Text);
        void Recount()
        {
            int count = Selected().Count();
            dialog.Accept.IsEnabled = count > 0;
            dialog.Accept.Content = count == 0 ? "Agregar reglas" : $"Agregar {RuleCount(count)}";
        }
        foreach (string text in LabRules.Unique(choice.Rules))
            rows.Add(new SelectionRow(text, !existing.Contains(LabRules.Key(text)), Recount));
        dialog.Selection.ItemsSource = rows;
        dialog.Alternative("Volver", "IconArrowLeftGeo", layer.Back);
        dialog.Show(anchor, "Agregar reglas", () => panel.Save(service =>
            service.SaveProjectRules(source, rules.Project.Concat(Selected()))));
        Recount();
    }

    private void SaveAsTemplate()
    {
        var dialog = new LabRulesDialog(panel, "Guardar como plantilla", "IconTaskGeo",
            $"Podés reutilizar estas reglas de {panel.ProjectName} en otras carpetas.");
        dialog.TemplateFields.Visibility = Visibility.Visible;
        dialog.TemplatePreview.ItemTemplate = panel.ProjectList.ItemTemplate;
        var lines = panel.Rules.Project;
        dialog.TemplatePreview.ItemsSource = lines;
        dialog.Alternative("Volver", "IconArrowLeftGeo", layer.Back);
        dialog.Cancel.Visibility = Visibility.Collapsed;
        dialog.Loaded += (_, _) => dialog.TemplateName.Focus();
        dialog.Show(Secondary, "Guardar plantilla", () => panel.Save(service =>
            service.SaveRuleTemplate(source, dialog.TemplateName.Text, lines)), 520);
    }

    // Template edits stay local to the open settings card until "Guardar cambios".
    private List<LabRuleSet>? draft;

    internal static void Settings(LabRulesPanel panel)
    {
        var dialog = new LabRulesDialog(panel, "Plantillas y reglas comunes", "IconSettingsGeo");
        dialog.SharedSettings.Visibility = dialog.Library.Visibility = dialog.NewTemplate.Visibility = Visibility.Visible;
        dialog.CommonText.Text = string.Join(Environment.NewLine, panel.Rules.Common);
        dialog.draft = [.. panel.Rules.Templates];
        dialog.RefreshTemplates();
        if (panel.CopiesDestination != null && panel.ChangeCopiesDestination != null)
        {
            dialog.Destination.Visibility = Visibility.Visible;
            dialog.CopiesPath.Text = panel.CopiesDestination();
        }
        dialog.Show(Keyboard.FocusedElement as FrameworkElement ?? panel, "Guardar cambios", () =>
            panel.Save(service => service.SaveRuleSettings(panel.Source, [dialog.CommonText.Text], dialog.draft)));
    }

    private void ChooseDestination(object sender, RoutedEventArgs e)
    {
        try
        {
            panel.ChangeCopiesDestination?.Invoke();
            CopiesPath.Text = panel.CopiesDestination?.Invoke() ?? "";
            Problem.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (LabRulesPanel.IsStorageError(ex))
        {
            Problem.Text = $"No se pudo cambiar la carpeta para las copias. {ex.Message}";
            Problem.Visibility = Visibility.Visible;
        }
    }

    private void RefreshTemplates() => Templates.ItemsSource = draft!.Select(set => new Choice(set)).ToArray();

    private void CreateTemplate(object sender, RoutedEventArgs e) => EditTemplate(NewTemplate, null);

    private void EditTemplate(Button anchor, LabRuleSet? item)
    {
        if (draft is not { } templates) return;
        var dialog = new LabRulesDialog(panel, item == null ? "Nueva plantilla" : "Editar plantilla", "IconTaskGeo",
            "Las reglas ya copiadas en tus proyectos se conservan.", backOnCancel: true);
        dialog.TemplateFields.Visibility = dialog.TemplateEditor.Visibility = Visibility.Visible;
        dialog.Loaded += (_, _) => dialog.TemplateName.Focus();
        if (item != null)
        {
            dialog.TemplateName.Text = item.Name;
            dialog.TemplateText.Text = string.Join(Environment.NewLine, item.Rules);
            dialog.Alternative("Eliminar", "IconTrashGeo", () =>
            {
                templates.Remove(item);
                RefreshTemplates();
                layer.Back();
            });
            dialog.Secondary.SetResourceReference(ForegroundProperty, "AccentDanger");
        }
        dialog.Show(anchor, "Listo", () =>
        {
            var name = dialog.TemplateName.Text.Trim();
            var key = LabRules.Key(name);
            if (key.Length == 0 || templates.Any(t => t != item && LabRules.Key(t.Name) == key))
                throw new InvalidOperationException("Elegí un nombre único para la plantilla.");
            var lines = LabRules.Unique([dialog.TemplateText.Text]);
            if (lines.Length == 0) throw new InvalidOperationException("Escribí al menos una regla.");
            if (item == null) templates.Add(new(name, lines));
            else templates[templates.IndexOf(item)] = new(name, lines);
            RefreshTemplates();
        }, 520);
    }
}

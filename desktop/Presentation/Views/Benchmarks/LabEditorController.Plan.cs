using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private string DefaultDestination => AppSettings.Load().Benchmarks.LastLabCopiesDir is { Length: > 0 } saved
        ? saved : service.DefaultCopiesBaseDir;

    private bool UsesDefaultCopiesDir => copiesDirectory.Equals(service.DefaultCopiesBaseDir, StringComparison.OrdinalIgnoreCase);

    private void ChooseCopiesDirectory()
    {
        if (SelectFolder("Elegí un destino fuera del proyecto para las próximas pruebas") is { } folder)
            SetCopiesDirectory(folder);
    }

    internal void SetCopiesDirectory(string folder)
    {
        service.ValidateCopiesDirectory(folder, view.SourceBox.Text, "");
        var isDefault = folder.Equals(service.DefaultCopiesBaseDir, StringComparison.OrdinalIgnoreCase);
        AppSettings.Update(s => s.Benchmarks.LastLabCopiesDir = isDefault ? null : folder);
        copiesDirectory = folder;
        ShowMessage();
    }

    private void ShowCopies()
    {
        var blind = view.Blind.IsChecked == true;
        var plan = new LabProjectPlan(CurrentChoices(), blind, CandidateError, Rounds);
        var source = view.SourceBox.Text;
        plan.ProjectPath.Text = source.Length > 0 ? source : "Todavía no elegiste una carpeta.";
        plan.SourceType.Text = source.Length == 0 ? "" : parentId.Length > 0 ? $"Propuesta {parentSlot}" :
            view.BasePicker.SelectedIndex == 0 ? "Último commit" : inspection?.Files == 0 ? "Desde cero" : "Archivos actuales";
        var note = "Cada ejecución parte de los mismos archivos. Abrí cada copia y probala según las instrucciones del proyecto, la consigna o las reglas.";
        if (blind) note += Rounds > 1 ? $" El orden se sortea en cada una de las {Rounds} rondas." : " El orden de las propuestas se sortea al iniciar.";
        var copies = Rounds > 1 ? $"{Rounds} rondas · {CopiesLabel(ExecutionCount)}" : CopiesLabel(ExecutionCount);
        var mode = BenchmarkExecutionPicker.Summary(view.ExecutionPicker.Parallelism, Configurations);
        var sheet = new LabProjectSheet(view.CopiesButton, "IconCopyGeo", $"{copies} · {mode}", note, plan);
        Button? reset = null;
        sheet.AddAction("Cambiar destino", () => UpdateFolder(ChooseCopiesDirectory));
        reset = sheet.AddAction("Usar predeterminado", () => UpdateFolder(() => SetCopiesDirectory(service.DefaultCopiesBaseDir)));
        void Refresh()
        {
            plan.Destination.Text = copiesDirectory;
            if (reset != null) reset.Visibility = UsesDefaultCopiesDir ? Visibility.Collapsed : Visibility.Visible;
        }
        void UpdateFolder(Action action)
        {
            try { action(); Refresh(); sheet.Notify(""); }
            catch (Exception ex) when (LabRulesPanel.IsStorageError(ex)) { sheet.Notify(ex.Message); }
        }
        Refresh();
        sheet.Show();
    }

    private void OpenCriteria()
    {
        var editor = new LabCriteriaEditor(service, view.SourceBox.Text, criteria);
        var sheet = new LabProjectSheet(view.CriteriaButton, "IconListGeo", "Criterios de revisión",
            "Son para vos. Los vas a ver en cada entrega y quedan fuera del mensaje a los modelos.", editor);
        sheet.CancelButton.Visibility = Visibility.Visible;
        sheet.Apply = () =>
        {
            criteria = editor.Read();
            UpdateSummary();
            return true;
        };
        sheet.Show();
    }

    private void PreviewMessage()
    {
        var spec = view.RulesPanel.ApplyTo(new() { Source = view.SourceBox.Text, Prompt = view.Prompt.Text.Trim() });
        var body = new StackPanel();
        var text = new TextBox
        {
            Name = "FullMessage", IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true, Text = spec.Message, Visibility = Visibility.Collapsed,
            VerticalContentAlignment = VerticalAlignment.Top, FontSize = 14
        };
        var sections = new StackPanel();
        void Section(string title, IEnumerable<string> lines, bool bullets)
        {
            var block = new StackPanel();
            block.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold,
                FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) });
            foreach (var line in lines)
                block.Children.Add(new TextBlock { Text = bullets ? "•  " + line : line, TextWrapping = TextWrapping.Wrap,
                    FontSize = 14, Margin = new Thickness(0, 4, 0, 0) });
            var first = sections.Children.Count == 0;
            sections.Children.Add(new Border
            {
                Child = block, Padding = new Thickness(0, first ? 0 : 12, 0, 12),
                BorderBrush = Ui.Theme("BorderSubtle"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0)
            });
        }
        foreach (var (title, lines) in LabRules.Sections(spec.Source, spec.CommonRules, spec.ProjectRules))
            Section(title, lines, true);
        Section("Consigna", [spec.Prompt.Length > 0 ? spec.Prompt : "Todavía no escribiste la consigna."], false);
        body.Children.Add(sections);
        body.Children.Add(text);
        body.Children.Add(new TextBlock
        {
            Text = "Cada proveedor también recibe las skills que elegiste para su modelo y el código necesario. Quitá los secretos antes de iniciar.",
            Style = Ui.FindStyle("Meta"), Margin = new Thickness(0, 6, 0, 0)
        });
        var sheet = new LabProjectSheet(view.PreviewMessageButton, "IconTaskGeo", "Mensaje completo",
            "Todas las ejecuciones reciben este mensaje. Las reglas van antes de la consigna.", body);
        sheet.AddAction("Seleccionar texto", () =>
        {
            sections.Visibility = Visibility.Collapsed;
            text.Visibility = Visibility.Visible;
            text.Focus();
            text.SelectAll();
        }, "IconListGeo").IsEnabled = spec.Message.Length > 0;
        sheet.Show();
    }
}

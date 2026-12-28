using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabCriteriaEditor : UserControl
{
    private static readonly LabCriterion[] Defaults =
        [new("Funcionalidad", 30), new("Experiencia de uso", 25), new("Diseño visual", 15),
         new("Calidad del código", 15), new("Rendimiento", 10), new("Accesibilidad", 5)];
    private readonly LabService service;
    private readonly string source;
    private readonly List<(TextBox Name, TextBox Weight)> criteria = [];

    internal LabCriteriaEditor(LabService service, string source, LabCriterion[] values)
    {
        InitializeComponent();
        this.service = service;
        this.source = source;
        ShowWeights.Checked += (_, _) => RefreshWeights();
        ShowWeights.Unchecked += (_, _) => RefreshWeights();
        RubricTools.Expanded += (_, _) => RefreshRubrics();
        ApplyRubric.Click += ApplyRubricClick;
        SaveRubric.Click += SaveRubricClick;
        RubricName.TextChanged += (_, _) => RefreshRubricButton();
        AddButton.Click += (_, _) =>
        {
            AddRow(new("", 1));
            criteria[^1].Name.Focus();
        };
        SetCriteria(values);
    }

    private void ShowMessage(string text, bool error = false)
    {
        Status.Text = text;
        Status.Visibility = Visibility.Visible;
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "AccentDanger" : "TextMuted");
    }

    private void SetCriteria(LabCriterion[] values)
    {
        CriteriaRows.Children.Clear();
        criteria.Clear();
        ShowWeights.IsChecked = values.Select(v => v.Weight).Distinct().Count() > 1;
        if (values.Length == 0) AddRow(new("", 1));
        else foreach (var item in values) AddRow(item);
    }

    private void AddRow(LabCriterion item)
    {
        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 4) };
        var name = new TextBox { Name = "CriterionName", Text = item.Name, MaxLength = 120, TextWrapping = TextWrapping.Wrap };
        var weight = new TextBox
        {
            Width = 62, Text = item.Weight.ToString("0.####", CultureInfo.CurrentCulture),
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top
        };
        var remove = new Button { Width = 30, Height = 32, Margin = new Thickness(5, 0, 0, 0),
            Style = Ui.FindStyle("TitleIconButton"), ToolTip = "Quitar criterio",
            Content = new System.Windows.Shapes.Path { Style = Ui.FindStyle("MetadataGlyph"), Data = (Geometry)FindResource("IconTrashGeo") } };
        AutomationProperties.SetName(name, "Criterio de revisión");
        AutomationProperties.SetName(weight, "Peso relativo");
        AutomationProperties.SetName(remove, "Quitar criterio");
        remove.Click += (_, _) =>
        {
            criteria.Remove((name, weight));
            CriteriaRows.Children.Remove(row);
            RefreshWeights();
        };
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(remove);
        DockPanel.SetDock(weight, Dock.Right);
        row.Children.Add(weight);
        row.Children.Add(name);
        CriteriaRows.Children.Add(row);
        criteria.Add((name, weight));
        weight.TextChanged += (_, _) => RefreshWeights();
        RefreshWeights();
    }

    private static bool TryWeight(TextBox weight, out double number) =>
        double.TryParse(weight.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number)
            && double.IsFinite(number) && number is >= 0 and <= 10000;

    private void RefreshWeights()
    {
        var visible = ShowWeights.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CriteriaTotal.Visibility = visible;
        foreach (var (_, weight) in criteria) weight.Visibility = visible;
        var total = 0d;
        foreach (var (_, weight) in criteria)
        {
            if (!TryWeight(weight, out var n)) { CriteriaTotal.Text = "Revisá los pesos."; return; }
            total += n;
        }
        CriteriaTotal.Text = $"Peso total {total:0.##} · Se ajusta al 100 %.";
    }

    internal LabCriterion[] Read(bool normalize = true)
    {
        var selected = new List<LabCriterion>();
        foreach (var (name, weight) in criteria)
        {
            var title = name.Text.Trim();
            if (title.Length == 0 && criteria.Count == 1) continue;
            var number = 1d;
            if (ShowWeights.IsChecked == true && !TryWeight(weight, out number))
                throw new InvalidOperationException("Usá pesos entre 0 y 10.000.");
            if (number == 0) continue;
            if (title.Length == 0) throw new InvalidOperationException("Completá el criterio o quitalo de la lista.");
            if (selected.Any(c => c.Name.Equals(title, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Cada criterio necesita un nombre distinto.");
            selected.Add(new(title, number));
        }
        if (selected.Count == 0 && (!normalize || criteria.Any(c => c.Name.Text.Trim().Length > 0)))
            throw new InvalidOperationException("Agregá al menos un criterio con peso mayor que cero.");
        if (!normalize) return [.. selected];
        var total = selected.Sum(c => c.Weight);
        return selected.Select(c => c with { Weight = c.Weight / total * 100 }).ToArray();
    }

    private sealed record RubricChoice(string Title, LabCriterion[] Criteria, string SavedName = "");

    private void RefreshRubrics(string? selected = null)
    {
        try
        {
            var choices = service.Rubrics().Select(r => new RubricChoice(r.Name, r.Criteria, r.Name))
                .Append(new("Predeterminados", Defaults))
                .Concat(service.Templates().Where(t => t.Criteria.Length > 0)
                    .Select(t => new RubricChoice($"Plantilla · {t.Name}", t.Criteria))).ToList();
            RubricPicker.ItemsSource = choices;
            RubricPicker.SelectedItem = choices.FirstOrDefault(r => r.SavedName == selected) ?? choices[0];
            RefreshRubricButton();
        }
        catch (Exception ex) { ShowMessage($"No se pudieron leer los criterios. {ex.Message}", true); }
    }

    private void RefreshRubricButton()
    {
        var name = RubricName.Text.Trim();
        SaveRubric.Content = name.Length > 0 && RubricPicker.Items.OfType<RubricChoice>()
            .Any(r => r.SavedName.Equals(name, StringComparison.OrdinalIgnoreCase)) ? "Actualizar" : "Guardar";
    }

    private void SaveRubricClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = RubricName.Text.Trim();
            if (name.Length == 0) throw new InvalidOperationException("Dale un nombre a los criterios.");
            var rubric = new LabRubric(name, Read(normalize: false));
            service.SaveRubric(rubric, source, "");
            RefreshRubrics(name);
            ShowMessage("Criterios y pesos guardados en este equipo.");
        }
        catch (Exception ex) { ShowMessage(ex.Message, true); }
    }

    private void ApplyRubricClick(object sender, RoutedEventArgs e)
    {
        if (RubricPicker.SelectedItem is not RubricChoice choice) return;
        SetCriteria(choice.Criteria);
        RubricName.Text = choice.SavedName;
        ShowMessage("Se aplicaron los criterios y sus pesos.");
    }
}

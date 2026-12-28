using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabRulesPanel : UserControl
{
    private LabService? service;
    private LabSpec? snapshot;

    public LabRulesPanel() => InitializeComponent();

    internal event Action? RulesChanged;
    internal Func<string>? CopiesDestination { get; set; }
    internal Action? ChangeCopiesDestination { get; set; }
    internal bool CanApply { get; private set; }
    internal string Source { get; private set; } = "";
    internal string ProjectName => Path.GetFileName(Path.TrimEndingDirectorySeparator(Source));
    internal LabRules Rules { get; private set; } = new();

    internal void Initialize(LabService lab)
    {
        service = lab;
        Reload();
    }

    internal void SetSource(string source)
    {
        Source = source;
        snapshot = null;
        Reload();
    }

    // A replay uses the recorded instructions without writing them into today's preferences.
    internal void RestoreRules(LabSpec spec)
    {
        Source = spec.Source;
        snapshot = spec;
        Reload();
    }

    internal LabSpec ApplyTo(LabSpec spec) => spec with
    {
        CommonRules = [.. snapshot?.CommonRules ?? Rules.Common],
        ProjectRules = [.. snapshot?.ProjectRules ?? Rules.Project]
    };

    internal static bool IsStorageError(Exception ex) => ex is InvalidOperationException or InvalidDataException
        or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException;

    private void Reload()
    {
        if (service == null) return;
        try
        {
            Rules = service.Rules(Source);
            CanApply = true;
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            Rules = new();
            CanApply = false;
            ErrorText.Text = ex is InvalidDataException ? ex.Message : $"No se pudieron cargar las reglas. {ex.Message}";
        }
        if (snapshot != null && CanApply && Rules.Common.SequenceEqual(snapshot.CommonRules) &&
            Rules.Project.SequenceEqual(snapshot.ProjectRules)) snapshot = null;
        Scopes.Visibility = CanApply ? Visibility.Visible : Visibility.Collapsed;
        ReadFailure.Visibility = CanApply ? Visibility.Collapsed : Visibility.Visible;
        Snapshot.Visibility = CanApply && snapshot != null ? Visibility.Visible : Visibility.Collapsed;
        EditCommon.Visibility = snapshot == null ? Visibility.Visible : Visibility.Collapsed;
        var project = !string.IsNullOrWhiteSpace(Source);
        ProjectActions.Visibility = project && snapshot == null ? Visibility.Visible : Visibility.Collapsed;
        ProjectTitle.Text = project ? $"Reglas de {ProjectName}" : "Reglas del proyecto";
        ProjectTitle.ToolTip = project ? Source : null;
        ProjectEmpty.Text = project ? "Esta carpeta no agrega instrucciones." : "Elegí una carpeta para agregar instrucciones.";
        ShowList(CommonList, CommonEmpty, EditCommon, snapshot?.CommonRules ?? Rules.Common, "reglas para todos los proyectos");
        ShowList(ProjectList, ProjectEmpty, EditProject, snapshot?.ProjectRules ?? Rules.Project, $"reglas de {ProjectName}");
        RulesChanged?.Invoke();
    }

    private static void ShowList(ItemsControl list, TextBlock empty, Button edit, string[] lines, string label)
    {
        list.ItemsSource = lines;
        empty.Visibility = lines.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        edit.Content = lines.Length == 0 ? "Agregar" : "Editar";
        AutomationProperties.SetName(edit, $"{edit.Content} {label}");
    }

    internal void Save(Action<LabService> update)
    {
        if (service == null) throw new InvalidOperationException("Volvé a cargar las reglas.");
        // A failed write can also mean that the file became unreadable while editing.
        try { update(service); }
        finally { Reload(); }
    }

    internal void ShowSettings()
    {
        if (!CanApply) Reload();
        if (CanApply) LabRulesDialog.Settings(this);
    }

    private void ManageTemplates(object sender, RoutedEventArgs e) => ShowSettings();
    private void Edit(object sender, RoutedEventArgs e) => LabRulesDialog.Edit(this, (Button)sender, sender == EditCommon);
    private void Import(object sender, RoutedEventArgs e) => LabRulesDialog.Import(this, BringButton);
    private void Retry(object sender, RoutedEventArgs e) => Reload();
    private void UseCurrent(object sender, RoutedEventArgs e) => SetSource(Source);

    private void FitScopes(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        double width = e.NewSize.Width;
        bool stacked = width < 580;
        double gap = width < 850 ? 16 : 23;
        ProjectColumn.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(ProjectGroup, stacked ? 1 : 0);
        Grid.SetColumn(ProjectGroup, stacked ? 0 : 1);
        CommonGroup.Margin = stacked ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, gap, 0);
        ProjectGroup.BorderThickness = new Thickness(stacked ? 0 : 1, 0, 0, 0);
        ProjectGroup.Padding = new Thickness(stacked ? 0 : gap, 0, 0, 0);
        CopyIcon.Visibility = width < 670 ? Visibility.Collapsed : Visibility.Visible;
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabRulesDialog : UserControl
{
    private readonly LabRulesPanel panel;
    private readonly ActivityDialogLayer layer;
    private readonly string source;
    private readonly Action dismiss;
    private Action? save;

    private LabRulesDialog(LabRulesPanel panel, string title, string icon, string hint = "", bool backOnCancel = false)
    {
        InitializeComponent();
        this.panel = panel;
        source = panel.Source;
        layer = ActivityDialogLayer.For(panel);
        dismiss = backOnCancel ? layer.Back : layer.Close;
        Title.Text = title;
        TitleIcon.Data = (Geometry)FindResource(icon);
        if (hint.Length == 0) return;
        Hint.Text = hint;
        Hint.Visibility = Visibility.Visible;
    }

    private void Show(FrameworkElement anchor, string? label = null, Action? commit = null, double width = 646)
    {
        save = commit;
        Accept.Content = label;
        Accept.Visibility = commit == null ? Visibility.Collapsed : Visibility.Visible;
        layer.Open(anchor, Title.Text, width, this);
    }

    private void Alternative(string text, string icon, Action action)
    {
        Secondary.Visibility = Visibility.Visible;
        Secondary.Content = Secondary.ToolTip = text;
        Ui.SetHeaderIcon(Secondary, (Geometry)FindResource(icon));
        Secondary.Click += (_, _) => action();
    }

    private void FitFooter(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        bool wrap = e.NewSize.Width < 320 || (Accept.Visibility == Visibility.Collapsed && e.NewSize.Width < 410);
        DockPanel.SetDock(Secondary, wrap ? Dock.Top : Dock.Left);
        Secondary.Margin = new Thickness(-4, 0, 8, wrap ? 6 : 0);
        Secondary.MaxWidth = wrap ? double.PositiveInfinity : e.NewSize.Width - 105;
    }

    private void Dismiss(object sender, RoutedEventArgs e) => dismiss();

    private void Confirm(object sender, RoutedEventArgs e)
    {
        try
        {
            if (source != panel.Source) throw new InvalidOperationException("Cambió la carpeta. Volvé a abrir las reglas.");
            save?.Invoke();
            dismiss();
        }
        catch (Exception ex) when (LabRulesPanel.IsStorageError(ex))
        {
            Problem.Text = $"No se pudieron guardar los cambios. {ex.Message}";
            Problem.Visibility = Visibility.Visible;
        }
    }

    private sealed class RuleLine(int number, string text)
    {
        public int Number { get; set; } = number;
        public string Text { get; set; } = text;
    }

    internal static void Edit(LabRulesPanel panel, Button anchor, bool common)
    {
        var dialog = new LabRulesDialog(panel, common ? "Reglas comunes" : $"Reglas de {panel.ProjectName}",
            "IconListGeo", common ? "Se guardan para todos los proyectos y se envían antes de la consigna."
                : "Se aplican a todas las pruebas de esta carpeta.");
        if (common) dialog.TitleIcon.Data = panel.Globe.Data;
        else
        {
            dialog.ProjectPath.Visibility = Visibility.Visible;
            dialog.FolderName.Text = panel.Source;
        }
        dialog.Editor.Visibility = Visibility.Visible;
        var lines = common ? panel.Rules.Common : panel.Rules.Project;
        foreach (var line in lines.DefaultIfEmpty(""))
            dialog.Rows.Items.Add(new RuleLine(dialog.Rows.Items.Count + 1, line));
        dialog.Loaded += (_, _) => dialog.FocusRow(0);
        dialog.Show(anchor, common ? "Guardar para todos" : $"Guardar en {panel.ProjectName}", () =>
        {
            var entries = dialog.Rows.Items.Cast<RuleLine>().Select(line => line.Text);
            panel.Save(service =>
            {
                if (common) service.SaveCommonRules(panel.Source, entries);
                else service.SaveProjectRules(panel.Source, entries);
            });
        });
    }

    private void AddRow(object sender, RoutedEventArgs e)
    {
        Rows.Items.Add(new RuleLine(Rows.Items.Count + 1, ""));
        FocusRow(Rows.Items.Count - 1);
    }

    private void RemoveRow(object sender, RoutedEventArgs e)
    {
        var line = (RuleLine)((Button)sender).DataContext;
        Rows.Items.Remove(line);
        int index = 0;
        foreach (RuleLine row in Rows.Items) row.Number = ++index;
        Rows.Items.Refresh();
        FocusRow(Math.Min(line.Number, index) - 1);
    }

    private void FocusRow(int index)
    {
        EmptyEditor.Visibility = index < 0 ? Visibility.Visible : Visibility.Collapsed;
        if (index < 0)
        {
            AddButton.Focus();
            return;
        }
        Rows.UpdateLayout();
        if (Rows.ItemContainerGenerator.ContainerFromIndex(index) is ContentPresenter presenter &&
            Rows.ItemTemplate.FindName("Entry", presenter) is TextBox entry)
        {
            entry.Focus();
            entry.BringIntoView();
        }
    }
}

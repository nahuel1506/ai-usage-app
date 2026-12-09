using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkGuideSource : UserControl
{
    public BenchmarkGuideSource()
    {
        InitializeComponent();
        IsProject = false;
    }

    internal event Action? SwitchRequested;
    public bool IsProject
    {
        get;
        set
        {
            field = value;
            Catalog.IsHitTestVisible = value;
            Project.IsHitTestVisible = !value;
            CatalogCheck.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            ProjectCheck.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetItemStatus(Catalog, value ? "" : "Seleccionado");
            AutomationProperties.SetItemStatus(Project, value ? "Seleccionado" : "");
        }
    }

    private void SwitchOrigin(object sender, RoutedEventArgs e)
    {
        if ((sender == Project) != IsProject) SwitchRequested?.Invoke();
    }
}

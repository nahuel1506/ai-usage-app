using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Activity;

public partial class ActivityView : UserControl
{
    public ActivityView() => InitializeComponent();

    internal event RoutedEventHandler? SwitchProviderRequested;
    internal event RoutedEventHandler? ToggleExplorerPaneRequested;
    internal event TextChangedEventHandler? SearchExplorerRequested;

    private void SwitchProvider(object sender, RoutedEventArgs e) => SwitchProviderRequested?.Invoke(sender, e);
    private void ToggleExplorerPane(object sender, RoutedEventArgs e) => ToggleExplorerPaneRequested?.Invoke(sender, e);
    private void SearchExplorer(object sender, TextChangedEventArgs e) => SearchExplorerRequested?.Invoke(sender, e);

    private void ClearExplorerSearch(object sender, RoutedEventArgs e)
    {
        ExplorerSearchBox.Clear();
        ExplorerSearchBox.Focus();
    }
}

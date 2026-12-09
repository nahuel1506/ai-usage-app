using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Activity;

public partial class ActivityExplorerView : UserControl
{
    public ActivityExplorerView() => InitializeComponent();

    internal bool HasQuery => ExplorerSearchBox.Text.Length > 0;

    internal void FocusSearch()
    {
        ExplorerSearchBox.Focus();
        ExplorerSearchBox.SelectAll();
    }

    internal void ClearSearch() => ExplorerSearchBox.Clear();

    internal event Action<string, string>? ExplorerCommand;
    private void OpenRow(object sender, RoutedEventArgs e) => InvokeRow(sender, "open");
    private void ToggleFolder(object sender, RoutedEventArgs e) => InvokeRow(sender, "expand");
    private void TogglePin(object sender, RoutedEventArgs e) => InvokeRow(sender, "pin");

    private void InvokeRow(object sender, string action)
    {
        if (sender is FrameworkElement { DataContext: ExplorerRow row })
            ExplorerCommand?.Invoke(action == "open" ? row.Kind : action, row.Reference);
    }

    private void ClearExplorerSearch(object sender, RoutedEventArgs e)
    {
        ClearSearch();
        ExplorerSearchBox.Focus();
    }
}

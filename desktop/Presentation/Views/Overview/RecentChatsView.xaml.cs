using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Overview;

public partial class RecentChatsView : UserControl
{
    internal event Action<string?>? OpenRequested;

    public RecentChatsView() => InitializeComponent();

    private void Open(object sender, RoutedEventArgs e) =>
        OpenRequested?.Invoke(((Button)sender).CommandParameter as string);
}

using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Collector;

public partial class UpdateBannerView : UserControl
{
    public UpdateBannerView() => InitializeComponent();

    internal event RoutedEventHandler? ActionRequested;
    internal event RoutedEventHandler? NotesRequested;
    internal event RoutedEventHandler? DismissRequested;

    private void TriggerAction(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(sender, e);
    private void ShowNotes(object sender, RoutedEventArgs e) => NotesRequested?.Invoke(sender, e);
    private void Dismiss(object sender, RoutedEventArgs e) => DismissRequested?.Invoke(sender, e);
}

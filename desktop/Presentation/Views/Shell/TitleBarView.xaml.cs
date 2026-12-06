using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Shell;

public partial class TitleBarView : UserControl
{
    public event RoutedEventHandler? RefreshRequested;
    public event RoutedEventHandler? ToggleRecordingRequested;
    public event RoutedEventHandler? ToggleThemeRequested;
    public event RoutedEventHandler? OpenSettingsRequested;
    public event RoutedEventHandler? MinimizeRequested;
    public event RoutedEventHandler? MaximizeRestoreRequested;
    public event RoutedEventHandler? CloseRequested;

    public TitleBarView() => InitializeComponent();

    private void RefreshClick(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(sender, e);
    private void ToggleRecordingClick(object sender, RoutedEventArgs e) => ToggleRecordingRequested?.Invoke(sender, e);
    private void ToggleThemeClick(object sender, RoutedEventArgs e) => ToggleThemeRequested?.Invoke(sender, e);
    private void OpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke(sender, e);
    private void MinimizeClick(object sender, RoutedEventArgs e) => MinimizeRequested?.Invoke(sender, e);
    private void MaximizeClick(object sender, RoutedEventArgs e) => MaximizeRestoreRequested?.Invoke(sender, e);
    private void CloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(sender, e);
}

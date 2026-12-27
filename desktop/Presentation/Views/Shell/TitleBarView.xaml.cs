using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Shell;

public partial class TitleBarView : UserControl
{
    private string statusText = "Preparando…";
    private string shortStatus = "Preparando…";
    public event RoutedEventHandler? RefreshRequested;
    public event RoutedEventHandler? ToggleRecordingRequested;
    public event RoutedEventHandler? ToggleThemeRequested;
    public event RoutedEventHandler? MinimizeRequested;
    public event RoutedEventHandler? MaximizeRestoreRequested;
    public event RoutedEventHandler? CloseRequested;

    public TitleBarView()
    {
        InitializeComponent();
        SizeChanged += (_, args) =>
        {
            if (!args.WidthChanged) return;
            UpdateLayoutMode();
        };
    }

    private void UpdateLayoutMode()
    {
        MiniLabel.Visibility = ActualWidth >= 930 ? Visibility.Visible : Visibility.Collapsed;
        RefreshLabel.Visibility = ActualWidth >= 650 ? Visibility.Visible : Visibility.Collapsed;
        MonitorStatus.Visibility = ActualWidth < 505 ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatusLabel();
    }

    internal void ShowStatus(string text, string? compact = null)
    {
        statusText = text;
        shortStatus = compact ?? text;
        System.Windows.Automation.AutomationProperties.SetName(MonitorStatus, text);
        UpdateStatusLabel();
    }

    private void UpdateStatusLabel()
    {
        var narrow = ActualWidth < 650;
        StatusLabel.MaxWidth = narrow ? 112 : 175;
        Status.Text = statusText.Length <= (narrow ? 16 : 27) ? statusText : shortStatus;
    }

    private void RefreshClick(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(sender, e);
    private void ToggleRecordingClick(object sender, RoutedEventArgs e) => ToggleRecordingRequested?.Invoke(sender, e);
    private void ToggleThemeClick(object sender, RoutedEventArgs e) => ToggleThemeRequested?.Invoke(sender, e);
    private void MinimizeClick(object sender, RoutedEventArgs e) => MinimizeRequested?.Invoke(sender, e);
    private void MaximizeClick(object sender, RoutedEventArgs e) => MaximizeRestoreRequested?.Invoke(sender, e);
    private void CloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(sender, e);
}

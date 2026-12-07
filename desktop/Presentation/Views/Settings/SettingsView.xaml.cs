using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Settings;

public partial class SettingsView : UserControl
{
    public event RoutedEventHandler? SelectColorModeRequested;
    public event RoutedEventHandler? PreferenceChangedRequested;
    public event RoutedEventHandler? TestNotificationRequested;
    public event RoutedEventHandler? RescanProvidersRequested;
    public event RoutedEventHandler? RescanRuntimesRequested;
    public event RoutedEventHandler? OpenRecordingsRequested;
    public event RoutedEventHandler? UpdateApplicationRequested;
    public event RoutedEventHandler? ExportDataBackupRequested;
    public event RoutedEventHandler? ChangeDataDirectoryRequested;
    public event RoutedEventHandler? ResetDataDirectoryRequested;
    public event RoutedEventHandler? ClearQuotaRecordingsRequested;
    public event RoutedEventHandler? ClearBenchmarkArtifactsRequested;
    public event RoutedEventHandler? ClearBenchmarkHistoryRequested;
    public event RoutedEventHandler? RestartApplicationRequested;

    public SettingsView() => InitializeComponent();

    private void SelectColorMode(object sender, RoutedEventArgs e) => SelectColorModeRequested?.Invoke(sender, e);
    private void PreferenceChanged(object sender, RoutedEventArgs e) => PreferenceChangedRequested?.Invoke(sender, e);
    private void ThresholdChanged(object sender, SelectionChangedEventArgs e) => PreferenceChangedRequested?.Invoke(sender, e);
    private void TestNotification(object sender, RoutedEventArgs e) => TestNotificationRequested?.Invoke(sender, e);
    private void RescanProviders(object sender, RoutedEventArgs e) => RescanProvidersRequested?.Invoke(sender, e);
    private void RescanRuntimes(object sender, RoutedEventArgs e) => RescanRuntimesRequested?.Invoke(sender, e);
    private void OpenRecordings(object sender, RoutedEventArgs e) => OpenRecordingsRequested?.Invoke(sender, e);
    private void UpdateApplication(object sender, RoutedEventArgs e) => UpdateApplicationRequested?.Invoke(sender, e);
    private void ExportDataBackup(object sender, RoutedEventArgs e) => ExportDataBackupRequested?.Invoke(sender, e);
    private void ChangeDataDirectory(object sender, RoutedEventArgs e) => ChangeDataDirectoryRequested?.Invoke(sender, e);
    private void ResetDataDirectory(object sender, RoutedEventArgs e) => ResetDataDirectoryRequested?.Invoke(sender, e);
    private void ClearQuotaRecordings(object sender, RoutedEventArgs e) => ClearQuotaRecordingsRequested?.Invoke(sender, e);
    private void ClearBenchmarkArtifacts(object sender, RoutedEventArgs e) => ClearBenchmarkArtifactsRequested?.Invoke(sender, e);
    private void ClearBenchmarkHistory(object sender, RoutedEventArgs e) => ClearBenchmarkHistoryRequested?.Invoke(sender, e);
    private void RestartApplication(object sender, RoutedEventArgs e) => RestartApplicationRequested?.Invoke(sender, e);
}

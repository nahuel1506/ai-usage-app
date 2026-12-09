using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Settings;

public partial class SettingsView : UserControl
{
    public event Action<string>? PaletteChosen;
    public event RoutedEventHandler? CloseRequested;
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

    private bool? paletteDark;
    private bool updatingAppearance;
    internal int LowQuotaThreshold { get; private set; } = 15;

    public SettingsView() => InitializeComponent();

    internal void ShowAppearance(bool dark, string themeId)
    {
        updatingAppearance = true;
        try
        {
            DarkModeCheck.IsChecked = dark;
            if (paletteDark != dark)
            {
                paletteDark = dark;
                PaletteChoices.ItemsSource = ThemeManager.Presets.Select(p =>
                    new { p.Id, p.Name, p.Subtitle, Accent = ThemeManager.Accent(p, dark) }).ToArray();
            }
            PaletteChoices.SelectedValue = themeId;
        }
        finally { updatingAppearance = false; }
    }

    private void PaletteChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingAppearance || Ui.RestoreRequiredChoice(PaletteChoices, e)) return;
        if (PaletteChoices.SelectedValue is string id) PaletteChosen?.Invoke(id);
    }

    internal void SetThreshold(int value)
    {
        LowQuotaThreshold = Math.Clamp(value, 5, 50);
        ThresholdValue.Text = $"{LowQuotaThreshold} %";
        ThresholdDown.IsEnabled = LowQuotaThreshold > 5;
        ThresholdUp.IsEnabled = LowQuotaThreshold < 50;
    }

    private void ChangeThreshold(int delta)
    {
        SetThreshold(LowQuotaThreshold + delta);
        PreferenceChangedRequested?.Invoke(this, new RoutedEventArgs());
    }

    private void LowerThreshold(object sender, RoutedEventArgs e) => ChangeThreshold(-5);
    private void RaiseThreshold(object sender, RoutedEventArgs e) => ChangeThreshold(5);

    private void RequestClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, e);
    private void SelectColorMode(object sender, RoutedEventArgs e) => SelectColorModeRequested?.Invoke(sender, e);
    private void PreferenceChanged(object sender, RoutedEventArgs e) => PreferenceChangedRequested?.Invoke(sender, e);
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

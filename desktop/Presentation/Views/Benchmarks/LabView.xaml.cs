using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabView : UserControl
{
    public LabView() => InitializeComponent();

    internal event RoutedEventHandler? RemoveRequested;
    internal event RoutedEventHandler? DuplicateRequested;
    internal event RoutedEventHandler? CopyFromFirstRequested;
    internal event Action<string[]>? ApplySkillsToAllRequested;

    private void RemoveCandidate(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(sender, e);
    private void DuplicateCandidate(object sender, RoutedEventArgs e) => DuplicateRequested?.Invoke(sender, e);
    private void CopyCandidateSkillsFromFirst(object sender, RoutedEventArgs e) => CopyFromFirstRequested?.Invoke(sender, e);
    private void ApplyCandidateSkillsToAll(string[] skillPaths) => ApplySkillsToAllRequested?.Invoke(skillPaths);

    private void ToggleSettings(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = !SettingsPopup.IsOpen;
        Selector.SetIsSelected(SettingsToggle, SettingsPopup.IsOpen);
    }

    private void ConfigureDocker(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = Advanced.IsExpanded = DockerSection.IsExpanded = true;
        Selector.SetIsSelected(SettingsToggle, true);
        DockerImage.BringIntoView();
        DockerImage.Focus();
    }

    private void TogglePrivacy(object sender, RoutedEventArgs e)
    {
        var show = PrivacyDetails.Visibility != Visibility.Visible;
        PrivacyDetails.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PrivacyButton.Content = show ? "Ocultar información" : "Qué reciben los proveedores";
    }

    private void SettingsPopupClosed(object? sender, EventArgs e) =>
        Selector.SetIsSelected(SettingsToggle, false);

    private void FitForm(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) BenchmarkPreparationLayout.Fit(e.NewSize.Width, ColumnGap, ProjectWidth, ProjectPanel);
    }
}

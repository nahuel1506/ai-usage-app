using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabView : UserControl
{
    public LabView()
    {
        InitializeComponent();
        ConnectLimit(TimePreset, TimeoutBox, CustomTimeout);
        ConnectLimit(StepPreset, MaxStepsBox, MaxStepsBox);
    }

    // The draft and the worker keep the exact number, including non-preset
    // values. Keep the custom field visible while the user is typing.
    private static void ConnectLimit(ComboBox preset, TextBox input, FrameworkElement custom)
    {
        void Match()
        {
            if (input.IsKeyboardFocused) return;
            var item = preset.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, input.Text));
            preset.SelectedValue = item?.Tag ?? "custom";
        }
        preset.SelectionChanged += (_, _) =>
        {
            if (preset.SelectedValue is not string value) return;
            var edit = value == "custom";
            custom.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
            if (!edit) input.Text = value;
            else if (preset.IsKeyboardFocusWithin)
            {
                input.Focus();
                input.SelectAll();
            }
        };
        input.TextChanged += (_, _) => Match();
        input.LostKeyboardFocus += (_, _) => Match();
        Match();
    }

    internal event RoutedEventHandler? RemoveRequested;
    internal event RoutedEventHandler? DuplicateRequested;
    internal event RoutedEventHandler? CopyFromFirstRequested;
    internal event Action<string[]>? ApplySkillsToAllRequested;

    private void RemoveCandidate(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(sender, e);
    private void DuplicateCandidate(object sender, RoutedEventArgs e) => DuplicateRequested?.Invoke(sender, e);
    private void CopyCandidateSkillsFromFirst(object sender, RoutedEventArgs e) => CopyFromFirstRequested?.Invoke(sender, e);
    private void ApplyCandidateSkillsToAll(string[] skillPaths) => ApplySkillsToAllRequested?.Invoke(skillPaths);

    private void OpenSettings(object sender, RoutedEventArgs e) => SettingsDialog.Open(SettingsToggle);

    private void ConfigureDocker(object sender, RoutedEventArgs e)
    {
        DockerSection.IsExpanded = true;
        SettingsDialog.Open((Button)sender, UseDocker.IsChecked == true ? DockerImage : UseDocker, DockerSection);
    }

    private void TogglePrivacy(object sender, RoutedEventArgs e)
    {
        var show = PrivacyDetails.Visibility != Visibility.Visible;
        PrivacyDetails.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PrivacyButton.Content = show ? "Ocultar información" : "Qué reciben los proveedores";
    }

    private void FitForm(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) BenchmarkPreparationLayout.Fit(e.NewSize.Width, ColumnGap, ProjectWidth, ProjectPanel);
    }
}

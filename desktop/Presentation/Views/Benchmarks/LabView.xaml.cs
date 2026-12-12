using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabView : UserControl
{
    public LabView()
    {
        InitializeComponent();
        ExitButton.Click += (_, _) => RequestCancel();
    }

    internal event Action? CancelRequested;
    internal void RequestCancel() => CancelRequested?.Invoke();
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

    private void SettingsPopupClosed(object? sender, EventArgs e) =>
        Selector.SetIsSelected(SettingsToggle, false);

    private void FitForm(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var wide = e.NewSize.Width >= 970;
        PromptWidth.Width = wide ? new GridLength(1.35, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(PromptCard, wide ? 1 : 0);
        Grid.SetRow(PromptCard, wide ? 0 : 1);
        PromptCard.Margin = wide ? new Thickness(24, 0, 0, 0) : new Thickness(0, 10, 0, 0);
    }
}

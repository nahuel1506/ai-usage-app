using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabCandidateRow : UserControl
{
    internal const double CompactWidth = 860;
    public event RoutedEventHandler? RemoveRequested;
    public event RoutedEventHandler? DuplicateRequested;
    public event RoutedEventHandler? CopyFromFirstRequested;
    internal event Action<string[]>? ApplySkillsToAllRequested;

    public LabCandidateRow()
    {
        InitializeComponent();
    }

    private void RemoveRow(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(this, e);
    private void DuplicateRow(object sender, RoutedEventArgs e) => DuplicateRequested?.Invoke(this, e);
    private void CopyFromFirst(object sender, RoutedEventArgs e) => CopyFromFirstRequested?.Invoke(this, e);

    private void FitRow(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < CompactWidth;
        EffortWidth.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(EffortField, narrow ? 1 : 0);
        Grid.SetColumn(EffortField, narrow ? 1 : 3);
        Grid.SetColumnSpan(EffortField, narrow ? 4 : 1);
        EffortField.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(0, 0, 10, 0);
    }

    private void OpenSkillPicker(object sender, RoutedEventArgs e)
    {
        if (DataContext is not LabParticipant participant) return;
        var title = !string.IsNullOrWhiteSpace(participant.SlotLetter)
            ? $"Elegir skills para Modelo {participant.SlotLetter}"
            : "Elegir skills";
        var dialog = new SkillPickerDialog(
            title,
            participant.AvailableSkills,
            participant.AssignedSkills.Select(s => s.FilePath),
            allowApplyAll: true);
        if (Window.GetWindow(this) is { } owner) dialog.Owner = owner;
        if (dialog.ShowDialog() != true) return;
        if (dialog.ApplyToAll) ApplySkillsToAllRequested?.Invoke(dialog.SelectedSkills.Select(s => s.FilePath).ToArray());
        else participant.SetSkills(dialog.SelectedSkills);
    }

    private void RemoveSkill(object sender, RoutedEventArgs e)
    {
        if (DataContext is LabParticipant participant && sender is Button { DataContext: LabAssignedSkill skill })
            participant.RemoveSkill(skill);
    }
}

using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabCandidateRow : UserControl
{
    public event RoutedEventHandler? RemoveRequested;
    public event RoutedEventHandler? DuplicateRequested;
    public event RoutedEventHandler? CopyFromFirstRequested;
    internal event Action<string[]>? ApplySkillsToAllRequested;

    public LabCandidateRow()
    {
        InitializeComponent();
        ModelRow.Configure(Badge, ProviderPicker, ModelPicker, EffortField, SkillsField, Actions);
    }

    private void RemoveRow(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(this, e);
    private void DuplicateRow(object sender, RoutedEventArgs e) => DuplicateRequested?.Invoke(this, e);
    private void CopyFromFirst(object sender, RoutedEventArgs e) => CopyFromFirstRequested?.Invoke(this, e);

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

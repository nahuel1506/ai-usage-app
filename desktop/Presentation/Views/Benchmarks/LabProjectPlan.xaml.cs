using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabProjectPlan : UserControl
{
    internal LabProjectPlan(BenchmarkChoice[] choices, bool blind, string? issue)
    {
        InitializeComponent();
        PlanRows.ItemsSource = choices.Select((choice, index) => new
        {
            choice.Option.Model,
            Mark = FindResource(Ui.ModelMarkKey(choice.Option.Model, choice.Option.Provider)),
            Effort = choice.Option.EffortLabel,
            Skills = string.Join(" · ", choice.Skills.Select(LabJournalItem.SkillLabel)),
            SkillVisibility = choice.Skills.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
            Slot = blind ? "Por sortear" : $"{(char)('A' + index)}\\",
            FolderVisibility = blind ? Visibility.Collapsed : Visibility.Visible
        }).ToArray();
        if (issue != null)
        {
            PlanWarning.Text = issue;
            PlanWarning.Visibility = Visibility.Visible;
        }
    }
}

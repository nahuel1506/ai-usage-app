using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabProjectPlan : UserControl
{
    internal LabProjectPlan(BenchmarkChoice[] choices, bool blind, string? issue, int rounds = 1)
    {
        InitializeComponent();
        var round = 1;
        void ShowRound(int number)
        {
            round = number;
            RoundLabel.Text = $"Ronda {round} de {rounds}";
            PreviousRound.IsEnabled = round > 1;
            NextRound.IsEnabled = round < rounds;
            var offset = (round - 1) * choices.Length;
            PlanRows.ItemsSource = choices.Select((choice, index) => new
            {
                choice.Option.Model,
                Mark = FindResource(Ui.ModelMarkKey(choice.Option.Model, choice.Option.Provider)),
                Effort = choice.Option.EffortLabel,
                Skills = string.Join(" · ", choice.Skills.Select(LabJournalItem.SkillLabel)),
                SkillVisibility = choice.Skills.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
                Slot = blind ? "Por sortear" : $"{BenchmarkSlot.Label(offset + index)}\\",
                FolderVisibility = blind ? Visibility.Collapsed : Visibility.Visible
            }).ToArray();
        }
        ShowRound(1);
        if (rounds > 1 && !blind)
        {
            RoundPicker.Visibility = Visibility.Visible;
            PreviousRound.Click += (_, _) => ShowRound(round - 1);
            NextRound.Click += (_, _) => ShowRound(round + 1);
        }
        if (issue != null)
        {
            PlanWarning.Text = issue;
            PlanWarning.Visibility = Visibility.Visible;
        }
    }
}

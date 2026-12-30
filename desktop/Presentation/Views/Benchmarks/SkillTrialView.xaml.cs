using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class SkillTrialView : UserControl
{
    internal SkillTrialController Controller { get; }

    internal SkillTrialView(string name, bool chooseSkill = false)
    {
        InitializeComponent();
        if (chooseSkill)
        {
            Heading.HorizontalAlignment = HorizontalAlignment.Left;
            Heading.Margin = default;
            Back.Visibility = NameLabel.Visibility = Visibility.Collapsed;
            SkillPicker.Visibility = Visibility.Visible;
        }
        Controller = new(this, name, chooseSkill);
    }
}

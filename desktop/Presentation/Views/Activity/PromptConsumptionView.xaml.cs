using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Activity;

public partial class PromptConsumptionView : UserControl
{
    internal PromptConsumptionController Controller { get; }

    public PromptConsumptionView()
    {
        InitializeComponent();
        Controller = new(this);
    }

    internal void Reset()
    {
        Visibility = Visibility.Collapsed;
        Rule.Visibility = Visibility.Collapsed;
        Activity.IsExpanded = false;
    }

    private void ToggleExplanation(object sender, RoutedEventArgs e) =>
        Rule.Visibility = Rule.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
}

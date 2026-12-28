using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabView : UserControl
{
    public LabView()
    {
        InitializeComponent();
        TimePreset.SelectionChanged += (_, _) =>
        {
            if (TimePreset.SelectedValue is not string value) return;
            var custom = value == "custom";
            CustomTimeout.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            if (!custom) TimeoutBox.Text = value;
            else if (TimePreset.IsKeyboardFocusWithin)
            {
                TimeoutBox.Focus();
                TimeoutBox.SelectAll();
            }
        };
        TimeoutBox.TextChanged += (_, _) => MatchTimeout();
        TimeoutBox.LostKeyboardFocus += (_, _) => MatchTimeout();
        MatchTimeout();
    }

    private void MatchTimeout()
    {
        // Don't collapse the custom field while a partially typed value matches a preset.
        if (TimeoutBox.IsKeyboardFocused) return;
        var item = TimePreset.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, TimeoutBox.Text));
        TimePreset.SelectedValue = item?.Tag ?? "custom";
    }

    private void FitForm(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var width = e.NewSize.Width;
        var narrow = width < 640;
        var compact = width < 505;
        var side = BenchmarkPreparationLayout.SideMargin(width);
        Preparation.Margin = new Thickness(side, 4, side, 14);
        var alongside = width >= 850;
        Grid.SetColumnSpan(ExecutionPicker, alongside ? 1 : 2);
        Grid.SetRow(RoundsPanel, alongside ? 0 : 1);
        Grid.SetColumn(RoundsPanel, alongside ? 1 : 0);
        Grid.SetColumnSpan(RoundsPanel, alongside ? 1 : 2);
        RoundsPanel.Margin = new Thickness(alongside ? 20 : 0, 6, 0, 0);
        Footer.Padding = new Thickness(side, 10, side, 14);
        Grid.SetRow(DraftActions, compact ? 1 : 0);
        DraftActions.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Grid.SetRow(Blind, narrow ? 1 : 0);
        Blind.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Blind.Margin = new Thickness(0, narrow ? 6 : 0, 0, 0);
        Grid.SetRow(SourceActions, narrow ? 1 : 0);
        Grid.SetColumn(SourceActions, narrow ? 0 : 1);
        Grid.SetColumnSpan(SourceIdentity, narrow ? 2 : 1);
        SourceActions.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        TimeLabel.Visibility = width < 850 ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetRow(RunActions, width < 705 ? 1 : 0);
        Grid.SetColumn(RunActions, width < 705 ? 0 : 1);
    }
}

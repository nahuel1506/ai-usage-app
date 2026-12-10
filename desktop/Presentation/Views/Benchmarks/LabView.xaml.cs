using System.Windows;
using System.Windows.Controls;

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

    private void RemoveCandidate(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(sender, e);

    private void FitForm(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var wide = e.NewSize.Width >= 565;
        PromptWidth.Width = wide ? new GridLength(1.8, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(PromptField, wide ? 1 : 0);
        Grid.SetRow(PromptField, wide ? 0 : 1);
        PromptField.Margin = wide ? new Thickness(24, 0, 0, 0) : new Thickness(0, 12, 0, 0);
    }

    private void FitRows(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) CandidateHeaders.Visibility = e.NewSize.Width < LabCandidateRow.CompactWidth
            ? Visibility.Collapsed : Visibility.Visible;
    }
}

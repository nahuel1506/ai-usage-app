using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabView : UserControl
{
    public LabView() => InitializeComponent();

    private void FitSourceHeader(object sender, SizeChangedEventArgs e) =>
        BenchmarkPreparationLayout.FitHeader(e.NewSize.Width, SourceButtons);

    internal bool Embedded { get; private set; }

    internal void SetEmbedded(bool active)
    {
        Embedded = active;
        Models.Visibility = ProjectSchedule.Visibility = ProjectHeader.Visibility = RunActions.Visibility =
            active ? Visibility.Collapsed : Visibility.Visible;
        // A mixed batch has one set of models, one launch button and a single scrolling surface.
        EditorScroll.VerticalScrollBarVisibility = active ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        if (active) LoadButton.Visibility = Visibility.Collapsed;
        FitWidth(Editor.ActualWidth);
    }

    private void FitForm(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        FitWidth(e.NewSize.Width);
    }

    private void FitWidth(double width)
    {
        var narrow = width < 640;
        var compact = width < 505;
        var side = BenchmarkPreparationLayout.SideMargin(width);
        Preparation.Margin = Embedded ? new Thickness() : new Thickness(side, 4, side, 14);
        Footer.Padding = Embedded ? new Thickness(0, 6, 0, 0) : new Thickness(side, 10, side, 14);
        Footer.BorderThickness = Embedded ? new Thickness() : new Thickness(0, 1, 0, 0);
        Grid.SetRow(DraftActions, compact ? 1 : 0);
        DraftActions.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Grid.SetRow(Blind, narrow ? 1 : 0);
        Blind.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Blind.Margin = new Thickness(0, narrow ? 6 : 0, 0, 0);
        Grid.SetRow(SourceActions, narrow ? 1 : 0);
        Grid.SetColumn(SourceActions, narrow ? 0 : 1);
        Grid.SetColumnSpan(SourceIdentity, narrow ? 2 : 1);
        SourceActions.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Grid.SetRow(RunActions, width < 540 ? 1 : 0);
        Grid.SetColumn(RunActions, width < 540 ? 0 : 1);
    }
}

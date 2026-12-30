using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal partial class EffortGuideView : UserControl
{
    internal EffortGuideController Controller { get; }

    internal EffortGuideView(EffortGuideController controller)
    {
        InitializeComponent();
        Controller = controller;
    }

    internal static StackPanel Bar(string label, double? value, double ceiling, string color, double? goal = null)
    {
        var number = RankingTable.Text(label, 13, strong: true);
        number.TextAlignment = TextAlignment.Right;
        var result = new StackPanel { Children = { number } };
        if (value == null) return result;
        var bar = new Grid { Height = 6 };
        var ratio = ceiling > 0 ? Math.Clamp(value.Value / ceiling, 0, 1) : 0;
        bar.ColumnDefinitions.Add(new() { Width = new(ratio, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new() { Width = new(1 - ratio, GridUnitType.Star) });
        var fill = new Border { CornerRadius = new(3) };
        fill.SetResourceReference(Border.BackgroundProperty, color);
        bar.Children.Add(fill);
        var background = new Border { Child = bar, Height = 6, CornerRadius = new(3) };
        background.SetResourceReference(Border.BackgroundProperty, "TrackBg");
        var track = new Grid { Margin = new Thickness(0, 4, 0, 0), Height = 12, Children = { background } };
        if (goal is { } target)
        {
            track.ColumnDefinitions.Add(new() { Width = new(target, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new() { Width = new(100 - target, GridUnitType.Star) });
            Grid.SetColumnSpan(background, 2);
            var marker = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Right };
            marker.SetResourceReference(Border.BackgroundProperty, "PaceMarker");
            track.Children.Add(marker);
        }
        result.Children.Add(track);
        return result;
    }
}

using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Activity;

public partial class PromptInspectorView : UserControl
{
    public PromptInspectorView() => InitializeComponent();

    internal void Render(PromptInspection prompt)
    {
        if ((DataContext as PromptInspection)?.Key != prompt.Key) Body.ScrollToTop();
        DataContext = prompt;
        ModelLine.Visibility = prompt.Model is null ? Visibility.Collapsed : Visibility.Visible;
        SkillSection.Visibility = prompt.Skills.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        SkillEvents.Render(prompt.Skills);
        SetLimit(Five, FiveAmount, prompt.Five);
        SetLimit(Week, WeekAmount, prompt.Week);
        Limits.Visibility = Five.Visibility == Visibility.Visible || Week.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        Method.Text = prompt.Method;
        RenderCost(prompt);
        Metrics.Children.Clear();
        AddMetric(Metrics, "Duración", prompt.Duration, timer: true);
        AddMetric(Metrics, "Tokens", prompt.Tokens);
        if (prompt.CostShare is { } share) AddMetric(Metrics, "Del costo API del período", share);
    }

    private static void SetLimit(StackPanel panel, TextBlock value, PromptLimit? limit)
    {
        panel.Visibility = limit is null ? Visibility.Collapsed : Visibility.Visible;
        if (limit is null) return;
        panel.ToolTip = limit.Hint;
        value.Text = limit.Text;
        value.FontSize = limit.Numeric ? 18 : 13;
        value.SetResourceReference(TextBlock.ForegroundProperty, limit.Active ? "AccentPrimary" : "TextPrimary");
    }

    private void RenderCost(PromptInspection prompt)
    {
        Cost.Text = prompt.Cost;
        PriceNote.Text = prompt.PriceNote ?? "";
        Cost.ToolTip = PriceNote.Text.Length == 0 ? prompt.ApiHint : null;
        PriceNote.Visibility = PriceNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Bar.Children.Clear();
        Bar.ColumnDefinitions.Clear();
        Breakdown.Children.Clear();
        foreach (var part in prompt.Parts)
        {
            AddMetric(Breakdown, part.Label, part.Price, part.Color);
            if (part.Amount <= 0) continue;
            var segment = new Border();
            segment.SetResourceReference(Border.BackgroundProperty, part.Color);
            Grid.SetColumn(segment, Bar.ColumnDefinitions.Count);
            Bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part.Amount, GridUnitType.Star) });
            Bar.Children.Add(segment);
        }
        Bar.Visibility = Bar.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void AddMetric(Panel panel, string label, string value, string? color = null, bool timer = false)
    {
        var line = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
        if (timer) line.Children.Add(Ui.Icon("IconTimerGeo", "AccentSecondary", 14, new Thickness(0, 0, 6, 0)));
        if (color is not null)
        {
            var mark = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 6, 0) };
            mark.SetResourceReference(Border.BackgroundProperty, color);
            line.Children.Add(mark);
        }
        var number = new TextBlock { Text = value, FontWeight = FontWeights.SemiBold };
        DockPanel.SetDock(number, Dock.Right);
        line.Children.Add(number);
        var caption = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        line.Children.Add(caption);
        panel.Children.Add(line);
    }
}

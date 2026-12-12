using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private sealed record QuotaSegment(string Label, double Value, string Color, bool Estimated = false, double Opacity = 1)
    {
        internal string Amount => Value is > 0 and < .005 ? "< 0,01 %" : Percent(Value);
        internal string Caption => $"{Label} · {Amount}";

        internal Border Fill() => new()
        {
            Background = Ui.Theme(Color),
            OpacityMask = Estimated ? EstimateMask : null,
            Opacity = Opacity,
            ToolTip = Caption
        };
    }

    private static readonly Brush EstimateMask = CreateEstimateMask();

    private static Brush CreateEstimateMask()
    {
        // Only opacity varies, so the hatch always uses the active theme's accent.
        var mask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(3.28, 2.29),
            SpreadMethod = GradientSpreadMethod.Repeat
        };
        var strong = Color.FromArgb(224, 0, 0, 0);
        var faint = Color.FromArgb(97, 0, 0, 0);
        mask.GradientStops.Add(new GradientStop(strong, 0));
        mask.GradientStops.Add(new GradientStop(strong, .5));
        mask.GradientStops.Add(new GradientStop(faint, .5));
        mask.GradientStops.Add(new GradientStop(faint, 1));
        mask.Freeze();
        return mask;
    }

    private static FrameworkElement QuotaMeter(double measured, double estimated, double maximum)
    {
        var meter = SegmentBar([
            new("Medida", measured, "AccentPrimary"),
            new("Estimada", estimated, "AccentPrimary", true)
        ], maximum, 6);
        meter.IsHitTestVisible = false;
        return meter;
    }

    private static Grid SegmentBar(IEnumerable<QuotaSegment> parts, double maximum, double height)
    {
        var bar = new Grid
        {
            Height = height, VerticalAlignment = VerticalAlignment.Center, Background = Ui.Theme("TrackBg")
        };
        var remaining = maximum;
        foreach (var part in parts)
        {
            var amount = Math.Min(remaining, part.Value);
            if (amount <= 0) continue;
            var strip = part.Fill();
            Grid.SetColumn(strip, bar.ColumnDefinitions.Count);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(amount, GridUnitType.Star) });
            bar.Children.Add(strip);
            remaining -= amount;
        }
        if (remaining > 0)
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(remaining, GridUnitType.Star) });
        bar.SizeChanged += (_, e) =>
        {
            var radius = Math.Min(4, e.NewSize.Height / 2);
            bar.Clip = new RectangleGeometry(new Rect(e.NewSize), radius, radius);
        };
        return bar;
    }

    private static FrameworkElement AccountBudget(ActivityAllocationData allocation, bool current, Action breakdown)
    {
        if (allocation.MeasuredAccount is not { } measured || allocation.Balance is not { } balance)
            return AccountText("Sin lectura de la cuenta", muted: true);

        var parts = new List<QuotaSegment>();
        if (measured > 0) parts.Add(new("Medida", measured, "AccentPrimary"));
        if (allocation.EstimatedAccount > 0)
            parts.Add(new("Estimada", allocation.EstimatedAccount, "AccentPrimary", true));
        if (allocation.Benchmarks > 0) parts.Add(new("Benchmarks", allocation.Benchmarks, "AccentSecondary"));
        parts.Add(new("Sin atribuir", allocation.RemainingAfterEstimates, "TextMuted", Opacity: .6));
        parts.Add(new(current ? "Disponible" : "Sin usar", balance, "TrackBg"));

        var panel = new StackPanel();
        var bar = SegmentBar(parts, 100, 11);
        panel.Children.Add(bar);
        var legend = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var free = BudgetLabel(parts[^1]);
        DockPanel.SetDock(free, Dock.Right);
        legend.Children.Add(free);
        var used = new WrapPanel();
        foreach (var part in parts.Take(parts.Count - 1))
        {
            var label = BudgetLabel(part);
            label.Margin = new Thickness(0, 0, 18, 6);
            used.Children.Add(label);
        }
        legend.Children.Add(used);
        panel.Children.Add(legend);
        var hint = string.Join(Environment.NewLine, parts.Select(part => part.Caption));
        if (!allocation.Reconciles)
            hint += "\nLas mediciones por proyecto difieren de la lectura de la cuenta.";
        if (allocation.Estimated > allocation.EstimatedAccount)
            hint += "\nLa estimación se limitó a la cuota sin medición directa.";
        var content = AccountLink(panel, "Ver mediciones de la cuenta", breakdown);
        content.ToolTip = hint;
        AutomationProperties.SetHelpText(content, hint);
        return new Border
        {
            BorderBrush = Ui.Theme("BorderSubtle"), BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 17, 0, 8), Child = content
        };
    }

    private static StackPanel BudgetLabel(QuotaSegment part)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var swatch = part.Fill();
        swatch.Width = swatch.Height = 10;
        swatch.CornerRadius = new CornerRadius(2);
        swatch.Margin = new Thickness(0, 0, 6, 0);
        item.Children.Add(swatch);
        item.Children.Add(AccountText(part.Label, muted: true));
        var amount = AccountText(part.Amount, bold: true);
        amount.Margin = new Thickness(6, 0, 0, 0);
        item.Children.Add(amount);
        return item;
    }
}

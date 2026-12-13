using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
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

        var hint = string.Join(Environment.NewLine, parts.Select(part => part.Caption));
        if (!allocation.Reconciles)
            hint += "\nLas mediciones por proyecto difieren de la lectura de la cuenta.";
        if (allocation.Estimated > allocation.EstimatedAccount)
            hint += "\nLa estimación se limitó a la cuota sin medición directa.";
        return BudgetChart(parts, Percent(100 - balance), "Cuota usada", "Ver mediciones de la cuenta", hint, breakdown);
    }

    private static FrameworkElement? ProjectBudget(ActivityAllocationData allocation, bool current)
    {
        var estimate = Math.Max(0, allocation.Estimated ?? 0);
        if (allocation.Usage is null && estimate == 0) return null;
        var measured = Math.Max(0, allocation.Usage ?? 0);
        var total = measured + estimate;
        var label = estimate > 0 ? QuotaEstimate.Format(total) : Percent(total);
        var parts = new List<QuotaSegment>();
        if (allocation.Usage.HasValue) parts.Add(new("Medida", measured, "AccentPrimary"));
        if (estimate > 0) parts.Add(new("Estimada", estimate, "AccentPrimary", true));
        if (allocation.Account is { } account && account >= total)
        {
            parts.Add(new("Otros usos", account - total, "TextMuted", Opacity: .6));
            parts.Add(new(current ? "Disponible" : "Sin usar", Math.Max(0, 100 - account), "TrackBg"));
        }
        else parts.Add(new("Resto de cuota", Math.Max(0, 100 - total), "TrackBg"));

        var hint = $"Este proyecto consumió {label} de la cuota del período.";
        if (allocation.Account.HasValue) hint += $"\nConsumo total de la cuenta · {Percent(allocation.Account)}";
        if (estimate > 0) hint += "\nEl total del proyecto incluye consumo estimado.";
        if (allocation.State == ActivityReading.Partial) hint += "\nHay mediciones parciales.";
        if (allocation.Account > total) hint += "\nOtros usos incluye todo el consumo de la cuenta fuera de este proyecto.";
        FrameworkElement? chart = null;
        void Explain() => ActivityAllocation.ShowPopup(chart!, "Consumo del proyecto", () =>
        {
            var description = AccountText(hint);
            description.TextWrapping = TextWrapping.Wrap;
            return description;
        });
        chart = BudgetChart(parts, label, "Del proyecto", "Ver mediciones del proyecto", hint, Explain);
        return chart;
    }

    private static FrameworkElement BudgetChart(List<QuotaSegment> parts, string value, string caption,
        string name, string hint, Action breakdown)
    {
        var panel = new Grid { Margin = new Thickness(8, 0, 24, 0), MaxWidth = 550 };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 150 });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        var ring = new Viewbox { StretchDirection = StretchDirection.DownOnly,
            Child = QuotaRing(parts, value, caption), MaxHeight = 150 };
        panel.Children.Add(ring);
        var legend = new StackPanel { Margin = new Thickness(20, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(legend, 1);
        foreach (var part in parts)
        {
            var label = BudgetLabel(part);
            if (part == parts[^1])
                legend.Children.Add(new Border { Height = 1, Background = Ui.Theme("BorderSubtle"), Margin = new Thickness(0, 5, 0, 4) });
            legend.Children.Add(label);
        }
        panel.Children.Add(legend);
        var content = AccountLink(panel, name, breakdown);
        content.ToolTip = hint;
        AutomationProperties.SetHelpText(content, hint);
        return content;
    }

    private static Grid QuotaRing(List<QuotaSegment> parts, string value, string label)
    {
        const double radius = 66, thickness = 15;
        var ring = new Grid { Width = 150, Height = 150 };
        Point At(double percent)
        {
            var angle = percent * Math.PI / 50;
            return new Point(75 + radius * Math.Sin(angle), 75 - radius * Math.Cos(angle));
        }
        var offset = 0d;
        foreach (var part in parts)
        {
            var sweep = Math.Clamp(part.Value, 0, Math.Max(0, 100 - offset));
            if (sweep == 0) continue;
            Geometry shape;
            if (sweep == 100) shape = new EllipseGeometry(new Point(75, 75), radius, radius);
            else
            {
                var arc = new StreamGeometry();
                using (var pen = arc.Open())
                {
                    pen.BeginFigure(At(offset), false, false);
                    pen.ArcTo(At(offset + sweep), new Size(radius, radius), 0, sweep > 50,
                        SweepDirection.Clockwise, true, false);
                }
                shape = arc;
            }
            shape.Freeze();
            ring.Children.Add(new System.Windows.Shapes.Path
            {
                Data = shape, Stroke = Ui.Theme(part.Color), StrokeThickness = thickness,
                OpacityMask = part.Estimated ? EstimateMask : null, Opacity = part.Opacity,
                ToolTip = part.Caption, Stretch = Stretch.None
            });
            offset += sweep;
        }
        var center = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var amount = AccountText(value, bold: true);
        amount.FontSize = 28;
        center.Children.Add(new Viewbox { MaxWidth = 98, StretchDirection = StretchDirection.DownOnly, Child = amount });
        var caption = AccountText(label, muted: true);
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        center.Children.Add(caption);
        ring.Children.Add(center);
        return ring;
    }

    private static DockPanel BudgetLabel(QuotaSegment part)
    {
        var item = new DockPanel { Height = 27 };
        var swatch = part.Fill();
        swatch.Width = swatch.Height = 10;
        swatch.CornerRadius = new CornerRadius(2);
        swatch.Margin = new Thickness(0, 0, 6, 0);
        item.Children.Add(swatch);
        var amount = AccountText(part.Amount, bold: true);
        amount.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(amount, Dock.Right);
        item.Children.Add(amount);
        item.Children.Add(AccountText(part.Label, muted: true));
        return item;
    }
}

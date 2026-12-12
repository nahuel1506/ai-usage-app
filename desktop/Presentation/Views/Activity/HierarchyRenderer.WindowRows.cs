using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static TextBlock Meta(string text) => new()
    {
        Text = text, Style = Ui.FindStyle("Meta"), VerticalAlignment = VerticalAlignment.Center,
    };

    private static Button Command(string caption, Action action)
    {
        var button = new Button
        {
            Style = Ui.FindStyle("SegmentButton"), Content = caption, Padding = new Thickness(9, 4, 9, 4),
        };
        button.Click += (_, _) => action();
        return button;
    }

    private static Border WindowLine(UIElement child) => new()
    {
        BorderBrush = Ui.Theme("BorderSubtle"), BorderThickness = new Thickness(0, 1, 0, 0), Child = child,
    };

    private static void SetCell(Grid row, FrameworkElement element, int column, bool right = false)
    {
        Grid.SetColumn(element, column);
        element.VerticalAlignment = VerticalAlignment.Center;
        if (right) element.HorizontalAlignment = HorizontalAlignment.Right;
        row.Children.Add(element);
    }

    internal static string WeekSegmentsHint(IEnumerable<JsonElement> parts) =>
        string.Join("\n", parts.Select(part =>
        {
            var label = part.Text("status") == "shared" ? "Compartida"
                : part.Number("deltaPp") is { } drop ? Percent(drop) : "Sin lectura";
            return $"{part.Date("resetsAt")?.ToLocalTime():dd/MM HH:mm} · {label}";
        }));
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class ActivityAllocation
{
    // Category colors follow the selected palette. The last two also label grouped
    // projects and unassigned usage in the table, the ring and the project finder.
    internal static Brush[] Colors =>
    [
        Ui.Theme("AccentPrimary"), Ui.Theme("AccentSecondary"), Ui.Theme("AccentAmber"),
        Ui.Theme("AccentPurple"), Ui.Theme("AccentRose"), Ui.Theme("AccentBlue"),
        Ui.Theme("AccentSuccess"), Ui.Theme("TextMuted"), Ui.Theme("QuotaUnassigned")
    ];

    // Resolve collisions once for the whole period. Changing sort or page must not
    // change the link between a folder and its segment. Reserve the final two colors.
    private static Func<string, Brush> ProjectColors(IEnumerable<string> references)
    {
        var palette = Colors;
        var count = palette.Length - 2;
        var assigned = new Dictionary<string, Brush>(StringComparer.Ordinal);
        var used = new HashSet<int>();
        foreach (var key in references.Distinct(StringComparer.Ordinal))
        {
            if (used.Count == count) used.Clear();
            uint hash = 2166136261;
            foreach (var c in key) hash = unchecked((hash ^ c) * 16777619);
            // The first five hues are distinct even on short, neighboring bars.
            var range = used.Count < 5 ? 5 : count;
            var index = (int)(hash % range);
            while (!used.Add(index)) index = (index + 1) % range;
            assigned[key] = palette[index];
        }
        return key => assigned.TryGetValue(key, out var brush) ? brush : Ui.Theme("TextMuted");
    }

    internal static StackPanel Figures(ActivityAllocationData data, bool weekly, bool hasWeekly)
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var facts = new WrapPanel();
        panel.Children.Add(facts);
        var fallback = data.State switch
        {
            ActivityReading.Shared => "Compartida",
            ActivityReading.Inactive => "Sin actividad",
            _ => "Sin lectura"
        };
        facts.Children.Add(Figure(weekly ? "IconCalendarGeo" : "IconClockGeo", weekly ? "Uso semanal" : "Uso en 5 h",
            data.Usage, fallback, true));
        if (!weekly && hasWeekly && (data.Usage.HasValue || data.WeeklyParts.Any(p => p.Usage.HasValue)))
        {
            ActivityWeekShare[] parts = data.WeeklyParts.Length == 0 ? [new(null, null)] : data.WeeklyParts;
            foreach (var part in parts)
            {
                var title = parts.Length > 1 && part.Reset is { } reset
                    ? $"Semana al {reset.ToLocalTime():dd/MM}" : "Semanal del tramo";
                var figure = Figure("IconCalendarGeo", title, part.Usage, "Sin lectura", false);
                figure.ToolTip = "Uso semanal medido durante estas 5 h." +
                    (part.Reset is { } date ? $" Reinicio del {LocalTime(date)}." : "");
                facts.Children.Add(figure);
            }
        }
        if (data.State == ActivityReading.Partial)
        {
            var warning = Row();
            warning.ToolTip = "Se incluye solo la parte que se pudo medir. La actividad compartida no se reparte entre chats.";
            warning.Children.Add(Ui.Icon("IconTargetGeo", Ui.Theme("MeasurementPartialFg"), 13));
            warning.Children.Add(Label("Medición parcial", 11.5, "MeasurementPartialFg"));
            panel.Children.Add(warning);
        }
        return panel;
    }

    private static StackPanel Figure(string icon, string title, double? usage, string fallback, bool primary)
    {
        var column = new StackPanel { Margin = new Thickness(primary ? 0 : 20, 0, 0, 0) };
        var heading = Row();
        heading.Children.Add(Ui.Icon(icon, Ui.Theme("TextMuted"), 14));
        heading.Children.Add(Label(title));
        column.Children.Add(heading);
        if (usage is { } value)
        {
            var amount = Label("", primary ? 30 : 24, primary ? "AccentPrimary" : "TextPrimary", true);
            Typography.SetNumeralAlignment(amount, FontNumeralAlignment.Tabular);
            amount.Margin = new Thickness(0, primary ? 4 : 8, 0, 0);
            amount.Inlines.Add(new Run(value.ToString("0.##", Locale)));
            amount.Inlines.Add(new Run(" %") { FontSize = amount.FontSize * 0.7 });
            column.Children.Add(amount);
        }
        else
        {
            var empty = Label(fallback, 17, "TextMuted", true);
            empty.Margin = new Thickness(0, 8, 0, 5);
            column.Children.Add(empty);
        }
        return column;
    }

    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Label(string text, double size = 12, string color = "TextMuted", bool bold = false) => new()
    {
        Text = text, Foreground = Ui.Theme(color), FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static Button Link(UIElement content, string hint, Action? click = null)
    {
        var button = new Button { Style = Ui.FindStyle("SegmentButton"), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = content, Padding = new(0), BorderThickness = new(0), ToolTip = hint };
        AutomationProperties.SetName(button, hint);
        if (click is not null) button.Click += (_, _) => click();
        return button;
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Settings;

public partial class QuotaDiagnosticView : UserControl
{
    internal QuotaDiagnosticController Controller { get; }

    public QuotaDiagnosticView()
    {
        InitializeComponent();
        Controller = new(this);
    }

    internal void AddPart(string caption, double amount, string text, string brushKey)
    {
        var swatch = new Border { Width = 10, Height = 10, CornerRadius = new(2), Margin = new(0, 0, 6, 0) };
        swatch.SetResourceReference(Border.BackgroundProperty, brushKey);
        var name = new DockPanel { Children = { swatch, new TextBlock { Text = caption, Style = Ui.FindStyle("Meta") } } };
        var label = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new(16, 1, 0, 0) };
        AutomationProperties.SetName(label, caption + " · " + text);
        Legend.Children.Add(new StackPanel { Children = { name, label } });
        if (amount <= 0) return;
        var segment = new Border { Margin = new(Bar.Children.Count > 0 ? 1 : 0, 0, 0, 0), CornerRadius = new(2) };
        segment.SetResourceReference(Border.BackgroundProperty, brushKey);
        Bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(amount, GridUnitType.Star) });
        Grid.SetColumn(segment, Bar.Children.Count);
        Bar.Children.Add(segment);
    }

    internal void ShowEvents(QuotaLogEntry[] entries)
    {
        LogHeading.Visibility = entries.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var existing = Events.Children.OfType<Expander>().ToArray();
        if (existing.Select(e => (QuotaLogEntry)e.Tag).SequenceEqual(entries)) return;
        var open = existing.Where(e => e.IsExpanded).Select(e => ((QuotaLogEntry)e.Tag).Title).ToHashSet();
        Events.Children.Clear();
        foreach (var entry in entries)
        {
            var row = new DockPanel { Margin = new(0, 4, 0, 4) };
            var value = new TextBlock { Text = entry.Value, FontSize = 13, FontWeight = FontWeights.Normal };
            Ui.SetForegroundKey(value, entry.Color);
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(value);
            row.Children.Add(Ui.Icon(entry.Icon, entry.Color, 14));
            var heading = new WrapPanel();
            heading.Children.Add(new TextBlock { Text = entry.Title, TextWrapping = TextWrapping.Wrap });
            if (entry.Time != null)
                heading.Children.Add(new TextBlock { Text = entry.Time, Style = Ui.FindStyle("Meta"), Margin = new(9, 1, 0, 0) });
            row.Children.Add(heading);
            var expander = new Expander
            {
                Tag = entry, Header = row, IsExpanded = open.Contains(entry.Title),
                Content = new TextBlock { Text = entry.Detail, Style = Ui.FindStyle("Meta"), Margin = new(23, 1, 8, 10) }
            };
            AutomationProperties.SetName(expander, $"{entry.Time} {entry.Title} · {entry.Value}".Trim());
            Events.Children.Add(expander);
        }
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

// The same compact, keyboard-accessible reading for account, chat and model totals.
internal sealed class ActivityDetail
{
    private readonly StackPanel body = new();

    internal void Add(FrameworkElement content) => body.Children.Add(content);

    private static TextBlock Text(string value, string color, double size = 13, bool bold = false) => new()
    {
        Text = value, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
        Foreground = Ui.Theme(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap
    };

    internal void Metric(string label, string value, bool primary = false, string? icon = null)
    {
        var row = new DockPanel { MinHeight = primary ? 36 : 26 };
        var number = Text(value, primary ? "AccentPrimary" : "TextPrimary", primary ? 21 : 13, true);
        number.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(number, Dock.Right);
        row.Children.Add(number);
        if (icon is not null) row.Children.Add(Ui.Icon(icon, "AccentSecondary", 14));
        row.Children.Add(Text(label, primary ? "TextPrimary" : "TextMuted", 13, primary));
        body.Children.Add(row);
    }

    internal void Note(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var note = Text(message, "TextMuted", 12);
        note.Margin = new Thickness(0, 4, 0, 3);
        note.LineHeight = 18;
        body.Children.Add(note);
    }

    internal void Divide(string? heading = null)
    {
        body.Children.Add(new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Ui.Theme("BorderSubtle"),
            Margin = new Thickness(0, 10, 0, 8)
        });
        if (heading is not null) body.Children.Add(Text(heading, "TextPrimary", 13, true));
    }

    internal void Usage(string label, double? measured, double estimated, double partial = 0)
    {
        var total = measured is null && estimated <= 0 ? "Sin medición" : ActivityPeriod.FormatTotal(measured, estimated);
        Metric(label, total, primary: true);
        Attribution(measured, estimated, partial);
    }

    internal void Attribution(double? measured, double estimated, double partial = 0)
    {
        if (estimated > 0 && measured is not > 0)
        {
            Note("El consumo se estimó a partir de lecturas compartidas.");
            return;
        }
        if (measured is not > 0) return;
        if (partial > 0 && partial < measured)
        {
            Metric("Medición completa", Percent(measured - partial));
            Metric("Medición parcial", Percent(partial));
        }
        else if (estimated > 0) Metric(partial > 0 ? "Medición parcial" : "Medido", Percent(measured));
        else if (partial > 0) Note("Las lecturas solo cubren parte de la actividad.");
        if (estimated > 0) Metric("Estimado", QuotaEstimate.Format(estimated));
    }

    internal Action ShowModal(FrameworkElement anchor, string title, double width, FrameworkElement? heading = null)
    {
        var layer = ActivityDialogLayer.For(anchor);
        var panel = BuildPanel(title, heading, layer.Close, layer.IsOpen ? layer.Back : null, modal: true);
        layer.Open(anchor, title, width, panel);
        return layer.Close;
    }

    // Short explanations stay next to the value they describe.
    internal void Show(FrameworkElement anchor, string title, double width)
    {
        var popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
            HorizontalOffset = -10, VerticalOffset = -7
        };
        void Close()
        {
            popup.IsOpen = false;
            if (anchor.IsVisible) anchor.Focus();
        }
        void Unloaded(object sender, RoutedEventArgs args) => popup.IsOpen = false;
        var panel = BuildPanel(title, null, Close, null, modal: false);
        var card = new Border
        {
            Width = Math.Min(width, SystemParameters.WorkArea.Width - 40),
            MaxHeight = Math.Min(580, SystemParameters.WorkArea.Height - 64), Padding = new Thickness(18, 12, 18, 14),
            Margin = new Thickness(10), Background = Ui.Theme("BgSurface"), BorderBrush = Ui.Theme("BorderSubtle"),
            BorderThickness = new(1), CornerRadius = new(10), Effect = Ui.PopupShadow(), Child = panel
        };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        card.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        popup.Child = card;
        anchor.Unloaded += Unloaded;
        popup.Closed += (_, _) => anchor.Unloaded -= Unloaded;
        popup.Opened += (_, _) => panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        popup.IsOpen = true;
    }

    private DockPanel BuildPanel(string title, FrameworkElement? heading, Action dismiss, Action? back, bool modal)
    {
        var panel = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, modal ? 14 : 6) };
        void Command(string name, string icon, Dock dock, Action action)
        {
            var button = new Button
            {
                Style = Ui.FindStyle("MutedReadingLink"), Width = modal ? 32 : 28, Height = modal ? 32 : 28,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = Ui.Icon(icon, "TextMuted", 15, new Thickness(0))
            };
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => action();
            DockPanel.SetDock(button, dock);
            header.Children.Add(button);
        }
        if (back != null) Command("Volver a modelos", "IconArrowLeftGeo", Dock.Left, back);
        Command("Cerrar", "IconWinCloseGeo", Dock.Right, dismiss);
        header.Children.Add(heading ?? Text(title, "TextPrimary", modal ? 18 : 15, true));
        AutomationProperties.SetName(header, title);
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        return panel;
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Activity;

internal static class ActivityAllocation
{
    internal static void ShowPopup(FrameworkElement anchor, string title, Func<FrameworkElement> content)
    {
        var popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true
        };
        void Close() => popup.IsOpen = false;
        void Unloaded(object sender, RoutedEventArgs args) => Close();
        var panel = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var close = new Button
        {
            Style = Ui.FindStyle("TitleIconButton"), ToolTip = "Cerrar",
            Content = Ui.Icon("IconWinCloseGeo", Ui.Theme("TextMuted"), 15, new Thickness(0))
        };
        AutomationProperties.SetName(close, "Cerrar");
        close.Click += (_, _) => Close();
        close.Width = close.Height = 26;
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Ui.Theme("TextPrimary"), TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(header);
        var body = content();
        panel.Children.Add(body);
        var card = new Border
        {
            Width = Math.Min(455, SystemParameters.WorkArea.Width - 40), Padding = new Thickness(18, 12, 18, 14),
            Margin = new Thickness(12), Background = Ui.Theme("BgSurface"), BorderBrush = Ui.Theme("BorderSubtle"),
            BorderThickness = new(1), CornerRadius = new(10), Effect = Ui.PopupShadow(),
            Child = new ScrollViewer { Content = panel, MaxHeight = SystemParameters.WorkArea.Height - 64,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        card.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        popup.Child = card;
        anchor.Unloaded += Unloaded;
        popup.Closed += (_, _) => anchor.Unloaded -= Unloaded;
        popup.Opened += (_, _) => { if (!body.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) close.Focus(); };
        popup.IsOpen = true;
    }
}

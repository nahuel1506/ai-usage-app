using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;

namespace QuotaLab.Presentation.Views.Activity;

// The layer belongs to the window, outside the individual scrolling surfaces.
// A detail opened from a list replaces its card, preserving the page and focus for Back.
public sealed class ActivityDialogLayer : Grid
{
    private Border? overlay;
    private FrameworkElement? opener;
    private readonly Stack<(Border Card, FrameworkElement Row)> previousCards = new();
    internal bool IsOpen => overlay != null;
    internal FrameworkElement? CurrentContent => (overlay?.Child as Border)?.Child as FrameworkElement;

    internal static ActivityDialogLayer For(FrameworkElement anchor)
    {
        for (DependencyObject? owner = anchor; owner != null; owner = VisualTreeHelper.GetParent(owner))
            if (owner is ActivityDialogLayer layer) return layer;
        throw new InvalidOperationException("Falta el contenedor de detalles de Chats.");
    }

    internal void Open(FrameworkElement anchor, string title, double width, FrameworkElement content, double? height = null,
        bool replaceCurrent = false)
    {
        if (overlay is null)
        {
            opener = anchor;
            overlay = new Border { Name = "ActivityDialogBackdrop" };
            overlay.SetResourceReference(Border.BackgroundProperty, "ModalBackdrop");
            overlay.MouseLeftButtonUp += (sender, e) =>
            {
                if (e.OriginalSource != sender) return;
                e.Handled = true;
                Close();
            };
            SetColumnSpan(overlay, Math.Max(1, ColumnDefinitions.Count));
            SetRowSpan(overlay, Math.Max(1, RowDefinitions.Count));
            WindowChrome.SetIsHitTestVisibleInChrome(overlay, true);
            KeyboardNavigation.SetTabNavigation(overlay, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetControlTabNavigation(overlay, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetDirectionalNavigation(overlay, KeyboardNavigationMode.Contained);
            Children.Add(overlay);
        }
        else if (!replaceCurrent && overlay.Child is Border list) previousCards.Push((list, anchor));

        var card = new Border
        {
            Name = "ActivityDialogCard", MaxWidth = width, MaxHeight = height ?? 720,
            Margin = new Thickness(22, 20, 22, 20), Padding = new Thickness(24, 14, 24, 22),
            VerticalAlignment = height.HasValue ? VerticalAlignment.Stretch : VerticalAlignment.Center, BorderThickness = new(1),
            CornerRadius = new(12), Child = content
        };
        card.SetResourceReference(Border.BackgroundProperty, "BgSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        card.SetResourceReference(EffectProperty, "PopupElevationShadow");
        AutomationProperties.SetName(card, title);
        Attach(overlay, card);
    }

    private static void Attach(Border backdrop, Border card, FrameworkElement? restore = null)
    {
        void FocusCard(object sender, RoutedEventArgs args)
        {
            card.Loaded -= FocusCard;
            if (!card.IsVisible || restore?.Focus() == true) return;
            card.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
        card.Loaded += FocusCard;
        backdrop.Child = card;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (IsOpen && e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else base.OnPreviewKeyDown(e);
    }

    internal void Back()
    {
        if (overlay is null || !previousCards.TryPop(out var previous)) return;
        Attach(overlay, previous.Card, previous.Row);
    }

    internal void Close()
    {
        if (overlay is null) return;
        Children.Remove(overlay);
        overlay = null;
        previousCards.Clear();
        if (opener?.IsVisible == true) opener.Focus();
        opener = null;
    }
}

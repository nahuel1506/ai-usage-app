using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Shapes;
using QuotaLab.Core.Config;

namespace QuotaLab.Presentation.Views.Shell;

public partial class MiniViewWindow : Window
{
    private static readonly AppSettings.MiniViewSizes Defaults = new(386, 334, 386, 76);
    private readonly AppSettings.MiniViewSizes initialSizes = AppSettings.Load().MiniView ?? Defaults;
    private AppSettings.MiniViewSizes sizes;
    private bool compact;

    internal event Action? AccountRequested;
    internal event Action? RestoreRequested;
    internal event Action<MiniViewData>? PromptRequested;

    public MiniViewWindow()
    {
        InitializeComponent();
        sizes = initialSizes;
        ApplySize(SystemParameters.WorkArea);
    }

    private void ApplySize(Rect work)
    {
        MinHeight = compact ? 60 : 256;
        Width = Math.Clamp(compact ? sizes.CompactWidth : sizes.Width, MinWidth, Math.Max(MinWidth, work.Width));
        Height = Math.Clamp(compact ? sizes.CompactHeight : sizes.Height, MinHeight, Math.Max(MinHeight, work.Height));
    }

    private void RememberSize()
    {
        if (WindowState != WindowState.Normal) return;
        var width = (int)Math.Round(Width);
        var height = (int)Math.Round(Height);
        sizes = compact ? sizes with { CompactWidth = width, CompactHeight = height }
                        : sizes with { Width = width, Height = height };
    }

    protected override void OnClosed(EventArgs e)
    {
        RememberSize();
        if (sizes != initialSizes) AppSettings.Update(prefs => prefs.MiniView = sizes);
        base.OnClosed(e);
    }

    private void FitContent(object sender, SizeChangedEventArgs e) => ScaleContent(e.NewSize);

    private void ScaleContent(Size available)
    {
        // Reflow at small sizes. Grow the text as well as the bars when both dimensions increase.
        var scale = compact
            ? Math.Min(available.Width / Defaults.CompactWidth, available.Height / Defaults.CompactHeight)
            : Math.Min(available.Width / Defaults.Width, available.Height / Defaults.Height);
        Zoom.ScaleX = Zoom.ScaleY = Math.Max(1, scale);
    }

    private void ArrangeCompactBalance(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || sender is not DockPanel { Children: [TextBlock label, Viewbox amount] }) return;
        // Keep both values aligned even when one percentage has more decimals.
        var stack = e.NewSize.Width < 84;
        DockPanel.SetDock(label, stack ? Dock.Top : Dock.Left);
        amount.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    internal void Render(MiniViewData data, bool allowPrompt, bool multipleAccounts)
    {
        DataContext = data;
        var both = data.Short != null && data.Week != null;
        Divider.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        Unavailable.Visibility = data.Short == null && data.Week == null ? Visibility.Visible : Visibility.Collapsed;
        ShowMeter(ShortMeter, CompactShort, data.Short != null, week: false);
        ShowMeter(WeekMeter, CompactWeek, data.Week != null, week: true);
        AccountButton.IsHitTestVisible = AccountButton.Focusable = multipleAccounts;
        AccountArrow.Visibility = multipleAccounts ? Visibility.Visible : Visibility.Collapsed;
        AccountButton.ToolTip = multipleAccounts ? "Cambiar de cuenta" : null;
        AutomationProperties.SetName(AccountButton, data.Label + (multipleAccounts ? " · Cambiar de cuenta" : ""));
        foreach (var dot in new[] { Dot, CompactDot })
            dot.SetResourceReference(Shape.FillProperty, data.Fresh ? "AccentSuccess" : "TextMuted");

        var canOpen = allowPrompt && data.Prompt is { CanOpen: true, PromptKey.Length: > 0 };
        LastPrompt.IsEnabled = canOpen;
        PromptArrow.Visibility = canOpen ? Visibility.Visible : Visibility.Collapsed;
        LastPrompt.ToolTip = data.Prompt is null ? null : string.Join(" · ",
            canOpen ? "Abrir último prompt" : "Último prompt", data.Prompt.Prompt.Description);
        AutomationProperties.SetName(LastPrompt, $"Último prompt · {data.PromptValue} · {data.PromptInfo}");

        void ShowMeter(ContentControl full, ContentControl small, bool visible, bool week)
        {
            full.Visibility = small.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetColumn(full, both && week ? 2 : 0);
            Grid.SetColumn(small, Grid.GetColumn(full) + 1);
            Grid.SetColumnSpan(full, both ? 1 : 3);
            Grid.SetColumnSpan(small, both ? 1 : 3);
        }
    }

    private void DragMiniView(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && IsVisible) DragMove();
    }

    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        RestoreRequested?.Invoke();
    }

    private void TogglePin(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        if (Topmost) PinButton.SetResourceReference(BackgroundProperty, "BgSurfaceTint");
        else PinButton.ClearValue(BackgroundProperty);
        PinButton.SetResourceReference(ForegroundProperty, Topmost ? "AccentPrimary" : "TextMuted");
        PinButton.ToolTip = Topmost ? "Dejar de fijar" : "Fijar sobre otras ventanas";
        AutomationProperties.SetItemStatus(PinButton, Topmost ? "Activado" : "Desactivado");
    }

    private void ToggleCompact(object sender, RoutedEventArgs e)
    {
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        RememberSize();
        var work = SystemParameters.WorkArea;
        var origin = new Point(Left, Top);
        var right = Left + Width;
        var bottom = Top + Height;
        compact = !compact;
        FullView.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactStrip.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        ApplySize(work);
        ScaleContent(new Size(Width, Height));
        if (IsVisible)
        {
            var onPrimary = work.Contains(origin);
            Left = onPrimary ? Math.Clamp(right - Width, work.Left, Math.Max(work.Left, work.Right - Width)) : right - Width;
            Top = onPrimary ? Math.Clamp(bottom - Height, work.Top, Math.Max(work.Top, work.Bottom - Height)) : bottom - Height;
            (compact ? ExpandButton : CompactButton).Focus();
        }
    }

    private void ReturnToApp(object sender, RoutedEventArgs e) => RestoreRequested?.Invoke();
    private void SelectAccount(object sender, RoutedEventArgs e) => AccountRequested?.Invoke();
    private void OpenPrompt(object sender, RoutedEventArgs e)
    {
        if (LastPrompt.IsEnabled && DataContext is MiniViewData data) PromptRequested?.Invoke(data);
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Shapes;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;

namespace QuotaLab.Presentation.Views.Shell;

public partial class MiniViewWindow : Window
{
    private static readonly AppSettings.MiniViewSizes Defaults = new(386, 388, 386, 76);
    private readonly AppSettings.MiniViewSizes initialSizes = AppSettings.Load().MiniView ?? Defaults;
    private AppSettings.MiniViewSizes sizes;
    private bool compact;

    internal MiniViewTarget? Fallback { get; init; }
    internal MiniViewTarget? Pinned { get; set; }
    private MiniViewData[] accounts = [];
    private AccountOption[] options = [];
    private bool updatingPicker;
    private bool allowPrompt;
    private DateTimeOffset? lastActivity;

    private sealed record AccountOption(string Label, MiniViewTarget? Target, string? Balance, string? Reading,
        bool FirstAccount = false)
    {
        public string Group => Target == null ? "" : Target.Value.Provider == ProviderKind.Antigravity
            ? "Antigravity" : "Agentes";
    }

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
        MinHeight = compact ? 60 : 318;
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

    private void AdjustHeader(object sender, SizeChangedEventArgs e) =>
        BrandName.Visibility = e.NewSize.Width < 310 ? Visibility.Collapsed : Visibility.Visible;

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

    internal void Render(MiniViewData[] available, bool allowPrompt)
    {
        this.allowPrompt = allowPrompt;
        accounts = available;
        if (!accounts.Any(a => a.Target == Pinned)) Pinned = null;
        RefreshPicker();
        ShowAccount();
    }

    private void RefreshPicker()
    {
        // Keep the open menu stable during a background poll, including keyboard navigation.
        if (AccountPicker.IsDropDownOpen || CompactPicker.IsDropDownOpen) return;
        AccountOption[] next = [
            new("Automático", null, null, null),
            .. accounts.OrderBy(a => a.Provider == ProviderKind.Antigravity)
                .Select((a, index) => new AccountOption(a.Label, a.Target, a.Week?.Text ?? "—", a.Reading, index == 0))
        ];
        updatingPicker = true;
        try
        {
            if (!options.SequenceEqual(next))
            {
                options = next;
                var grouped = new ListCollectionView(options);
                grouped.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AccountOption.Group)));
                AccountPicker.ItemsSource = CompactPicker.ItemsSource = grouped;
            }
            AccountPicker.SelectedIndex = CompactPicker.SelectedIndex = Array.FindIndex(options, o => o.Target == Pinned);
        }
        finally { updatingPicker = false; }
    }

    private void PickAccount(object sender, SelectionChangedEventArgs e)
    {
        if (updatingPicker || sender is not ComboBox { SelectedItem: AccountOption chosen }) return;
        if (chosen.Target == null || accounts.Any(a => a.Target == chosen.Target)) Pinned = chosen.Target;
        RefreshPicker();
        ShowAccount();
    }

    private void PickerClosed(object sender, EventArgs e) => RefreshPicker();

    private MiniViewData ActiveAccount()
    {
        if (Pinned is { } target) return accounts.First(a => a.Target == target);
        var current = DataContext as MiniViewData;
        var prior = current == null ? null : accounts.FirstOrDefault(a => a.Target == current.Target && a.Account == current.Account);
        // A polling timestamp is not activity. Hold the last known prompt time while
        // awaiting its analytics, but hide all stale details until they match the new reading.
        var latest = accounts.MaxBy(a => a.Prompt?.Details?.At);
        if (prior is { Updating: true } && lastActivity.HasValue && !(latest?.Prompt?.Details?.At > lastActivity)) return prior;
        if (latest?.Prompt?.Details?.At is not { } stamp)
            return prior ?? accounts.FirstOrDefault(a => a.Target == Fallback) ?? accounts[0];
        return prior?.Prompt?.Details?.At == stamp ? prior : latest;
    }

    private void ShowAccount()
    {
        var data = ActiveAccount();
        if (!data.Updating || DataContext is not MiniViewData old || old.Target != data.Target || old.Account != data.Account)
            lastActivity = data.Prompt?.Details?.At;
        DataContext = data;
        var both = data.Short != null && data.Week != null;
        Unavailable.Visibility = data.Short == null && data.Week == null ? Visibility.Visible : Visibility.Collapsed;
        ShowMeter(ShortMeter, CompactShort, data.Short != null, week: false);
        ShowMeter(WeekMeter, CompactWeek, data.Week != null, week: true);
        var mode = Pinned == null ? "Automático" : "Fijo";
        foreach (var picker in new[] { AccountPicker, CompactPicker })
            AutomationProperties.SetName(picker, $"{data.Label} · {mode} · Cambiar de cuenta");
        Dot.SetResourceReference(Shape.FillProperty, data.Fresh ? "AccentSuccess" : "TextMuted");

        var canOpen = allowPrompt && data.Prompt is { CanOpen: true, PromptKey.Length: > 0 };
        LastPrompt.IsEnabled = data.Prompt != null;
        PromptArrow.Visibility = ActivityDetails.Visibility = data.Prompt != null ? Visibility.Visible : Visibility.Collapsed;
        EmptyActivity.Visibility = data.Prompt == null ? Visibility.Visible : Visibility.Collapsed;
        PromptCaption.Visibility = data.Prompt?.Prompt.Caption.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        OpenLastPrompt.IsEnabled = canOpen;
        OpenLastPrompt.Visibility = canOpen ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(LastPrompt, $"Último prompt · {data.PromptValue} · {data.PromptInfo}");

        void ShowMeter(ContentControl full, ContentControl small, bool visible, bool week)
        {
            full.Visibility = small.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetRow(full, both && week ? 1 : 0);
            Grid.SetColumn(small, both && week ? 3 : 1);
            Grid.SetRowSpan(full, both ? 1 : 2);
            Grid.SetColumnSpan(small, both ? 1 : 3);
        }
    }

    private void DragMiniView(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && IsVisible) DragMove();
    }

    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || AccountPicker.IsDropDownOpen || CompactPicker.IsDropDownOpen) return;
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
    private void SelectPanel(object sender, RoutedEventArgs e)
    {
        bool showActivity = sender != BalancesButton;
        Selector.SetIsSelected(ActivityButton, showActivity);
        Selector.SetIsSelected(BalancesButton, !showActivity);
        ActivityPanel.Visibility = showActivity ? Visibility.Visible : Visibility.Collapsed;
        BalancePanel.Visibility = showActivity ? Visibility.Collapsed : Visibility.Visible;
        if (sender == LastPrompt) ActivityButton.Focus();
    }

    private void OpenPrompt(object sender, RoutedEventArgs e)
    {
        if (OpenLastPrompt.IsEnabled && DataContext is MiniViewData data) PromptRequested?.Invoke(data);
    }
}

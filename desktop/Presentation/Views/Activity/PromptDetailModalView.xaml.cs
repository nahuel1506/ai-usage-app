using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace QuotaLab.Presentation.Views.Activity;

public partial class PromptDetailModalView : UserControl
{
    private const double PreviewHeight = 140;
    private bool messagesExpanded;
    private bool closing;
    private TabItem? preferredSection;
    private bool selectingFallback;
    private readonly DispatcherTimer copyTimer = new() { Interval = TimeSpan.FromSeconds(1.4) };

    public PromptDetailModalView()
    {
        InitializeComponent();
        DetailTabs.SelectionChanged += Shared.Motion.FollowTabSelection;
        DetailTabs.SelectionChanged += (_, e) =>
        {
            if (!selectingFallback && e.OriginalSource == DetailTabs)
                preferredSection = DetailTabs.SelectedItem as TabItem;
        };
        copyTimer.Tick += (_, _) =>
        {
            copyTimer.Stop();
            CopyPromptLabel.Text = "Copiar";
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Dispatcher.InvokeAsync(() =>
            {
                if (IsVisible) CloseDetailButton.Focus();
            }, DispatcherPriority.Loaded);
        };
    }

    internal void Open()
    {
        if (IsVisible && !closing) return;
        closing = false;
        BeginAnimation(OpacityProperty, null);
        ModalCard.IsHitTestVisible = true;
        Visibility = Visibility.Visible;
        ModalScroll.ScrollToTop();
        Shared.Motion.RevealView(ModalCard, offsetY: 4, durationMs: 140);
    }

    internal void Dismiss(Action onClosed)
    {
        if (closing || Visibility != Visibility.Visible) return;
        closing = true;
        // Leave the backdrop in the input path for the full release and fade.
        ModalCard.IsHitTestVisible = false;
        Shared.Motion.DismissView(this, () =>
        {
            if (!closing) return;
            closing = false;
            Visibility = Visibility.Collapsed;
            ModalCard.IsHitTestVisible = true;
            onClosed();
        });
    }

    internal void UpdateExecutionViews()
    {
        // The summary can arrive before the timeline. Preserve an explicit choice
        // across updates and navigation, but never leave a hidden section selected.
        var next = preferredSection is { Visibility: Visibility.Visible } preferred
            ? preferred : DetailTabs.Items.OfType<TabItem>().First(tab => tab.Visibility == Visibility.Visible);
        if (next == DetailTabs.SelectedItem) return;
        selectingFallback = true;
        try { DetailTabs.SelectedItem = next; }
        finally { selectingFallback = false; }
    }

    internal void ResetDetail()
    {
        ModalScroll.ScrollToTop();
        messagesExpanded = false;
        UpdateMessageLength();
        copyTimer.Stop();
        CopyPromptLabel.Text = "Copiar";
        if (!IsVisible || closing)
            preferredSection = null;
    }

    private void MessageSizeChanged(object sender, SizeChangedEventArgs e) => UpdateMessageLength();

    private void ToggleMessageLength(object sender, RoutedEventArgs e)
    {
        messagesExpanded = !messagesExpanded;
        UpdateMessageLength();
        if (!messagesExpanded) PromptTextCard.BringIntoView();
    }

    private void UpdateMessageLength()
    {
        var longMessage = MessageBody.ActualHeight > PreviewHeight;
        MessageViewport.MaxHeight = longMessage && !messagesExpanded ? PreviewHeight : double.PositiveInfinity;
        ToggleMessages.Visibility = longMessage ? Visibility.Visible : Visibility.Collapsed;
        ToggleMessages.Content = messagesExpanded ? "Mostrar menos" : "Leer completo";
    }

    internal event RoutedEventHandler? CloseInteractionDetailRequested;
    internal event RoutedEventHandler? UseBenchmarkPromptRequested;
    internal event RoutedEventHandler? NavigatePrevPromptRequested;
    internal event RoutedEventHandler? NavigateNextPromptRequested;

    private void BackdropClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CloseInteractionDetailRequested?.Invoke(sender, new RoutedEventArgs());
    }

    private void CopyFullPrompt(object sender, RoutedEventArgs e)
    {
        var text = PromptFullTextBox.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            Clipboard.SetText(text);
            CopyPromptLabel.Text = "✓ Copiado";
        }
        catch (System.Runtime.InteropServices.ExternalException) { CopyPromptLabel.Text = "Reintentar"; }
        copyTimer.Stop();
        copyTimer.Start();
    }

    private void CloseInteractionDetail(object sender, RoutedEventArgs e) => CloseInteractionDetailRequested?.Invoke(sender, e);
    private void UseBenchmarkPrompt(object sender, RoutedEventArgs e) => UseBenchmarkPromptRequested?.Invoke(sender, e);
    private void NavigatePrevPrompt(object sender, RoutedEventArgs e) => NavigatePrevPromptRequested?.Invoke(sender, e);
    private void NavigateNextPrompt(object sender, RoutedEventArgs e) => NavigateNextPromptRequested?.Invoke(sender, e);
}

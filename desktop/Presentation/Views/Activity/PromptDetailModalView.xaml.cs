using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace QuotaLab.Presentation.Views.Activity;

public partial class PromptDetailModalView : UserControl
{
    public PromptDetailModalView() => InitializeComponent();

    internal event RoutedEventHandler? CloseInteractionDetailRequested;
    internal event RoutedEventHandler? UseBenchmarkPromptRequested;
    internal event RoutedEventHandler? OpenParentChatRequested;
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
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                CopyPromptLabel.Text = "Copiar";
            };
            timer.Start();
        }
        catch { /* Clipboard temporarily locked by another app */ }
    }

    private void CloseInteractionDetail(object sender, RoutedEventArgs e) => CloseInteractionDetailRequested?.Invoke(sender, e);
    private void UseBenchmarkPrompt(object sender, RoutedEventArgs e) => UseBenchmarkPromptRequested?.Invoke(sender, e);
    private void OpenParentChat(object sender, RoutedEventArgs e) => OpenParentChatRequested?.Invoke(sender, e);
    private void NavigatePrevPrompt(object sender, RoutedEventArgs e) => NavigatePrevPromptRequested?.Invoke(sender, e);
    private void NavigateNextPrompt(object sender, RoutedEventArgs e) => NavigateNextPromptRequested?.Invoke(sender, e);
}

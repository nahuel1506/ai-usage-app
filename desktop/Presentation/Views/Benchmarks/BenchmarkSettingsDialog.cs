using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;

namespace QuotaLab.Presentation.Views.Benchmarks;

// Keep the fields in the editor's logical tree so bindings, validation and drafts
// survive closing the dialog. Only their visual presentation moves to the modal layer.
public sealed class BenchmarkSettingsDialog : ContentControl
{
    private readonly ContentPresenter presenter = new() { Margin = new Thickness(0, 0, 8, 0) };
    private ActivityDialogLayer? layer;
    private FrameworkElement? dialog;
    private TextBlock? notice;

    public BenchmarkSettingsDialog()
    {
        Template = null;
        Visibility = Visibility.Collapsed;
    }

    public string Title { get; set; } = "";
    internal bool IsOpen => dialog != null && layer?.CurrentContent == dialog;

    internal void Open(FrameworkElement anchor, FrameworkElement? field = null, FrameworkElement? section = null)
    {
        if (!IsOpen)
        {
            layer = ActivityDialogLayer.For(anchor);
            if (presenter.Parent is Panel previous) previous.Children.Remove(presenter);
            presenter.Content = Content;
            var detail = new ActivityDetail();
            detail.Add(presenter);
            var title = new ContentControl { Content = Title, FontSize = 18 };
            title.SetResourceReference(StyleProperty, "SettingCaption");
            title.SetResourceReference(Ui.HeaderIconProperty, "IconEffortGeo");
            notice = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, Margin = new(0, 5, 0, 0) };
            var heading = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, notice } };
            detail.ShowModal(anchor, Title, MaxWidth, heading);
            dialog = layer.CurrentContent;
        }
        if (field == null) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsOpen) return;
            field.Focus();
            (section ?? field).BringIntoView();
        }, DispatcherPriority.Input);
    }

    internal void ShowMessage(string message, bool error)
    {
        if (!IsOpen || notice == null) return;
        notice.Text = message;
        notice.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        notice.SetResourceReference(TextBlock.ForegroundProperty, error ? "AccentDanger" : "TextMuted");
    }

    internal void Close()
    {
        if (IsOpen) layer!.Close();
    }
}

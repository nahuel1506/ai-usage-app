using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabProjectSheet : UserControl
{
    private readonly FrameworkElement anchor;
    private readonly ActivityDialogLayer layer;

    internal LabProjectSheet(FrameworkElement anchor, string icon, string title, string hint, FrameworkElement content)
    {
        InitializeComponent();
        this.anchor = anchor;
        layer = ActivityDialogLayer.For(anchor);
        Glyph.SetResourceReference(System.Windows.Shapes.Path.DataProperty, icon);
        Heading.Text = title;
        Description.Text = hint;
        Scroll.Content = content;
        ConfirmButton.Click += (_, _) =>
        {
            try
            {
                if (Apply?.Invoke() != false) Close();
            }
            catch (Exception ex) when (LabRulesPanel.IsStorageError(ex)) { Notify(ex.Message); }
        };
    }

    internal Func<bool>? Apply { get; set; }
    internal void Show(double width = 650) => layer.Open(anchor, Heading.Text, width, this);
    internal void Close() => layer.Close();
    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    internal void Notify(string message, bool error = true)
    {
        Notification.Text = message;
        Notification.SetResourceReference(TextBlock.ForegroundProperty, error ? "AccentDanger" : "TextMuted");
        Notification.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal Button AddAction(string text, Action click, string? icon = null)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 14, 0), MinHeight = 30 };
        button.SetResourceReference(StyleProperty, "ReadingLink");
        button.SetResourceReference(ForegroundProperty, "AccentPrimary");
        if (icon != null)
        {
            button.SetResourceReference(Ui.HeaderIconProperty, icon);
            button.SetResourceReference(Button.ContentTemplateProperty, "ActionCaption");
        }
        button.Click += (_, _) => click();
        Actions.Children.Add(button);
        return button;
    }
}

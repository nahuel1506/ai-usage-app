using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Activity;

internal partial class ActivityTimelineView : UserControl
{
    internal Action<string, string?>? OpenRequested { get; set; }

    public static readonly DependencyProperty CompactProperty =
        DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(ActivityTimelineView));
    public bool Compact => (bool)GetValue(CompactProperty);

    public ActivityTimelineView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => SetValue(CompactProperty, e.NewSize.Width < 650);
    }

    private void OpenChat(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TimelineChatRow { Available: true } row })
            OpenRequested?.Invoke(row.Session, null);
    }

    private void OpenPrompt(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TimelinePromptRow { Available: true } row })
            OpenRequested?.Invoke(row.Session, row.Key);
    }
}

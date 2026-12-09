using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Activity;

public partial class ActivityView : UserControl
{
    public ActivityView()
    {
        InitializeComponent();
        ReadingArea.SizeChanged += (_, args) =>
        {
            if (!args.WidthChanged) return;
            var narrow = args.NewSize.Width < 945;
            ActivityHeader.Margin = new Thickness(narrow ? 14 : 24, 0, narrow ? 14 : 24, 0);
            PathProject.MaxWidth = Math.Max(100, args.NewSize.Width * .42);
            ReadingContent.Margin = narrow ? new Thickness(14, 12, 14, 20) : new Thickness(24, 16, 24, 28);
        };
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace QuotaLab.Presentation.Shared;

public partial class KpiStatCard : UserControl
{
    public KpiStatCard() => InitializeComponent();

    public string Title
    {
        get => TitleText.Text;
        set => TitleText.Text = value;
    }

    public string Value
    {
        get => ValueText.Text;
        set => ValueText.Text = value;
    }

    public string Subtitle
    {
        get => SubtitleText.Text;
        set => SubtitleText.Text = value;
    }

    public Geometry? IconData
    {
        get => IconPath.Data;
        set
        {
            IconPath.Data = value;
            IconBox.Visibility = value is not null ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public string IconBrushKey
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
                IconPath.SetResourceReference(Shape.StrokeProperty, value);
        }
    }

    public string ValueBrushKey
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
                ValueText.SetResourceReference(TextBlock.ForegroundProperty, value);
        }
    }
}

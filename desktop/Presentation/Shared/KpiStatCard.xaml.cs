using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace QuotaLab.Presentation.Shared;

public partial class KpiStatCard : UserControl
{
    private bool showSubtitle = true;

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

    public bool ShowSubtitle
    {
        get => showSubtitle;
        set
        {
            showSubtitle = value;
            SubtitleText.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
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

    public string CardTint
    {
        set
        {
            switch (value)
            {
                case "Tint":
                    RootBorder.SetResourceReference(Border.BackgroundProperty, "BgSurfaceTint");
                    RootBorder.SetResourceReference(Border.BorderBrushProperty, "BorderTint");
                    break;
                case "Mint":
                    RootBorder.SetResourceReference(Border.BackgroundProperty, "BgSurfaceMint");
                    RootBorder.SetResourceReference(Border.BorderBrushProperty, "BorderMint");
                    break;
                case "Success":
                    RootBorder.SetResourceReference(Border.BackgroundProperty, "BgSurfaceMint");
                    RootBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSuccess");
                    break;
                default:
                    RootBorder.ClearValue(Border.BackgroundProperty);
                    RootBorder.ClearValue(Border.BorderBrushProperty);
                    break;
            }
        }
    }

    public bool ShowBar
    {
        get => BarHostGrid.Visibility == Visibility.Visible;
        set => BarHostGrid.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool ShowBadge
    {
        get => BadgeText.Visibility == Visibility.Visible;
        set => BadgeText.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public double BarHeight
    {
        get => BarControl.Height;
        set
        {
            BarControl.Height = value;
            BarHostGrid.Height = Math.Max(10, value + 4);
        }
    }

    public string BarBrushKey
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
                BarControl.SetResourceReference(ProgressBar.ForegroundProperty, value);
        }
    }

    public string BadgeBrushKey
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
                BadgeText.SetResourceReference(TextBlock.ForegroundProperty, value);
        }
    }

    internal TextBlock TitleLabel => TitleText;
    internal TextBlock ValueLabel => ValueText;
    internal TextBlock SubtitleLabel => SubtitleText;
    internal TextBlock BadgeLabel => BadgeText;
    internal Grid BarHost => BarHostGrid;
    internal ProgressBar Bar => BarControl;
    internal Grid PaceTrack => PaceTrackGrid;
}

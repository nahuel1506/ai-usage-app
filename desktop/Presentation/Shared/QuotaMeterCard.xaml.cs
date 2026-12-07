using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace QuotaLab.Presentation.Shared;

public partial class QuotaMeterCard : UserControl
{
    private bool compact;
    private string accentBrushKey = "AccentPrimary";

    public QuotaMeterCard()
    {
        InitializeComponent();
        ApplyLayoutMode();
    }

    public string Title
    {
        get => TitleText.Text;
        set => TitleText.Text = value;
    }

    public Geometry? IconData
    {
        get => IconPath.Data;
        set => IconPath.Data = value;
    }

    public string AccentBrushKey
    {
        get => accentBrushKey;
        set
        {
            accentBrushKey = string.IsNullOrWhiteSpace(value) ? "AccentPrimary" : value;
            IconPath.SetResourceReference(Shape.StrokeProperty, accentBrushKey);
            ValueText.SetResourceReference(TextBlock.ForegroundProperty, accentBrushKey);
            Bar.SetResourceReference(ProgressBar.ForegroundProperty, accentBrushKey);
            AutonomyText.SetResourceReference(TextBlock.ForegroundProperty, accentBrushKey);
        }
    }

    public bool Compact
    {
        get => compact;
        set
        {
            if (compact == value) return;
            compact = value;
            ApplyLayoutMode();
        }
    }

    internal TextBlock QuotaValueText => ValueText;
    internal ProgressBar QuotaBar => Bar;
    internal TextBlock ActiveResetText => compact ? FooterResetText : HeaderResetText;
    internal TextBlock ActivePaceText => compact ? FooterPaceText : HeaderPaceText;
    internal Grid PaceTrackGrid => PaceTrack;
    internal TextBlock AutonomyLabel => AutonomyText;

    private void ApplyLayoutMode()
    {
        if (compact)
        {
            RootBorder.SetResourceReference(FrameworkElement.StyleProperty, "SubCardLight");
            RootBorder.Padding = new Thickness(11, 10, 11, 10);
            RootBorder.Margin = new Thickness(4, 0, 4, 0);
            IconBox.Width = 11.5;
            IconBox.Height = 11.5;
            TitleText.FontSize = 11.5;
            ValueRow.Margin = new Thickness(0, 4, 0, 7);
            ValueText.FontSize = 24;
            HeaderResetText.Visibility = Visibility.Collapsed;
            HeaderPaceText.Visibility = Visibility.Collapsed;
            FooterResetText.Visibility = Visibility.Visible;
            AutonomyText.FontSize = 10.5;
            AutonomyText.Margin = new Thickness(0, 2, 0, 0);
        }
        else
        {
            RootBorder.SetResourceReference(FrameworkElement.StyleProperty, "SubCard");
            RootBorder.Padding = new Thickness(14);
            RootBorder.Margin = new Thickness(6, 0, 6, 0);
            IconBox.Width = 12;
            IconBox.Height = 12;
            TitleText.FontSize = 12;
            ValueRow.Margin = new Thickness(0, 5, 0, 9);
            ValueText.FontSize = 26;
            HeaderResetText.Visibility = Visibility.Visible;
            FooterResetText.Visibility = Visibility.Collapsed;
            FooterPaceText.Visibility = Visibility.Collapsed;
            AutonomyText.FontSize = 11;
            AutonomyText.Margin = new Thickness(0, 5, 0, 0);
        }
    }
}

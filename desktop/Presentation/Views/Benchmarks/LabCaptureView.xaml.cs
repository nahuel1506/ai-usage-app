using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabCaptureView : UserControl
{
    internal event Action? PairReady;

    public LabCaptureView()
    {
        InitializeComponent();
        LayoutMode.SelectionChanged += (_, _) => AlignImages();
        Split.ValueChanged += (_, _) => AlignImages();
    }

    internal void ShowPair(string leftLabel, BitmapSource left, string rightLabel, BitmapSource right)
    {
        if (left.PixelWidth != right.PixelWidth || left.PixelHeight != right.PixelHeight)
            throw new InvalidOperationException("Las capturas tienen dimensiones distintas.");
        LeftLabel.Text = leftLabel;
        RightLabel.Text = rightLabel;
        LeftImage.Source = left;
        RightImage.Source = right;
        LayoutMode.SelectedIndex = 0;
        Split.Value = 50;
        AlignImages();
        Frames.ScrollToTop();
        Visibility = Visibility.Visible;
        PairReady?.Invoke();
    }

    internal void Clear()
    {
        Visibility = Visibility.Collapsed;
        LeftImage.Source = RightImage.Source = null;
        LeftLabel.Text = RightLabel.Text = "";
    }

    private void AlignImages()
    {
        if (LeftImage.Source is not BitmapSource image) return;
        bool overlay = LayoutMode.SelectedIndex == 1;
        Split.Visibility = overlay ? Visibility.Visible : Visibility.Collapsed;
        // One surface and one scroller keep both versions on the same pixel coordinates.
        double width = image.PixelWidth, height = image.PixelHeight;
        LeftImage.Width = RightImage.Width = width;
        Surface.Width = overlay ? width : 2 * width;
        Surface.Height = height;
        double boundary = overlay ? width * Split.Value / 100 : width;
        LeftImage.Clip = overlay ? new RectangleGeometry(new Rect(0, 0, boundary, height)) : null;
        RightImage.Clip = overlay ? new RectangleGeometry(new Rect(boundary, 0, width - boundary, height)) : null;
        Divider.Margin = new Thickness(boundary - Divider.Width / 2, 0, 0, 0);
    }
}

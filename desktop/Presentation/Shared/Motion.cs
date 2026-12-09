using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace QuotaLab.Presentation.Shared;

/// <summary>
/// Lightweight, GPU-composited WPF micro-transitions (Opacity &amp; TranslateTransform only).
/// Never animates layout geometry (Width/Height/Margin) and releases clocks immediately via FillBehavior.Stop.
/// </summary>
internal static class Motion
{
    private static readonly CubicEase EaseOut = CreateFrozenEase(EasingMode.EaseOut);
    private static readonly QuadraticEase EaseInOut = CreateFrozenQuadEase(EasingMode.EaseInOut);

    private static CubicEase CreateFrozenEase(EasingMode mode)
    {
        var ease = new CubicEase { EasingMode = mode };
        ease.Freeze();
        return ease;
    }

    private static QuadraticEase CreateFrozenQuadEase(EasingMode mode)
    {
        var ease = new QuadraticEase { EasingMode = mode };
        ease.Freeze();
        return ease;
    }

    private static bool Enabled => SystemParameters.ClientAreaAnimation;

    /// <summary>
    /// Smoothly reveals a page or tab panel (155 ms fade + 5 px upward glide).
    /// </summary>
    internal static void RevealView(FrameworkElement element, double offsetY = 5.0, int durationMs = 155)
    {
        if (!Enabled || element.Visibility != Visibility.Visible) return;

        var transform = EnsureTranslateTransform(element);
        var dur = new Duration(TimeSpan.FromMilliseconds(durationMs));

        var fade = new DoubleAnimation(0.0, 1.0, dur)
        {
            EasingFunction = EaseOut,
            FillBehavior = FillBehavior.Stop,
        };
        var slide = new DoubleAnimation(offsetY, 0.0, dur)
        {
            EasingFunction = EaseOut,
            FillBehavior = FillBehavior.Stop,
        };

        element.Opacity = 1.0;
        transform.Y = 0.0;
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        transform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    /// <summary>
    /// Smoothly reveals an inline detail drawer or contextual card and optionally scrolls it into view.
    /// </summary>
    internal static void RevealDrawer(FrameworkElement element, bool bringIntoView = true)
    {
        RevealView(element, offsetY: 6.0, durationMs: 150);
        if (bringIntoView)
            element.Dispatcher.InvokeAsync(element.BringIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Keep the overlay hit-testable until the dismissing gesture has finished.
    /// </summary>
    internal static void DismissView(FrameworkElement element, Action onClosed)
    {
        if (!Enabled || !element.IsVisible)
        {
            onClosed();
            return;
        }
        var anim = new DoubleAnimation(element.Opacity, 0, TimeSpan.FromMilliseconds(100))
        {
            EasingFunction = EaseInOut,
            FillBehavior = FillBehavior.Stop,
        };
        anim.Completed += (_, _) => onClosed();
        element.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    /// <summary>
    /// Move the active underline without shifting the contents of the tab.
    /// </summary>
    internal static void FollowTabSelection(object sender, SelectionChangedEventArgs e)
    {
        if (!Enabled || sender != e.OriginalSource || e.AddedItems.Count != 1 || e.RemovedItems.Count != 1 ||
            e.AddedItems[0] is not TabItem current || e.RemovedItems[0] is not TabItem prior ||
            !current.IsVisible || !prior.IsVisible || current.Template?.FindName("ActiveLine", current) is not Border line)
            return;
        var offset = prior.TranslatePoint(new Point(), current);
        if (Math.Abs(offset.Y) <= 1) MoveSelection(line, offset.X);
    }

    internal static void MoveSelection(FrameworkElement line, double offset)
    {
        if (!Enabled || Math.Abs(offset) < 1) return;
        var slide = new TranslateTransform();
        line.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(160))
            { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop });
    }

    internal static void AnimateColumn(FrameworkElement bar, double from, double to)
    {
        if (!Enabled || Math.Abs(to - from) < 1 || to < 1) return;
        var scale = new ScaleTransform();
        bar.RenderTransformOrigin = new Point(0.5, 1);
        bar.RenderTransform = scale;
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(Math.Clamp(from / to, 0, 3), 1,
            TimeSpan.FromMilliseconds(170)) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop });
    }

    internal static void AnimateProgress(ProgressBar bar, double targetValue)
    {
        var clamped = Math.Clamp(targetValue, bar.Minimum, bar.Maximum);
        if (!Enabled || !bar.IsLoaded || Math.Abs(bar.Value - clamped) < 0.25)
        {
            bar.BeginAnimation(RangeBase.ValueProperty, null);
            bar.Value = clamped;
            return;
        }
        var from = bar.Value;
        bar.Value = clamped;
        var anim = new DoubleAnimation(from, clamped, new Duration(TimeSpan.FromMilliseconds(240)))
        {
            EasingFunction = EaseOut,
            FillBehavior = FillBehavior.Stop,
        };
        bar.BeginAnimation(RangeBase.ValueProperty, anim);
    }

    /// <summary>
    /// Starts or stops a gentle opacity pulse on a running-status dot (0% idle CPU when inactive).
    /// </summary>
    internal static void SetPulse(UIElement element, bool active)
    {
        if (!active || !Enabled)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1.0;
            return;
        }
        var pulse = new DoubleAnimation(1.0, 0.32, new Duration(TimeSpan.FromMilliseconds(850)))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = EaseInOut,
        };
        element.BeginAnimation(UIElement.OpacityProperty, pulse);
    }

    private static TranslateTransform EnsureTranslateTransform(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            return existing;
        var created = new TranslateTransform();
        element.RenderTransform = created;
        return created;
    }
}

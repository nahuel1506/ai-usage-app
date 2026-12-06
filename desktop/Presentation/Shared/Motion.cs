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
    /// Subtle brightness lift used on theme switches so Light ↔ Dark and palette changes feel soft instead of flashing.
    /// </summary>
    internal static void CrossfadeTheme(FrameworkElement element)
    {
        if (!Enabled) return;
        var anim = new DoubleAnimation(0.76, 1.0, new Duration(TimeSpan.FromMilliseconds(160)))
        {
            EasingFunction = EaseOut,
            FillBehavior = FillBehavior.Stop,
        };
        element.Opacity = 1.0;
        element.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    /// <summary>
    /// Smoothly interpolates a ProgressBar value without snapping (240 ms cubic ease-out).
    /// </summary>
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

    /// <summary>
    /// Smoothly fades a chart canvas in on major redraws without adding lag during resize drags.
    /// </summary>
    internal static void RevealChart(UIElement canvas, int durationMs = 140)
    {
        if (!Enabled || !canvas.IsVisible) return;
        var fade = new DoubleAnimation(0.45, 1.0, new Duration(TimeSpan.FromMilliseconds(durationMs)))
        {
            EasingFunction = EaseOut,
            FillBehavior = FillBehavior.Stop,
        };
        canvas.Opacity = 1.0;
        canvas.BeginAnimation(UIElement.OpacityProperty, fade);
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

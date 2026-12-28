using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Wheelhouse.App.Controls;

/// <summary>The app's small movements: short, and none at all with Windows' "Animation effects" off.</summary>
public static class Motion
{
    public static bool IsOn => SystemParameters.ClientAreaAnimation;

    /// <summary>Fades in from <paramref name="from"/>; afterwards the element's own opacity counts again.</summary>
    public static void FadeIn(UIElement element, double from = 0, double ms = 150)
    {
        if (IsOn) element.BeginAnimation(UIElement.OpacityProperty, Ease(from, 1, ms));
    }

    /// <summary>Slides in from <paramref name="distance"/> pixels to the right. Only the drawing moves, so nothing is laid out again.</summary>
    public static void SlideIn(UIElement element, double distance, double ms = 180)
    {
        if (!IsOn || distance <= 0) return;
        var shift = new TranslateTransform();
        element.RenderTransform = shift;
        shift.BeginAnimation(TranslateTransform.XProperty, Ease(distance, 0, ms));
    }

    /// <summary>Sets a value for good and, if <paramref name="move"/>, plays from where it is now to there.</summary>
    public static void Glide(DependencyObject target, DependencyProperty property, double from, double to, double ms, bool move)
    {
        target.SetValue(property, to);
        ((IAnimatable)target).BeginAnimation(property, move ? Ease(from, to, ms) : null);
    }

    private static DoubleAnimation Ease(double from, double to, double ms) => new(from, to, TimeSpan.FromMilliseconds(ms))
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        FillBehavior = FillBehavior.Stop,
    };
}

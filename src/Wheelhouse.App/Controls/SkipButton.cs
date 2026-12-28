using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Wheelhouse.App.Controls;

/// <summary>A Previous or Next button: on a click its arrow dims as it moves a little ahead and comes back from just behind. The look is
/// whatever Button style it is given. With Windows' "Animation effects" off the arrow stays still.</summary>
public sealed class SkipButton : Button
{
    private const double Ms = 280, GoneMs = Ms * 0.4, Faintest = 0.2;

    public static readonly DependencyProperty TravelProperty = DependencyProperty.Register(nameof(Travel), typeof(double), typeof(SkipButton));

    /// <summary>How far the arrow moves, in pixels: below 0 = left.</summary>
    public double Travel { get => (double)GetValue(TravelProperty); set => SetValue(TravelProperty, value); }

    protected override void OnClick()
    {
        if (Motion.IsOn && Content is UIElement arrow) FadeAcross(arrow);
        base.OnClick();
    }

    private void FadeAcross(UIElement arrow)
    {
        if (arrow.RenderTransform is not TranslateTransform { IsFrozen: false } shift) arrow.RenderTransform = shift = new TranslateTransform();
        var move = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        move.KeyFrames.Add(Key(Travel, GoneMs));
        move.KeyFrames.Add(new DiscreteDoubleKeyFrame(-Travel, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(GoneMs))));   // at its faintest: to just behind its place
        move.KeyFrames.Add(Key(0, Ms));
        shift.BeginAnimation(TranslateTransform.XProperty, move);
        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(Key(Faintest, GoneMs));
        fade.KeyFrames.Add(Key(1, Ms));
        arrow.BeginAnimation(OpacityProperty, fade);
    }

    private static EasingDoubleKeyFrame Key(double value, double ms) =>
        new(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), new SineEase { EasingMode = EasingMode.EaseOut });
}

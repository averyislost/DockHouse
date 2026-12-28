using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Wheelhouse.App.Controls;

/// <summary>Holds the Play icon and the Pause icon (its two children, in that order) and melts one into the other when
/// <see cref="IsPlaying"/> changes; with Windows' "Animation effects" off, or while hidden, it just swaps them.</summary>
public sealed class PlayPauseIcon : Grid
{
    private const double SmallScale = 0.7, Ms = 160;

    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(nameof(IsPlaying), typeof(bool),
        typeof(PlayPauseIcon), new PropertyMetadata(false, (d, _) => ((PlayPauseIcon)d).Update(animate: true)));

    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        foreach (UIElement icon in Children)
        {
            icon.RenderTransformOrigin = new Point(0.5, 0.5);
            icon.RenderTransform = new ScaleTransform();
        }
        Update(animate: false);
    }

    private void Update(bool animate)
    {
        if (!IsInitialized) return;
        for (var i = 0; i < Children.Count; i++)
        {
            var icon = Children[i];
            var shown = i == (IsPlaying ? 1 : 0);
            var scale = (ScaleTransform)icon.RenderTransform;
            var move = animate && IsVisible && Motion.IsOn;
            Motion.Glide(icon, OpacityProperty, icon.Opacity, shown ? 1 : 0, Ms, move);
            Motion.Glide(scale, ScaleTransform.ScaleXProperty, scale.ScaleX, shown ? 1 : SmallScale, Ms, move);
            Motion.Glide(scale, ScaleTransform.ScaleYProperty, scale.ScaleY, shown ? 1 : SmallScale, Ms, move);
        }
    }
}

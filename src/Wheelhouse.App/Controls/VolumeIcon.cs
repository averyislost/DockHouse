using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Controls;

/// <summary>
/// The icon font's speaker, whose sound bars follow <see cref="Volume"/> (<see cref="VolumeLevel"/>): bars fade in and out, and
/// a cross takes their place when it is silent. Font, size and colour come from TextElement on it. The font draws the same
/// speaker for every volume, so one speaker stays put and only the part to its right changes.
/// </summary>
public sealed class VolumeIcon : Grid
{
    private const double Ms = 200;
    /// <summary>Where the speaker ends and the bars begin, as a share of the font size.</summary>
    private const double SpeakerEnd = 0.47;

    public static readonly DependencyProperty VolumeProperty = DependencyProperty.Register(nameof(Volume), typeof(double),
        typeof(VolumeIcon), new PropertyMetadata(1.0, (d, _) => ((VolumeIcon)d).Update()));

    // By VolumeLevel.Bars: the cross, then one, two and three bars (each also draws the smaller ones).
    private readonly TextBlock[] _marks = [Glyph('\uE74F'), Glyph('\uE993'), Glyph('\uE994'), Glyph('\uE995')];
    private readonly TextBlock _speaker = Glyph('\uE992');
    private int _shown = 3;

    public VolumeIcon()
    {
        Background = Brushes.Transparent;   // the tooltip shows anywhere on it
        Children.Add(_speaker);
        foreach (var mark in _marks) Children.Add(mark);
        for (var i = 0; i < 3; i++) _marks[i].Opacity = 0;
        SizeChanged += (_, _) => Cut();
    }

    public double Volume { get => (double)GetValue(VolumeProperty); set => SetValue(VolumeProperty, value); }

    private static TextBlock Glyph(char c) => new() { Text = c.ToString() };

    private void Cut()
    {
        var at = _speaker.FontSize * SpeakerEnd;
        _speaker.Clip = new RectangleGeometry(new Rect(0, 0, at, ActualHeight));
        foreach (var mark in _marks) mark.Clip = new RectangleGeometry(new Rect(at, 0, Math.Max(0, ActualWidth - at), ActualHeight));
    }

    private void Update()
    {
        var bars = VolumeLevel.Bars(Volume);
        if (bars == _shown) return;
        var move = IsVisible && Motion.IsOn;
        for (var i = 0; i < _marks.Length; i++)
        {
            var mark = _marks[i];
            // Between bars, the bars both have stay solid: the smaller set is there at once, or until the larger has faded in.
            if (move && i > 0 && bars > 0 && i < Math.Max(bars, _shown) && (i == bars || i == _shown))
            {
                mark.Opacity = i == bars ? 1 : 0;
                mark.BeginAnimation(OpacityProperty, i == bars ? null : new DoubleAnimation(1, 1, TimeSpan.FromMilliseconds(Ms)) { FillBehavior = FillBehavior.Stop });
            }
            else Motion.Glide(mark, OpacityProperty, mark.Opacity, i == bars ? 1 : 0, Ms, move);
        }
        _shown = bars;
    }
}

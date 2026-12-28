using System.Windows;
using System.Windows.Media;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Controls;

/// <summary>The three small bars beside the playing song. They follow the music and settle when it pauses, then cost nothing.
/// With Windows' animation effects off they stand still.</summary>
public sealed class PlayingBars : SpectrumElement
{
    public static readonly DependencyProperty BarBrushProperty = DependencyProperty.Register(
        nameof(BarBrush), typeof(Brush), typeof(PlayingBars), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(PlayingBars),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((PlayingBars)d).OnIsPlayingChanged()));

    private const int Bars = 3;
    private bool _settled = true;

    public PlayingBars()
    {
        BarCount = Bars;
        Width = 13;
        Height = 12;
    }

    public Brush BarBrush { get => (Brush)GetValue(BarBrushProperty); set => SetValue(BarBrushProperty, value); }
    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }

    protected override double FramesPerSecond => 30;
    protected override bool Moves => Motion.IsOn && (IsPlaying || !_settled);

    protected override bool Listens => IsPlaying;

    private void OnIsPlayingChanged()
    {
        if (IsPlaying) _settled = false;
        Follow();
    }

    protected override void LevelsChanged() => InvalidateVisual();

    protected override void Frame(double seconds, bool changed)
    {
        base.Frame(seconds, changed);
        if (changed || IsPlaying) return;
        _settled = true;
        Follow();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        // The shared levels are made for these bars with the first frame; until then they are at rest.
        var levels = !Motion.IsOn && IsPlaying ? BarMotion.Still(Bars) : Motion.IsOn && Levels.Length == Bars ? Levels : new float[Bars];
        const double gap = 2;
        var width = (ActualWidth - gap * (levels.Length - 1)) / levels.Length;
        if (width <= 0 || ActualHeight < 3) return;
        for (var i = 0; i < levels.Length; i++)
        {
            var height = 3 + levels[i] * (ActualHeight - 3);
            dc.DrawRoundedRectangle(BarBrush, null, new Rect(i * (width + gap), ActualHeight - height, width, height), 1, 1);
        }
    }
}

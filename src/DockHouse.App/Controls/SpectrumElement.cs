using System.Windows;
using System.Windows.Media;
using DockHouse.Core.Playback;
using DockHouse.Presentation.Services;

namespace DockHouse.App.Controls;

/// <summary>What the bar visualizer and the porthole share: the music's levels, asked for only while the control can be seen.</summary>
public abstract class SpectrumElement : FrameworkElement
{
    public static readonly DependencyProperty PlayerProperty = DependencyProperty.Register(
        nameof(Player), typeof(IAudioPlayer), typeof(SpectrumElement), new PropertyMetadata(null));

    public static readonly DependencyProperty BarCountProperty = DependencyProperty.Register(
        nameof(BarCount), typeof(int), typeof(SpectrumElement), new FrameworkPropertyMetadata(14, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Whether a song is playing: without one the bars come down to rest, and then nothing is drawn any more.</summary>
    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(SpectrumElement), new PropertyMetadata(false, (d, _) => ((SpectrumElement)d).OnIsPlayingChanged()));

    private float[] _bands = new float[14];
    private BarMotion _motion = new(14);
    private TimeSpan _lastFrame;
    private bool _subscribed;
    private bool _atRest = true;
    private Window? _window;

    protected SpectrumElement()
    {
        Loaded += (_, _) =>
        {
            if (_window is not null) _window.StateChanged -= OnWindowStateChanged;
            _window = Window.GetWindow(this);
            if (_window is not null) _window.StateChanged += OnWindowStateChanged;
            Follow();
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null) _window.StateChanged -= OnWindowStateChanged;
            _window = null;
            Unsubscribe();
        };
        IsVisibleChanged += (_, _) => Follow();
    }

    public IAudioPlayer? Player
    {
        get => (IAudioPlayer?)GetValue(PlayerProperty);
        set => SetValue(PlayerProperty, value);
    }

    public int BarCount
    {
        get => (int)GetValue(BarCountProperty);
        set => SetValue(BarCountProperty, value);
    }

    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }

    /// <summary>The bars now, each 0 to 1.</summary>
    protected float[] Levels => _motion.Levels;

    /// <summary>About this many frames a second.</summary>
    protected virtual double FramesPerSecond => 40;

    /// <summary>False = no movement: nothing is asked of the player.</summary>
    protected virtual bool Moves => true;

    /// <summary>False = the bars come down to rest, whatever is playing.</summary>
    protected virtual bool Listens => true;

    /// <summary>False = frames go on while nothing plays (WPF then draws at the screen's full rate, which costs power).</summary>
    protected virtual bool Rests => true;

    protected abstract void LevelsChanged();

    protected virtual void PlayingChanged() { }

    private void OnIsPlayingChanged()
    {
        if (IsPlaying) _atRest = false;
        PlayingChanged();
        Follow();
    }

    /// <summary>Every frame while it can be seen; <paramref name="changed"/> = the bars moved.</summary>
    protected virtual void Frame(double seconds, bool changed)
    {
        if (changed) LevelsChanged();
    }

    /// <summary>A refresh of the screen that is left out, because the last frame was too short ago.</summary>
    protected virtual void Skipped() { }

    private void OnWindowStateChanged(object? sender, EventArgs e) => Follow();

    /// <summary>Starts or stops following the music.</summary>
    protected void Follow()
    {
        if (!IsLoaded || !IsVisible || _window?.WindowState == WindowState.Minimized || !Moves || (Rests && _atRest))
        {
            Unsubscribe();
            return;
        }
        if (_subscribed) return;
        _subscribed = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        var seconds = (now - _lastFrame).TotalSeconds;
        if (seconds < 1 / FramesPerSecond)
        {
            Skipped();
            return;
        }
        _lastFrame = now;

        var n = Math.Max(1, BarCount);
        if (_bands.Length != n)
        {
            _bands = new float[n];
            _motion = new BarMotion(n);
        }
        if (Listens) Player?.GetSpectrum(_bands);
        else Array.Clear(_bands);
        var changed = _motion.Step(_bands, seconds);
        Frame(seconds, changed);
        if (changed || IsPlaying) return;
        _atRest = true;
        Follow();
    }
}

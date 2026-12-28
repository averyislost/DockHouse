using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Controls;

/// <summary>
/// The big porthole: a close-up of a ship's porthole with a sea behind the glass, under the sky of that hour, and sea spray on it. Sizes, waves,
/// drops and colours are <see cref="PortholeSceneLayout"/>, <see cref="NightSea"/>, <see cref="GlassDrops"/> and <see cref="PortholeSky"/>; this only draws them. From back to front: the sky,
/// the sea, the water on the glass, and the metal with a hole in it, which hides what is outside the glass, so nothing that
/// moves has to be clipped. Only the sea and the water are drawn again as they move, and the sky with the clock. The metal's colours are the Porthole… theme keys.
/// </summary>
public sealed class PortholeScene : SpectrumElement
{
    private static readonly List<(DependencyProperty Property, string Key)> Keys = [];

    private static DependencyProperty Paint(string key)
    {
        var property = DependencyProperty.Register(key + "Paint", typeof(Brush), typeof(PortholeScene),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        Keys.Add((property, key));
        return property;
    }

    private static readonly DependencyProperty Wall = Paint("PortholeWall"), Rim = Paint("PortholeRim"), Lip = Paint("PortholeLip"), Edge = Paint("PortholeEdge"),
        Rivet = Paint("PortholeRivet"), RivetEdge = Paint("PortholeRivetEdge"), Shine = Paint("PortholeShine"), Shade = Paint("PortholeShade");

    /// <summary>Whether a song is playing: without one the sea comes to rest and the drops stay where they are.</summary>
    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(PortholeScene), new PropertyMetadata(false, (d, _) => ((PortholeScene)d).DrawStill()));

    private readonly NightSea _night = new(PortholeSceneLayout.Bars);
    private readonly GlassDrops _drops = new(Environment.TickCount);
    private readonly DrawingVisual _back = new(), _sea = new(), _water = new(), _pace = new(), _front = new();
    private readonly Dictionary<(Brush, int), Brush> _faded = [];
    /// <summary>Often enough that nothing is seen to jump: the sun moves about half a pixel.</summary>
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };
    private PortholeSky _sky = PortholeSky.At(0);
    private Brush[] _waves = [];
    private Brush _light = Brushes.White, _glow = Brushes.White, _drop = Brushes.White;
    private static readonly Brush Star = Solid(PortholeSky.Star);
    private PortholeSceneFit? _fit;
    private bool _moving;

    public PortholeScene()
    {
        BarCount = PortholeSceneLayout.Bars;
        ClipToBounds = true;
        foreach (var (property, key) in Keys) SetResourceReference(property, key);
        AddVisualChild(_back);
        AddVisualChild(_sea);
        AddVisualChild(_water);
        AddVisualChild(_pace);
        AddVisualChild(_front);
        Loaded += (_, _) => SystemParameters.StaticPropertyChanged += OnSystemSettingChanged;
        Unloaded += (_, _) => SystemParameters.StaticPropertyChanged -= OnSystemSettingChanged;
        TakeSky();
        _clock.Tick += (_, _) => ShowSky();
        IsVisibleChanged += (_, _) => FollowClock();
        Loaded += (_, _) => FollowClock();
        Unloaded += (_, _) => _clock.Stop();
#if DEBUG
        if (Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_HOUR") == "day") _clock.Interval = TimeSpan.FromMilliseconds(50);
#endif
    }

    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }

    protected override int VisualChildrenCount => 5;
    protected override Visual GetVisualChild(int index) => index switch { 0 => _back, 1 => _sea, 2 => _water, 3 => _pace, _ => _front };

    protected override double FramesPerSecond => 75;

    /// <summary>WPF stops following the screen's refresh after one that changes nothing (the next comes some 17 ms later: 43 frames a
    /// second at 360 Hz), so a refresh that is left out moves a dot behind the metal by a thousandth of a pixel, as SmoothScrolling does. Not at rest.</summary>
    protected override void Skipped()
    {
        if (_moving) _pace.Offset = new Vector(_pace.Offset.X == 0 ? 0.001 : 0, 0);
    }
    protected override bool Moves => SystemParameters.ClientAreaAnimation;
    protected override void LevelsChanged() { }

    /// <summary>The wave crests' colour now; the artist's name has it too.</summary>
    public Brush Crest { get; private set; } = Brushes.White;
    /// <summary>The nearest wave's colour now: the drops' edge, and the plate under the cover.</summary>
    public Brush WaterEdge { get; private set; } = Brushes.Black;
    public event Action? SkyChanged;

    private void FollowClock()
    {
        _clock.Stop();
        if (!IsLoaded || !IsVisible) return;
        ShowSky();
        _clock.Start();
    }

    private void ShowSky()
    {
        TakeSky();
        DrawBack();
        DrawSea();
        DrawWater();
        SkyChanged?.Invoke();
    }

    private static double Hour()
    {
#if DEBUG
        // WHEELHOUSE_DEBUG_HOUR=18.5: the sky of that hour; =day: a whole day in four minutes.
        var wanted = Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_HOUR");
        if (wanted == "day") return Environment.TickCount64 / 10_000.0 % 24;
        if (double.TryParse(wanted, System.Globalization.CultureInfo.InvariantCulture, out var hour)) return hour;
#endif
        return DateTime.Now.TimeOfDay.TotalHours;
    }

    private void TakeSky()
    {
        _sky = PortholeSky.At(Hour());
        _faded.Clear();
        _waves = [.. _sky.Waves.Select(Solid)];
        _light = Solid(_sky.Light);
        Crest = Solid(_sky.Crest);
        WaterEdge = _waves[^1];
        _glow = Frozen(new RadialGradientBrush(ToColor(_sky.Glow, 0.6 * _sky.Shown), ToColor(_sky.Glow, 0)));
        _drop = Frozen(new LinearGradientBrush([new(ToColor(_sky.Waves[4], 0.72), 0), new(ToColor(_sky.Waves[1], 0.5), 0.5),
            new(ToColor(AccentPalette.Mix(_sky.Crest, "#FFFFFF", 0.35), 0.88), 1)], new Point(0, 0), new Point(0, 1)));
    }

    private static Color ToColor(string hex, double opacity = 1)
    {
        var (r, g, b) = AccentPalette.Parse(hex);
        return Color.FromArgb((byte)Math.Round(opacity * 255), r, g, b);
    }

    private static Brush Solid(string hex) => Frozen(new SolidColorBrush(ToColor(hex)));

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    /// <summary>The sky. By day its colours end just under the horizon, so the pale part lies on the water; at night they reach the bottom.</summary>
    private void DrawBack()
    {
        using var dc = _back.RenderOpen();
        if (_fit is not { } fit) return;
        var horizon = fit.CenterY + 40 * fit.Tall;
        var end = horizon + (fit.Height - horizon) * _sky.Dark;
        var sky = new LinearGradientBrush([new(ToColor(_sky.Top), 0), new(ToColor(_sky.Middle), 0.5), new(ToColor(_sky.Bottom), 1)], new Point(0, 0), new Point(0, end))
            { MappingMode = BrushMappingMode.Absolute };
        dc.DrawRectangle(Frozen(sky), null, new Rect(0, 0, fit.Width, fit.Height));
    }

    private Brush? Of(DependencyProperty paint) => (Brush?)GetValue(paint);

    /// <summary>A colour at an opacity in twentieths, made once: cheaper than an opacity layer per shape.</summary>
    private Brush Faded(Brush full, double opacity)
    {
        var step = (int)Math.Round(Math.Clamp(opacity, 0, 1) * 20);
        if (_faded.TryGetValue((full, step), out var known)) return known;
        var brush = full.Clone();
        brush.Opacity = step / 20.0;
        brush.Freeze();
        return _faded[(full, step)] = brush;
    }

    private static Pen? Line(Brush? brush, double thickness, PenLineCap cap = PenLineCap.Round)
    {
        if (brush is null) return null;
        var pen = new Pen(brush, thickness) { StartLineCap = cap, EndLineCap = cap, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private void OnSystemSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.ClientAreaAnimation)) return;
        Dispatcher.BeginInvoke(() =>
        {
            Follow();
            DrawStill();
        });
    }

    /// <summary>With Windows' animation effects off nothing moves: one picture, drawn when something about it changes.</summary>
    private void DrawStill()
    {
        if (Moves) return;
        _night.Still(IsPlaying);
        DrawSea();
        DrawWater();
    }

    protected override void Frame(double seconds, bool changed)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _moving = _night.Step(Levels, IsPlaying, seconds);
        if (_moving) DrawSea();
        if (IsPlaying)
        {
            _drops.Step(seconds, _night.Beat);
            DrawWater();
        }
        Measure(seconds, start);
    }

    protected override void OnRender(DrawingContext dc)
    {
        _fit = PortholeSceneLayout.Fit(ActualWidth, ActualHeight);
        if (_fit is { } fit) _drops.Resize(fit.Width / 2 / fit.Unit, fit.Height / 2 / fit.Unit);
        if (!Moves) _night.Still(IsPlaying);
        using (var dot = _pace.RenderOpen()) dot.DrawRectangle(Of(Wall), null, new Rect(0, 0, 1, 1));
        DrawBack();
        DrawFront();
        DrawSea();
        DrawWater();
    }

    private void DrawFront()
    {
        using var dc = _front.RenderOpen();
        if (_fit is not { } fit) return;
        var (u, center) = (fit.Unit, new Point(fit.CenterX, fit.CenterY));

        // Light on the glass, and the shade under the song.
        dc.PushTransform(new RotateTransform(-17, fit.CenterX - 195 * u, fit.CenterY - 205 * fit.Tall));
        dc.DrawEllipse(Of(Shine), null, new Point(fit.CenterX - 195 * u, fit.CenterY - 205 * fit.Tall), 280 * u, 85 * fit.Tall);
        dc.Pop();
        var shade = Math.Min(fit.Height, fit.SongBottom - 190 * u);
        dc.DrawRectangle(Of(Shade), null, new Rect(0, Math.Max(0, shade), fit.Width, fit.Height - Math.Max(0, shade)));

        var hole = new EllipseGeometry(center, fit.GlassRadius, fit.GlassRadius);
        Geometry Around(Geometry shape)
        {
            var ring = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { shape, hole } };
            ring.Freeze();
            return ring;
        }
        dc.DrawGeometry(Of(Wall), null, Around(new RectangleGeometry(Rect.Union(new Rect(0, 0, fit.Width, fit.Height), hole.Bounds))));
        dc.DrawGeometry(Of(Rim), null, Around(new EllipseGeometry(center, fit.RingRadius, fit.RingRadius)));
        dc.DrawGeometry(Of(Lip), null, Around(new EllipseGeometry(center, fit.LipRadius, fit.LipRadius)));
        dc.DrawEllipse(null, Line(Of(Edge), 4 * u), center, fit.LipRadius, fit.LipRadius);
        dc.DrawEllipse(null, Line(Of(Edge), 2 * u), center, fit.GlassRadius, fit.GlassRadius);
        var bolt = Line(Of(RivetEdge), 2.5 * u);
        foreach (var (x, y) in fit.Bolts) dc.DrawEllipse(Of(Rivet), bolt, new Point(x, y), fit.BoltRadius, fit.BoltRadius);
    }

    private void DrawSea()
    {
        using var dc = _sea.RenderOpen();
        if (_fit is not { } fit) return;
        var (u, v, cx, cy) = (fit.Unit, fit.Tall, fit.CenterX, fit.CenterY);

        for (var i = 0; i < NightSea.Stars && _sky.Stars > 0; i++)
        {
            var down = i * 89 % 315;
            // At dawn and dusk only the upper sky is dark enough for stars.
            var strength = _night.Star(i) * _sky.Stars * double.Lerp(Math.Max(0, 1 - down / 170.0), 1, _sky.Dark);
            var at = new Point(cx + (i * 197 % 1036 - 518) * u, cy + (down - 325) * v);
            var size = (1 + i % 3 * 0.5) * u;
            dc.DrawEllipse(Faded(Star, strength), null, at, size, size);
        }

        var light = new Point(cx + _sky.X * u, cy + _sky.Y * v);
        var size0 = _sky.Size * Math.Min(u, v);
        var glow = (130 + _night.Bass * 130) * Math.Min(u, v);
        dc.DrawEllipse(_glow, null, light, glow, glow);
        dc.DrawEllipse(Faded(_light, _sky.Shown), null, light, size0, size0);

        var (left, right) = (Math.Max(0, cx - fit.GlassRadius) - 4, Math.Min(fit.Width, cx + fit.GlassRadius) + 4);
        var steps = (int)Math.Ceiling((right - left) / (8 * u));
        for (var layer = 0; layer < NightSea.Layers; layer++)
        {
            var points = new Point[steps + 1];
            for (var i = 0; i <= steps; i++)
            {
                var x = left + (right - left) * i / steps;
                points[i] = new Point(x, cy + _night.Height(layer, (x - cx) / u) * v);
            }
            var wave = new StreamGeometry();
            using (var g = wave.Open())
            {
                // Only the crest has a line, not the sides and the bottom.
                g.BeginFigure(points[0], true, true);
                g.PolyLineTo(points.AsSpan(1).ToArray(), true, true);
                g.LineTo(new Point(right, fit.Height), false, false);
                g.LineTo(new Point(left, fit.Height), false, false);
                g.LineTo(points[0], false, false);
            }
            wave.Freeze();
            dc.DrawGeometry(_waves[layer], Line(Faded(Crest, 0.55 - layer * 0.09), 2 * u), wave);
        }

        for (var i = 0; i < 9; i++)
            dc.DrawRectangle(Faded(_light, 0.45 * _sky.Shown), null, new Rect(light.X + (_night.Glint(i) - 30 - i * 3) * u, cy + (20 + i * 20) * v, (60 + i * 6) * u, 2 * u));
    }

    private void DrawWater()
    {
        using var dc = _water.RenderOpen();
        if (_fit is not { } fit) return;
        dc.PushTransform(new MatrixTransform(fit.Unit, 0, 0, fit.Unit, fit.CenterX, fit.CenterY));
        foreach (var drop in _drops.Runners)
        {
            // Fading towards its old end, a few points at a time.
            for (var i = 0; i < drop.Trail.Count - 1; i += 5)
            {
                var piece = new StreamGeometry();
                using (var g = piece.Open())
                {
                    g.BeginFigure(new Point(drop.Trail[i].X, drop.Trail[i].Y), false, false);
                    for (var j = i + 1; j <= Math.Min(i + 5, drop.Trail.Count - 1); j++) g.LineTo(new Point(drop.Trail[j].X, drop.Trail[j].Y), true, true);
                }
                piece.Freeze();
                dc.DrawGeometry(null, Line(Faded(Crest, 0.05 + 0.2 * i / drop.Trail.Count), drop.Radius * 1.1, PenLineCap.Flat), piece);
            }
        }
        foreach (var bead in _drops.Beads)
        {
            var at = new Point(bead.X, bead.Y);
            dc.DrawEllipse(Faded(_drop, bead.Shown), bead.Radius > 2.4 ? Line(Faded(WaterEdge, bead.Shown * 0.5), bead.Radius * 0.1) : null, at, bead.Radius, bead.Radius * bead.Stretch);
            if (bead.Radius > 2.4) dc.DrawEllipse(Faded(Star, bead.Shown * 0.9), null, new Point(bead.X - bead.Radius * 0.32, bead.Y - bead.Radius * 0.38), bead.Radius * 0.2, bead.Radius * 0.28);
        }
        foreach (var drop in _drops.Runners.Where(d => !d.Gone))
        {
            var (x, y, r, tail) = (drop.X, drop.Y, drop.Radius, drop.Radius * 1.25 * (1.4 + Math.Min(0.5, drop.Speed / 400)));
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(new Point(x, y - tail), true, true);
                g.BezierTo(new Point(x + r * 0.45, y - r * 0.9), new Point(x + r, y - r * 0.4), new Point(x + r, y + r * 0.15), true, true);
                g.ArcTo(new Point(x - r, y + r * 0.15), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
                g.BezierTo(new Point(x - r, y - r * 0.4), new Point(x - r * 0.45, y - r * 0.9), new Point(x, y - tail), true, true);
            }
            shape.Freeze();
            dc.DrawGeometry(_drop, Line(Faded(WaterEdge, 0.5), r * 0.1), shape);
            dc.DrawEllipse(Faded(Star, 0.9), null, new Point(x - r * 0.32, y - r * 0.38), r * 0.2, r * 0.28);
        }
        dc.Pop();
    }

#if DEBUG
    private readonly List<double> _frames = [];
    private double _drawing;
    private TimeSpan _processor;

    /// <summary>Debug builds, full screen trial: every 5 seconds how smoothly it runs, in the log.</summary>
    private void Measure(double seconds, long start)
    {
        if (Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_OPEN") != "porthole-full") return;
        _drawing += System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _frames.Add(seconds);
        var total = _frames.Sum();
        if (total < 5) return;
        var used = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
        var dpi = VisualTreeHelper.GetDpi(this);
        Services.Log.Info(FormattableString.Invariant($"porthole {ActualWidth * dpi.DpiScaleX:0}x{ActualHeight * dpi.DpiScaleY:0} tier {RenderCapability.Tier >> 16}: {_frames.Count / total:0.0} fps, slowest {_frames.Max() * 1000:0.0} ms, over 25 ms: {_frames.Count(f => f > 0.025)}, drawing {_drawing / _frames.Count:0.00} ms a frame, processor {(used - _processor).TotalSeconds / total * 100:0}% of one core"));
        _frames.Clear();
        (_drawing, _processor) = (0, used);
    }
#else
    private static void Measure(double seconds, long start) { }
#endif
}

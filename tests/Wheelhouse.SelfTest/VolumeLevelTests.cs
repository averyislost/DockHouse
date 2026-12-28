using Wheelhouse.Presentation.Services;

namespace Wheelhouse.SelfTest;

/// <summary>The speaker icon's bars (<see cref="VolumeLevel"/>).</summary>
public static class VolumeLevelTests
{
    public static void Run(Check t)
    {
        foreach (var (volume, bars) in new[] { (0.0, 0), (-1.0, 0), (1e-9, 0), (0.01, 1), (0.33, 1), (0.34, 2), (0.66, 2), (0.67, 3), (1.0, 3), (2.0, 3) })
            t.Equal($"speaker icon: volume {volume} shows {bars} bars", bars, VolumeLevel.Bars(volume));
    }
}

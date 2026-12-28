namespace Wheelhouse.Presentation.Services;

/// <summary>How many sound bars the speaker icon shows for a volume (0–1).</summary>
public static class VolumeLevel
{
    /// <summary>0 = silent (a cross instead of bars), 1 up to 33 %, 2 up to 66 %, 3 above. Goes by the whole percent, so a
    /// tiny leftover from stepping the volume down still counts as silent.</summary>
    public static int Bars(double volume) => (int)Math.Round(Math.Clamp(volume, 0, 1) * 100) switch
    {
        0 => 0,
        <= 33 => 1,
        <= 66 => 2,
        _ => 3,
    };
}

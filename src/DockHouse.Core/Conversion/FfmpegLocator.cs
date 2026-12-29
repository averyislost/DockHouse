namespace DockHouse.Core.Conversion;

/// <summary>
/// Where ffmpeg.exe is: DOCKHOUSE_FFMPEG (a full path; for development and tests), else ffmpeg.exe next to the app.
/// Never searches PATH: DockHouse only runs the copy it ships with (or one you named on purpose).
/// </summary>
public static class FfmpegLocator
{
    public static string? Find()
    {
        var env = Environment.GetEnvironmentVariable("DOCKHOUSE_FFMPEG");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        var beside = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        return File.Exists(beside) ? beside : null;
    }
}

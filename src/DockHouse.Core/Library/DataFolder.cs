namespace DockHouse.Core.Library;

/// <summary>
/// Where the library, settings and everything else DockHouse keeps is: %LOCALAPPDATA%\DockHouse. Version 0.7.0 and earlier kept it
/// under the app's old name; <see cref="Find"/> renames that folder once, whole, so nothing is copied, merged or left half done.
/// </summary>
public static class DataFolder
{
    public const string Name = "DockHouse";
    public const string LogName = "dockhouse.log";
    public const string OldName = "Wheelhouse";
    private const string OldLogName = "wheelhouse.log";
    private static string? _current;

    public static string Usual => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>The folder in use. Never moves anything by itself: only the app's start does (<see cref="Use"/>).</summary>
    public static string Current => _current ??= Find(Usual, mayMove: false, out _);

    /// <summary>At the app's start, before anything in the folder is opened.</summary>
    /// <param name="mayMove">False while another copy of the app runs: it would go on saving to the old place.</param>
    public static string Use(string under, bool mayMove, out string? problem) => _current = Find(under, mayMove, out problem);

    /// <summary>
    /// The folder to use inside <paramref name="under"/>. A library under the old name is moved to the new one when allowed. If that
    /// can't be done (a file in it is open), the old folder is used as it is and <paramref name="problem"/> says why; the next start tries again.
    /// </summary>
    public static string Find(string under, bool mayMove, out string? problem, int tries = 10)
    {
        problem = null;
        var now = Path.Combine(under, Name);
        var old = Path.Combine(under, OldName);
        if (!HasLibrary(now) && IsOurs(old))
        {
            if (!mayMove) return old;
            for (var n = 1; ; n++)
            {
                try
                {
                    if (Directory.Exists(now)) Directory.Delete(now);   // only an empty one; anything in it stops the move
                    Directory.Move(old, now);
                    break;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (n >= tries) { problem = e.Message; return old; }
                    Thread.Sleep(100);
                }
            }
        }
        if (mayMove)
        {
            Rename(now, OldLogName, LogName);
            Rename(now, Path.ChangeExtension(OldLogName, ".old.log"), Path.ChangeExtension(LogName, ".old.log"));
        }
        return now;
    }

    private static bool HasLibrary(string folder) => Directory.Exists(folder)
        && (File.Exists(Path.Combine(folder, "settings.json")) || Directory.EnumerateFiles(folder, "library*.json").Any());

    /// <summary>Another app has the old name too, so the folder must hold our log or a library written by us.</summary>
    private static bool IsOurs(string folder)
    {
        if (!HasLibrary(folder)) return false;
        if (File.Exists(Path.Combine(folder, OldLogName)) || File.Exists(Path.Combine(folder, LogName))) return true;
        try
        {
            return Directory.EnumerateFiles(folder, "library*.json").Any(f => File.ReadLines(f).Take(4).Any(l => l.Contains("\"NextId\"", StringComparison.Ordinal)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void Rename(string folder, string from, string to)
    {
        try
        {
            if (File.Exists(Path.Combine(folder, from)) && !File.Exists(Path.Combine(folder, to)))
                File.Move(Path.Combine(folder, from), Path.Combine(folder, to));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // only a log
    }
}

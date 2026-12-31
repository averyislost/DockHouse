using System.Text.RegularExpressions;
using DockHouse.IPod.ITunesDb;

namespace DockHouse.Presentation.Sync;

/// <summary>What a playlist imported from an iPod is called in the library (averyislost's rule). Every iPod has an "On-The-Go 1", so those always
/// get the iPod's name; others only when the library has a playlist of that name.</summary>
public static partial class IpodPlaylistNames
{
    [GeneratedRegex(@"^On-The-Go(\s+\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnTheGo();

    /// <summary>The name for the library. When that is taken too, the library itself puts a number after it.</summary>
    public static string ForImport(string? name, string ipodName, IEnumerable<string> inLibrary)
    {
        name = string.IsNullOrWhiteSpace(name) ? "iPod playlist" : name.Trim();
        return OnTheGo().IsMatch(name) || inLibrary.Any(n => n.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) ? With(name, ipodName) : name;
    }

    /// <summary>"Road Trip (Gym Nano)"; a name that already ends so stays.</summary>
    internal static string With(string name, string ipodName) =>
        name.Trim() is var clean && clean.EndsWith($"({ipodName})", StringComparison.OrdinalIgnoreCase) ? clean : $"{clean} ({ipodName})";

    /// <summary>The iPod's own name, or "iPod".</summary>
    public static string IpodName(ITunesDatabase database) =>
        database.Playlists.FirstOrDefault(p => p.IsMaster && !string.IsNullOrWhiteSpace(p.Name))?.Name?.Trim() ?? "iPod";
}

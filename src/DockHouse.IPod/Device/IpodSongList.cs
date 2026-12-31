using DockHouse.IPod.ITunesDb;

namespace DockHouse.IPod.Device;

/// <summary>Where an iPod keeps its song list and the plays made on it: the names differ between models.</summary>
public static class IpodSongList
{
    public const string Folder = "iPod_Control/iTunes";
    public const string Plain = Folder + "/iTunesDB";
    /// <summary>The iPod nano 5th to 7th generation's. Their iTunesDB is there too, but empty.</summary>
    public const string Packed = Folder + "/iTunesCDB";

    private static bool HasContent(string root, string relative) =>
        new FileInfo(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))) is { Exists: true, Length: > 0 };

    /// <summary>The song list to read: the packed one only when there's nothing in the plain one.</summary>
    public static string Locate(string ipodRoot) => !HasContent(ipodRoot, Plain) && HasContent(ipodRoot, Packed) ? Packed : Plain;

    public static string PathOn(string ipodRoot) => Path.Combine(ipodRoot, Locate(ipodRoot).Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The file with the plays made on the iPod since its last sync, or null.</summary>
    public static (string Name, byte[] Data)? ReadPlays(string itunesFolder)
    {
        foreach (var name in new[] { PlayCountsFile.FileName, PlayCountsPlist.FileName })
            if (Path.Combine(itunesFolder, name) is var path && File.Exists(path)) return (name, File.ReadAllBytes(path));
        return null;
    }

    /// <summary>
    /// Files with plays that DockHouse can't add: of a kind it doesn't read (iTunesStats, an iPod shuffle's), or beside the one
    /// <see cref="ReadPlays"/> gives, as both could hold the same plays.
    /// </summary>
    internal static IReadOnlyList<string> OtherPlays(string itunesFolder)
    {
        var read = new[] { PlayCountsFile.FileName, PlayCountsPlist.FileName }.FirstOrDefault(n => File.Exists(Path.Combine(itunesFolder, n)));
        return Directory.EnumerateFiles(itunesFolder).Select(f => Path.GetFileName(f)!).Where(name => !name.Equals(read, StringComparison.OrdinalIgnoreCase)
                && !name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".backup", StringComparison.OrdinalIgnoreCase)
                && (name.StartsWith("playcounts", StringComparison.OrdinalIgnoreCase) || name.StartsWith("itunesstats", StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>What <see cref="OtherPlays"/> means for a sync, or null.</summary>
    internal static string? OtherPlaysProblem(string itunesFolder) => OtherPlays(itunesFolder) is [var name, ..]
        ? $"The iPod has a \"{name}\" file with plays that DockHouse can't add to the others." : null;
}

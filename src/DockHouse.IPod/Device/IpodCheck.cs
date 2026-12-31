using System.IO.Enumeration;
using DockHouse.IPod.ArtworkDb;
using DockHouse.IPod.ITunesDb;

namespace DockHouse.IPod.Device;

/// <summary>A file in the music folders of the iPod.</summary>
public sealed record IpodMusicFile(string Path, long Size);

/// <summary>
/// What is broken on an iPod: song files and covers that are gone, music files that no song uses, entries in playlists for songs that don't
/// exist. Only reads. When something can't be found out it says nothing: a check that fails must never stop a sync. The one
/// exception is <see cref="Unreadable"/>, a damaged disk.
/// </summary>
public sealed record IpodCheck
{
    public static IpodCheck Fine { get; } = new();

    /// <summary>Songs (persistent ids) whose file isn't there, or is there with 0 bytes.</summary>
    public IReadOnlySet<ulong> MissingFiles { get; init; } = new HashSet<ulong>();
    /// <summary>Songs (persistent ids) that should show a cover, but whose picture isn't there. Empty when the cover list itself is damaged.</summary>
    public IReadOnlySet<ulong> BrokenCovers { get; init; } = new HashSet<ulong>();
    /// <summary>The iPod's list of covers can't be read, so no cover can be sent.</summary>
    public bool CoverListDamaged { get; init; }
    /// <summary>Playlists with entries for songs that don't exist: persistent id → how many.</summary>
    public IReadOnlyDictionary<ulong, int> EmptyEntries { get; init; } = new Dictionary<ulong, int>();
    /// <summary>Music files in the iPod's music folders that no song uses.</summary>
    public IReadOnlyList<IpodMusicFile> Unlisted { get; init; } = [];
    /// <summary>Covers no song uses any more, and the room they take; null when there are none or anything about the covers is unclear.</summary>
    public ArtworkCleanupPlan? UnusedCovers { get; init; }
    /// <summary>Windows says the disk is damaged where the music is: why nothing may be written, or null.</summary>
    public string? Unreadable { get; init; }

    public const string CantRead = "DockHouse can't read some of the music folders on this iPod, so it can't tell which songs are missing. "
        + "This can be a warning sign of disk failure. Nothing was changed.";

    /// <summary>Songs only: a video no song names isn't something DockHouse can bring back.</summary>
    private static readonly HashSet<string> Music = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a", ".m4b", ".m4p", ".aac", ".wav", ".aif", ".aiff", ".aa" };

    /// <param name="unfinished">An interrupted sync is still to be finished: its files aren't "unlisted".</param>
    /// <param name="list">Tests: lists the files of the music folder.</param>
    public static IpodCheck Run(string root, ITunesDatabase database, bool unfinished, Func<string, IEnumerable<IpodMusicFile>>? list = null)
    {
        try { return Look(root, database, unfinished, list ?? List) with { BrokenCovers = FindBrokenCovers(root, database), UnusedCovers = unfinished ? null : FindUnusedCovers(root, database), CoverListDamaged = IsCoverListDamaged(root) }; }
        catch (IOException e) when (IpodBackup.IsDiskError(e)) { return new IpodCheck { Unreadable = CantRead }; }
        catch (Exception e) when (e is not OutOfMemoryException) { return Fine; }
    }

    private static IpodCheck Look(string root, ITunesDatabase database, bool unfinished, Func<string, IEnumerable<IpodMusicFile>> list)
    {
        var folder = Path.Combine(root, "iPod_Control", "Music");
        // The iPod itself must be there: one that was just unplugged has no missing songs.
        if (!Directory.Exists(Path.Combine(root, "iPod_Control"))) return Fine;
        var files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(folder))
            foreach (var file in list(folder)) files[file.Path] = file.Size;

        var missing = new HashSet<ulong>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var song in database.Tracks)
        {
            if (string.IsNullOrWhiteSpace(song.Location)) continue;      // nothing says where it should be
            var path = IpodDevice.LocationToPath(root, song.Location);
            if (files.TryGetValue(path, out var size))
            {
                used.Add(path);
                if (size == 0) missing.Add(song.DbTrackId);
                continue;
            }
            // Written another way (a short name like ABCDEF~1.MP3), or outside the music folder: Windows has the last word.
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0) missing.Add(song.DbTrackId);
            if (file.Exists && file.DirectoryName is { } where)
                foreach (var real in Directory.EnumerateFiles(where, file.Name)) used.Add(real);
        }
        // Taken away while it was being looked at: everything after that looked missing.
        if (missing.Count > 0 && !Directory.Exists(Path.Combine(root, "iPod_Control"))) return Fine;

        var unlisted = unfinished ? [] : files.Where(f => f.Value > 0 && !used.Contains(f.Key) && Music.Contains(Path.GetExtension(f.Key))
                && !Path.GetFileName(f.Key).StartsWith("._", StringComparison.Ordinal))
            .Select(f => new IpodMusicFile(f.Key, f.Value)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return new IpodCheck { MissingFiles = missing, Unlisted = unlisted };
    }

    /// <summary>The files these songs use, by their full real names (a song list may hold a short one, like ABCDEF~1.MP3).</summary>
    internal static HashSet<string> FilesUsed(string root, IEnumerable<string?> locations)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var location in locations)
        {
            if (string.IsNullOrWhiteSpace(location)) continue;
            var path = Path.GetFullPath(IpodDevice.LocationToPath(root, location));
            used.Add(path);
            if (path.Contains('~') && File.Exists(path))
                foreach (var real in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path))) used.Add(real);
        }
        return used;
    }

    private static HashSet<ulong> FindBrokenCovers(string root, ITunesDatabase database)
    {
        try
        {
            var withCover = database.Tracks.Where(t => t.HasArtwork).ToList();
            var folder = Path.Combine(root, "iPod_Control", "Artwork");
            var list = Path.Combine(folder, "ArtworkDB");
            if (withCover.Count == 0 || !Directory.Exists(Path.Combine(root, "iPod_Control"))) return [];
            if (!File.Exists(list)) return withCover.Select(t => t.DbTrackId).ToHashSet();

            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);      // -1 = no such file
            bool IsThere(ArtworkThumbnail picture)
            {
                if (picture.FileName is not { } name) return true;       // nothing to compare
                if (!sizes.TryGetValue(name, out var size))
                {
                    var file = new FileInfo(Ithmb.PathFor(folder, name));
                    sizes[name] = size = file.Exists ? file.Length : -1;
                }
                return picture.Offset + (long)picture.Size <= size;
            }
            var images = ArtworkDbDocument.Parse(File.ReadAllBytes(list)).Images;
            var whole = images.GroupBy(i => i.ImageId).ToDictionary(g => g.Key, g => g.Any(i => i.Thumbnails.All(IsThere)));
            // Older iPods find a cover by its song.
            var bySong = images.Where(i => i.DbTrackId != 0).GroupBy(i => i.DbTrackId).ToDictionary(g => g.Key, g => g.Any(i => whole[i.ImageId]));
            return withCover.Where(t => !(t.ArtworkIdRef != 0 ? whole.GetValueOrDefault(t.ArtworkIdRef) : bySong.GetValueOrDefault(t.DbTrackId)))
                .Select(t => t.DbTrackId).ToHashSet();
        }
        // A damaged cover list isn't ours to repair here, and is no reason not to sync.
        catch (Exception e) when (e is not OutOfMemoryException) { return []; }
    }

    private static bool IsCoverListDamaged(string root)
    {
        try
        {
            var list = Path.Combine(root, "iPod_Control", "Artwork", "ArtworkDB");
            if (File.Exists(list)) ArtworkDbDocument.Parse(File.ReadAllBytes(list));
            return false;
        }
        catch (Exception e) when (e is ArtworkDbFormatException or ArgumentException or IndexOutOfRangeException) { return true; }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    private static ArtworkCleanupPlan? FindUnusedCovers(string root, ITunesDatabase database)
    {
        try
        {
            var folder = Path.Combine(root, "iPod_Control", "Artwork");
            var list = Path.Combine(folder, "ArtworkDB");
            if (!File.Exists(list)) return null;
            var bytes = File.ReadAllBytes(list);
            return ArtworkCleanup.Look(ArtworkDbDocument.Parse(bytes), bytes.Length, database.Tracks, folder);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    /// <summary>Every file in the music folders with its size, in one go: nothing is opened. Links aren't followed.</summary>
    private static IEnumerable<IpodMusicFile> List(string folder) =>
        new FileSystemEnumerable<IpodMusicFile>(folder, (ref FileSystemEntry e) => new IpodMusicFile(e.ToFullPath(), e.Length),
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint })
        { ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory };
}

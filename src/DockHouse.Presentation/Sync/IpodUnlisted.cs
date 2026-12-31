using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;

namespace DockHouse.Presentation.Sync;

/// <summary>
/// The music files on an iPod that its song list doesn't name (<see cref="IpodCheck.Unlisted"/>), as songs of the On This iPod tab: named
/// by their own tags, with the library song each one is. Only reads.
/// </summary>
public static class IpodUnlisted
{
    /// <param name="tags">What was read before (path and size → tags), so a library change doesn't read the iPod again. Filled in here.</param>
    /// <param name="wanted">False stops the reading; the answer is then null.</param>
    public static IReadOnlyList<IpodOnlySong>? Read(string root, IReadOnlyList<IpodMusicFile> files, IReadOnlyList<Track> library,
        IDictionary<IpodMusicFile, Track> tags, Func<bool> wanted)
    {
        var songs = new List<(IpodMusicFile File, IpodTrack Song)>(files.Count);
        foreach (var file in files)
        {
            if (!wanted()) return null;
            if (!tags.TryGetValue(file, out var track)) tags[file] = track = TagReader.Read(file.Path);
            songs.Add((file, AsSong(root, file, track)));
        }
        var match = IpodMatcher.Match(library, songs.Select(s => s.Song).ToList());
        var inLibrary = match.Linked.Select(l => (l.Item1, l.Item2)).Concat(match.Ambiguous.Select(a => (a.Item1, a.Item2[0])))
            .GroupBy(x => x.Item1.DbTrackId).ToDictionary(g => g.Key, g => g.First().Item2);
        return songs.Select(s => new IpodOnlySong(s.Song, IpodContents.WhyNotCopy(s.Song), inLibrary.GetValueOrDefault(s.Song.DbTrackId), 0) { File = s.File.Path }).ToList();
    }

    /// <summary>Everything was read before, so there is nothing to wait for.</summary>
    public static bool IsKnown(IReadOnlyList<IpodMusicFile> files, IDictionary<IpodMusicFile, Track> tags) => files.All(tags.ContainsKey);

    private static IpodTrack AsSong(string root, IpodMusicFile file, Track t)
    {
        var inside = Path.GetRelativePath(root, file.Path);
        return new IpodTrack
        {
            DbTrackId = IdOf(inside), Size = (uint)Math.Min(file.Size, uint.MaxValue), LengthMs = (uint)Math.Clamp(t.DurationMs, 0, uint.MaxValue),
            TrackNumber = (uint)t.TrackNumber, TotalTracks = (uint)t.TrackCount, DiscNumber = (uint)t.DiscNumber, TotalDiscs = (uint)t.DiscCount, Year = (uint)t.Year,
            Compilation = t.Compilation, MediaType = 1,
            Strings = new Dictionary<int, string>
            {
                [MhodType.Title] = string.IsNullOrWhiteSpace(t.Title) ? Path.GetFileNameWithoutExtension(file.Path) : t.Title,
                [MhodType.Artist] = t.Artist, [MhodType.AlbumArtist] = t.AlbumArtist, [MhodType.Album] = t.Album, [MhodType.Genre] = t.Genre, [MhodType.Composer] = t.Composer,
                [MhodType.Location] = ":" + inside.Replace(Path.DirectorySeparatorChar, ':'),
            },
        };
    }

    /// <summary>An id made from the path: the same each time, so a tick stays with its file.</summary>
    private static ulong IdOf(string inside) => BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes("unlisted:" + inside.ToUpperInvariant())));
}

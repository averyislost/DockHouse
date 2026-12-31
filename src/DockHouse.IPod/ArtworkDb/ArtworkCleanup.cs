using System.Text.RegularExpressions;
using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;

namespace DockHouse.IPod.ArtworkDb;

/// <summary>A picture file as it is and as it would be: only the pictures at <paramref name="Keep"/> stay, in that order, without gaps.</summary>
public sealed record ArtworkCleanupFile(string Name, long OldLength, int PictureSize, IReadOnlyList<uint> Keep)
{
    public long NewLength => (long)Keep.Count * PictureSize;
}

/// <summary>What <see cref="ArtworkCleanup"/> would do.</summary>
/// <param name="Unused">The cover entries (image ids) no song uses.</param>
/// <param name="Files">Only the picture files that get smaller. One that keeps no picture goes.</param>
/// <param name="BytesNeeded">Room needed on the iPod meanwhile: the new files, and the old ones once more until the change is done.</param>
/// <param name="Formats">Every picture format in the cover list, with its size, for <see cref="Fits"/>.</param>
public sealed record ArtworkCleanupPlan(IReadOnlySet<uint> Unused, IReadOnlyList<ArtworkCleanupFile> Files, long BytesFreed, long BytesNeeded,
    IReadOnlyList<ArtworkFormat> Formats)
{
    /// <summary>Whether this model stores covers in all of these formats and sizes. If not, DockHouse leaves them alone.</summary>
    public bool Fits(IReadOnlyList<IthmbFormat> model) => Formats.All(f => model.Any(m => m.FormatId == f.FormatId && m.Size == f.ImageSize));
}

/// <summary>
/// Makes the iPod's picture files smaller by leaving out covers no song uses any more (songs that were removed, covers that were replaced).
/// This is DockHouse's own; iOpenPod keeps them. Covers that stay keep their number and their exact picture; only their place in the
/// files changes, so the song list isn't touched. Anything unclear about the covers means hands off.
/// </summary>
public static partial class ArtworkCleanup
{
    /// <summary>Less than this isn't worth copying all the covers that stay.</summary>
    public const long Worthwhile = 100L << 20;

    [GeneratedRegex(@"^F(\d+)_\d+\.ithmb$", RegexOptions.IgnoreCase)]
    private static partial Regex PictureFile();

    /// <summary>What could be freed; null when there is nothing, or when anything about the covers is unclear.</summary>
    public static ArtworkCleanupPlan? Look(ArtworkDbDocument artwork, long artworkDbLength, IReadOnlyCollection<IpodTrack> songs, string artworkFolder)
    {
        if (!artwork.IsPlain) return null;
        var images = artwork.Images;
        var ids = images.Select(i => i.ImageId).ToHashSet();
        if (ids.Count != images.Count || ids.Contains(0)) return null;
        var formats = artwork.Formats;
        var sizes = formats.GroupBy(f => f.FormatId).ToDictionary(g => g.Key, g => g.First().ImageSize);
        if (sizes.Count != formats.Count) return null;

        // Used = a song points at it, or it names a song (how older iPods find a cover). Either will do.
        var direct = songs.Select(s => s.ArtworkIdRef).Where(r => r != 0).ToHashSet();
        var owners = songs.Select(s => s.DbTrackId).Where(o => o != 0).ToHashSet();
        var unused = images.Where(i => !direct.Contains(i.ImageId) && !owners.Contains(i.DbTrackId)).Select(i => i.ImageId).ToHashSet();
        if (unused.Count == 0) return null;
        var named = images.Select(i => i.DbTrackId).ToHashSet();
        if (songs.Any(s => s.HasArtwork && !(s.ArtworkIdRef != 0 ? ids.Contains(s.ArtworkIdRef) : named.Contains(s.DbTrackId)))) return null;

        var onIpod = Directory.EnumerateFiles(artworkFolder, "*.ithmb").ToDictionary(f => Path.GetFileName(f), f => new FileInfo(f).Length, StringComparer.OrdinalIgnoreCase);
        var kept = new Dictionary<string, SortedSet<uint>>(StringComparer.OrdinalIgnoreCase);
        var all = new Dictionary<string, SortedSet<uint>>(StringComparer.OrdinalIgnoreCase);
        var formatOf = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (var image in images)
            foreach (var picture in image.Thumbnails)
            {
                var name = picture.FileName?.TrimStart(':');
                if (name is null || PictureFile().Match(name) is not { Success: true } match || match.Groups[1].Value != picture.FormatId.ToString()) return null;
                if (!sizes.TryGetValue(picture.FormatId, out var size) || size == 0 || picture.Size != size || picture.Size2 > size) return null;
                formatOf[name] = picture.FormatId;
                if (!all.TryGetValue(name, out var places)) (all[name], kept[name]) = (places = [], []);
                // Beyond the end of its file: a broken cover. One that is in use needs repairing first; an unused one just goes.
                if (picture.Offset + (long)size > onIpod.GetValueOrDefault(name, -1))
                {
                    if (!unused.Contains(image.ImageId)) return null;
                    continue;
                }
                places.Add(picture.Offset);
                if (!unused.Contains(image.ImageId)) kept[name].Add(picture.Offset);
            }
        if (onIpod.Keys.Any(f => !all.ContainsKey(f))) return null;      // a picture file the list doesn't explain

        var files = new List<ArtworkCleanupFile>();
        foreach (var (name, places) in all)
        {
            var size = (int)sizes[formatOf[name]];
            long end = 0;
            foreach (var place in places)
            {
                if (place < end) return null;       // two pictures that overlap in part
                end = (long)place + size;
            }
            if (!onIpod.TryGetValue(name, out var length)) continue;
            var file = new ArtworkCleanupFile(name, length, size, kept[name].ToList());
            if (file.NewLength < length || file.Keep.Count == 0) files.Add(file);
        }
        return new ArtworkCleanupPlan(unused, files, files.Sum(f => f.OldLength - f.NewLength),
            files.Where(f => f.Keep.Count > 0).Sum(f => f.OldLength + f.NewLength) + 2 * artworkDbLength + (2 << 20), formats);
    }

    /// <summary>
    /// Makes the new files in <paramref name="workFolder"/> on the PC, and compares every picture that stays with the one on the iPod. Throws
    /// when one differs.
    /// </summary>
    public static (byte[] ArtworkDb, IReadOnlyList<(string Name, string File)> Pictures) Make(ArtworkCleanupPlan plan, byte[] artworkDb,
        string artworkFolder, string workFolder, CancellationToken ct = default)
    {
        var moved = new Dictionary<(string Name, uint Offset), uint>();
        var pictures = new List<(string, string)>();
        foreach (var file in plan.Files.Where(f => f.Keep.Count > 0))
        {
            var target = Path.Combine(workFolder, file.Name);
            using var from = File.OpenRead(Path.Combine(artworkFolder, file.Name));
            using var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            var buffer = new byte[file.PictureSize];
            foreach (var place in file.Keep)
            {
                ct.ThrowIfCancellationRequested();
                from.Position = place;
                from.ReadExactly(buffer);
                moved[(file.Name.ToLowerInvariant(), place)] = (uint)to.Position;
                to.Write(buffer);
            }
            pictures.Add((file.Name, target));
        }
        var changed = ArtworkDbDocument.Parse(artworkDb);
        changed.LeaveOut(plan.Unused, (name, place) => moved.TryGetValue((name.TrimStart(':').ToLowerInvariant(), place), out var now) ? now : place);
        var bytes = changed.Serialize();
        Compare(plan, ArtworkDbDocument.Parse(artworkDb), ArtworkDbDocument.Parse(bytes), artworkFolder, pictures.ToDictionary(p => p.Item1, p => p.Item2, StringComparer.OrdinalIgnoreCase), ct);
        return (bytes, pictures);
    }

    /// <summary>Reads both lists as an iPod would: the same covers but for the unused ones, and the same bytes for every picture.</summary>
    private static void Compare(ArtworkCleanupPlan plan, ArtworkDbDocument before, ArtworkDbDocument after, string artworkFolder,
        Dictionary<string, string> made, CancellationToken ct)
    {
        static InvalidDataException Differs() => new("The covers that stay didn't come out the same.");
        var old = before.Images.Where(i => !plan.Unused.Contains(i.ImageId)).ToList();
        var now = after.Images;
        if (old.Count != now.Count || before.NextImageId != after.NextImageId) throw Differs();
        var gone = plan.Files.Where(f => f.Keep.Count == 0).Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var open = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
        var compared = new HashSet<(string, uint, uint)>();
        FileStream Open(string path) => open.TryGetValue(path, out var stream) ? stream : open[path] = File.OpenRead(path);
        try
        {
            for (var i = 0; i < old.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (a, b) = (old[i], now[i]);
                if (a.ImageId != b.ImageId || a.DbTrackId != b.DbTrackId || a.Thumbnails.Count != b.Thumbnails.Count) throw Differs();
                foreach (var (x, y) in a.Thumbnails.Zip(b.Thumbnails))
                {
                    var name = x.FileName!.TrimStart(':');
                    if (x with { Offset = y.Offset } != y || gone.Contains(name)) throw Differs();
                    if (!made.TryGetValue(name, out var path))
                    {
                        if (x.Offset != y.Offset) throw Differs();      // a file that stays as it is
                        continue;
                    }
                    if (!compared.Add((name.ToLowerInvariant(), x.Offset, y.Offset))) continue;
                    if (!Read(Open(Path.Combine(artworkFolder, name)), x).AsSpan().SequenceEqual(Read(Open(path), y))) throw Differs();
                }
            }
        }
        finally { foreach (var stream in open.Values) stream.Dispose(); }

        static byte[] Read(FileStream file, ArtworkThumbnail picture)
        {
            var bytes = new byte[picture.Size];
            file.Position = picture.Offset;
            file.ReadExactly(bytes);
            return bytes;
        }
    }

    /// <summary>
    /// The whole cleanup on an iPod: look again, make the new files on the PC, then swap them all in one transaction, or none. Returns the
    /// bytes freed. Throws, with the covers as they were, when it can't be done. The caller holds the iPod's lock and has made a backup.
    /// </summary>
    /// <param name="workRoot">A folder on the PC for the new files.</param>
    /// <param name="prepare">Tests: sets the transaction's hooks.</param>
    public static long Run(string root, IReadOnlyList<IthmbFormat> formats, string workRoot, CancellationToken ct = default, Action<IpodTransaction>? prepare = null)
    {
        const string artworkDir = "iPod_Control/Artwork";
        var folder = Path.Combine(root, "iPod_Control", "Artwork");
        var listFile = IpodSongList.PathOn(root);
        var songList = File.ReadAllBytes(listFile);
        var artworkDb = File.ReadAllBytes(Path.Combine(folder, "ArtworkDB"));
        var plan = Look(ArtworkDbDocument.Parse(artworkDb), artworkDb.Length, ITunesDbReader.Read(songList).Tracks, folder);
        if (plan is null || !plan.Fits(formats)) throw new InvalidOperationException("DockHouse isn't sure which covers are unused");
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!);
        if (drive.IsReady && drive.AvailableFreeSpace < plan.BytesNeeded) throw new InvalidOperationException("there isn't enough room on the iPod to do it");

        var work = Path.Combine(workRoot, "dockhouse-covers-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var tx = new IpodTransaction(root);
            // Hashed before they are read: a file that changes from here on stops the swap.
            foreach (var file in plan.Files)
            {
                ct.ThrowIfCancellationRequested();
                var condition = new IpodPrecondition($"{artworkDir}/{file.Name}", IpodTransaction.Sha256Of(Path.Combine(folder, file.Name)));
                (file.Keep.Count == 0 ? tx.Removals : tx.Preconditions).Add(condition);
            }
            tx.Preconditions.Add(new IpodPrecondition($"{artworkDir}/ArtworkDB", Hash(artworkDb)));
            tx.Preconditions.Add(new IpodPrecondition(IpodSongList.Locate(root), Hash(songList)));      // it says which covers are used
            var (newDb, pictures) = Make(plan, artworkDb, folder, work, ct);
            foreach (var (name, file) in pictures) tx.Writes.Add(new IpodWrite($"{artworkDir}/{name}", SourceFile: file));
            tx.Writes.Add(new IpodWrite($"{artworkDir}/ArtworkDB", Data: newDb));       // after its pictures
            prepare?.Invoke(tx);
            tx.Execute(null, ct);
            return plan.BytesFreed;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string Hash(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
}

public sealed partial class ArtworkDbDocument
{
    /// <summary>Nothing in it but covers, each with pictures DockHouse can read: no photo albums, no parts it doesn't understand.</summary>
    internal bool IsPlain => Dataset(1) is { } covers && Dataset(3) is not null && (Dataset(2)?.Children.Count ?? 0) == 0
        && covers.Children.All(row => row.Marker == "mhii" && row.Trailing.Length == 0 && row.Children.All(part =>
            part.Marker == "mhod" && (part.Children.Count == 0 ? part.U16(0x0C) != 2
                : part.Trailing.Length == 0 && part.Children is [{ Marker: "mhni" } picture]
                  && picture.Children.Count(c => c.Marker == "mhod" && c.U16(0x0C) == 3) == 1)));

    /// <summary>Takes these cover entries out and gives every other picture its new place in its file.</summary>
    internal void LeaveOut(IReadOnlySet<uint> unused, Func<string, uint, uint> placeOf)
    {
        var rows = Dataset(1)!.Children;
        rows.RemoveAll(row => unused.Contains(row.U32(0x10)));
        foreach (var picture in rows.SelectMany(row => row.Children).SelectMany(part => part.Children).Where(c => c.Marker == "mhni"))
        {
            var name = StringOf(picture.Children.First(c => c.Marker == "mhod" && c.U16(0x0C) == 3))!;
            picture.SetU32(0x14, placeOf(name, picture.U32(0x14)));
        }
    }
}

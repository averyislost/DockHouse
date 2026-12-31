// Follows iOpenPod's Library save flow (src/iOpenPod/app/services/library_resources.py capture/transaction,
// _capture_sidecars), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DockHouse.IPod.ArtworkDb;
using DockHouse.IPod.ITunesDb;
using static DockHouse.IPod.ITunesDb.ITunesDbDocument;   // NothingChanged

namespace DockHouse.IPod.Device;

/// <summary>A song to copy onto the iPod: the file on this PC (already in an iPod-ready format) and its details.</summary>
/// <param name="Track">Details for the database. Its <see cref="NewIpodTrack.Location"/> is filled in by the save.</param>
/// <param name="Cover">The song's cover image file (JPEG/PNG bytes, e.g. its embedded picture), or null for none.
/// Songs with identical cover bytes share one cover entry on the iPod.</param>
/// <param name="Key">Names the song for <see cref="IpodPlaylistChange"/>s in the same <see cref="IpodChangeSet"/>.</param>
public sealed record IpodSongToAdd(string SourceFile, NewIpodTrack Track, byte[]? Cover = null, string? Key = null)
{
    /// <summary>Gives the song's lyrics. Asked only for the newest nanos, which keep them in a database of their own as well.</summary>
    public Func<string?>? ReadLyrics { get; init; }
    /// <summary>It has a cover, but the picture couldn't be read: the song goes without, and is named in <see cref="IpodSaveResult.CoversLeftOut"/>.</summary>
    public bool CoverUnreadable { get; init; }
}

/// <summary>Something about the covers went wrong while the change was being made up. Nothing has been written yet.</summary>
internal sealed class CoverTroubleException(string reason, Exception? inner = null) : Exception(reason, inner);

/// <summary>What a save did. <see cref="RemovedFiles"/> includes the old files of songs given new audio.</summary>
public sealed record IpodSaveResult(int PlayCountsMerged, IReadOnlyList<AddedIpodTrack> Added, IReadOnlyList<string> RemovedFiles, byte[] Database,
    byte[]? Artwork = null, int CoversAdded = 0)
{
    /// <summary>Persistent ids of the playlists this save created, by <see cref="CreateIpodPlaylist.Key"/>.</summary>
    public IReadOnlyDictionary<string, ulong> CreatedPlaylists { get; init; } = new Dictionary<string, ulong>();

    /// <summary>Where each song given new audio now lives on the iPod (like iPod_Control/Music/F00/ABCD.m4a, the same form
    /// as <see cref="RemovedFiles"/>), by track id.</summary>
    public IReadOnlyDictionary<uint, string> ReplacedLocations { get; init; } = new Dictionary<uint, string>();

    /// <summary>With <see cref="IpodChangeSet.SkipBadCovers"/>: the covers that weren't sent, and why.</summary>
    public IReadOnlyList<IpodCoverLeftOut> CoversLeftOut { get; init; } = [];

    /// <summary>The ordinary playlists made of the iPod's On-The-Go ones.</summary>
    public IReadOnlyList<string> OnTheGo { get; init; } = [];
    /// <summary>Playlist files of the iPod's own that couldn't be read or followed: only a .bak copy is left of each.</summary>
    public IReadOnlyList<string> SetAside { get; init; } = [];
}

/// <summary>A cover a save left out: of a song already on the iPod (<paramref name="TrackId"/>) or a new one (<paramref name="Key"/>).</summary>
/// <param name="Lasting">It would fail the same way next time.</param>
public sealed record IpodCoverLeftOut(uint? TrackId, string? Key, byte[] Image, string Reason, bool Lasting);

/// <summary>
/// One save to the iPod, the way iOpenPod publishes a Library write:
/// read the database (and any pending Play Counts file) → merge play counts → remove songs, edit songs, point songs
/// at new audio files, add songs and change playlists in one database edit (<see cref="ITunesDbDocument.Apply"/>) →
/// add covers → sign → copy song files, cover pictures and the new database in one <see cref="IpodTransaction"/>
/// (songs first, database last), keeping the consumed Play Counts as "Play Counts.bak" and removing removed and
/// replaced songs' old files only at the end. Back up the iPod (<see cref="IpodBackup"/>) before calling this.
/// </summary>
public sealed partial class IpodLibrarySave
{
    private const string ITunesDir = "iPod_Control/iTunes";
    private const string ArtworkDir = "iPod_Control/Artwork";
    private const string ArtworkRel = ArtworkDir + "/ArtworkDB";
    private const int TrackIdOffset = 0x10;            // mhit track_id
    private const int HashingSchemeOffset = 0x30;      // mhbd hashing_scheme (u16)
    private const ushort Hash58Scheme = 1;             // HASH58-signed
    private const ushort HashAbScheme = 3;             // HASHAB-signed (nano 6th and 7th generation)

    private readonly string _root;
    private readonly string _databaseRel;               // iTunesDB, or iTunesCDB on the newest nanos
    private readonly byte[] _database;
    private readonly string _playsName;                // "Play Counts" or PlayCounts.plist
    private readonly byte[]? _playCounts;
    private readonly byte[]? _artwork;
    private bool _dropPlays;
    private IReadOnlyList<(string Name, byte[] Data)> _otherPlays = [];
    private IpodPlaylistFiles _playlistFiles = IpodPlaylistFiles.None;

    /// <summary>
    /// The iPod's database as opened, for building change sets (track ids, playlists, locations). Treat it as
    /// read-only: <see cref="Save(IpodChangeSet, byte[], TimeZoneInfo, int?, bool, IReadOnlyList{IthmbFormat})"/>
    /// never changes it (each save edits its own copy), and changes made to it are not saved.
    /// </summary>
    public ITunesDbDocument Document { get; }

    [GeneratedRegex(@"^F(\d\d)$", RegexOptions.IgnoreCase)]
    private static partial Regex MusicFolder();

    private IpodLibrarySave(string root, string databaseRel, byte[] database, (string Name, byte[] Data)? plays, byte[]? artwork)
    {
        _root = root;
        _databaseRel = databaseRel;
        _database = database;
        _playCounts = plays?.Data;
        _playsName = plays?.Name ?? PlayCountsFile.FileName;
        _artwork = artwork;
        Document = ITunesDbDocument.Load(database);
    }

    /// <summary>Follows a problem with the iPod's plays.</summary>
    internal const string WithoutPlays = " On the Sync tab, \"Sync without those plays\" leaves them out. " + NothingChanged;

    /// <summary>Read the iPod's database. Refuses files with plays that can't be merged (they'd be lost), unless <paramref name="dropPlays"/>.</summary>
    /// <param name="dropPlays">Leave out the plays made on the iPod: their files are only kept as .bak copies. For when they can't be read, and
    /// the person said so.</param>
    public static IpodLibrarySave Open(string ipodRoot, bool dropPlays = false)
    {
        if (IpodTransaction.IsUnfinished(ipodRoot))
            IpodTransaction.Recover(ipodRoot);
        var itunes = Path.Combine(ipodRoot, "iPod_Control", "iTunes");
        if (!dropPlays && IpodSongList.OtherPlaysProblem(itunes) is { } problem) throw new NotSupportedException(problem + WithoutPlays);
        var artwork = Path.Combine(ipodRoot, "iPod_Control", "Artwork", "ArtworkDB");
        var where = IpodSongList.Locate(ipodRoot);
        var save = new IpodLibrarySave(ipodRoot, where, File.ReadAllBytes(IpodSongList.PathOn(ipodRoot)), IpodSongList.ReadPlays(itunes),
            File.Exists(artwork) ? File.ReadAllBytes(artwork) : null)
        {
            _dropPlays = dropPlays, _playlistFiles = IpodPlaylistFiles.Read(itunes),
            _otherPlays = dropPlays ? IpodSongList.OtherPlays(itunes).Select(n => (n, File.ReadAllBytes(Path.Combine(itunes, n)))).ToList() : [],
        };
        if (save.Document.ForNano) save.ReadNanoFiles();
        return save;
    }

    public bool HasPendingPlayCounts => _playCounts is not null;

    /// <summary>Test hook passed to the transaction (see <see cref="IpodTransaction.BeforePublishStep"/>).</summary>
    public Action<int>? BeforePublishStep { get; set; }
    /// <summary>Largest .ithmb picture file before new pictures go to the next F&lt;format&gt;_&lt;n&gt;.ithmb (iOpenPod's
    /// max_artwork_file_bytes, 256 MiB). Tests only lower it.</summary>
    public long MaxIthmbFileBytes { get; set; } = 256L * 1024 * 1024;
    /// <summary>Test hook (see <see cref="IpodTransaction.SimulateCrash"/>).</summary>
    public bool SimulateCrash { get; set; }

    /// <summary>
    /// Apply the changes and save them to the iPod. <paramref name="firewireGuid"/> signs the database (iPod classic
    /// needs it). <paramref name="pathStart"/> fixes where file naming starts (tests only). <paramref name="dryRun"/>
    /// does everything in memory and checks the preconditions' inputs, but writes nothing to the iPod.
    /// Covers (<see cref="IpodSongToAdd.Cover"/>) are written in <paramref name="coverFormats"/> (default: iPod classic).
    /// Existing cover entries and pictures are never changed or deleted; removed songs, and songs given a new cover or
    /// none (<see cref="IpodChangeSet.Covers"/>), only lose their old entry's link back to them.
    /// </summary>
    public IpodSaveResult Save(IReadOnlyCollection<uint> removeTrackIds, IReadOnlyList<IpodSongToAdd> add, byte[]? firewireGuid,
        TimeZoneInfo? deviceZone = null, int? pathStart = null, bool dryRun = false, IReadOnlyList<IthmbFormat>? coverFormats = null,
        Models.IpodCapabilities? capabilities = null) =>
        Save(new IpodChangeSet { Remove = removeTrackIds, Add = add }, firewireGuid, deviceZone, pathStart, dryRun, coverFormats,
            capabilities: capabilities);

    /// <summary>
    /// Apply every change of one sync in one save, in this order: merge Play Counts → take entries for nothing out of playlists → remove songs → edit songs → point
    /// songs at new audio files → add songs → playlist changes → covers (taken away, changed, new songs') → sign. New song files (replacements and adds)
    /// are published first, then cover pictures, ArtworkDB, "Play Counts.bak" and the iTunesDB last; removed songs'
    /// files and replaced songs' old files are deleted only after that. Anything refused stops the save before the
    /// iPod is touched. See the other overload for the parameters. <paramref name="progress"/> hears about each file before
    /// it is copied; <paramref name="ct"/> stops the save (<see cref="OperationCanceledException"/>, iPod unchanged) only
    /// while files are being copied, never once the new database starts to be published.
    /// <paramref name="capabilities"/> are the iPod model's values (from <see cref="Models.IpodModelCatalog"/>): its cover
    /// formats (unless <paramref name="coverFormats"/> is given) and how many music folders a new iPod gets. A model
    /// DockHouse can't write yet (<see cref="Models.IpodCapabilities.Supported"/> false, or a signature or database
    /// DockHouse doesn't write) is refused before anything is touched. Null = iPod classic values (callers that know
    /// the model should always pass them).
    /// </summary>
    public IpodSaveResult Save(IpodChangeSet changes, byte[]? firewireGuid, TimeZoneInfo? deviceZone = null, int? pathStart = null,
        bool dryRun = false, IReadOnlyList<IthmbFormat>? coverFormats = null, IProgress<IpodCopyProgress>? progress = null,
        CancellationToken ct = default, Models.IpodCapabilities? capabilities = null)
    {
        try { return SaveOnce(changes, firewireGuid, deviceZone, pathStart, dryRun, coverFormats, progress, ct, capabilities, null); }
        catch (CoverTroubleException e) when (changes.SkipBadCovers)
        {
            // Everything but the covers, as iOpenPod does when its artwork step fails.
            return SaveOnce(changes, firewireGuid, deviceZone, pathStart, dryRun, coverFormats, progress, ct, capabilities, e.Message);
        }
    }

    /// <summary><paramref name="noCovers"/>: why this save leaves the iPod's covers as they are, or null.</summary>
    private IpodSaveResult SaveOnce(IpodChangeSet changes, byte[]? firewireGuid, TimeZoneInfo? deviceZone, int? pathStart, bool dryRun,
        IReadOnlyList<IthmbFormat>? coverFormats, IProgress<IpodCopyProgress>? progress, CancellationToken ct, Models.IpodCapabilities? capabilities, string? noCovers)
    {
        // Trouble with a cover, but never with the disk, the memory or a Stop: those still stop the save.
        T Covers<T>(Func<T> work)
        {
            if (!changes.SkipBadCovers) return work();
            try { return work(); }
            catch (Exception e) when (e is not (IOException or UnauthorizedAccessException or OutOfMemoryException or OperationCanceledException or CoverTroubleException))
            {
                throw new CoverTroubleException("the iPod's list of covers can't take new ones", e);
            }
        }
        var removeTrackIds = changes.Remove;
        var add = changes.Add;
        var playsRel = $"{ITunesDir}/{_playsName}";
        if (capabilities is not null)
        {
            if (!capabilities.Supported || capabilities.UsesCompressedDatabase != (capabilities.Checksum is Models.IpodChecksum.Hash72 or Models.IpodChecksum.HashAB))
                throw new InvalidOperationException($"DockHouse can't write this iPod model's song list yet. {NothingChanged}");
            if (capabilities.Checksum == Models.IpodChecksum.None) firewireGuid = null;     // these iPods' song lists are never signed
            else if (firewireGuid is null)
                throw new InvalidOperationException($"This iPod's song list has to be signed, but its FireWire GUID wasn't found. {NothingChanged}");
            coverFormats ??= capabilities.CoverFormats;
            if (capabilities.CoverFormats.Count == 0 && coverFormats.Count == 0)     // no colour screen: songs go without covers
                changes = changes with { Add = changes.Add.Select(s => s with { Cover = null }).ToList(), Covers = [] };
            add = changes.Add;
        }
        Validate(changes);
        CheckSongList(capabilities, firewireGuid);
        coverFormats ??= CoverArt.ClassicFormats;
        var leftOut = new List<IpodCoverLeftOut>();
        var covers = new Dictionary<string, RgbImage>();
        ArtworkDbDocument? artwork;
        if (changes.SkipBadCovers)
        {
            (changes, artwork) = WithUsableCovers(changes, coverFormats, covers, leftOut, noCovers);
            add = changes.Add;
        }
        else artwork = _artwork is null ? null : ArtworkDbDocument.Parse(_artwork);
        var hasCovers = add.Any(s => s.Cover is not null) || changes.Covers.Any(c => c.Image is not null);
        if (hasCovers && artwork is not null)
        {
            var unknown = artwork.Formats.Select(f => f.FormatId).Except(coverFormats.Select(f => f.FormatId)).ToList();
            if (unknown.Count > 0)
                throw new NotSupportedException($"This iPod stores covers in a format DockHouse doesn't know ({string.Join(", ", unknown)}). {NothingChanged}");
        }
        // Prepare covers before touching anything, so a bad image stops the save early.
        foreach (var song in add.Where(s => s.Cover is not null))
        {
            var key = Hash(song.Cover!);
            if (!covers.ContainsKey(key)) covers[key] = CoverArt.Prepare(song.Cover!, coverFormats.Max(f => Math.Max(f.Width, f.Height)));
        }
        foreach (var change in changes.Covers.Where(c => c.Image is not null))
        {
            var key = Hash(change.Image!);
            if (covers.ContainsKey(key)) continue;
            try { covers[key] = CoverArt.Prepare(change.Image!, coverFormats.Max(f => Math.Max(f.Width, f.Height))); }
            catch (CoverDecodeException e) { throw new ArgumentException($"The new cover for track {change.TrackId} can't be used: {e.Message} {NothingChanged}", e); }
        }
        // Which cover entry each song whose cover changes shows now (from the database as opened), in song order as
        // iOpenPod handles them. Removing a cover a song doesn't have changes nothing.
        var trackOrder = Document.Tracks.Select((m, i) => (Id: m.U32(TrackIdOffset), i)).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().i);
        var coverOwners = changes.Covers.Count > 0 ? Document.PersistentIds(changes.Covers.Select(c => c.TrackId).ToList()) : new Dictionary<uint, ulong>();
        var coverChanges = Covers(() => changes.Covers.OrderBy(c => trackOrder[c.TrackId])
            .Select(c => (Change: c, Owner: coverOwners[c.TrackId],
                Old: artwork?.ResolveImageId(coverOwners[c.TrackId], Document.DirectArtworkId(c.TrackId)) ?? 0u))
            // An entry that can't be built on: the cover gets a new one of its own.
            .Select(c => changes.SkipBadCovers && c.Change.Image is not null && c.Old != 0 && !artwork!.CanBuildOn(c.Old, coverFormats) ? (c.Change, c.Owner, Old: 0u) : c)
            .Where(c => c.Change.Image is not null || c.Old != 0).ToList());

        // Every save edits its own fresh copy of the database as opened; Document (the view) is never changed, so a dry
        // run, or a refused save, can be followed by a real save on the same object.
        var document = ITunesDbDocument.Load(_database);
        document.TargetVersion = capabilities?.DatabaseVersion;
        var merged = _playCounts is null || _dropPlays ? 0 : document.MergePlays(_playsName, _playCounts);
        document.RemoveEmptyEntries();     // with them in it, a change to such a playlist would be refused
        var orderBefore = document.SongOrder();
        var removedOwners = removeTrackIds.Count > 0 ? document.PersistentIds(removeTrackIds) : new Dictionary<uint, ulong>();

        // Name new files: never reuse a name a current or to-be-removed song uses, or that already exists on disk.
        var locations = TrackLocations(document);
        var allocator = new MusicPathAllocator(MusicFolderCount(capabilities?.MusicFolders), locations.Values.OfType<string>(),
            rel => File.Exists(Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar))), pathStart);
        var tracks = new List<NewIpodTrack>();
        var tx = new IpodTransaction(_root) { BeforePublishStep = BeforePublishStep, SimulateCrash = SimulateCrash };

        // New audio files for songs already on the iPod: each gets a fresh name (the old file stays until the change is
        // committed). Validate has checked the songs and files.
        var updates = changes.Update.ToList();
        var replacedLocations = new List<string>();
        var replacedNew = new Dictionary<uint, string>();
        foreach (var r in changes.Replace)
        {
            var ext = Path.GetExtension(r.SourceFile).TrimStart('.');
            var location = allocator.Allocate(ext.Length > 0 ? ext : IpodAudioFormats.Extension(r.Update.Encoding!.Value));
            updates.Add(r.Update with { Location = location, SizeBytes = (uint)new FileInfo(r.SourceFile).Length });
            replacedNew[r.Update.TrackId] = location;
            tx.Writes.Add(new IpodWrite(location, SourceFile: r.SourceFile) { ExpectedLength = updates[^1].SizeBytes });
            if (locations[r.Update.TrackId] is { } old) replacedLocations.Add(old);
        }
        foreach (var song in add)
        {
            var ext = Path.GetExtension(song.SourceFile).TrimStart('.');
            var location = allocator.Allocate(ext.Length > 0 ? ext : IpodAudioFormats.Extension(song.Track.Encoding));
            tracks.Add(song.Track with { Location = location });
            tx.Writes.Add(new IpodWrite(location, SourceFile: song.SourceFile) { ExpectedLength = song.Track.SizeBytes });
        }

        // Playlists name new songs by key; the database edit takes their position in the list of new songs.
        var newSongIndex = new Dictionary<string, int>();
        for (var i = 0; i < add.Count; i++)
            if (add[i].Key is { } key) newSongIndex[key] = i;
        List<int> NewSongs(IReadOnlyList<string> keys) => keys.Select(k => newSongIndex[k]).ToList();
        var edits = changes.Playlists.Select(change => change switch
        {
            CreateIpodPlaylist c => (PlaylistEdit)new NewPlaylistEdit(c.Name, c.TrackIds, NewSongs(c.NewSongKeys)) { NewAt = c.NewAt },
            SetIpodPlaylist s => new ChangePlaylistEdit(s.PersistentId, s.Name, s.TrackIds, NewSongs(s.NewSongKeys)) { NewAt = s.NewAt },
            DeleteIpodPlaylist d => new DeletePlaylistEdit(d.PersistentId),
            _ => throw new NotSupportedException($"Unknown playlist change. {NothingChanged}"),
        }).ToList();
        // The On-The-Go playlists come first, as iOpenPod has them.
        var onTheGo = OnTheGoPlaylists(document, _playlistFiles, changes.Playlists.Select(p => p switch { CreateIpodPlaylist c => c.Name, SetIpodPlaylist s => s.Name, _ => null }).OfType<string>().ToList(),
                out var usedFiles, out var damagedLists)
            .Select(p => p with { TrackIds = WithoutRemoved(p.TrackIds, removeTrackIds.ToHashSet(), changes.StandIns) }).Where(p => p.TrackIds.Count > 0).ToList();
        edits.InsertRange(0, onTheGo);
        if (changes.StandIns.Count > 0)
            edits.AddRange(document.StandInEdits(changes.StandIns, removeTrackIds.ToHashSet(),
                edits.Select(e => e switch { ChangePlaylistEdit c => c.PersistentId, DeletePlaylistEdit d => d.PersistentId, _ => 0ul }).ToHashSet()));

        // One database write for everything, as iOpenPod does. Even an empty change set is a write (the Play Counts
        // merge), and every write starts by repairing a dataset 2 that disagrees with dataset 3; with nothing to repair,
        // an empty Apply changes nothing.
        var applied = document.Apply(removeTrackIds, updates, tracks, edits, deviceZone, changes.DeviceName);
        var added = applied.Added;
        var removedLocations = applied.RemovedLocations;
        var maxArtworkRef = document.MaxArtworkIdRef;   // before any cover is taken away, as iOpenPod counts it
        if (artwork is not null && removedOwners.Count > 0) artwork.ClearTrackLinks(removedOwners.Values.ToHashSet());
        // Covers taken away: the song stops pointing at its entry; the entry and its pictures stay (others may share them).
        foreach (var (change, owner, _) in coverChanges.Where(c => c.Change.Image is null))
        {
            document.ClearArtwork(change.TrackId);
            artwork?.ClearTrackLinks(new HashSet<ulong> { owner });
        }
        // Apply reports new playlist ids in the order of their NewPlaylistEdits, which is the order of the
        // CreateIpodPlaylist changes (edits above keep the change set's order).
        var createdPlaylists = new Dictionary<string, ulong>();
        var created = onTheGo.Count;
        foreach (var c in changes.Playlists.OfType<CreateIpodPlaylist>()) createdPlaylists[c.Key] = applied.CreatedPlaylists[created++];

        // Covers: pictures are appended to the .ithmb files (existing bytes never change), then ArtworkDB is written.
        var coversAdded = 0;
        if (hasCovers)
        {
            artwork ??= capabilities is null ? ArtworkDbDocument.CreateEmpty() : ArtworkDbDocument.CreateEmpty(capabilities.ArtworkRoot);
            // Songs share a cover entry only on models that can, and only when the song's record can name the entry.
            bool Own(uint trackId) => capabilities is { SharedCovers: false } || !document.CanPointAtArtwork(trackId);
            // Songs already on the iPod first (in database order), then new songs, as iOpenPod orders them.
            var links = coverChanges.Where(c => c.Change.Image is not null)
                .Select(c => new CoverLink(c.Owner, Hash(c.Change.Image!), c.Old, Own(c.Change.TrackId))).ToList();
            for (var i = 0; i < add.Count; i++)
                if (add[i].Cover is { } c) links.Add(new CoverLink(added[i].PersistentId, Hash(c), OwnEntry: Own(added[i].TrackId)));
            var artworkFull = Path.Combine(_root, ArtworkDir.Replace('/', Path.DirectorySeparatorChar));
            var onIpod = Directory.Exists(artworkFull)
                ? Directory.EnumerateFiles(artworkFull, "*.ithmb").ToDictionary(f => Path.GetFileName(f), f => new FileInfo(f).Length, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var appender = new IthmbAppender(onIpod, artwork.ReferencedExtents(), MaxIthmbFileBytes);
            var before = artwork.Images.Count;
            var map = Covers(() => artwork.AddCovers(links, covers, coverFormats, appender, maxArtworkRef, capabilities?.ExtraCoverRecord ?? true));
            coversAdded = artwork.Images.Count - before;
            foreach (var (change, owner, _) in coverChanges.Where(c => c.Change.Image is not null)) document.SetArtwork(change.TrackId, map[owner]);
            foreach (var a in added.Where(a => map.ContainsKey(a.PersistentId))) document.SetArtwork(a.TrackId, map[a.PersistentId]);
            foreach (var append in appender.Appends)
            {
                var rel = ArtworkDir + "/" + append.FileName;
                var full = Path.Combine(artworkFull, append.FileName);
                if (append.PrefixLength > 0)
                {
                    tx.Writes.Add(new IpodWrite(rel, SourceFile: full, Data: append.Added, PrefixLength: append.PrefixLength));
                    tx.Preconditions.Add(new IpodPrecondition(rel, IpodTransaction.Sha256Of(full)));
                }
                else
                {
                    tx.Writes.Add(new IpodWrite(rel, Data: append.Added));
                    tx.Preconditions.Add(new IpodPrecondition(rel, null));
                }
            }
        }
        byte[]? artworkBytes = null;
        if (artwork is not null)
        {
            var bytes = Covers(artwork.Serialize);
            if (changes.SkipBadCovers && hasCovers && bytes.Length > capabilities?.DatabaseLimitBytes) throw new CoverTroubleException("the iPod can't hold a longer list of covers");
            if (_artwork is null || !bytes.AsSpan().SequenceEqual(_artwork))
            {
                artworkBytes = bytes;
                tx.Writes.Add(new IpodWrite(ArtworkRel, Data: bytes));        // after its pictures, before the iTunesDB
                tx.Preconditions.Add(new IpodPrecondition(ArtworkRel, _artwork is null ? null : Hash(_artwork)));
            }
        }

        List<(string Path, byte[] Data)> lists;
        if (document.ForNano)
        {
            // An unpacked song list has to fit the iPod's memory too.
            if (capabilities is not null) CheckSize(document.Write().Length, artworkBytes?.Length ?? 0, capabilities.DatabaseLimitBytes);
            var replaced = document.PersistentIds(replacedNew.Keys.ToList());
            var lyrics = add.Select((s, i) => (Id: added[i].PersistentId, Text: s.ReadLyrics?.Invoke()))
                .Concat(changes.Replace.Select(r => (Id: replaced[r.Update.TrackId], Text: r.ReadLyrics?.Invoke())))
                .Where(x => !string.IsNullOrEmpty(x.Text)).ToDictionary(x => x.Id, x => x.Text!);
            lists = NanoOutput(document, artwork, capabilities!, firewireGuid!, new Nano.NanoChanges(replaced.Values.ToHashSet(), new HashSet<ulong>(), lyrics), deviceZone);
        }
        else lists = [(_databaseRel, document.Write(firewireGuid))];
        var database = lists[^1].Data;
        if (capabilities is not null) CheckSize(database.Length, artworkBytes?.Length ?? 0, capabilities.DatabaseLimitBytes);
        if (_playCounts is not null) tx.Writes.Add(new IpodWrite(playsRel + ".bak", Data: _playCounts));
        foreach (var (name, data) in _otherPlays) SetAside(name, data);
        var orderAfter = document.SongOrder();
        var playlistFiles = _playlistFiles.Follow(orderBefore.TrackIds, orderAfter.TrackIds, orderBefore.PersistentIds, orderAfter.PersistentIds, usedFiles);
        AddPlaylistFiles(tx, _playlistFiles, playlistFiles, usedFiles);
        foreach (var (path, data) in lists) tx.Writes.Add(new IpodWrite(path, Data: data));      // the song list goes last

        tx.Preconditions.Add(new IpodPrecondition(_databaseRel, Hash(_database)));
        if (document.ForNano)
            foreach (var name in Nano.NanoDatabases.Files.Append(Nano.NanoDatabases.BookFile))
                tx.Preconditions.Add(new IpodPrecondition($"{Nano.NanoDatabases.Folder}/{name}", _nanoFiles.TryGetValue(name, out var was) ? Hash(was) : null));
        if (_playCounts is not null) tx.Removals.Add(new IpodPrecondition(playsRel, Hash(_playCounts)));
        else tx.Preconditions.Add(new IpodPrecondition(playsRel, null));
        var removedFiles = new List<string>();
        foreach (var location in removedLocations.Concat(replacedLocations).Concat(changes.DeleteFiles.Distinct(StringComparer.OrdinalIgnoreCase)))
        {
            var rel = location.TrimStart(':').Replace(':', '/');
            var full = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) continue;   // already gone: nothing to remove
            tx.Removals.Add(new IpodPrecondition(rel, IpodTransaction.Sha256Of(full)));
            removedFiles.Add(rel);
        }
        if (!dryRun) tx.Execute(progress, ct);
        return new IpodSaveResult(merged, added, removedFiles, database, artworkBytes, coversAdded) { CreatedPlaylists = createdPlaylists, ReplacedLocations = replacedNew, CoversLeftOut = leftOut, OnTheGo = onTheGo.Select(p => p.Name).ToList(),
            SetAside = damagedLists.Concat(playlistFiles.SetAside).ToList() };

        void SetAside(string name, byte[] data)
        {
            tx.Writes.Add(new IpodWrite($"{ITunesDir}/{name}.bak", Data: data));
            tx.Removals.Add(new IpodPrecondition($"{ITunesDir}/{name}", Hash(data)));
        }
    }

    private static List<uint> WithoutRemoved(IReadOnlyList<uint> songs, HashSet<uint> removed, IReadOnlyDictionary<uint, uint> standIns) =>
        songs.Select(s => standIns.TryGetValue(s, out var stays) ? stays : s).Where(s => !removed.Contains(s)).ToList();

    /// <summary>
    /// The On-The-Go playlists on the iPod as new ordinary ones, "On-The-Go 1" and so on (the next free number when the iPod has one of that
    /// name). None in the few song lists that can't take a playlist: there the files stay, so nothing is lost and nothing stops.
    /// </summary>
    internal static List<NewPlaylistEdit> OnTheGoPlaylists(ITunesDbDocument document, IpodPlaylistFiles files, IReadOnlyList<string> alsoTaken,
        out IReadOnlyList<string> used, out IReadOnlyList<string> damaged)
    {
        (used, damaged) = ([], []);
        if (files.Files.Count == 0 || !document.TakesPlaylists()) return [];
        var ids = document.SongOrder().TrackIds;
        var names = document.PlaylistNames().Concat(alsoTaken).Select(n => n.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var made = new List<NewPlaylistEdit>();
        foreach (var list in files.OnTheGo(ids.Count, out used, out damaged))
        {
            var number = list.Number + 1;
            while (!names.Add($"On-The-Go {number}")) number++;
            made.Add(new NewPlaylistEdit($"On-The-Go {number}", list.Songs.Select(p => (uint)ids[p]).ToList()) { SortedByHand = true });
        }
        return made;
    }

    /// <summary>What happened to the iPod's playlist files, as part of the same change. Used ones stay as .bak copies, as iOpenPod keeps them.</summary>
    internal static void AddPlaylistFiles(IpodTransaction tx, IpodPlaylistFiles files, IpodPlaylistFiles.Changes changes, IReadOnlyCollection<string> used)
    {
        var data = files.Files.ToDictionary(f => f.Name, f => f.Data);
        foreach (var name in used.Concat(changes.SetAside)) tx.Writes.Add(new IpodWrite($"{ITunesDir}/{name}.bak", Data: data[name]));
        foreach (var name in used.Concat(changes.SetAside).Concat(changes.Removals)) tx.Removals.Add(new IpodPrecondition($"{ITunesDir}/{name}", Hash(data[name])));
        foreach (var (name, now) in changes.Writes)
        {
            tx.Writes.Add(new IpodWrite($"{ITunesDir}/{name}", Data: now));
            tx.Preconditions.Add(new IpodPrecondition($"{ITunesDir}/{name}", Hash(data[name])));
        }
    }

    /// <summary>
    /// The changes without the covers that can't be used, each prepared once into <paramref name="covers"/>. A damaged cover list is left
    /// as it is (null), and no cover is sent.
    /// </summary>
    private (IpodChangeSet Changes, ArtworkDbDocument? Artwork) WithUsableCovers(IpodChangeSet changes, IReadOnlyList<IthmbFormat> formats,
        Dictionary<string, RgbImage> covers, List<IpodCoverLeftOut> leftOut, string? noCovers)
    {
        ArtworkDbDocument? artwork = null;
        (string Reason, bool Lasting)? none = noCovers is null ? null : (noCovers, false);
        if (none is null) try { artwork = _artwork is null ? null : ArtworkDbDocument.Parse(_artwork); }
        catch (Exception e) when (e is ArtworkDbFormatException or ArgumentException or IndexOutOfRangeException) { none = ("the iPod's list of covers is damaged", false); }
        if (artwork?.WhyNoCovers(formats) is { } why) none = (why, true);
        var bad = new Dictionary<string, string>();
        (string Reason, bool Lasting)? WhyNot(byte[] image)
        {
            if (none is not null) return none;
            var key = Hash(image);
            if (!covers.ContainsKey(key) && !bad.ContainsKey(key))
                try { covers[key] = CoverArt.Prepare(image, formats.Max(f => Math.Max(f.Width, f.Height))); }
                catch (Exception e) when (e is not OutOfMemoryException) { bad[key] = e is CoverDecodeException ? e.Message.TrimEnd('.') : CantRead; }
            return bad.TryGetValue(key, out var reason) ? (reason, true) : null;
        }
        var add = changes.Add.Select(song =>
        {
            if (song.CoverUnreadable)
            {
                leftOut.Add(new IpodCoverLeftOut(null, song.Key, [], CantRead, false));
                return song;
            }
            if (song.Cover is not { } cover || WhyNot(cover) is not { } no) return song;
            leftOut.Add(new IpodCoverLeftOut(null, song.Key, cover, no.Reason, no.Lasting));
            return song with { Cover = null };
        }).ToList();
        var changed = changes.Covers.Where(c =>
        {
            if (c.Unreadable)
            {
                leftOut.Add(new IpodCoverLeftOut(c.TrackId, null, [], CantRead, false));
                return false;
            }
            if (c.Image is not { } cover || WhyNot(cover) is not { } no) return true;
            leftOut.Add(new IpodCoverLeftOut(c.TrackId, null, cover, no.Reason, no.Lasting));
            return false;
        }).ToList();
        return (changes with { Add = add, Covers = changed }, artwork);
    }

    private const string CantRead = "the picture can't be read";

    /// <summary>The iPod loads its whole song list into memory: past the model's limit it would show no music.</summary>
    private static void CheckSize(long database, long artwork, long limit)
    {
        if (database <= limit && artwork <= limit) return;
        throw new InvalidOperationException($"This iPod can't hold a song list this long (its limit is {limit / (1024 * 1024)} MB). Choose fewer songs. {NothingChanged}");
    }

    /// <summary>Checks on the change set and its files, before anything is changed (even in memory).</summary>
    private void Validate(IpodChangeSet changes)
    {
        var removing = changes.Remove.ToHashSet();
        var changing = new HashSet<uint>();
        // A plain update can't change the song file: the database would point at a file this save never copied.
        if (changes.Update.Any(u => u.Location is not null || u.Encoding is not null || u.SizeBytes is not null || u.HasLyrics is not null))
            throw new ArgumentException($"Song file changes go in Replace. {NothingChanged}");
        foreach (var id in changes.Update.Select(u => u.TrackId).Concat(changes.Replace.Select(r => r.Update.TrackId)))
        {
            if (removing.Contains(id))
                throw new ArgumentException($"Track {id} is being removed, so it can't also be changed. {NothingChanged}");
            if (!changing.Add(id))
                throw new ArgumentException($"Track {id} is changed twice in one save (put a re-ripped song's tag changes in its new-audio update). {NothingChanged}");
        }
        var onIpod = TrackLocations(Document);
        foreach (var r in changes.Replace)
        {
            if (!onIpod.ContainsKey(r.Update.TrackId))
                throw new ArgumentException($"Track {r.Update.TrackId} isn't on the iPod, so it can't get a new audio file. {NothingChanged}");
            if (!File.Exists(r.SourceFile))
                throw new FileNotFoundException($"A new audio file to copy is missing. {NothingChanged}", r.SourceFile);
            if (new FileInfo(r.SourceFile).Length is 0 or > uint.MaxValue)
                throw new ArgumentException($"\"{r.SourceFile}\" is empty or too large for the iPod. {NothingChanged}");
            if (r.Update.Encoding is not { } encoding)
                throw new ArgumentException($"DockHouse needs to know the new file's format (MP3, AAC, ALAC…). {NothingChanged}");
            if (!NameFits(r.SourceFile, encoding))
                throw new ArgumentException($"The new file \"{Path.GetFileName(r.SourceFile)}\" isn't {encoding} audio the iPod can play, going by its name (it needs {AllowedNames(encoding)}). {NothingChanged}");
        }
        foreach (var song in changes.Add)
        {
            if (!NameFits(song.SourceFile, song.Track.Encoding))
                throw new ArgumentException($"\"{Path.GetFileName(song.SourceFile)}\" isn't {song.Track.Encoding} audio the iPod can play, going by its name (it needs {AllowedNames(song.Track.Encoding)}). {NothingChanged}");
            if (!File.Exists(song.SourceFile)) throw new FileNotFoundException($"A song file to copy is missing. {NothingChanged}", song.SourceFile);
            if (new FileInfo(song.SourceFile).Length != song.Track.SizeBytes)
                throw new ArgumentException($"\"{song.Track.Title}\": the size given doesn't match the file. {NothingChanged}");
        }
        if (changes.DeleteFiles.Count > 0)
        {
            var used = IpodCheck.FilesUsed(_root, onIpod.Values);
            foreach (var file in changes.DeleteFiles)
            {
                if (!file.StartsWith("iPod_Control/Music/", StringComparison.OrdinalIgnoreCase) || file.Contains('\\') || file.Contains(':') || file.Split('/').Any(p => p is "" or "." or ".."))
                    throw new ArgumentException($"\"{file}\" isn't in the iPod's music folder. {NothingChanged}");
                if (used.Contains(Path.Combine(_root, file.Replace('/', Path.DirectorySeparatorChar))))
                    throw new ArgumentException($"A song on the iPod uses \"{file}\". {NothingChanged}");
            }
        }
        var covered = new HashSet<uint>();
        foreach (var c in changes.Covers)
        {
            if (!onIpod.ContainsKey(c.TrackId))
                throw new ArgumentException($"Track {c.TrackId} isn't on the iPod, so its cover can't be changed (a song being added takes its cover with it). {NothingChanged}");
            if (removing.Contains(c.TrackId))
                throw new ArgumentException($"Track {c.TrackId} is being removed, so its cover can't also be changed. {NothingChanged}");
            if (!covered.Add(c.TrackId))
                throw new ArgumentException($"Track {c.TrackId}'s cover is changed twice in one save. {NothingChanged}");
            if (c.Image is { Length: 0 })
                throw new ArgumentException($"The new cover for track {c.TrackId} is empty. To take a cover away, leave the picture out instead. {NothingChanged}");
        }
        var keys = new HashSet<string>();
        foreach (var key in changes.Add.Select(s => s.Key).OfType<string>())
            if (!keys.Add(key)) throw new ArgumentException($"Two new songs share the key \"{key}\". {NothingChanged}");
        var created = new HashSet<string>();
        foreach (var change in changes.Playlists)
        {
            var newSongs = change switch
            {
                CreateIpodPlaylist c => c.NewSongKeys,
                SetIpodPlaylist s => s.NewSongKeys,
                _ => [],
            };
            foreach (var key in newSongs)
                if (!keys.Contains(key))
                    throw new ArgumentException($"A playlist lists a new song (\"{key}\") that isn't being added in this save. {NothingChanged}");
            if (change is CreateIpodPlaylist { Key: var k } && !created.Add(k))
                throw new ArgumentException($"Two new playlists share the key \"{k}\". {NothingChanged}");
        }
    }

    // The file extensions the iPod classic plays for each encoding. The allocator keeps the source's extension
    // (iOpenPod's music_paths does too), so .m4b/.mp4 stay as they are.
    private static string[] PlayableExtensions(IpodAudioEncoding e) => e switch
    {
        IpodAudioEncoding.Mp3 => ["mp3"],
        IpodAudioEncoding.Aac => ["m4a", "m4b", "mp4"],
        IpodAudioEncoding.Alac => ["m4a"],
        IpodAudioEncoding.Wav => ["wav"],
        IpodAudioEncoding.Aiff => ["aif", "aiff"],
        _ => [],
    };

    private static bool NameFits(string file, IpodAudioEncoding e)
    {
        var ext = Path.GetExtension(file).TrimStart('.');
        return ext.Length == 0 || PlayableExtensions(e).Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    private static string AllowedNames(IpodAudioEncoding e) => string.Join(", ", PlayableExtensions(e).Select(x => "." + x));

    /// <summary>Each song's stored location (":iPod_Control:Music:…"), by track id.</summary>
    private static Dictionary<uint, string?> TrackLocations(ITunesDbDocument document)
    {
        var locations = new Dictionary<uint, string?>();
        foreach (var t in document.Tracks)
            locations.TryAdd(t.U32(TrackIdOffset), t.ChildrenWith("mhod").FirstOrDefault(m => m.MhodType == MhodType.Location)?.StringValue());
        return locations;
    }

    /// <summary>How many F00… folders the iPod uses: as many as it has, else the model's default (iPod classic: 50).</summary>
    private int MusicFolderCount(int? modelDefault)
    {
        var music = Path.Combine(_root, "iPod_Control", "Music");
        var highest = Directory.Exists(music)
            ? Directory.EnumerateDirectories(music).Select(d => MusicFolder().Match(Path.GetFileName(d)))
                .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(-1).Max()
            : -1;
        return Math.Max(highest + 1, modelDefault ?? (highest < 0 ? 50 : 0));   // iPod classic default: F00–F49
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}

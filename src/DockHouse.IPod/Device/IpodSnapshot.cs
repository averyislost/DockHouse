using System.Security.Cryptography;
using DockHouse.IPod.ITunesDb;

namespace DockHouse.IPod.Device;

/// <summary>The iPod has no song list (as after a restore), so there is nothing to read or add to.</summary>
public sealed class IpodSongListMissingException() : IOException("This iPod has no song list yet.");

/// <summary>What's on an iPod right now, read without writing anything (no recovery, Play Counts not consumed).</summary>
public sealed class IpodSnapshot
{
    public required string Root { get; init; }
    /// <summary>The database with the iPod's pending Play Counts merged in memory (plays since its last sync included).</summary>
    public required ITunesDatabase Database { get; init; }
    /// <summary>SHA-256 of iTunesDB + "Play Counts" (absent = empty) as read; the runner compares it before saving.</summary>
    public required string Fingerprint { get; init; }
    /// <summary>A recovery folder with content exists (an earlier save was interrupted).</summary>
    public required bool NeedsRecovery { get; init; }
    public required bool HasPendingPlayCounts { get; init; }
    public required TimeSpan HeaderTimeZoneOffset { get; init; }
    public required long FreeBytes { get; init; }
    public required long CapacityBytes { get; init; }
    /// <summary>Why nothing may be written to the iPod, or null.</summary>
    public string? Blocker { get; init; }
    /// <summary>The plays made on the iPod can't be read, and that is the only thing in the way: a sync may leave them out
    /// (<see cref="IpodLibrarySave.Open"/>). They aren't in <see cref="Database"/>. Null = no trouble with them.</summary>
    public string? PlaysProblem { get; init; }
    /// <summary>On-The-Go playlists waiting on the iPod, with how many songs each has: any save makes ordinary playlists of them.</summary>
    public IReadOnlyList<(string Name, int Songs)> OnTheGo { get; init; } = [];
    /// <summary>How many more there are that can't be read: a save sets them aside.</summary>
    public int DamagedOnTheGo { get; init; }
    /// <summary>What is broken on it. Entries for songs that don't exist are already left out of <see cref="Database"/>, as every save does.</summary>
    public IpodCheck Check { get; init; } = IpodCheck.Fine;

    public static IpodSnapshot Read(string ipodRoot)
    {
        var itunes = Path.Combine(ipodRoot, "iPod_Control", "iTunes");
        var list = new FileInfo(IpodSongList.PathOn(ipodRoot));
        // After an interrupted sync a missing list means something else.
        if (list is not { Exists: true, Length: > 0 } && Directory.Exists(ipodRoot) && !IpodTransaction.IsUnfinished(ipodRoot)) throw new IpodSongListMissingException();
        var database = File.ReadAllBytes(list.FullName);
        var plays = IpodSongList.ReadPlays(itunes);
        var playCounts = plays?.Data;

        var document = ITunesDbDocument.Load(database);
        var playsProblem = IpodSongList.OtherPlaysProblem(itunes);
        if (playsProblem is null && plays is var (name, data))
        {
            try { document.MergePlays(name, data); }
            // A bad file is rejected before any song changes.
            catch (Exception e) when (e is ITunesDbFormatException or OverflowException or NotSupportedException) { playsProblem = $"The iPod's {name} file is damaged, so DockHouse can't read the plays made on the iPod."; }
        }
        var empty = document.RemoveEmptyEntries();
        var files = IpodPlaylistFiles.Read(itunes);
        var onTheGo = IpodLibrarySave.OnTheGoPlaylists(document, files, [], out _, out var damaged);
        // The same no-edit Apply every save runs after the merge: it repairs a dataset 2 that disagrees with dataset 3.
        document.Apply([], [], [], []);
        // Write(null) only serializes in memory (unsigned); nothing goes near the iPod.
        var merged = ITunesDbReader.Read(document.Write(null));

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Each part is length-prefixed so bytes can't shift from one file to the other unnoticed.
        sha.AppendData(BitConverter.GetBytes((long)database.Length));
        sha.AppendData(database);
        sha.AppendData(BitConverter.GetBytes((long)(playCounts?.Length ?? 0)));
        if (playCounts is not null) sha.AppendData(playCounts);
        foreach (var (file, content) in files.Files)      // none on most iPods
        {
            var called = System.Text.Encoding.UTF8.GetBytes(file);
            sha.AppendData(BitConverter.GetBytes((long)called.Length));
            sha.AppendData(called);
            sha.AppendData(BitConverter.GetBytes((long)content.Length));
            sha.AppendData(content);
        }

        var unfinished = IpodTransaction.IsUnfinished(ipodRoot);
        var check = IpodCheck.Run(ipodRoot, merged, unfinished) with { EmptyEntries = empty };
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(ipodRoot))!);
        return new IpodSnapshot
        {
            Root = ipodRoot,
            Database = merged,
            Fingerprint = Convert.ToHexString(sha.GetHashAndReset()),
            NeedsRecovery = unfinished,
            HasPendingPlayCounts = playCounts is not null,
            OnTheGo = onTheGo.Select(p => (p.Name, p.TrackIds.Count)).ToList(),
            DamagedOnTheGo = damaged.Count,
            PlaysProblem = check.Unreadable is null ? playsProblem : null,
            HeaderTimeZoneOffset = document.HeaderTimeZoneOffset,
            FreeBytes = drive.AvailableFreeSpace,
            CapacityBytes = drive.TotalSize,
            Check = check,
            Blocker = check.Unreadable ?? (playsProblem is null ? null : playsProblem + IpodLibrarySave.WithoutPlays),
        };
    }
}

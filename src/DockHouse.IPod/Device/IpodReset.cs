// The rules for making a first song list follow iOpenPod (docs/adr 0173, src/iPodDB/library/creation.py), Copyright (C) 2025-2026
// John Gibbons, GPL-3.0-or-later. Erasing is DockHouse's own.
using System.Text.RegularExpressions;
using DockHouse.IPod.ITunesDb;
using DockHouse.IPod.Models;

namespace DockHouse.IPod.Device;

public enum IpodEraseKind
{
    /// <summary>Songs, videos, podcasts, audiobooks, playlists and covers. Photos, notes and the person's own files stay.</summary>
    MusicAndMedia,
    /// <summary>Every file on the disk Windows shows, but for <see cref="IpodReset.Keeps"/>.</summary>
    Everything,
}

/// <summary>A file on the iPod: its path from the root, "/" between the parts.</summary>
public sealed record IpodFile(string Path, long Bytes);

/// <summary>What is on an iPod's disk, sorted by what each kind of erasing deletes. Links are never followed or listed.</summary>
public sealed class IpodDiskContents
{
    /// <summary>Everything in the Music and Artwork folders, and files about plays and playlists; not the song list itself.</summary>
    public required IReadOnlyList<IpodFile> Media { get; init; }
    /// <summary>What only <see cref="IpodEraseKind.Everything"/> deletes.</summary>
    public required IReadOnlyList<IpodFile> Other { get; init; }

    /// <summary>The songs, videos and episodes themselves.</summary>
    public IEnumerable<IpodFile> MediaFiles => Media.Where(f => f.Path.StartsWith("iPod_Control/Music/", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Erasing broke off after the empty song list was on the iPod: some files may still be there, and erasing again does the rest.</summary>
public sealed class IpodHalfErasedException(Exception why) : IOException(why.Message, why);

/// <summary>How deleting went.</summary>
/// <param name="Failed">Files that are still there, with why.</param>
/// <param name="Stopped">The person stopped it: the song list is empty, but some files are still there.</param>
public sealed record IpodEraseResult(int Deleted, long Bytes, IReadOnlyList<string> Failed, bool Stopped);

/// <summary>
/// Gives an iPod its first song list (<see cref="SetUp"/>) and empties one (<see cref="Erase"/>). The iPod's own software is on a part
/// of the disk that Windows doesn't show; nothing here goes near it. The caller checks which iPod it is and holds its lock.
/// </summary>
public static class IpodReset
{
    private const string NothingChanged = "Nothing was changed.";
    private const string Covers = "iPod_Control/Artwork/ArtworkDB";

    /// <summary>
    /// Folders and files that even a full erase leaves: what an iPod has from the factory or a restore, its games (not their saved games)
    /// and the permissions bought games need to start (IC-Info.sidb), Rockbox (some iPods start with it) and Windows' own.
    /// A restored iPod's files: iOpenPod's docs/research/mini2-finder-comparison-2026-10-22.md, and an iPod classic looked at on Dec 31 2026.
    /// </summary>
    public static bool Keeps(string path) =>
        Kept.Any(k => path.Equals(k, StringComparison.OrdinalIgnoreCase) || path.StartsWith(k + "/", StringComparison.OrdinalIgnoreCase));

    private static readonly string[] Kept =
    [
        "iPod_Control/Device", "iPod_Control/Tones",
        "iPod_Control/iTunes/iTunesControl", "iPod_Control/iTunes/iTunesPrefs", "iPod_Control/iTunes/iTunesPrefs.plist",
        "iPod_Control/Games_RO", "iPod_Control/iTunes/IC-Info.sidb", "iPod_Control/iTunes/iTunesGameIDs",
        "Notes/Instructions", "Contacts/ipod_created_instructions.vcf", "Contacts/ipod_created_sample.vcf", ".metadata_never_index",
        ".rockbox", "System Volume Information", "$RECYCLE.BIN",
    ];

    /// <summary>A full erase empties these, but the folders stay: the iPod made them, and each game keeps its saved games and stats in its own.</summary>
    private static readonly string[] KeptFolders = ["iPod_Control/GameData_RW", "iPod_Control/GameStats_WO", "Calendars", "Contacts", "Notes", "Recordings"];

    /// <summary>A file in iPod_Control/iTunes about songs that will be gone: plays, On-The-Go and Genius playlists.</summary>
    internal static bool IsAboutSongs(string name) => Regex.IsMatch(name,
        @"^(play ?counts|itunesstats|itunespstate|itunesshuffle|itunessd|otgplaylist|on-the-go|geniusplaylist_)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Looks through the disk; changes nothing. Throws when part of it can't be read.</summary>
    public static IpodDiskContents Look(string root)
    {
        var (media, other) = (new List<IpodFile>(), new List<IpodFile>());
        foreach (var file in Files(new DirectoryInfo(root), ""))
        {
            var path = file.Path;
            if (path.Equals(IpodSongList.Plain, StringComparison.OrdinalIgnoreCase)) continue;
            var parts = path.Split('/');
            var isMedia = parts.Length >= 3 && parts[0].Equals("iPod_Control", StringComparison.OrdinalIgnoreCase)
                && (parts[1].Equals("Music", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("Artwork", StringComparison.OrdinalIgnoreCase)
                    || (parts.Length == 3 && parts[1].Equals("iTunes", StringComparison.OrdinalIgnoreCase)
                        && (IsAboutSongs(parts[2]) || path.Equals(IpodSongList.Packed, StringComparison.OrdinalIgnoreCase))));
            (isMedia ? media : other).Add(file);
        }
        return new IpodDiskContents { Media = media, Other = other };
    }

    private static IEnumerable<IpodFile> Files(DirectoryInfo folder, string prefix)
    {
        foreach (var item in folder.EnumerateFileSystemInfos("*", All))
        {
            var path = prefix + item.Name;
            if (Keeps(path) || item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (item is DirectoryInfo inner)
                foreach (var file in Files(inner, path + "/")) yield return file;
            else yield return new IpodFile(path, ((FileInfo)item).Length);
        }
    }

    /// <summary>Hidden files too; a folder that can't be read is an error, not an empty one.</summary>
    private static EnumerationOptions All => new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false };

    /// <summary>
    /// Makes the first song list, with no songs in it. Never replaces one, and refuses when songs, covers or plays from before are
    /// still there: they wouldn't fit the new list.
    /// </summary>
    /// <param name="guid">Signs the list, on models that need it.</param>
    public static void SetUp(string root, string name, IpodCapabilities model, byte[] guid)
    {
        if (IpodTransaction.IsUnfinished(root)) throw new IOException("An earlier change to this iPod was interrupted. " + NothingChanged);
        if (Look(root).Media.Count > 0) throw new IOException("There are still songs or covers from before on this iPod. " + NothingChanged);
        var list = Full(root, IpodSongList.Plain);
        if (new FileInfo(list) is { Exists: true, Length: > 0 }) throw new IOException("This iPod has a song list already. " + NothingChanged);
        // The list first: folders alone mean nothing, but nothing may be left behind when there's no room for it.
        WriteEmptyList(root, name, model, guid, new IpodTransaction(root));
        MakeFolders(root);
    }

    /// <summary>
    /// Empties the iPod. The empty song list goes on first, in one step together with removing the covers' list and the plays, so an
    /// iPod that is unplugged halfway still works, and erasing it again does the rest. Only then are files deleted.
    /// </summary>
    /// <param name="progress">Files done, files in all.</param>
    /// <param name="deleteFile">Test hook.</param>
    /// <param name="beforeStep">Test hook (<see cref="IpodTransaction.BeforePublishStep"/>).</param>
    public static IpodEraseResult Erase(string root, IpodEraseKind kind, string name, IpodCapabilities model, byte[] guid,
        Action<int, int>? progress = null, CancellationToken ct = default, Action<string>? deleteFile = null, Action<int>? beforeStep = null)
    {
        var before = Look(root);
        var change = new IpodTransaction(root) { BeforePublishStep = beforeStep };
        foreach (var file in before.Media.Where(f => f.Path.Equals(Covers, StringComparison.OrdinalIgnoreCase) || f.Path.StartsWith(IpodSongList.Folder + "/", StringComparison.OrdinalIgnoreCase)))
            change.Removals.Add(new IpodPrecondition(file.Path, IpodTransaction.Sha256Of(Full(root, file.Path))));
        ct.ThrowIfCancellationRequested();
        WriteEmptyList(root, name, model, guid, change);

        // From here on the old songs are gone from the iPod's menus whatever happens.
        try { return DeleteFiles(root, kind, progress, ct, deleteFile ?? Delete); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new IpodHalfErasedException(e); }
    }

    private static IpodEraseResult DeleteFiles(string root, IpodEraseKind kind, Action<int, int>? progress, CancellationToken ct, Action<string> delete)
    {
        var now = Look(root);
        var files = kind == IpodEraseKind.Everything ? [.. now.Media, .. now.Other] : now.Media;
        var (deleted, bytes, failed) = (0, 0L, new List<string>());
        for (var i = 0; i < files.Count; i++)
        {
            if (ct.IsCancellationRequested) return new IpodEraseResult(deleted, bytes, failed, Stopped: true);
            progress?.Invoke(i, files.Count);
            var full = Full(root, files[i].Path);
            try
            {
                delete(full);
                deleted++;
                bytes += files[i].Bytes;
            }
            // The iPod itself is gone: every other file would fail the same way.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && !Directory.Exists(Path.Combine(root, "iPod_Control"))) { throw new IOException("The iPod was disconnected.", e); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add($"{files[i].Path.Replace('/', '\\')}: {e.Message}"); }
        }
        if (kind == IpodEraseKind.Everything) RemoveEmptyFolders(new DirectoryInfo(root), "");
        MakeFolders(root);
        // The iPod looks for contacts, appointments and notes in these.
        if (kind == IpodEraseKind.Everything)
            foreach (var folder in new[] { "Calendars", "Contacts", "Notes" }) Directory.CreateDirectory(Path.Combine(root, folder));
        return new IpodEraseResult(deleted, bytes, failed, Stopped: false);
    }

    private static void WriteEmptyList(string root, string name, IpodCapabilities model, byte[] guid, IpodTransaction change)
    {
        if (!model.Supported || model.UsesCompressedDatabase || model.Checksum is not (IpodChecksum.None or IpodChecksum.Hash58))
            throw new NotSupportedException("DockHouse can't make an empty song list for this iPod model yet. " + NothingChanged);
        var empty = ITunesDbDocument.Empty(name, model.DatabaseVersion, model.Podcasts, TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow));
        var bytes = empty.Write(model.Checksum == IpodChecksum.Hash58 ? guid : null);
        var list = Full(root, IpodSongList.Plain);
        change.Preconditions.Add(new IpodPrecondition(IpodSongList.Plain, File.Exists(list) ? IpodTransaction.Sha256Of(list) : null));
        change.Writes.Add(new IpodWrite(IpodSongList.Plain, Data: bytes));
        change.Execute();
    }

    private static void MakeFolders(string root)
    {
        foreach (var folder in new[] { "Device", "iTunes", "Music", "Artwork" }) Directory.CreateDirectory(Path.Combine(root, "iPod_Control", folder));
    }

    private static void Delete(string file)
    {
        var attributes = File.GetAttributes(file);
        if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        File.Delete(file);
    }

    /// <summary>Best effort: a folder that stays does no harm.</summary>
    private static void RemoveEmptyFolders(DirectoryInfo folder, string prefix)
    {
        foreach (var inner in folder.EnumerateDirectories("*", All).ToList())
        {
            var path = prefix + inner.Name;
            if (Keeps(path) || KeptFolders.Contains(path, StringComparer.OrdinalIgnoreCase) || inner.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            try
            {
                RemoveEmptyFolders(inner, path + "/");
                if (!inner.EnumerateFileSystemInfos("*", All).Any()) inner.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string Full(string root, string path) => Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
}

using DockHouse.Core.Util;
using DockHouse.IPod.Device;
using DockHouse.IPod.Models;

namespace DockHouse.Presentation.Sync;

/// <summary>An iPod without a song list, as the page shows it.</summary>
/// <param name="Name">The drive's label, else "iPod".</param>
/// <param name="WhyNotSetUp">Why DockHouse can't set it up; null = it can.</param>
/// <param name="WhyNotErase">Why it can't be erased; null = it can.</param>
public sealed record IpodSetupLook(string Name, string Format, long CapacityBytes, IpodModelResult Model, string? Identity, string? WhyNotSetUp, string? WhyNotErase);

/// <summary>Setting up an iPod that has no song list, and erasing one. Every member but <see cref="WhyNot"/> may block: call them off the UI thread.</summary>
public interface IIpodSetup
{
    /// <summary>Why this model can be neither set up nor erased, or null.</summary>
    string? WhyNot(IpodModelResult? model);
    /// <summary>An iPod that has no song list. Only reads it.</summary>
    IpodSetupLook Look(string root);
    /// <summary>What erasing would delete. Only reads. Throws when part of the disk can't be read.</summary>
    IpodDiskContents LookAtDisk(string root);
    IpodWorkResult SetUp(string root, string identity, string name, IProgress<IpodSyncProgress>? progress);
    /// <param name="name">The iPod keeps this name.</param>
    IpodWorkResult Erase(string root, string identity, IpodEraseKind kind, string name, IProgress<IpodSyncProgress>? progress, CancellationToken ct);
}

/// <summary>The real <see cref="IIpodSetup"/>: the checks and lock of a sync, a backup, then <see cref="IpodReset"/>.</summary>
/// <param name="usbSerials">Usually <see cref="IpodDevice.AppleUsbSerials"/>: the iPods that are plugged in.</param>
/// <param name="isIpodDisk">Usually <see cref="IpodDisk.IsIpod(string)"/>: the last guard against erasing another drive.</param>
public sealed class IpodSetup(IpodDeviceRecordStore records, Func<string, IpodGuid?> resolveGuid, Func<string, IpodModelResult> identifyModel,
    Func<IReadOnlyList<string>> usbSerials, Func<string, bool> isIpodDisk, string? backupRoot = null) : IIpodSetup
{
    private const string NothingChanged = "Nothing was changed.";

    /// <summary>Runs the work while no sync and no choices save runs (set by <see cref="IpodAccess"/>).</summary>
    internal Func<Func<IpodWorkResult>, IpodWorkResult> OneAtATime { get; set; } = work => work();
    /// <summary>Tests: see <see cref="IpodReset.Erase"/>.</summary>
    internal Action<string>? DeleteFile { get; set; }
    internal Action<int>? BeforeStep { get; set; }

    public string? WhyNot(IpodModelResult? model)
    {
        if (IpodSyncEligibility.WhyNot(model) is { } reason) return reason;
        if (model!.Capabilities is not { UsesCompressedDatabase: false }) return IpodEraseText.NewNano;
        // Without a song list to go by, files left by another iPod mustn't decide which kind of list this one gets.
        return model.ConfirmedByIpod ? null : IpodEraseText.NotConfirmed;
    }

    public IpodSetupLook Look(string root)
    {
        IpodModelResult model;
        try { model = identifyModel(root); }
        catch (Exception e) when (e is not OperationCanceledException) { model = IpodModelResult.Unknown; }
        var guid = resolveGuid(root);
        var identity = guid is null ? null : IpodIdentity.For(guid.Hex, null);
        var whyNot = WhyNot(model) ?? WhyNotSign(guid, model);
        var leftovers = whyNot is null && IpodReset.Look(root).Media.Count > 0;
        var (label, format, size) = ("", "", 0L);
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!);
            (label, format, size) = (drive.VolumeLabel, drive.DriveFormat, drive.TotalSize);
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { }
        return new IpodSetupLook(string.IsNullOrWhiteSpace(label) ? "iPod" : label.Trim(), format, size, model, identity,
            whyNot ?? (leftovers ? IpodEraseText.Leftovers : null), whyNot);
    }

    /// <summary>
    /// A model that looks at the signature shows no music with a wrong one. When the song list can't confirm the ID, it must be that of an
    /// iPod that is plugged in, not just what a file says.
    /// </summary>
    private string? WhyNotSign(IpodGuid? guid, IpodModelResult model) =>
        guid is null ? IpodEraseText.NoId
        : guid.Check == GuidCheck.Mismatch ? IpodEraseText.WrongId
        : guid.Check == GuidCheck.Unchecked && model.Capabilities!.Checksum != IpodChecksum.None && !usbSerials().Contains(guid.Hex, StringComparer.OrdinalIgnoreCase) ? IpodEraseText.NoId
        : null;

    public IpodDiskContents LookAtDisk(string root) => IpodReset.Look(root);

    public IpodWorkResult SetUp(string root, string identity, string name, IProgress<IpodSyncProgress>? progress) => OneAtATime(() =>
    {
        using var session = new IpodWriteSession(root, records, resolveGuid, identifyModel, backupRoot, progress);
        try
        {
            // An interrupted change is put right by a sync, not by a new song list.
            if (IpodTransaction.IsUnfinished(root)) return IpodWorkResult.Refused("An earlier change to this iPod was interrupted. " + NothingChanged);
            if (Open(session, identity) is { } refused) return refused;
            progress?.Report(new IpodSyncProgress("Setting up your iPod", 0, 0, null));
            IpodReset.SetUp(root, name.Trim(), session.Model.Capabilities!, session.Guid.Bytes);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return IpodWorkResult.Refused("Your iPod couldn't be set up: " + e.Message); }
        return new IpodWorkResult(true, IpodEraseText.SetUpDone, AfterEmptying(session, root));
    });

    public IpodWorkResult Erase(string root, string identity, IpodEraseKind kind, string name, IProgress<IpodSyncProgress>? progress, CancellationToken ct) => OneAtATime(() =>
    {
        using var session = new IpodWriteSession(root, records, resolveGuid, identifyModel, backupRoot, progress, IpodBackupReason.Removal);
        IpodEraseResult done;
        try
        {
            if (Open(session, identity) is { } refused) return refused;
            // Nothing worth keeping without a song list.
            if (IpodDevice.TryOpen(root) is not null) session.BackUp();
            progress?.Report(new IpodSyncProgress("Erasing your iPod", 0, 0, null));
            done = IpodReset.Erase(root, kind, name.Trim(), session.Model.Capabilities!, session.Guid.Bytes,
                (i, all) => { if (i % 20 == 0) progress?.Report(new IpodSyncProgress("Erasing your iPod", i, all, null)); }, ct, DeleteFile, BeforeStep);
        }
        catch (OperationCanceledException) { return IpodWorkResult.Refused(session.AfterRecovery("Stopped. " + NothingChanged), session.Backup); }
        catch (IpodHalfErasedException e) { return new IpodWorkResult(false, IpodEraseText.HalfDone(e.Message), AfterEmptying(session, root), session.Backup); }
        catch (Exception e) when (e is not OutOfMemoryException) { return IpodWorkResult.Refused("Your iPod couldn't be erased: " + session.AfterRecovery(e.Message), session.Backup); }
        var problems = AfterEmptying(session, root);
        if (done.Failed.Count > 0) problems.AddRange([IpodEraseText.NotDeleted(done.Failed.Count), .. done.Failed.Take(5)]);
        return new IpodWorkResult(!done.Stopped, done.Stopped ? IpodEraseText.Stopped : IpodEraseText.Erased(kind, done), problems, session.Backup);
    });

    private IpodWorkResult? Open(IpodWriteSession session, string identity)
    {
        var root = session.Root;
        if (!isIpodDisk(root)) return IpodWorkResult.Refused(IpodEraseText.NotAnIpodDisk + " " + NothingChanged);
        if (session.Open(anyState: true) is { } refused) return IpodWorkResult.Refused(refused.Reason, session.Backup);
        if (session.Identity != identity) return IpodWorkResult.Refused(session.AfterRecovery(IpodAccess.NotTheSameIpod), session.Backup);
        return (WhyNot(session.Model) ?? WhyNotSign(session.Guid, session.Model)) is { } whyNot
            ? IpodWorkResult.Refused(session.AfterRecovery(whyNot + " " + NothingChanged), session.Backup) : null;
    }

    /// <summary>
    /// Reads the empty list back, and takes what the notes say about songs and playlists on the iPod out of them: none are there any more.
    /// What the person chose to sync stays.
    /// </summary>
    private List<string> AfterEmptying(IpodWriteSession session, string root)
    {
        var problems = new List<string>();
        try
        {
            var now = IpodSnapshot.Read(root);
            if (now.Database.Tracks.Count > 0) problems.Add("The iPod's new song list isn't empty as it should be.");
            if (session.Record is { } record)
            {
                record.Songs.Clear();
                record.Playlists.Clear();
                record.KeptUnmatched.Clear();
                record.Selection.FoundOnIpod.Clear();
                record.Fingerprint = now.Fingerprint;
                records.Save(session.Identity, record);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { problems.Add("DockHouse hit a problem afterwards (" + e.Message + ")."); }
        return problems;
    }
}

/// <summary>What setting up and erasing an iPod say. Pure.</summary>
public static class IpodEraseText
{
    public const string SetUpTitle = "Set Up This iPod";
    public const string EraseTitle = "Erase This iPod";
    public const string SetUpQuestion = "DockHouse will make an empty song list on this iPod. After that you can sync it.\n\nWhat should this iPod be called?";
    public const string SetUpDone = "Your iPod is set up. Choose what to sync, then press Sync.";
    public const string NoSongList = "This iPod has no music list yet. That is normal after a restore. Set it up here, then sync your music to it.";
    public const string Leftovers = "This iPod's song list is missing, but songs or covers from before are still on it. DockHouse can't put them back in a list. "
        + "To start over, erase the iPod, then sync your music to it.";
    public const string NewNano = "DockHouse can't set up or erase this iPod model yet. Use iTunes for that.";
    public const string NotConfirmed = "DockHouse couldn't make sure which model this iPod is. Unplug it, plug it back in, and try again.";
    public const string NoId = "DockHouse couldn't make sure of this iPod's ID. Unplug any other iPods, plug this one in again, and try once more.";
    public const string WrongId = "This iPod's ID doesn't match the signature on its song list, so DockHouse won't write to it.";
    public const string NotAnIpodDisk = "Windows doesn't say that this drive is an iPod, so DockHouse won't erase or set it up.";
    public const string Stopped = "Stopped. The iPod's song list is empty, but some files weren't deleted yet. Choose Erase… again to delete the rest.";

    public const string MediaTitle = "Music and media";
    public const string MediaDetail = "Deletes all songs, videos, podcasts, audiobooks, playlists and covers. Photos, contacts, notes, games and other files stay.";
    public const string EverythingTitle = "Everything (full wipe)";
    public const string EverythingDetail = "Also deletes photos, contacts, calendars, notes, games and any files of your own on the iPod.";
    public const string Understood = "I understand that this can't be undone";
    public const string BackupNote = "DockHouse first makes a backup of the song list on this PC. It doesn't hold the songs themselves.";
    public const string SoftwareNote = "The iPod's own software isn't touched, and your DockHouse library stays as it is.";
    public const string UnsyncedPlays = "Plays and ratings made on the iPod since its last sync will be lost. To keep them, cancel and sync first.";
    public const string UnknownSongs = "The iPod's song list is missing, so DockHouse can't tell whether these songs are in your library.";
    public const string RockboxNote = "Rockbox stays on the iPod.";

    /// <summary>No song list, and DockHouse can't make one.</summary>
    public static string CantSetUp(IpodSetupLook look) => look.WhyNotErase is null ? look.WhyNotSetUp! : "This iPod has no song list yet. " + look.WhyNotSetUp;

    public static string HalfDone(string reason) =>
        $"Erasing stopped partway ({reason.Trim().TrimEnd('.')}). The iPod's song list is empty, but some files may still be there. Choose Erase… again to delete the rest.";

    public static string Erased(IpodEraseKind kind, IpodEraseResult done) =>
        (kind == IpodEraseKind.Everything ? "Your iPod was erased" : "The music and media on your iPod were erased") + $" ({TimeFormat.Size(done.Bytes)} deleted).";

    public static string NotDeleted(int files) => TimeFormat.Count(files, "file", "files") + " couldn't be deleted:";

    /// <summary>"812 songs and videos, 5.4 GB"</summary>
    public static string MediaCount(IpodDiskContents disk) =>
        disk.Media.Count == 0 ? "There is nothing to delete."
        : $"Deletes {TimeFormat.Count(disk.MediaFiles.Count(), "song or video", "songs and videos")}, {TimeFormat.Size(disk.Media.Sum(f => f.Bytes))} with covers.";

    /// <summary>"Also 214 other files (1.2 GB), in: Photos, Notes, My Documents."</summary>
    public static string OtherCount(IpodDiskContents disk)
    {
        if (disk.Other.Count == 0) return "There are no other files on this iPod.";
        var names = disk.Other.Where(f => !f.Path.StartsWith("iPod_Control/", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path.Split('/')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var shown = names.Take(6).ToList();
        return $"Also deletes {TimeFormat.Count(disk.Other.Count, "other file", "other files")} ({TimeFormat.Size(disk.Other.Sum(f => f.Bytes))})"
            + (names.Count == 0 ? "." : $": {string.Join(", ", shown)}{(names.Count > shown.Count ? $" and {names.Count - shown.Count:N0} more" : "")}.");
    }

    public static string NotInLibrary(int count) =>
        $"{TimeFormat.Count(count, "item", "items")} on this iPod {(count == 1 ? "isn't" : "aren't")} in your DockHouse library and will be gone for good. "
        + "To keep songs, cancel and import them from the On This iPod tab first.";
}

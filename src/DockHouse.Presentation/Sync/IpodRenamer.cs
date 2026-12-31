using DockHouse.IPod.Device;
using DockHouse.IPod.Models;

namespace DockHouse.Presentation.Sync;

/// <summary>
/// Gives the iPod another name right away, without a sync: checks, a backup of the song list, one save that changes only the name
/// in it, and a look at the result. Then the drive gets the name too, as far as it fits, for File Explorer.
/// </summary>
/// <param name="setVolumeLabel">Usually <see cref="IpodVolumeLabel.Set"/>; null = the drive keeps its name (tests, the practice iPod).</param>
public sealed class IpodRenamer(IpodDeviceRecordStore records, Func<string, IpodGuid?> resolveGuid,
    Func<string, IpodModelResult> identifyModel, Action<string, string>? setVolumeLabel = null, string? backupRoot = null)
{
    private const string NothingChanged = "Nothing was changed.";

    /// <param name="expectedIdentity">The iPod the page shows: a drive letter can change hands.</param>
    public IpodWorkResult Rename(string root, string expectedIdentity, string name, IProgress<IpodSyncProgress>? progress = null, CancellationToken ct = default)
    {
        name = name.Trim();
        using var session = new IpodWriteSession(root, records, resolveGuid, identifyModel, backupRoot, progress, IpodBackupReason.Rename);
        var saved = false;
        try
        {
            if (session.Open() is { } refused) return IpodWorkResult.Refused(refused.Reason, session.Backup);
            if (session.Identity != expectedIdentity) return IpodWorkResult.Refused(session.AfterRecovery(IpodAccess.NotTheSameIpod), session.Backup);

            session.BackUp();
            ct.ThrowIfCancellationRequested();
            progress?.Report(new IpodSyncProgress("Renaming your iPod", 0, 0, null));
            IpodLibrarySave.Open(root).Save(new IpodChangeSet { DeviceName = name }, session.Guid.Bytes, TimeZoneInfo.Local, capabilities: session.Model.Capabilities);
            saved = true;

            var problems = new List<string>();
            var after = IpodSnapshot.Read(root);
            if (after.Database.Playlists.Where(p => p.IsMaster).Any(p => p.Name != name) || after.Database.Tracks.Count != session.Snapshot.Database.Tracks.Count)
                problems.Add("The iPod's song list isn't what it should be. A copy of it from before is in " + session.Backup + ".");
            // Saving an older backup copy over the damaged file would make it look current (plays could be counted twice).
            if (session.Record is { LoadedFromBackup: false } record)
            {
                record.Fingerprint = after.Fingerprint;
                try { records.Save(session.Identity, record); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    problems.Add("DockHouse couldn't save its notes about your iPod (" + e.Message + ").");
                }
            }
            if (setVolumeLabel is not null && IpodVolumeLabel.For(name) is { } label)
                try { setVolumeLabel(root, label); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
                {
                    problems.Add("File Explorer still shows the drive's old name (" + e.Message.Trim() + ").");
                }
            return new IpodWorkResult(true, $"Your iPod is now called \"{name}\".", problems, session.Backup);
        }
        catch (OperationCanceledException)
        {
            return IpodWorkResult.Refused(session.AfterRecovery("Stopped. " + NothingChanged), session.Backup);
        }
        catch (Exception e)
        {
            return saved
                ? new IpodWorkResult(true, "Your iPod was renamed, but DockHouse hit a problem afterwards (" + e.Message + ").", [], session.Backup)
                : IpodWorkResult.Refused("Your iPod couldn't be renamed: " + session.AfterRecovery(e.Message), session.Backup);
        }
    }
}

using DockHouse.IPod.Device;
using DockHouse.IPod.Models;

namespace DockHouse.Presentation.Sync;

/// <summary>
/// Everything that must be right before DockHouse writes to an iPod, shared by a sync and by removing playlists: a supported
/// model, its ID, no other program writing, readable notes, and an interrupted sync finished first. Holds the iPod's lock until
/// disposed. <see cref="Open"/> returns why not; then nothing was changed (but see <see cref="AfterRecovery"/>).
/// </summary>
internal sealed class IpodWriteSession(string root, IpodDeviceRecordStore records, Func<string, IpodGuid?> resolveGuid,
    Func<string, IpodModelResult> identifyModel, string? backupRoot, IProgress<IpodSyncProgress>? progress,
    IpodBackupReason reason = IpodBackupReason.Sync) : IDisposable
{
    private const string NothingChanged = "Nothing was changed.";
    private IpodWriterLock? _writerLock;
    private IpodDevice? _device;

    /// <param name="Reason">The whole message, ending with "Nothing was changed." when that is so.</param>
    /// <param name="NeedsStartFresh">The notes about this iPod are damaged.</param>
    public sealed record Refusal(string Reason, bool NeedsStartFresh = false);

    public string Root => root;
    public IpodModelResult Model { get; private set; } = IpodModelResult.Unknown;
    public IpodGuid Guid { get; private set; } = null!;
    public string Identity { get; private set; } = "";
    /// <summary>The notes about this iPod, or null when there are none (or with startFresh).</summary>
    public IpodDeviceRecord? Record { get; private set; }
    /// <summary>The iPod as it is now, after any recovery.</summary>
    public IpodSnapshot Snapshot { get; private set; } = null!;
    /// <summary>The folder of the latest backup made, if any.</summary>
    public string? Backup { get; private set; }
    /// <summary>An interrupted sync was finished, so "Nothing was changed" isn't true any more.</summary>
    public bool Recovered { get; private set; }

    /// <param name="anyState">For erasing and setting up: the song list may be missing or hold what DockHouse can't merge (then
    /// <see cref="Snapshot"/> isn't read), and damaged notes are left out rather than refused.</param>
    /// <param name="dropPlays">Plays made on the iPod that can't be read are no reason to refuse: the person chose to leave them out.</param>
    public Refusal? Open(bool startFresh = false, bool anyState = false, bool dropPlays = false)
    {
        progress?.Report(new IpodSyncProgress("Checking your iPod", 0, 0, null));
        _device = anyState ? IpodDevice.Find(root) : IpodDevice.TryOpen(root);
        if (_device is null) return new Refusal("DockHouse can't find an iPod there. " + NothingChanged);
        // Second guard (the page checks first): only a model DockHouse supports is written to.
        Model = identifyModel(root);
        if (IpodSyncEligibility.WhyNot(Model) is { } notAllowed) return new Refusal(notAllowed + " " + NothingChanged);
        var guid = resolveGuid(root);
        if (guid is null)
            return new Refusal("DockHouse couldn't work out this iPod's ID, which it needs to write to it safely. " + NothingChanged);
        if (guid.Check == GuidCheck.Mismatch)
            return new Refusal("This iPod's ID doesn't match the signature on its song list, so DockHouse won't write to it. " + NothingChanged);
        Guid = guid;

        try { Identity = IpodIdentity.For(guid.Hex, IpodIdentity.VolumeSerial(root)); }
        catch (InvalidOperationException e) { return new Refusal(e.Message); }

        try { _writerLock = IpodWriterLock.Acquire(Identity); }
        catch (InvalidOperationException e)
        {
            return new Refusal(e.Message.EndsWith(NothingChanged) ? e.Message : e.Message + " " + NothingChanged);
        }

        if (!startFresh)
        {
            try { Record = records.Load(Identity); }
            catch (InvalidDataException) when (anyState) { }
            catch (InvalidDataException e) { return new Refusal(e.Message + " " + NothingChanged, NeedsStartFresh: true); }
            catch (IOException e) { return new Refusal(e.Message); }
        }

        // Finishing an interrupted sync writes to the iPod, so it gets a backup first, and from then on "Nothing was changed" is not true.
        if (IpodTransaction.IsUnfinished(root))
        {
            BackUp();
            progress?.Report(new IpodSyncProgress("Finishing an earlier sync that was interrupted", 0, 0, null));
            IpodTransaction.Recover(root);
            Recovered = true;
        }

        if (anyState) return null;
        Snapshot = IpodSnapshot.Read(root);
        return Snapshot.Blocker is { } blocker && !(dropPlays && Snapshot.PlaysProblem is not null) ? new Refusal(AfterRecovery(blocker)) : null;
    }

    /// <summary>Copies the iPod's song list to this PC and returns the folder.</summary>
    public string BackUp()
    {
        progress?.Report(new IpodSyncProgress("Backing up your iPod's song list", 0, 0, null));
        Backup = IpodBackup.Create(_device!, backupRoot);
        IpodBackupStore.LabelNew(Backup, Identity, Model.Model is null ? null : Model.DisplayName, reason);
        return Backup;
    }

    public string AfterRecovery(string message) => !Recovered ? message
        : message.Replace(" " + NothingChanged, "").Replace(NothingChanged, "").TrimEnd()
          + " DockHouse first finished an earlier sync that had been interrupted, so the iPod was repaired.";

    public void Dispose() => _writerLock?.Dispose();
}

using DockHouse.Core.Conversion;
using DockHouse.Core.Formats;
using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.IPod.ArtworkDb;
using DockHouse.IPod.Device;
using DockHouse.IPod.Models;

namespace DockHouse.Presentation.Sync;

/// <summary>Where a sync is up to. <see cref="Done"/> of <see cref="Total"/> counts files while copying.</summary>
public sealed record IpodSyncProgress(string Step, int Done, int Total, string? Current);

/// <summary>
/// What a sync did. <see cref="Synced"/> false means the iPod's songs were not changed (see <see cref="Message"/>).
/// <see cref="NewPlan"/> is set when the iPod changed (a sync, or a refreshed preview after the iPod changed under us).
/// </summary>
public sealed record IpodSyncResult(bool Synced, string Message, int Added, int Updated, int Removed,
    IReadOnlyList<string> Problems, string? BackupFolder, IpodSyncPlan? NewPlan, bool NeedsStartFresh = false)
{
    /// <summary>Synced, but stopped before every batch was saved (cancelled or failed part way): <see cref="Message"/> says how far it got.</summary>
    public bool Incomplete { get; init; }
    /// <summary>Songs sent again because their file or cover was gone (not in <see cref="Updated"/>).</summary>
    public int Repaired { get; init; }
    /// <summary>Bytes freed by clearing out covers no song uses.</summary>
    public long Freed { get; init; }
}

/// <summary>What the page calls to sync (the real runner, or a scripted one in tests and the debug page).</summary>
public interface IIpodSyncRunner
{
    IpodSyncResult Run(string ipodRoot, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress = null, CancellationToken ct = default, bool startFresh = false);
}

/// <summary>
/// Runs one sync of a previewed plan (spec "Runner"): lock the iPod, check it is still as previewed, back it up, save
/// every change in one go, then update DockHouse's notes about the iPod and the library's plays and ratings.
/// Ejecting is left to the caller.
/// </summary>
public sealed class IpodSyncRunner : IIpodSyncRunner
{
    private const string NothingChanged = "Nothing was changed.";

    private readonly MusicLibrary _library;
    private readonly IpodDeviceRecordStore _records;
    private readonly TagEditor _tags;
    private readonly Func<string, IpodGuid?> _resolveGuid;
    private readonly Func<string, IpodModelResult> _identifyModel;
    private readonly string? _backupRoot;
    private readonly IAudioConverter? _converter;
    private readonly int _batchSongs;
    private readonly long _batchBytes;
    private readonly string? _tempRoot;

    /// <summary>Conversions run at once: one core left free, at most four.</summary>
    private static int Parallelism => Math.Clamp(Environment.ProcessorCount - 1, 1, 4);

    /// <param name="resolveGuid">Finds the iPod's FireWire GUID from its root folder (usually <c>root =&gt; IpodDevice.TryOpen(root)?.ResolveFirewireGuid()</c>).</param>
    /// <param name="identifyModel">Which iPod model is at a root folder (usually <c>root =&gt; IpodDevice.TryOpen(root)?.IdentifyModel()</c>).
    /// Checked again just before anything is written: only models DockHouse supports are synced.</param>
    /// <param name="backupRoot">Where backups go; null = the usual place in %LOCALAPPDATA%.</param>
    /// <param name="converter">Converts songs the iPod can't play as they are; null = no converter (ffmpeg missing): the
    /// planner input must then say <see cref="IpodSyncInput.CanConvert"/> false, and a plan with conversions is refused.</param>
    /// <param name="batchSongs">Songs added or replaced per save (spec "Batches").</param>
    /// <param name="batchBytes">Bytes (estimated) per save.</param>
    /// <param name="tempRoot">Where converted files wait to be copied; null = the system temp folder.</param>
    public IpodSyncRunner(MusicLibrary library, IpodDeviceRecordStore records, TagEditor tags,
        Func<string, IpodGuid?> resolveGuid, Func<string, IpodModelResult> identifyModel, string? backupRoot = null,
        IAudioConverter? converter = null, int batchSongs = 100, long batchBytes = 5L << 30, string? tempRoot = null)
    {
        _converter = converter;
        _batchSongs = Math.Max(1, batchSongs);
        _batchBytes = Math.Max(1, batchBytes);
        _tempRoot = tempRoot;
        _library = library;
        _records = records;
        _tags = tags;
        _resolveGuid = resolveGuid;
        _identifyModel = identifyModel;
        _backupRoot = backupRoot;
    }

    /// <summary>Tests: sets the hooks of the change that clears out unused covers.</summary>
    public Action<IpodTransaction>? PrepareCoverCleanup { get; set; }

    /// <param name="startFresh">Use after the saved notes about this iPod were found damaged (the result said so): ignores them
    /// and keeps new ones, so the next sync re-matches the songs. Plan with <c>Record = null</c> in that case.</param>
    public IpodSyncResult Run(string ipodRoot, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress = null, CancellationToken ct = default, bool startFresh = false)
    {
        // Its checks hold for anything that writes to an iPod, so they are shared (IpodPlaylistRemover).
        using var session = new IpodWriteSession(ipodRoot, _records, _resolveGuid, _identifyModel, _backupRoot, progress);
        try
        {
            if (session.Open(startFresh, dropPlays: input.DropPlays) is { } refused)
                return Refused(refused.Reason) with { NeedsStartFresh = refused.NeedsStartFresh, BackupFolder = session.Backup };
            var (loaded, snapshot) = (session.Record, session.Snapshot);
            if (snapshot.Fingerprint != plan.SnapshotFingerprint)
            {
                var fresh = IpodSyncPlanner.Plan(input with { Library = _library.Snapshot(), Ipod = snapshot, Record = input.Record ?? loaded });
                return new IpodSyncResult(false,
                    session.AfterRecovery("Your iPod changed since the preview (another app may have synced it). The preview has been refreshed."),
                    0, 0, 0, [], session.Backup, fresh);
            }
            if (_converter is null && TickedSongs(plan, input.Unticked).Any(s => NeedsConverting(plan, s.Song)))
                return Refused(session.AfterRecovery("Some songs need converting, but the converter (ffmpeg) is missing. " + NothingChanged)) with { BackupFolder = session.Backup };

            session.BackUp();
            ct.ThrowIfCancellationRequested();

            // Ticked because its file was gone. It is there again, so taking the song off the list would delete it: leave it for the next preview.
            var back = plan.Gone.Where(g => !snapshot.Check.MissingFiles.Contains(g.OnIpod.DbTrackId)).Select(g => g.Item.Key).ToList();
            if (back.Count > 0) input = input with { Unticked = new HashSet<string>(input.Unticked.Concat(back)) };
            return RunBatches(ipodRoot, plan, input, loaded, session.Identity, session.Guid, session.Model, session.Backup, session.AfterRecovery, progress, ct);
        }
        catch (OperationCanceledException)
        {
            return new IpodSyncResult(false, session.Recovered ? "The sync was cancelled after DockHouse finished an earlier interrupted sync." : "The sync was cancelled. " + NothingChanged,
                0, 0, 0, [], session.Backup, null);
        }
        catch (Exception e)
        {
            return new IpodSyncResult(false, "The sync stopped: " + session.AfterRecovery(e.Message), 0, 0, 0, [], session.Backup, null);
        }
    }

    /// <summary>
    /// The saves, in batches (spec "Batches"): pick a batch → convert its songs (the queue works ahead) → one save → the
    /// record → release the converted files → re-plan, until nothing ticked is left. Plays and ratings go into the library
    /// once, after the first batch. A cancel or failure after a finished batch keeps what was saved (Synced = true).
    /// </summary>
    private IpodSyncResult RunBatches(string ipodRoot, IpodSyncPlan plan, IpodSyncInput input, IpodDeviceRecord? loaded,
        string identity, IpodGuid guid, IpodModelResult model, string? backup, Func<string, string> afterRecovery,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct)
    {
        var skip = new HashSet<string>(input.Unticked);   // the person's unticks, plus songs that couldn't be converted
        // Later batches only carry on with what the person previewed: anything new a re-plan finds (a song deleted from
        // the library mid-sync, a new playlist…) waits for the next sync's preview.
        var previewed = TickedItemKeys(plan, skip).ToHashSet();
        var previewedPlaylists = plan.Playlists.Select(PlaylistKey).ToHashSet();
        var total = TickedSongs(plan, skip).Count();
        var problems = new List<string>();
        int added = 0, updated = 0, removed = 0, repaired = 0, done = 0, batches = 0;
        var current = plan;
        var currentInput = input;
        var baseRecord = input.Record ?? loaded;
        IpodDeviceRecord? record = null;
        IpodSnapshot? after = null;
        var recordSaved = false;
        var extra = "";
        var stoppedEarly = false;
        ConversionQueue? queue = null;
        var shown = 0;   // the bar never moves back (conversion counts ahead of the copy that follows it)
        void Report(string step, int value, string? song)
        {
            shown = Math.Min(total, Math.Max(shown, value));
            progress?.Report(new IpodSyncProgress(step, shown, total, song));
        }

        var leftOut = new Dictionary<string, (int Line, List<string> Titles)>();
        void LeaveOut(IReadOnlyList<(string Key, Track Song, string Reason)> songs)
        {
            foreach (var (key, song, reason) in songs)
            {
                skip.Add(key);
                if (!leftOut.TryGetValue(reason, out var line))
                {
                    leftOut[reason] = line = (problems.Count, []);
                    problems.Add("");
                }
                line.Titles.Add(song.DisplayTitle);
                problems[line.Line] = $"Not copied: {Named(line.Titles)} ({reason}).";
            }
        }

        // The next batch's plan: the iPod and record as they are now, limited to the previewed work.
        IpodSyncPlan Replan()
        {
            for (var round = 0; round < 4; round++)
            {
                currentInput = currentInput with
                {
                    Library = _library.Snapshot(), Ipod = after!, Record = record, Unticked = new HashSet<string>(skip),
                };
                var next = IpodSyncPlanner.Plan(currentInput);
                var unseen = TickedItemKeys(next, skip).Where(k => !previewed.Contains(k)).ToList();
                if (unseen.Count == 0)
                    return next with { Playlists = next.Playlists.Where(p => previewedPlaylists.Contains(PlaylistKey(p))).ToList() };
                skip.UnionWith(unseen);   // left unticked (then planned again), so the plan's links stay as they are for those songs
            }
            // Never returns a plan with unpreviewed ticked items; the finished batches stay (the Incomplete result).
            throw new InvalidOperationException("the songs to sync kept changing during the sync");
        }
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var (keys, isLast) = IpodChangeSetBuilder.SelectBatch(current, skip, _batchSongs, _batchBytes);
                var batch = keys.ToHashSet();

                // Every remaining song that needs converting, in the order it will be copied: the queue works ahead.
                var toConvert = TickedSongs(current, skip).Where(s => NeedsConverting(current, s.Song))
                    .Select(s => (IpodTrackMapper.WithFileAlacFacts(s.Song), current.Formats[s.Song.Id])).ToList();
                if (toConvert.Count > 0 && _converter is not null)
                {
                    // Room for the batch being copied plus the next one, so converting carries on during the copy.
                    queue ??= new ConversionQueue(_converter, _tempRoot ?? Path.GetTempPath(), Parallelism,
                        _batchSongs * 2, _batchBytes > long.MaxValue / 2 ? long.MaxValue : _batchBytes * 2);
                    queue.SetOrder(toConvert);
                }
                var converted = new Dictionary<long, ConvertedAudio>();
                var i = 0;
                foreach (var (key, song) in TickedSongs(current, skip).Where(s => batch.Contains(s.Key)).ToList())
                {
                    ct.ThrowIfCancellationRequested();
                    if (NeedsConverting(current, song))
                    {
                        Report(ConvertingStep(Math.Min(total, done + i + 1), total), done + i, song.DisplayTitle);
                        var result = queue?.Get(song.Id, ct) ?? ConversionResult.Fail("the converter (ffmpeg) is missing");
                        if (result.Audio is { } audio) converted[song.Id] = audio;
                        else
                        {
                            problems.Add($"\"{song.DisplayTitle}\" couldn't be converted: {result.Error}");
                            skip.Add(key);
                        }
                    }
                    i++;
                }
                ct.ThrowIfCancellationRequested();

                var before = done;
                var last = Math.Max(0, keys.Count - 1);   // "done" moves past this batch only once it is saved
                Report("Copying to your iPod", before, null);
                IpodChangeSet changes;
                IpodSaveResult saved;
                while (true)
                {
                    // A song whose file went away or changed is left out and named; everything else still goes.
                    LeaveOut(UnusableFiles(current, skip, batch, converted));
                    try
                    {
                        (changes, _) = IpodChangeSetBuilder.Build(current, skip, DateTimeOffset.UtcNow, converted: converted, batchKeys: batch);
                        var names = changes.Add.GroupBy(a => a.SourceFile, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(g => g.Key, g => g.First().Track.Title, StringComparer.OrdinalIgnoreCase);
                        var copyProgress = new Inline<IpodCopyProgress>(c => Report("Copying to your iPod", before + Math.Min(c.FilesDone, last),
                            c.CurrentSource is null ? null : names.GetValueOrDefault(c.CurrentSource) ?? Path.GetFileName(c.CurrentSource)));
                        // A failed save rolls this batch back; earlier batches stay (the catch at the end).
                        saved = IpodLibrarySave.Open(ipodRoot, dropPlays: currentInput.Ipod.PlaysProblem is not null && input.DropPlays).Save(changes, guid.Bytes, currentInput.DeviceZone, progress: copyProgress, ct: ct,
                            capabilities: model.Capabilities);
                        break;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        // Only a song's file is a reason to go on without that song. Each round leaves out at least one, so this ends.
                        var gone = UnusableFiles(current, skip, batch, converted);
                        if (gone.Count == 0 && e is IpodSourceException source)
                            gone = TickedSongs(current, skip).Where(s => batch.Contains(s.Key) && string.Equals(FileOf(s.Song, converted), source.SourceFile, StringComparison.OrdinalIgnoreCase))
                                .Select(s => (s.Key, s.Song, source.Reason)).ToList();
                        if (gone.Count == 0) throw;
                        LeaveOut(gone);
                    }
                }

                // From here on the iPod HAS changed: nothing below may report "nothing was changed".
                batches++;
                added += changes.Add.Count;
                var again = current.Repair.Select(r => r.OnIpod.TrackId).ToHashSet();
                var mended = changes.Replace.Count(r => again.Contains(r.Update.TrackId));
                var recovered = current.RepairCovers.Where(c => changes.Covers.Any(x => x.TrackId == c.OnIpod.TrackId)).Select(c => c.OnIpod.TrackId).ToHashSet();
                recovered.ExceptWith(saved.CoversLeftOut.Select(c => c.TrackId ?? 0));
                repaired += mended + recovered.Count;     // as the preview counts them; tidied playlists have a line of their own there
                updated += changes.Update.Count(u => !recovered.Contains(u.TrackId)) + changes.Replace.Count - mended;
                removed += changes.Remove.Count;
                done += keys.Count;
                try
                {
                    after = IpodSnapshot.Read(ipodRoot);
                    record = BuildRecord(current, currentInput, baseRecord, changes, saved, after);
                    record.Mix = input.Autofill?.Clone(finished: isLast);
                    NoteCoversLeftOut(saved, current, record, problems);
                    if (saved.SetAside.Count > 0) problems.Add(IpodPageText.PlaylistsSetAside(saved.SetAside.Count));
                    record.ModelNumber = model.Model?.ModelNumber ?? baseRecord?.ModelNumber;
                    if (batches == 1 && loaded?.LoadedFromBackup == true)
                        problems.Add("DockHouse's saved notes about this iPod came from an older backup copy, so play counts were worked out cautiously.");

                    progress?.Report(new IpodSyncProgress("Saving DockHouse's notes about your iPod", 0, 0, null));
                    recordSaved = false;
                    try { _records.Save(identity, record); recordSaved = true; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        problems.Add("Your iPod was updated, but DockHouse couldn't save its notes about it (" + e.Message
                            + "). The next sync will need to re-match the songs.");
                    }

                    if (batches == 1)
                    {
                        if (recordSaved)
                        {
                            progress?.Report(new IpodSyncProgress("Updating plays and ratings", 0, 0, null));
                            var wroteFiles = ApplyPlaysAndRatings(current, changes, record, baseRecord, identity, problems, input.Autofill is not null);
                            if (wroteFiles)
                            {
                                try { _records.Save(identity, record); }
                                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                                {
                                    problems.Add("DockHouse couldn't refresh its notes after writing ratings to your song files (" + e.Message + ").");
                                }
                            }
                        }
                        else
                        {
                            // Without the saved notes the next sync can't tell which plays are new, so adding them now could count them twice.
                            problems.Add("Plays and ratings from the iPod were not added to your library this time.");
                            extra = " DockHouse couldn't save its notes about your iPod, so plays and ratings from the iPod weren't added to your library.";
                        }
                    }

                    foreach (var id in converted.Keys) queue?.Release(id);
                    Report("Copying to your iPod", done, null);
                    if (isLast)
                    {
                        if (recordSaved) NoteCovers(record, identity, input.CoverHash, progress, ct);
                        break;
                    }
                    if (!recordSaved)
                    {
                        // Without its notes the next batch couldn't be matched up safely: stop here.
                        extra += " Sync again to add the rest.";
                        stoppedEarly = true;
                        break;
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    return new IpodSyncResult(true,
                        "Your iPod was updated, but DockHouse hit a problem afterwards (" + e.Message + "). Its notes about the iPod may be out of date, "
                        + "so run the sync preview again before the next sync. A copy of the iPod's song list from before the sync is in " + backup + ".",
                        added, updated, removed, problems, backup, null);
                }
                skip.UnionWith(keys);   // never tried twice in one sync, whatever the re-plan says
                baseRecord = record;
                current = Replan();
            }

            long freed = 0;
            if (plan.CleanUpCovers is { Item.Unticked: false } && !input.Unticked.Contains(IpodSyncPlanner.UnusedCoversKey) && !stoppedEarly)
                (freed, after) = CleanUpCovers(ipodRoot, model, after, problems, progress, ct);
            var message = SuccessMessage(added, updated, removed, repaired) + extra;
            return new IpodSyncResult(true, message, added, updated, removed, problems, backup,
                FreshPlan(input, ipodRoot, after, recordSaved ? record : null, problems))
            { Incomplete = stoppedEarly, Repaired = repaired, Freed = freed };
        }
        catch (OperationCanceledException)
        {
            if (batches == 0)
                return new IpodSyncResult(false, afterRecovery("The sync was cancelled. " + NothingChanged), 0, 0, 0, [], backup, null);
            return new IpodSyncResult(true, $"Stopped: {Count(added)} of {Count(total)} songs added. Sync again to add the rest.",
                added, updated, removed, problems, backup, FreshPlan(input, ipodRoot, null, recordSaved ? record : null, problems))
            { Incomplete = true, Repaired = repaired };
        }
        catch (Exception e) when (batches > 0)
        {
            // A later batch failed (and was rolled back): the finished batches stay, so this is a partial sync, not a failure.
            problems.Add("What stopped the sync: " + e.Message);
            return new IpodSyncResult(true,
                $"{Count(added)} of {Count(total)} songs were added before the sync stopped ({StopReason(e)}). Sync again to add the rest.",
                added, updated, removed, problems, backup, FreshPlan(input, ipodRoot, null, recordSaved ? record : null, problems))
            { Incomplete = true, Repaired = repaired };
        }
        finally
        {
            queue?.Dispose();
        }
    }

    /// <summary>
    /// The sync's last step, in a change of its own: everything else is saved by now, so whatever goes wrong here (or a Stop) is only a line in
    /// the result, and the covers are as they were.
    /// </summary>
    private (long Freed, IpodSnapshot? After) CleanUpCovers(string ipodRoot, IpodModelResult model, IpodSnapshot? after, List<string> problems,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct)
    {
        long freed;
        try
        {
            progress?.Report(new IpodSyncProgress("Freeing the space of unused covers", 0, 0, null));
            freed = ArtworkCleanup.Run(ipodRoot, model.Capabilities?.CoverFormats ?? [], _tempRoot ?? Path.GetTempPath(), ct, PrepareCoverCleanup);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            problems.Add(IpodPageText.CoversNotFreed(e is OperationCanceledException ? "the sync was stopped first" : e.Message.Split(" Nothing was changed")[0].Trim().TrimEnd('.')));
            return (0, after);
        }
        try { return (freed, IpodSnapshot.Read(ipodRoot)); }
        catch (Exception e) when (e is not OutOfMemoryException) { return (freed, after); }
    }

    /// <summary>"A", "B", "C" and 4 more.</summary>
    private static string Named(IReadOnlyList<string> titles) =>
        string.Join(", ", titles.Take(3).Select(x => $"\"{x}\"")) + (titles.Count > 3 ? $" and {Count(titles.Count - 3)} more" : "");

    private static string FileOf(Track song, IReadOnlyDictionary<long, ConvertedAudio> converted) => converted.TryGetValue(song.Id, out var c) ? c.Path : song.Path;

    /// <summary>The batch's songs whose file can't be copied as things are now, and why.</summary>
    private static List<(string Key, Track Song, string Reason)> UnusableFiles(IpodSyncPlan plan, IReadOnlySet<string> skip, IReadOnlySet<string> batch,
        IReadOnlyDictionary<long, ConvertedAudio> converted)
    {
        var adds = plan.Add.Select(a => a.Item.Key).ToHashSet();
        var result = new List<(string, Track, string)>();
        foreach (var (key, song) in TickedSongs(plan, skip).Where(s => batch.Contains(s.Key)))
        {
            string? reason = null;
            try
            {
                using var file = new FileStream(FileOf(song, converted), FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length == 0) reason = "its file is empty";
                // The iPod is told the size the library knows.
                else if (adds.Contains(key) && !converted.ContainsKey(song.Id) && file.Length != song.FileSize) reason = "its file changed since the preview";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { reason = IpodSourceException.ReasonOf(e); }
            if (reason is not null) result.Add((key, song, reason));
        }
        return result;
    }

    /// <summary>Says which covers couldn't be sent, and remembers them so that they aren't tried again until they change.</summary>
    private static void NoteCoversLeftOut(IpodSaveResult saved, IpodSyncPlan plan, IpodDeviceRecord record, List<string> problems)
    {
        if (saved.CoversLeftOut.Count == 0) return;
        var byTrack = plan.OnIpod.GroupBy(o => o.Value.TrackId).ToDictionary(g => g.Key, g => g.First().Key);
        var byKey = plan.Add.ToDictionary(a => IpodChangeSetBuilder.AddKey(a.Song.Id), a => a.Song.Id);
        var names = plan.Add.Select(a => a.Song).Concat(plan.Update.Concat(plan.RepairCovers).Concat(plan.Replacements).Select(u => u.Song))
            .GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First().DisplayTitle);
        var links = record.Songs.GroupBy(l => l.LibraryTrackId).ToDictionary(g => g.Key, g => g.First());
        foreach (var reason in saved.CoversLeftOut.GroupBy(c => c.Reason))
        {
            var titles = new List<string>();
            foreach (var cover in reason)
            {
                var id = cover.Key is { } key ? byKey.GetValueOrDefault(key) : byTrack.GetValueOrDefault(cover.TrackId ?? 0);
                titles.Add(names.GetValueOrDefault(id) ?? "a song");
                if (links.TryGetValue(id, out var link))
                    link.CoverHash = (cover.Lasting ? IpodSongLink.BadCover : IpodSongLink.LaterCover)
                        + (cover.Image.Length > 0 ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(cover.Image)) : "");
            }
            problems.Add($"The cover wasn't sent for {Named(titles)}: {reason.Key}. The {(titles.Count == 1 ? "song itself is" : "songs themselves are")} fine.");
        }
    }

    /// <summary>
    /// Looks once at the cover of every song whose cover isn't in the notes yet, so a later change of the file (its stars, say) isn't taken
    /// for a new cover. Only files that are still as they were synced count. Stop ends it early, and the next sync does the rest; nothing
    /// here can make a sync fail.
    /// </summary>
    private void NoteCovers(IpodDeviceRecord record, string identity, Func<Track, string?> coverHash, IProgress<IpodSyncProgress>? progress, CancellationToken ct)
    {
        var unknown = record.Songs.Where(l => l.CoverHash is null).ToList();
        if (unknown.Count == 0) return;
        progress?.Report(new IpodSyncProgress("Remembering your songs' covers", 0, 0, null));
        var noted = 0;
        Parallel.ForEach(unknown, new ParallelOptions { MaxDegreeOfParallelism = 4 }, (link, state) =>
        {
            if (ct.IsCancellationRequested) { state.Stop(); return; }
            try
            {
                if (_library.Get(link.LibraryTrackId) is not { } t) return;
                var file = new FileInfo(t.Path);
                if (!file.Exists || file.Length != link.FileSize || file.LastWriteTimeUtc != link.FileModifiedUtc) return;
                var cover = coverHash(t);
                if (cover is null && t.HasEmbeddedArtwork) return;   // it has one that couldn't be read just now
                link.CoverHash = cover ?? IpodSongLink.NoCover;
                Interlocked.Increment(ref noted);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
        if (noted == 0) return;
        try { _records.Save(identity, record); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // the notes from just before stay; asked again next time
    }

    /// <summary>A short reason with no file path in it (the full message goes in the problems list).</summary>
    private static string StopReason(Exception e) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException => "a song file couldn't be found",
        IOException io when (io.HResult & 0xFFFF) is 0x70 or 0x27 => "the iPod is full",
        UnauthorizedAccessException => "a file couldn't be opened",
        IOException => "a file couldn't be read or written",
        InvalidDataException => "a file wasn't what DockHouse expected",
        // DockHouse's own plain reasons (e.g. the mapper's "\"Song\" can't go on the iPod: the file is missing."), no paths.
        ArgumentException { ParamName: null } or InvalidOperationException => e.Message.Trim().TrimEnd('.'),
        _ => "an unexpected problem",
    };

    /// <summary>Every ticked item's key (removals, updates, replacements, adds).</summary>
    private static IEnumerable<string> TickedItemKeys(IpodSyncPlan plan, IReadOnlySet<string> unticked) =>
        plan.Removals.Select(r => r.Item).Concat(plan.Update.Concat(plan.RepairCovers).Select(u => u.Item)).Concat(plan.Replacements.Select(r => r.Item))
            .Concat(plan.Add.Select(a => a.Item)).Where(i => !i.Unticked && !unticked.Contains(i.Key)).Select(i => i.Key);

    /// <summary>Which playlist a playlist change is about: the library playlist, or (deletions) the iPod one.</summary>
    private static string PlaylistKey(IpodPlaylistPlan p) => p.Library is { } l ? "library:" + l.Id : "ipod:" + p.IpodPlaylistId;

    /// <summary>"Converting and copying 120 of 3,069…"</summary>
    public static string ConvertingStep(int n, int total) => $"Converting and copying {Count(n)} of {Count(total)}…";

    private static string Count(int n) => n.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>The ticked replacements, then the ticked adds, in plan order (the order batches take them).</summary>
    private static IEnumerable<(string Key, Track Song)> TickedSongs(IpodSyncPlan plan, IReadOnlySet<string> unticked) =>
        plan.Replacements.Select(r => (r.Item, r.Song)).Concat(plan.Add.Select(a => (a.Item, a.Song)))
            .Where(x => !x.Item.Unticked && !unticked.Contains(x.Item.Key)).Select(x => (x.Item.Key, x.Song));

    private static bool NeedsConverting(IpodSyncPlan plan, Track song) =>
        plan.Formats.TryGetValue(song.Id, out var p) && FormatInfo.NeedsConversion(p);

    /// <summary>The preview after a sync (nothing unticked or chosen in Review any more), or null with a problem line.</summary>
    private IpodSyncPlan? FreshPlan(IpodSyncInput input, string ipodRoot, IpodSnapshot? after, IpodDeviceRecord? record, List<string> problems)
    {
        try
        {
            return IpodSyncPlanner.Plan(input with
            {
                Library = _library.Snapshot(), Ipod = after ?? IpodSnapshot.Read(ipodRoot), Record = record,
                Unticked = new HashSet<string>(), Ticked = new HashSet<string>(),
                ReviewChoices = new Dictionary<ulong, ReviewChoice>(), ReviewPairs = new Dictionary<ulong, long>(),
            });
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            problems.Add("The sync worked, but DockHouse couldn't refresh the preview (" + e.Message + ").");
            return null;
        }
    }

    /// <summary>A fingerprint of a song's embedded cover (SHA-256 of its bytes), or null for none. Reads the file; pass as <see cref="IpodSyncInput.CoverHash"/>.</summary>
    public static string? CoverHashOf(Track t) =>
        ArtworkExtractor.TryGetImageBytes(t.Path) is { Length: > 0 } bytes
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) : null;

    /// <summary>The message of a sync that went entirely to plan. Anything else after <c>Synced = true</c> needs showing.</summary>
    public static string SuccessMessage(int added, int updated, int removed, int repaired = 0) =>
        $"Synced: {added} added, {updated} updated, {removed} removed{(repaired > 0 ? $", {repaired} repaired" : "")}.";

    private static IpodSyncResult Refused(string message) => new(false, message, 0, 0, 0, [], null, null);

    /// <summary>The device record after the sync: the plan's links with new songs' persistent ids filled in, playlist links, kept songs.</summary>
    private static IpodDeviceRecord BuildRecord(IpodSyncPlan plan, IpodSyncInput input, IpodDeviceRecord? baseRecord,
        IpodChangeSet changes, IpodSaveResult saved, IpodSnapshot after)
    {
        var record = new IpodDeviceRecord
        {
            Mode = input.Mode,
            Selection = (input.Selection ?? baseRecord?.Selection)?.Clone() ?? new IpodSelection(),
            EjectWhenDone = input.EjectWhenDone ?? baseRecord?.EjectWhenDone ?? false,
            // A song kept earlier that was removed or paired this time is no longer "kept".
            KeptUnmatched = [.. (baseRecord?.KeptUnmatched ?? []).Where(id => input.ReviewChoices.GetValueOrDefault(id, ReviewChoice.Keep) == ReviewChoice.Keep),
                .. input.ReviewChoices.Where(c => c.Value == ReviewChoice.Keep).Select(c => c.Key),
                // Not ticked: it stays in the iPod's list, and isn't asked about again.
                .. plan.Gone.Select(g => g.OnIpod).Where(p => !changes.Remove.Contains(p.TrackId)).Select(p => p.DbTrackId)],
            KeptOffPlaylists = [.. baseRecord?.KeptOffPlaylists ?? []],
            Fingerprint = after.Fingerprint,
            LastSyncedUtc = DateTime.UtcNow,
        };
        record.KeptUnmatched = record.KeptUnmatched.Distinct().ToList();
        // The links now say what the first connection found; and what was synced as "Selected" is a choice of its own.
        record.Selection.FoundOnIpod = [];
        if (input.Mode == IpodSyncMode.Selected) record.Selection.FollowIpod = false;
        (input.FormatSettings ?? IpodFormatSettings.From(baseRecord)).ApplyTo(record);

        // The save returns its adds in the order given (the writer can't carry our keys without changing its output),
        // so check the counts line up before trusting the order.
        if (saved.Added.Count != changes.Add.Count)
            throw new InvalidOperationException($"the iPod reported {saved.Added.Count} added songs but {changes.Add.Count} were sent");
        var persistentIds = new Dictionary<string, ulong>();
        for (var i = 0; i < changes.Add.Count; i++)
            if (changes.Add[i].Key is { } key) persistentIds[key] = saved.Added[i].PersistentId;
        // A ticked replacement that wasn't in this save (a later batch, or its conversion failed): the iPod still has the
        // old audio and tags, so the link keeps the old file facts and the replacement is offered again.
        var sentAudio = changes.Replace.Select(r => r.Update.TrackId).ToHashSet();
        // (An unticked one isn't: the plan's link already says what it stays as, with the song's other changes.)
        var notSent = plan.Replacements.Where(r => !r.Item.Unticked && !sentAudio.Contains(r.OnIpod.TrackId)).Select(r => r.OnIpod.DbTrackId).ToHashSet();
        var oldLinks = (baseRecord?.Songs ?? []).GroupBy(l => l.IpodPersistentId).ToDictionary(g => g.Key, g => g.First());
        foreach (var link in plan.LinksAfter)
        {
            if (link.IpodPersistentId == 0)
            {
                if (!persistentIds.TryGetValue(IpodChangeSetBuilder.AddKey(link.LibraryTrackId), out var pid)) continue;   // that add didn't happen
                link.IpodPersistentId = pid;
            }
            else if (notSent.Contains(link.IpodPersistentId)) KeepOldAudio(link, oldLinks.GetValueOrDefault(link.IpodPersistentId));
            record.Songs.Add(link);
        }

        // Only playlist deletions that were in this save (playlists change with the last batch).
        var deleted = changes.Playlists.OfType<DeleteIpodPlaylist>().Select(p => p.PersistentId).ToHashSet();
        record.Playlists.AddRange((baseRecord?.Playlists ?? []).Where(p => !deleted.Contains(p.IpodPlaylistId))
            .Select(p => new IpodPlaylistLink { IpodPlaylistId = p.IpodPlaylistId, LibraryPlaylistId = p.LibraryPlaylistId }));
        foreach (var p in plan.Playlists.Where(p => p.Action == IpodPlaylistAction.Create && p.Library is not null))
            if (saved.CreatedPlaylists.TryGetValue(IpodChangeSetBuilder.PlaylistKey(p.Library!.Id), out var id))
                record.Playlists.Add(new IpodPlaylistLink { IpodPlaylistId = id, LibraryPlaylistId = p.Library.Id });
        return record;
    }

    /// <summary>The file facts of the last sync (or, without one, values that make the next plan send the audio and tags).</summary>
    private static void KeepOldAudio(IpodSongLink link, IpodSongLink? old)
    {
        link.FileSize = old?.FileSize ?? 0;
        link.FileModifiedUtc = old?.FileModifiedUtc ?? default;
        link.AudioKey = old?.AudioKey ?? "";
        link.LyricsHash = old?.LyricsHash;
        link.TagHash = old?.TagHash ?? IpodSyncPlanner.NotSent;
        link.CoverHash = old?.CoverHash;
        link.SentAs = old?.SentAs;
    }

    /// <summary>
    /// Plays and ratings go into the library; ratings that came from the iPod are written to the song files too (a file
    /// that can't be written is listed in <paramref name="problems"/>). Returns true if any file was rewritten, which
    /// changes its size or date, so the record's file facts for those songs are refreshed.
    /// </summary>
    private bool ApplyPlaysAndRatings(IpodSyncPlan plan, IpodChangeSet changes, IpodDeviceRecord record, IpodDeviceRecord? oldRecord,
        string identity, List<string> problems, bool isMix)
    {
        // A song that leaves because of the mix stays in the library: its plays on the iPod are its last chance to be counted.
        var removed = isMix ? [] : changes.Remove.ToHashSet();
        var changed = plan.PlaysAndRatings.Where(p => !removed.Contains(p.OnIpod.TrackId)).GroupBy(p => p.Song.Id).Select(g => g.First()).ToList();
        var byId = changed.ToDictionary(p => p.Song.Id);
        var before = changed.Select(p => _library.Get(p.Song.Id)).OfType<Track>()
            .ToDictionary(t => t.Id, t => (t.PlayCount, t.LastPlayedUtc, t.Rating, t.ResumeMs));
        try
        {
            // One batched update. Only the difference the sync made is applied, so plays made in DockHouse since the
            // preview are kept; last played is the later of the two.
            _library.Update(byId.Keys, t =>
            {
                var p = byId[t.Id];
                var outcome = p.Outcome.Library;
                var delta = p.LibraryBefore is { } seen ? outcome.PlayCount - seen.PlayCount : 0;
                t.PlayCount = p.LibraryBefore is null ? Math.Max(t.PlayCount, outcome.PlayCount) : Math.Max(0, t.PlayCount + delta);
                var played = outcome.LastPlayedUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(outcome.LastPlayedUnix).UtcDateTime : (DateTime?)null;
                if (played is not null && (t.LastPlayedUtc is null || played > t.LastPlayedUtc)) t.LastPlayedUtc = played;
                // A rating that came from the iPod goes into the library here too (the file is written separately below),
                // so the library and the saved notes agree even if writing the file fails.
                if (p.Outcome.RatingFromIpod || p.LibraryBefore is null || t.Rating == p.LibraryBefore.Rating) t.Rating = outcome.Rating;
                // Listened to here since the preview: that place is the newer one, and the next sync sends it.
                if (!t.IsMusic && (p.LibraryBefore is null || t.ResumeMs == p.LibraryBefore.ResumeMs)) t.ResumeMs = outcome.ResumeMs;
            }, LibraryChangeKind.StatsUpdated);
            _library.SaveNow();
        }
        catch (Exception e)
        {
            // Put the library back and roll the record's baselines back to match, so the next sync adds these plays once.
            try
            {
                _library.Update(before.Keys, t =>
                {
                    (t.PlayCount, t.LastPlayedUtc, t.Rating, t.ResumeMs) = before[t.Id];
                }, LibraryChangeKind.StatsUpdated);
            }
            catch (Exception) { /* the original failure is the one reported */ }
            var oldLinks = (oldRecord?.Songs ?? []).GroupBy(l => l.IpodPersistentId).ToDictionary(g => g.Key, g => g.First());
            var linkByLibraryId = record.Songs.GroupBy(l => l.LibraryTrackId).ToDictionary(g => g.Key, g => g.First());
            foreach (var p in changed)
            {
                if (!linkByLibraryId.TryGetValue(p.Song.Id, out var link)) continue;
                if (!oldLinks.TryGetValue(link.IpodPersistentId, out var old)) { record.Songs.Remove(link); continue; }   // no baseline: matched again next time
                var delta = p.LibraryBefore is { } seen ? p.Outcome.Library.PlayCount - seen.PlayCount : 0;
                link.PlayCount = Math.Max(0, p.Outcome.Ipod.PlayCount - delta);
                link.Rating = old.Rating;
                link.LastPlayedUnix = old.LastPlayedUnix;
                link.ResumeMs = old.ResumeMs;
            }
            try { _records.Save(identity, record); }
            catch (Exception) { problems.Add("DockHouse couldn't undo its notes either; the next sync may count some plays twice."); }
            problems.Add("DockHouse couldn't update the library's play counts (" + e.Message + "). They'll be added at the next sync.");
            return false;
        }

        var wroteFile = false;
        foreach (var group in changed.Where(p => p.Outcome.RatingFromIpod).GroupBy(p => (p.Outcome.Library.Rating + 10) / 20))
        {
            var ids = group.Select(p => p.Song.Id).ToList();
            try
            {
                var result = _tags.Apply(ids, new TagEdit { Stars = group.Key }, recordUndo: false);
                foreach (var (path, error) in result.Failures)
                    problems.Add($"Couldn't save the new rating into \"{Path.GetFileName(path)}\" ({error}). The library has the rating.");
                wroteFile |= result.Succeeded > 0;
            }
            catch (Exception e)
            {
                problems.Add("Couldn't save new ratings into the song files (" + e.Message + "). The library has the ratings.");
            }
        }

        if (!wroteFile) return false;
        var ratedFromIpod = changed.Where(p => p.Outcome.RatingFromIpod).Select(p => p.Song.Id).ToHashSet();
        foreach (var link in record.Songs)
            if (ratedFromIpod.Contains(link.LibraryTrackId) && _library.Get(link.LibraryTrackId) is { } t)
            {
                link.FileSize = t.FileSize;
                link.FileModifiedUtc = t.FileModifiedUtc;
            }
        return true;
    }

    private sealed class Inline<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

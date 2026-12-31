using System.Globalization;
using DockHouse.Core.Formats;
using DockHouse.Core.Util;
using DockHouse.IPod.ITunesDb;

namespace DockHouse.Presentation.Sync;

/// <summary>Every piece of text the iPod page shows, in one place so it can be checked and kept plain.</summary>
public static class IpodPageText
{
    public const string Unplugged = "The iPod was unplugged during the sync. Nothing was changed. Plug it back in and press Sync.";
    public const string LoadedFromBackup = "DockHouse's notes about this iPod were damaged, so it is using an older backup copy. The next sync counts plays from the iPod carefully so none are added twice.";
    public const string NeedsRecovery = "An earlier sync of this iPod was interrupted. Pressing Sync first finishes repairing it (after making a backup).";
    public const string StartFreshTitle = "Start fresh";
    public const string StartFreshQuestion = "DockHouse will forget what it knew about this iPod and match its songs with your library again. Nothing on the iPod changes until you press Sync.";
    public const string Ejected = "Your iPod was ejected. It's safe to unplug it.";
    public const string Ejecting = "Ejecting the iPod…";
    public const string Disconnected ="Your iPod was disconnected.";
    public const string Stopping = "Stopping at a safe point…";
    public const string UpToDate = "Everything is up to date.";
    /// <summary>No song changes, but there is something to look at (skipped songs, or iPod songs to review).</summary>
    public const string NothingToSync = "Nothing to sync. Some songs are skipped or need a look.";
    /// <summary>The header tag while DockHouse's notes about the iPod can't be opened (it may or may not have synced before).</summary>
    public const string RecordBusyTag = "Sync history not available right now";
    /// <summary>Shown instead of the preview while those notes can't be opened.</summary>
    public const string PreviewWaitingForRecord = "The preview will appear once DockHouse can read its notes about this iPod. Unplug the iPod and plug it back in to try again.";

    /// <summary>DockHouse's notes about the iPod couldn't be read for an unexpected reason.</summary>
    public static string RecordUnreadable(string reason) =>
        $"DockHouse couldn't read its notes about this iPod ({reason.Trim().TrimEnd('.')}). Unplug the iPod and plug it back in to try again.";

    /// <summary>"149 GB · FAT32" ("149 GB" when the format is blank).</summary>
    public static string DetailLine(long capacity, string format) =>
        string.IsNullOrWhiteSpace(format) ? TimeFormat.Size(capacity) : TimeFormat.Size(capacity) + " · " + format.Trim();

    /// <summary>"Synced Wednesday, December 9, 2026 at 4:12 PM", or "Not synced with DockHouse yet".</summary>
    public static string SyncedTag(DateTime? lastSyncedUtc, TimeZoneInfo zone, CultureInfo culture)
    {
        if (lastSyncedUtc is not { } utc) return "Not synced with DockHouse yet";
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);
        return "Synced " + local.ToString("D", culture) + " at " + local.ToString("t", culture);
    }

    /// <summary>
    /// A synced result: "Last sync: Added 12, updated 3, removed 0. Synced 4:12 PM."; otherwise (or when it stopped part way:
    /// "Stopped: 120 of 3,069 songs added. Sync again to add the rest.") the result's message.
    /// </summary>
    public static string ResultLine(IpodSyncResult result, DateTime localNow, CultureInfo culture) =>
        result.Synced && !result.Incomplete
            ? $"Last sync: Added {result.Added.ToString("N0", culture)}, updated {result.Updated.ToString("N0", culture)}, removed {result.Removed.ToString("N0", culture)}{(result.Repaired > 0 ? $", repaired {result.Repaired.ToString("N0", culture)}" : "")}{(result.Freed > 0 ? $", freed {TimeFormat.Size(result.Freed)}" : "")}. Synced {localNow.ToString("t", culture)}."
            : result.Message;

    /// <summary>Like <see cref="Unplugged"/> but without "Nothing was changed.", for when the runner had already changed the iPod.</summary>
    public const string UnpluggedAfterChange = "The iPod was unplugged during the sync. Plug it back in and press Sync; DockHouse will finish or undo what was interrupted.";

    /// <summary>A sync that didn't happen because the iPod is gone says so plainly (promising "Nothing was changed." only
    /// when the runner did); anything else keeps the runner's message.</summary>
    public static string FailureMessage(IpodSyncResult result, bool ipodStillThere) =>
        result.Synced || ipodStillThere ? result.Message
        : result.Message.Contains("Nothing was changed.") ? Unplugged : UnpluggedAfterChange;

    public static string NotEnoughSpace(long needsMore) =>
        $"Not enough space: this sync needs {TimeFormat.Size(needsMore)} more. Unselect some playlists or artists.";

    /// <summary>The overview's warning before many songs are removed.</summary>
    public static string BigRemoval(int count) =>
        $"This sync removes {count.ToString("N0", CultureInfo.CurrentCulture)} songs from your iPod. Open the Remove line to check them first.";

    /// <summary>The same when they leave for a mix.</summary>
    public static string BigSwap(int leaving, int coming) =>
        $"Your library doesn't fit on this iPod, so this sync swaps songs: {N(leaving)} leave to make room for {N(coming)} others. The songs that leave stay in your library.";

    /// <summary>"about 1,900 of 3,852 songs".</summary>
    public static string AboutSongs(int songs, int of) => $"about {N(songs)} of {TimeFormat.Count(of, "song", "songs")}";

    /// <summary>Under "Entire library" when it doesn't fit (averyislost's words); the Sync window says how they are picked (<see cref="MixHalves"/>).</summary>
    public static string Mix(IpodMixFacts mix, bool choosesFormat) =>
        $"Your library won't fit, so DockHouse will select {AboutSongs(mix.Songs, mix.Of)}."
        + (mix.Better is { } better ? $" In {IpodFormatChoices.Label(better)} all of them would fit." + (choosesFormat ? "" : " " + ChooseFormatToFit) : "");

    /// <summary>In the Sync window when the library doesn't fit (averyislost's words).</summary>
    public const string MixHalves = "Half are your most played, and half will be randomly selected on every sync.";

    private static string N(int n) => n.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>averyislost's words (Dec 31 2026). "Can be": another program or a person may have deleted the files.</summary>
    public static string ManyMissing(int count) =>
        $"{count.ToString("N0", CultureInfo.CurrentCulture)} songs appear to be missing from this iPod. This can be a warning sign of disk failure. Select them under Repairs if you want to copy them again.";

    public const string RepairsDontFit = "There isn't enough room on this iPod for the repairs, so they aren't selected. The rest can sync.";

    public const string UnusedCovers = "Unused covers";
    public static string FreeUpCovers(long bytes) => $"Free up {TimeFormat.Size(bytes)}: covers of songs that are no longer on this iPod";
    public static string NoRoomForCovers(long needed) => $"needs {TimeFormat.Size(needed)} free on the iPod while it works";
    public static string CoversNotFreed(string why) => $"The space of unused covers wasn't freed: {why}. Everything else was synced.";
    public const string MissingCovers = "Covers missing from the iPod";
    public const string MissingFiles = "Song files missing from the iPod";
    public const string MissingAndNotInLibrary = "Files missing, and not in your library";
    public const string Unlisted = "Not in the iPod's song list";
    public static string UnlistedFiles(int count, long bytes) => (count == 1 ? "1 music file on this iPod isn't" : $"{count.ToString("N0", CultureInfo.CurrentCulture)} music files on this iPod aren't")
        + $" in its song list ({TimeFormat.Size(bytes)}).";
    /// <summary>On the Sync tab while playlists made on the iPod wait there.</summary>
    public static string OnTheGoWaiting(int n) => (n == 1 ? "An On-The-Go playlist made on this iPod is" : $"{n:N0} On-The-Go playlists made on this iPod are")
        + " kept as " + (n == 1 ? "an ordinary playlist" : "ordinary playlists") + " with the next sync. After that, you can import " + (n == 1 ? "it" : "them") + " under On This iPod.";
    public const string SyncWithoutPlaysTitle = "Sync without those plays?";
    public const string SyncWithoutPlaysQuestion = "Plays, skips and ratings made on the iPod since its last sync will be lost. Your songs, playlists and everything DockHouse already knows stay. Nothing on the iPod changes until you press Sync.";
    public const string PlaysLeftOut = "The next sync leaves out the plays, skips and ratings made on the iPod since its last sync, because DockHouse can't read them.";
    public static string PlaylistsSetAside(int n) =>
        (n == 1 ? "A playlist made on the iPod couldn't be read, so it was" : $"{n:N0} playlists made on the iPod couldn't be read, so they were") + " left out. Your songs and other playlists are fine.";
    public const string EmptyEntries = "Playlists with songs that no longer exist";

    /// <summary>"58.3 GB free now, 52.4 GB free after".</summary>
    public static string FreeNowAndAfter(IpodCapacity c) => c.ThisSync == 0
        ? $"{TimeFormat.Size(c.Free)} free"
        : $"{TimeFormat.Size(c.Free)} free now, {TimeFormat.Size(Math.Max(0, c.FreeAfter))} free after";

    public const string BelowFormatTitle = "Some songs won't be converted";

    /// <summary>
    /// The warning for albums or playlists with songs below their own format. Each is named in <see cref="BelowFormatLine"/>
    /// when there are several.
    /// </summary>
    public static string BelowFormat(IReadOnlyList<IpodBelowFormat> below)
    {
        const string why = "Converting up would make the files bigger, not better, so the iPod gets the originals.";
        if (below.Count != 1) return $"{TimeFormat.Count(below.Count, "album or playlist has", "albums and playlists have")} songs below the format chosen for them. {why}";
        var b = below[0];
        return $"{CountBelow(b)} in “{b.Name}” {(b.Below == 1 ? "is" : "are")} already below {FormatTag(b.Choice)}. {why}";
    }

    /// <summary>"Artist – Album (MP3 320): 7 of 12 songs".</summary>
    public static string BelowFormatLine(IpodBelowFormat b) => $"{b.Name} ({FormatTag(b.Choice)}): {CountBelow(b)}";

    /// <summary>"12 songs" when that is all of them, else "7 of 12 songs".</summary>
    private static string CountBelow(IpodBelowFormat b) => b.Below == b.Total
        ? TimeFormat.Count(b.Total, "song", "songs")
        : $"{b.Below.ToString("N0", CultureInfo.CurrentCulture)} of {TimeFormat.Count(b.Total, "song", "songs")}";

    public static string ReadFailed(string reason) =>
        $"DockHouse couldn't read this iPod ({reason.Trim().TrimEnd('.')}). Unplug it, plug it back in, and try again.";

    /// <summary>A restored iPod: DockHouse can only add to a song list that is there.</summary>
    public const string NoSongList = "This iPod has no song list yet, which is normal after a restore. DockHouse can't make the first one. "
        + "Add a song to the iPod with iTunes or MediaMonkey, eject it and plug it in again. After that, DockHouse can sync it.";

    public static string EjectFailed(string reason) => "DockHouse couldn't eject the iPod. " + reason;

    /// <summary>Why Sync is off (shown next to the button).</summary>
    public const string PreviewWorking = "Working out the preview…";
    public const string Reading = "Reading the iPod…";
    public const string NeedsStartFreshFirst = "Press Start fresh before syncing.";
    public const string NoIdentity = "DockHouse can't tell which iPod this is, so it won't write to it.";
    /// <summary>The preview changed just as Sync now was pressed.</summary>
    public const string PreviewChanged = "The preview changed just before the sync started. Open Sync… and check it again. Nothing was changed.";
    /// <summary>Added to the result line when "Eject when done" couldn't run because the iPod was being read again.</summary>
    public const string EjectSkipped = "DockHouse didn't eject the iPod because it was still reading it. Press Eject when you're ready.";
    /// <summary>Shown before the first progress report arrives.</summary>
    // ---------- On This iPod ----------

    public const string BusyNow = "DockHouse is busy with this iPod.";
    public const string NotNoted = "DockHouse couldn't save where these came from. The next sync finds the songs by name instead.";
    public const string SyncFirst = "DockHouse is using a backup copy of what it knows about this iPod. Sync it once, then try again.";
    public static string WorkStopped(string reason) => "Something went wrong: " + reason;

    /// <summary>"Kept off this iPod: Gym, Run and 2 more. …"</summary>
    public static string KeptOff(IReadOnlyList<string> names) =>
        $"Kept off this iPod: {string.Join(", ", names.Take(3))}{(names.Count > 3 ? $" and {names.Count - 3:N0} more" : "")}. Change this under On This iPod.";
    public static string Allowed(string name) => $"\"{name}\" can go on this iPod again with the next sync.";

    /// <summary>"42 songs · Smart playlist · 4 songs not in your library". Only playlists DockHouse lacks are listed, so it doesn't say so.</summary>
    public static string PlaylistLine(IpodListedPlaylist p)
    {
        if (p.Kind == IpodPlaylistKind.Folder) return "Folder";
        var parts = new List<string> { TimeFormat.Count(p.Songs.Count, "song", "songs") };
        if (p.Kind == IpodPlaylistKind.Podcasts) return parts[0];
        if (p.Kind == IpodPlaylistKind.Smart) parts.Add("Smart playlist");
        if (p.Kind == IpodPlaylistKind.Genius) parts.Add("Genius playlist");
        if (p.Missing > 0) parts.Add($"{TimeFormat.Count(p.Missing, "song", "songs")} not in your library");
        return string.Join(" · ", parts);
    }

    public static string WillCopy(int songs, long bytes, string folder) =>
        $"{TimeFormat.Count(songs, "song", "songs")} ({TimeFormat.Size(bytes)}) will be copied to {folder} first.";
    /// <param name="onIpodToo">The next sync makes the iPod's playlist the same.</param>
    public static string WillLack(int songs, bool onIpodToo) => $"{TimeFormat.Count(songs, "song", "songs")} will be left out."
        + (onIpodToo ? " The next sync then makes the playlist on your iPod the same." : "");

    /// <summary>"Song — Artist", for lists and messages.</summary>
    public static string SongName(IpodTrack s) =>
        (string.IsNullOrWhiteSpace(s.Title) ? "Untitled song" : s.Title!) + (string.IsNullOrWhiteSpace(s.Artist) ? "" : " — " + s.Artist);

    public static string RemoveTitle(IReadOnlyList<IpodListedPlaylist> p, IReadOnlyList<IpodOnlySong> s) => (p.Count, s.Count) switch
    {
        (1, 0) => "Remove this playlist from your iPod?",
        (_, 0) => $"Remove {p.Count:N0} playlists from your iPod?",
        (0, 1) => "Remove this song from your iPod?",
        (0, _) => $"Remove {s.Count:N0} songs from your iPod?",
        _ => $"Remove {TimeFormat.Count(p.Count, "playlist", "playlists")} and {TimeFormat.Count(s.Count, "song", "songs")} from your iPod?",
    };

    /// <summary>"1 playlist and 3 songs (12 MB)": what is ticked, for the Import and Remove windows.</summary>
    public static string WhatTicked(int playlists, IReadOnlyList<IpodOnlySong> songs)
    {
        var parts = new List<string>();
        if (playlists > 0) parts.Add(TimeFormat.Count(playlists, "playlist", "playlists"));
        if (songs.Count > 0) parts.Add($"{TimeFormat.Count(songs.Count, "song", "songs")} ({TimeFormat.Size(songs.Sum(x => (long)x.Song.Size))})");
        return string.Join(" and ", parts);
    }

    /// <summary>The Import window's question; <paramref name="songs"/> includes the songs the playlists need.</summary>
    public static string ImportQuestion(int playlists, IReadOnlyList<IpodOnlySong> songs) => $"Import {WhatTicked(playlists, songs)} to DockHouse?";

    /// <summary>What the Import window says under its lines.</summary>
    public static IReadOnlyList<string> ImportNotes(int songs, string? folder, string? lacking)
    {
        var notes = new List<string>();
        if (songs > 0 && folder is not null) notes.Add((songs == 1 ? "The song is copied to " : "The songs are copied to ") + folder + ".");
        if (lacking is not null) notes.Add(lacking);
        notes.Add("Nothing on your iPod changes.");
        return notes;
    }

    /// <summary>What the Remove window says under its lines (the warning about songs is <see cref="RemoveWarning"/>).</summary>
    public static IReadOnlyList<string> RemoveNotes(IReadOnlyList<IpodListedPlaylist> p, IReadOnlyList<IpodOnlySong> s)
    {
        var notes = new List<string> { "This happens right away." };
        if (p.Count > 0)
            notes.Add((s.Count > 0 ? "Other songs of the playlists stay on the iPod." : "The songs stay on the iPod.")
                + (p.All(x => x.LibraryPlaylist is null) ? "" : p.Count == 1 ? " The playlist stays in DockHouse, and syncs leave it off this iPod from now on."
                    : " Playlists that are also in DockHouse stay there, and syncs leave them off this iPod from now on."));
        return notes;
    }

    /// <summary>Songs not in the library are deleted for good; null without songs. <paramref name="inLibrary"/> more are copies of songs in the library.</summary>
    public static string? RemoveWarning(int songs, int inLibrary = 0) => songs switch
    {
        0 when inLibrary == 0 => null,
        0 => inLibrary == 1 ? "The file is deleted from the iPod. The song is in your DockHouse library." : "The files are deleted from the iPod. The songs are in your DockHouse library.",
        _ when inLibrary > 0 => $"The songs are deleted from the iPod. {(songs == 1 ? "1 of them isn't" : $"{songs:N0} of them aren't")} in your DockHouse library, so {(songs == 1 ? "it" : "they")} will be gone for good unless you import {(songs == 1 ? "it" : "them")} first.",
        1 => "The song is deleted from the iPod. It isn't in your DockHouse library, so it will be gone for good unless you import it first.",
        _ => "The songs are deleted from the iPod. They aren't in your DockHouse library, so they will be gone for good unless you import them first.",
    };

    public const string Starting = "Starting the sync…";

    // ---------- First connection ----------

    public const string Matching = "Matching the songs on this iPod with your library…";
    public const string LibraryEmpty = "Add your music to DockHouse first, so it can be matched with this iPod.";

    /// <summary>
    /// "First time with this iPod. 3,401 of its 3,512 songs match your library. 111 aren't in your library and will be
    /// kept unless you choose otherwise in Review."; with <paramref name="selected"/> "… and are ticked below".
    /// </summary>
    public static string FirstTime(IpodFirstMatchResult found, bool selected, bool startedFresh)
    {
        if (found.SongsOnIpod == 0) return "This iPod has no music yet. Choose what to sync.";
        var ticked = selected && found.Matched > 0;
        var of = found.Matched == found.SongsOnIpod && found.SongsOnIpod > 1 ? $"All its {Number(found.SongsOnIpod)} songs match"
            : $"{Number(found.Matched)} of its {TimeFormat.Count(found.SongsOnIpod, "song", "songs")} {(found.Matched == 1 ? "matches" : "match")}";
        var line = (startedFresh ? "" : "First time with this iPod. ") + $"{of} your library{(ticked ? found.Matched == 1 ? " and is ticked below" : " and are ticked below" : "")}.";
        if (found.NotInLibrary > 0)
            line += $" {Number(found.NotInLibrary)} {(found.NotInLibrary == 1 ? "isn't" : "aren't")} in your library and will be kept unless you choose otherwise in Review.";
        if (found.Unsure > 0)
            line += $" {Number(found.Unsure)} could be more than one song in your library: choose which in Review.";
        return line;
    }

    /// <summary>The runner (or something under it) threw instead of returning a result.</summary>
    public static string SyncStopped(string reason) => "The sync stopped: " + reason;

    /// <summary>The Review dialog's opening line.</summary>
    public static string ReviewSummary(int count, int duplicates = 0) => (count == 1
        ? "1 song on your iPod isn't matched with your library. Keep it, remove it, or pair it with a library song."
        : $"{count.ToString("N0", CultureInfo.CurrentCulture)} songs on your iPod aren't matched with your library. Keep them, remove them, or pair each with a library song.")
        + (duplicates == 0 ? "" : duplicates == 1 ? " 1 looks like a duplicate and is listed first." : $" {duplicates.ToString("N0", CultureInfo.CurrentCulture)} look like duplicates and are listed first.");

    /// <summary>The Review button that pairs all extra copies; 0 = all of them have been dealt with.</summary>
    public static string PairExtraCopies(int count) => count switch
    {
        0 => "Pair extra copies",
        1 => "Pair 1 extra copy",
        _ => $"Pair {count.ToString("N0", CultureInfo.CurrentCulture)} extra copies",
    };

    /// <summary>What a Review song looks like (<see cref="IpodLikelyDuplicates"/>), or null. <paramref name="song"/>: the library song, with its album.</summary>
    public static string? Likeness(IpodLikeness kind, string? song) => kind switch
    {
        IpodLikeness.ExtraCopy => $"Duplicate? Looks like an extra copy of {song}, which is already on the iPod.",
        IpodLikeness.Twice => song is null ? "Duplicate? This song is on the iPod twice." : "Duplicate? This song is on the iPod twice: pair one copy and remove the other.",
        IpodLikeness.InLibrary => $"Looks like {song} in your library, which isn't on the iPod yet.",
        _ => null,
    };

    /// <summary>A Review row's reason: "Not in your library" or "2 possible matches in your library", "· you chose to keep it".</summary>
    public static string ReviewReason(int candidates, bool keptBefore = false) => (candidates == 0
        ? "Not in your library"
        : TimeFormat.Count(candidates, "possible match", "possible matches") + " in your library") + (keptBefore ? " · you chose to keep it" : "");

    /// <summary>A Review row paired with a library song that is on the iPod already.</summary>
    public static string ExtraCopyOf(string song) => $"Extra copy of {song}, which is already on the iPod. This copy will be removed; its plays and rating are kept.";

    /// <summary>Why extra copies are removed, in the overview.</summary>
    public const string ExtraCopies = "Extra copies of songs that are already on the iPod.";

    /// <summary>"1,204 songs · 5.1 GB · fits" or "… · doesn't fit".</summary>
    public static string PickerTotal(int songs, long bytes, bool fits) =>
        RowCount(songs, bytes) + (fits ? " · fits" : " · doesn't fit");

    // ---------- Rows of the Selected lists ----------

    /// <summary>The line under an artist: "All albums, and new ones", "1 of 4 albums" or "12 songs · 276 MB".</summary>
    public static string ArtistLine(IpodTickInfo tick, int songs, long bytes) => tick.Tick switch
    {
        IpodTick.All => "All albums, and new ones",
        IpodTick.Some => $"{Number(tick.Chosen)} of {TimeFormat.Count(tick.Of, "album", "albums")}",
        _ => RowCount(songs, bytes),
    };

    /// <summary>The line under an album: "5 of 12 songs" when only some are chosen, else "12 songs · 276 MB".</summary>
    public static string AlbumLine(IpodTickInfo tick, int songs, long bytes) => tick.Tick == IpodTick.Some
        ? $"{Number(tick.Chosen)} of {TimeFormat.Count(tick.Of, "song", "songs")}"
        : RowCount(songs, bytes);

    /// <summary>"3 songs still sync from Recently Added", "1 song still syncs from Road trip and 2 more".</summary>
    public static string StillSyncsFrom(int songs, IReadOnlyList<string> from) =>
        $"{TimeFormat.Count(songs, "song still syncs", "songs still sync")} from {from[0]}" + (from.Count > 1 ? $" and {Number(from.Count - 1)} more" : "");

    private static string Number(int n) => n.ToString("N0", CultureInfo.CurrentCulture);

    // ---------- The format setting ----------

    /// <summary>
    /// The line under "Target format": what is converted, and how many of this iPod's MP3 and AAC songs aren't (at or
    /// below the target).
    /// </summary>
    public static string TargetLine(IpodFormatChoice target, int staying)
    {
        var lossy = IpodFormatChoices.IsLossy(target);
        var line = lossy
            ? $"Lossless songs and anything in the current Library above {IpodFormatChoices.Kbps(target)} kbps are converted."
            : "Lossless songs in the current Library are converted to ALAC.";
        if (staying <= 0) return line;
        var one = staying == 1;
        return $"{line} {TimeFormat.Count(staying, "song", "songs")} {(one ? "is" : "are")} already {(lossy ? "at or below it" : "in a smaller format")} and {(one ? "stays as it is" : "stay as they are")}.";
    }

    /// <summary>Under "Move featured artists to song names on this iPod".</summary>
    public const string GuestsLine = "Changes only this iPod, not your library or music files.";
    /// <summary>Under "Choose target format" while it is off: what DockHouse does by itself.</summary>
    public const string AutoFormatLine = "Incompatible songs are automatically converted to the highest available iPod-compatible format.";

    /// <summary>Added to the won't-fit warning while "Choose target format" is off.</summary>
    public const string ChooseFormatToFit = "Turn on \"Choose target format\" to pick a smaller one.";

    /// <summary>Shown under the format setting when ffmpeg wasn't found.</summary>
    public const string ConverterMissing = "The converter (ffmpeg) isn't included in this copy of DockHouse, so songs that need converting are skipped.";

    /// <summary>A playlist or album with its own format that has left the library.</summary>
    public static string MissingOverride(string name) => name + " (not in library)";

    /// <summary>The small tag on a row with its own format: "ALAC", "AAC 256", "MP3 192".</summary>
    public static string FormatTag(IpodFormatChoice choice) =>
        choice == IpodFormatChoice.Alac ? "ALAC" : $"{(IpodFormatChoices.IsAac(choice) ? "AAC" : "MP3")} {IpodFormatChoices.Kbps(choice)}";

    /// <summary>The Format menu's last line: "Use the default format (AAC 256 kbps)".</summary>
    public static string UseDefaultFormat(IpodFormatChoice main) => $"Use the default format ({IpodFormatChoices.Label(main)})";

    /// <summary>The title of the window that lists every playlist and album with its format.</summary>
    public const string FormatsWindowTitle = "Formats for albums and playlists";

    /// <summary>
    /// The line under the format setting: "2 albums and 1 playlist use their own format", "1 album uses its own
    /// format", or "Albums and playlists can have their own format" when none do.
    /// </summary>
    public static string FormatExceptions(int albums, int playlists)
    {
        if (albums <= 0 && playlists <= 0) return "Albums and playlists can have their own format";
        var parts = new List<string>(2);
        if (albums > 0) parts.Add(TimeFormat.Count(albums, "album", "albums"));
        if (playlists > 0) parts.Add(TimeFormat.Count(playlists, "playlist", "playlists"));
        var one = Math.Max(albums, 0) + Math.Max(playlists, 0) == 1;
        return string.Join(" and ", parts) + (one ? " uses its own format" : " use their own format");
    }

    /// <summary>The link after <see cref="FormatExceptions"/>: "Show…" when some have their own format, else "Choose…".</summary>
    public static string FormatExceptionsLink(bool any) => any ? "Show…" : "Choose…";

    /// <summary>The right-click menu's Format line (with its access key) for one row.</summary>
    public const string FormatMenu = "_Format";

    /// <summary>The Format line when it acts on every ticked row of a list: "_Format (5 albums)", "_Format (1 playlist)".</summary>
    public static string FormatMenuFor(int count, bool playlists)
    {
        var kind = playlists ? (count == 1 ? "playlist" : "playlists") : (count == 1 ? "album" : "albums");
        return $"{FormatMenu} ({count.ToString("N0", CultureInfo.CurrentCulture)} {kind})";
    }

    /// <summary>"Artist – Album" for an album override ("(no album)" when blank).</summary>
    public static string AlbumName(string artist, string album) =>
        (string.IsNullOrWhiteSpace(artist) ? "Unknown artist" : artist.Trim()) + " – " + (string.IsNullOrWhiteSpace(album) ? "(no album)" : album.Trim());

    /// <summary>"12 songs · 48 MB" / "1 song · 4 MB".</summary>
    public static string RowCount(int songs, long bytes) =>
        TimeFormat.Count(songs, "song", "songs") + " · " + TimeFormat.Size(bytes);
}

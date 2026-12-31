using DockHouse.Core.Models;
using DockHouse.IPod.Device;
using DockHouse.Presentation.Mvvm;
using DockHouse.Presentation.Sync;

namespace DockHouse.Presentation.ViewModels;

/// <summary>What keeps an iPod's page busy.</summary>
/// <remarks><see cref="Remove"/>: playlists and/or songs taken off the iPod.</remarks>
public enum IpodWork { Sync, Import, Remove, BackUp, Restore, SetUp, Erase, Rename }

public enum IpodPageTab { Sync, Contents, Backups }

/// <summary>
/// The On This iPod tab: when its lists are made again, and running what it starts (importing songs and playlists, removing
/// playlists). The lists and ticks are in <see cref="IpodContentsViewModel"/>. Like a sync, each of these sets
/// <see cref="IsSyncing"/>, so only one thing runs at a time and Stop, progress, unplugging and closing work the same.
/// </summary>
public sealed partial class IpodPageViewModel
{
    private bool _contentsStale = true;
    private int _contentsVersion;

    /// <summary>The On This iPod tab.</summary>
    public IpodContentsViewModel Contents { get; }

    private IpodPageTab _tab;

    private void Show(IpodPageTab tab)
    {
        if (_tab == tab) return;
        _tab = tab;
        foreach (var name in new[] { nameof(ShowsSync), nameof(ShowsContents), nameof(ShowsBackups), nameof(ShowsResult), nameof(ShowsSyncButton),
            nameof(ShowsContentsButtons), nameof(ShowsBackupsButtons) }) OnPropertyChanged(name);
        if (ShowsContents && _contentsStale) ScheduleContents();
        if (ShowsBackups && _backupsStale) ScheduleBackups();
    }

    /// <summary>The On This iPod tab is in front. (The tab buttons set false when another is chosen, before or after that one is set.)</summary>
    public bool ShowsContents
    {
        get => _tab == IpodPageTab.Contents;
        set { if (value) Show(IpodPageTab.Contents); else if (ShowsContents) Show(IpodPageTab.Sync); }
    }

    /// <summary>The Sync tab is in front.</summary>
    public bool ShowsSync { get => _tab == IpodPageTab.Sync; set { if (value) Show(IpodPageTab.Sync); } }

    /// <summary>The header shows Sync… (only on the Sync tab; Stop takes its place while anything runs).</summary>
    public bool ShowsSyncButton => ShowsSync && !IsSyncing && !NeedsSetup;
    /// <summary>The header shows Remove from iPod… and Import… (only on the On This iPod tab, and not while anything runs).</summary>
    public bool ShowsContentsButtons => ShowsContents && !IsSyncing && !NeedsSetup;

    /// <summary>Compares the iPod with the library again, in the background; later, if the tab can't be seen now.</summary>
    private void ScheduleContents()
    {
        if (!ShowsContents || !IsActive || IsSyncing || IsLoading || _look is not { } look)
        {
            _contentsStale = true;
            return;
        }
        _contentsStale = false;
        var version = Next(ref _contentsVersion);
        var record = _record;
        Contents.IsWorking = true;
        StartJob(Contents.IsReady ? Options.Debounce : TimeSpan.Zero, () => Is(ref _contentsVersion, version), () =>
        {
            var library = _library.Snapshot();
            var contents = IpodContents.Make(look.Snapshot, library, _library.Playlists, record);
            var files = look.Snapshot.Check.Unlisted;
            // Their names are read from the files, which can take a while the first time: the rest is shown meanwhile.
            var later = files.Count > 0 && !IpodUnlisted.IsKnown(files, _unlistedTags);
            if (files.Count > 0 && !later && IpodUnlisted.Read(Root, files, library, _unlistedTags, () => true) is { } unlisted) contents = contents.With(unlisted);
            return () =>
            {
                Contents.IsWorking = later;
                Contents.Show(look.Snapshot, contents);
                if (later) ReadUnlisted(look, contents, version);
            };
        });
    }

    /// <summary>The tags of the files the song list doesn't name, kept while the page is open.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IpodMusicFile, Track> _unlistedTags = new();

    private void ReadUnlisted(IpodLook look, IpodContents contents, int version)
    {
        bool Wanted() => Is(ref _contentsVersion, version);
        StartJob(TimeSpan.Zero, Wanted, () =>
        {
            var unlisted = IpodUnlisted.Read(look.Snapshot.Root, look.Snapshot.Check.Unlisted, _library.Snapshot(), _unlistedTags, Wanted);
            return () =>
            {
                Contents.IsWorking = false;
                if (unlisted is not null) Contents.Show(look.Snapshot, contents.With(unlisted));
            };
        });
    }

    /// <summary>"12 music files on this iPod aren't in its song list (84 MB).", with Show; or null.</summary>
    public string? UnlistedNotice => _look?.Snapshot.Check.Unlisted is { Count: > 0 } files ? IpodPageText.UnlistedFiles(files.Count, files.Sum(f => f.Size)) : null;
    /// <summary>There is something to say above the choices.</summary>
    public bool HasNotices => Notices.Count > 0 || UnlistedNotice is not null;
    /// <summary>Opens On This iPod with those files unfolded.</summary>
    public RelayCommand ShowUnlistedCommand { get; }

    private void ShowUnlisted()
    {
        Contents.OpenUnlisted();
        ShowsContents = true;
    }

    /// <summary>Why nothing can be copied from this iPod now, or null.</summary>
    internal string? WhyNotRead() => WhyBusy() ?? LoadProblem ?? (IsLoading || _look is null ? IpodPageText.Reading : null);

    /// <summary>Why nothing at all can be done with this iPod now, or null.</summary>
    private string? WhyBusy() =>
        _disposed || IsUnplugged ? IpodPageText.Disconnected
        : IsSyncing ? IpodPageText.BusyNow
        : IsEjected ? IpodPageText.Ejected
        : IsEjecting ? IpodPageText.Ejecting
        : null;

    /// <summary>The snapshot is what was last read from the iPod.</summary>
    internal bool IsLatest(IpodSnapshot? snapshot) => snapshot is not null && ReferenceEquals(snapshot, _look?.Snapshot);

    /// <summary>Why playlists can't be removed from this iPod now, or null: what a sync needs, but not a library.</summary>
    internal string? WhyNotChange() => WhyNotRead() ?? (WhyNoOverview() is { } reason && reason != IpodPageText.LibraryEmpty ? reason : null);

    /// <summary>"Kept off this iPod: Gym. …" on the Sync tab, so a playlist that doesn't sync isn't a riddle.</summary>
    private string? KeptOffNotice()
    {
        if (_record is not { KeptOffPlaylists.Count: > 0 } record) return null;
        var names = _library.Playlists.Where(p => record.KeptOffPlaylists.Contains(p.Id)).Select(p => p.Name).ToList();
        return names.Count == 0 ? null : IpodPageText.KeptOff(names);
    }

    internal IpodImportRequest ImportRequest(IpodSnapshot snapshot, IpodContents contents, IReadOnlyList<ulong> songs,
        IReadOnlyList<IpodListedPlaylist> playlists, bool complete) =>
        new(snapshot, contents, songs, playlists, complete, ImportFolder, IpodImportSettings.Layout(Options.Settings), Options.Zone);

    internal string? ImportFolder => IpodImportSettings.Folder(Options.Settings, _library.WatchFolders);
    internal string? PickImportFolder() => _ui.PickFolder("Choose the folder to copy songs from your iPod to");

    /// <summary>Copies songs and makes playlists, then notes in the iPod's record what came from where.</summary>
    internal Task ImportAsync(IpodImportRequest request)
    {
        var identity = _identity;
        IpodImportNotes? notes = null;
        return RunWorkAsync(IpodWork.Import, "Starting the import…", (progress, ct) =>
        {
            var outcome = new IpodImporter(_library, _access).Run(request, progress, ct);
            notes = outcome.Notes;
            if (identity is null || !notes.Any) return outcome.Result;
            var noted = false;
            try { noted = _access.SaveImported(identity, notes); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
            return noted ? outcome.Result : outcome.Result with { Problems = [.. outcome.Result.Problems, IpodPageText.NotNoted] };
        }, () => TakeInImported(notes));
    }

    /// <summary>The choices on screen get the same ticks as the record: "Selected music" keeps what was imported.</summary>
    private void TakeInImported(IpodImportNotes? notes)
    {
        if (notes is not { Any: true } || !_choicesLoaded) return;
        if (_selection.FollowIpod)
        {
            // The ticks are what is on the iPod: the reload that follows works them out again.
            _followStart = _followStart.Clone();
            notes.Tick(_followStart);
            _choicesLoaded = false;
            return;
        }
        var selection = _selection.Clone();
        notes.Tick(selection);
        _selection = selection;
        _selectionVersion++;
    }

    /// <summary>The Import or Remove window while it is open, else null.</summary>
    private IpodContentsActionViewModel? _contentsAction;

    /// <summary>Shows what an import or removal will do; true if the person pressed Import now or Remove now.</summary>
    internal bool AskWithWindow(IpodContentsActionViewModel action)
    {
        if (_disposed) return false;
        _contentsAction = action;
        try { _ui.ShowIpodContentsAction(action); }
        finally
        {
            _contentsAction = null;
            action.Close();
        }
        return action.Accepted && !_disposed;
    }

    /// <summary>Shows what will go, then takes playlists and songs (with their files) off the iPod right away, in one save.</summary>
    internal Task RemoveAsync(IReadOnlyList<IpodListedPlaylist> playlists, IReadOnlyList<IpodOnlySong> songs)
    {
        if (playlists.Count + songs.Count == 0 || WhyNotChange() is not null || _identity is not { } identity) return Task.CompletedTask;
        if (!AskWithWindow(IpodContentsActionViewModel.ForRemove(Name, playlists, songs))) return Task.CompletedTask;
        // The window is modal, but an unplug can still close this page while it is open.
        if (WhyNotChange() is not null) return Task.CompletedTask;
        var lists = playlists.Select(p => new IpodPlaylistToRemove(p.Id, p.Name, p.LibraryPlaylist?.Id)).ToList();
        var gone = songs.Select(s => new IpodSongToRemove(s.Id, IpodPageText.SongName(s.Song)) { File = s.File }).ToList();
        return RunWorkAsync(IpodWork.Remove, "Removing from your iPod…", (progress, ct) => _access.RemoveFromIpod(Root, identity, lists, gone, progress, ct));
    }

    /// <summary>A playlist that was kept off the iPod may be synced again.</summary>
    internal async Task AllowPlaylistAsync(Playlist playlist)
    {
        if (WhyNotRead() is not null || _identity is not { } identity) return;
        string? error = null;
        await FlushChoicesAsync().ConfigureAwait(true);
        var allow = Task.Run(() =>
        {
            try { if (!_access.AllowPlaylist(identity, playlist.Id)) error = IpodPageText.SyncFirst; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { error = e.Message; }
        });
        Track(allow);
        await allow.ConfigureAwait(true);
        if (_disposed || IsSyncing) return;   // a sync started meanwhile reads the record itself, and the reload after it
        ShowResult(error ?? IpodPageText.Allowed(playlist.Name), problem: error is not null, only: IpodPageTab.Contents);
        Problems = [];
        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>Runs one import, removal, backup or restore like a sync, shows how it ended and reads the iPod again.</summary>
    private async Task RunWorkAsync(IpodWork kind, string step, Func<IProgress<IpodSyncProgress>, CancellationToken, IpodWorkResult> work, Action? whenDone = null)
    {
        // Without a song list there is nothing to read, and that is what these two are for.
        if ((kind is IpodWork.SetUp or IpodWork.Erase ? WhyBusy() : WhyNotRead()) is not null) return;
        var cts = StartWork(kind, step);
        IpodWorkResult result;
        try
        {
            await FlushChoicesAsync().ConfigureAwait(true);
            var progress = new CoalescingProgress(this);
            result = await Task.Run(() => work(progress, cts.Token)).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            result = new IpodWorkResult(false, IpodPageText.WorkStopped(e.Message), []);
        }
        Task? load = null;
        lock (_applyGate)
        {
            _syncCts = null;
            IsStopping = false;
            if (!_disposed)
            {
                var failed = !result.Done && !cts.IsCancellationRequested;
                LastSyncFailed = failed;
                ShowResult(result.Message, problem: failed, only: kind switch
                {
                    IpodWork.SetUp or IpodWork.Erase or IpodWork.Rename => null,
                    IpodWork.BackUp or IpodWork.Restore => IpodPageTab.Backups,
                    _ => IpodPageTab.Contents,
                });
                Problems = result.Problems;
                whenDone?.Invoke();
                (_contentsStale, _backupsStale) = (true, true);
                if (!IsUnplugged) load = LoadAsync();
            }
            IsSyncing = false;
        }
        if (_disposed) return;
        if (IsUnplugged) Finished?.Invoke(this, EventArgs.Empty);
        else if (load is not null) await load.ConfigureAwait(true);
    }
}

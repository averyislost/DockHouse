using DockHouse.IPod.Device;
using DockHouse.Presentation.Mvvm;
using DockHouse.Presentation.Sync;

namespace DockHouse.Presentation.ViewModels;

/// <summary>Set Up… (an iPod without a song list, as after a restore) and Erase…. Both set <see cref="IsSyncing"/>, like a sync.</summary>
public sealed partial class IpodPageViewModel
{
    /// <summary>The iPod has no song list: what can be done about it. Null = it has one, or can't be read at all.</summary>
    private IpodSetupLook? _setup;
    private bool _isLookingAtDisk;

    public RelayCommand SetUpCommand { get; }
    public RelayCommand EraseCommand { get; }

    /// <summary>The page shows the setup part instead of its tabs.</summary>
    public bool NeedsSetup => _setup is not null;
    public bool ShowsSetUp => _setup is { WhyNotSetUp: null } && !IsSyncing;
    /// <summary>On the setup part: only when setting up won't do.</summary>
    public bool ShowsEraseInSetup => _setup is { WhyNotSetUp: not null, WhyNotErase: null } && !IsSyncing;
    /// <summary>Erase… is offered on the Backups tab.</summary>
    public bool HasErase => _access.Setup is not null;

    private LoadResult ReadWithoutSongList()
    {
        if (_access.Setup is not { } access) return new LoadResult(null, IpodPageText.NoSongList, null, null, null);
        try
        {
            var look = access.Look(Root);
            return new LoadResult(null, look.WhyNotSetUp is null ? IpodEraseText.NoSongList : IpodEraseText.CantSetUp(look), null, null, null) { Setup = look };
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return new LoadResult(null, IpodPageText.ReadFailed(e.Message), null, null, null); }
    }

    private void ShowSetup(IpodSetupLook? setup)
    {
        _setup = setup;
        if (setup is not null)
        {
            // Nothing read earlier holds any more.
            (_look, _identity) = (null, null);
            Name = setup.Name;
            ModelLine = setup.Model.DisplayName ?? "";
            PictureShape = IpodPicture.ShapeFor(setup.Model);
            PictureColors = IpodFinish.For(setup.Model);
            DetailLine = IpodPageText.DetailLine(setup.CapacityBytes, setup.Format);
        }
        SetupChanged();
    }

    private void SetupChanged()
    {
        foreach (var name in new[] { nameof(NeedsSetup), nameof(ShowsSetUp), nameof(ShowsEraseInSetup), nameof(EraseOffReason),
            nameof(ShowsSyncButton), nameof(ShowsContentsButtons), nameof(ShowsBackupsButtons) }) OnPropertyChanged(name);
        SetUpCommand.RaiseCanExecuteChanged();
        EraseCommand.RaiseCanExecuteChanged();
        RenameCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Why the iPod can't be set up now, or null.</summary>
    internal string? WhyNotSetUp() => WhyBusy() ?? (IsLoading ? IpodPageText.Reading : _setup is null ? "" : _setup.WhyNotSetUp);

    internal string? WhyNotErase()
    {
        if (_access.Setup is not { } access) return "";
        if (_isLookingAtDisk) return IpodPageText.Reading;
        if (WhyBusy() is { } busy) return busy;
        if (IsLoading) return IpodPageText.Reading;
        if (_setup is not null) return _setup.WhyNotErase;
        if (WhyNotRead() is { } reason) return reason;
        return _identity is null ? _look!.IdentityProblem ?? IpodPageText.NoIdentity : access.WhyNot(_look!.Model);
    }

    /// <summary>Why the Erase… button is off (its tooltip), or null.</summary>
    public string? EraseOffReason => WhyNotErase() is { Length: > 0 } reason ? reason : null;

    internal Task SetUpAsync()
    {
        if (WhyNotSetUp() is not null || _setup is not { Identity: { } identity } setup || _access.Setup is not { } access) return Task.CompletedTask;
        if (_ui.Prompt(IpodEraseText.SetUpTitle, IpodEraseText.SetUpQuestion, setup.Name)?.Trim() is not { Length: > 0 } name) return Task.CompletedTask;
        // The window is modal, but an unplug can still close this page while it is open.
        if (WhyNotSetUp() is not null || !ReferenceEquals(_setup, setup)) return Task.CompletedTask;
        return RunWorkAsync(IpodWork.SetUp, "Setting up your iPod", (progress, _) => access.SetUp(Root, identity, name, progress), ForgetWhatWasOnIt);
    }

    /// <summary>Nothing is on the iPod any more, so nothing counts as found there.</summary>
    private void ForgetWhatWasOnIt()
    {
        if (_selection.FollowIpod) _choicesLoaded = false;     // the reload works the ticks out again
        else
        {
            _selection = _selection.Clone();
            _selection.FoundOnIpod.Clear();
            _selectionVersion++;
        }
    }

    private IpodEraseViewModel? _erase;

    /// <summary>Looks at what is on the iPod, asks what to erase, and does it after Erase now.</summary>
    internal async Task EraseAsync()
    {
        if (WhyNotErase() is not null || _access.Setup is not { } access || (_setup?.Identity ?? _identity) is not { } identity) return;
        var (look, setup, record, name) = (_look, _setup, _record, Name);
        IpodEraseViewModel? ask = null;
        string? problem = null;
        _isLookingAtDisk = true;
        SetupChanged();
        try
        {
            var task = Task.Run(() =>
            {
                try
                {
                    int? missing = null;
                    if (look is not null)
                    {
                        var contents = IpodContents.Make(look.Snapshot, _library.Snapshot(), _library.Playlists, record);
                        missing = look.Snapshot.Database.Tracks.Select(t => t.DbTrackId).Distinct().Count(id => !contents.InLibrary.ContainsKey(id));
                    }
                    ask = new IpodEraseViewModel(name, access.LookAtDisk(Root), missing, look?.Snapshot.HasPendingPlayCounts == true, Directory.Exists(Path.Combine(Root, ".rockbox")));
                }
                catch (Exception e) when (e is not OutOfMemoryException) { problem = IpodPageText.ReadFailed(e.Message); }
            });
            Track(task);
            await task.ConfigureAwait(true);
        }
        finally
        {
            _isLookingAtDisk = false;
            SetupChanged();
        }
        if (_disposed) return;
        if (ask is null)
        {
            ShowResult(problem, problem: true);
            Problems = [];
            return;
        }
        _erase = ask;
        try { _ui.ShowIpodErase(ask); }
        finally
        {
            _erase = null;
            ask.Close();
        }
        // Only the iPod that the window was about.
        if (!ask.Accepted || WhyNotErase() is not null || (_setup?.Identity ?? _identity) != identity || !ReferenceEquals(setup, _setup)) return;
        await RunWorkAsync(IpodWork.Erase, "Erasing your iPod", (progress, ct) => access.Erase(Root, identity, ask.Kind, name, progress, ct), ForgetWhatWasOnIt).ConfigureAwait(true);
    }
}

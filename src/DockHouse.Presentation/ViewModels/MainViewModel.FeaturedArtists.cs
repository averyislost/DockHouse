using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.Core.Util;
using DockHouse.Presentation.Mvvm;

namespace DockHouse.Presentation.ViewModels;

/// <summary>Moving featured artists into song names ("Song" by "Ann feat. Bob" → "Song ft. Bob" by "Ann"): Library Checkup's button for the
/// songs that are there, and Edit ▸ Move Featured Artists to Song Names for songs as they are added. Both change the music files.</summary>
public sealed partial class MainViewModel
{
    private const string MoveTitle = "Move Featured Artists to Song Names";

    public RelayCommand ToggleMoveFeaturedArtistsCommand { get; private set; } = null!;

    public bool MovesFeaturedArtists => _settings.MoveFeaturedArtists;

    private void ToggleMoveFeaturedArtists()
    {
        if (!_settings.MoveFeaturedArtists && !_ui.Confirm(MoveTitle,
            "This changes your music files.\n\nFrom now on, when songs are added to your library, DockHouse saves a new artist and song name into their files: "
            + "“Song” by “Ann feat. Bob” becomes “Song ft. Bob” by “Ann”. Other music apps will show that too. Edit > Undo takes it back until you close DockHouse.\n\n"
            + "Songs already in your library stay as they are. To change those, use File > Library Checkup.")) return;
        _settings.MoveFeaturedArtists = !_settings.MoveFeaturedArtists;
        if (!_settings.MoveFeaturedArtists) _added.Clear();
        OnPropertyChanged(nameof(MovesFeaturedArtists));
        SaveSettings();
    }

    /// <summary>Library Checkup's button.</summary>
    private async Task MoveGuestsAsync(IReadOnlyList<Track> songs)
    {
        var count = TimeFormat.Count(songs.Count, "song", "songs");
        if (!_ui.Confirm(MoveTitle, $"This changes the music files of {count}.\n\nDockHouse saves the new artist and song name into "
            + (songs.Count == 1 ? "the file" : "each file") + ", so other music apps will show them too. Edit > Undo takes it back until you close DockHouse.")) return;
        await MoveGuestsAsync(songs.Select(s => s.Id).ToHashSet());
    }

    /// <summary>Goes by what the songs say now. How many changed.</summary>
    private async Task<int> MoveGuestsAsync(IReadOnlySet<long> ids)
    {
        var edits = await Task.Run(() =>
        {
            var library = _library.Snapshot();
            return FeaturedArtists.Edits(library.Where(t => ids.Contains(t.Id)), library);
        });
        if (edits.Count == 0) return 0;
        return await SaveAsync($"Moving featured artists in {TimeFormat.Count(edits.Count, "song", "songs")}…", () => _editor.ApplyEachAsync(edits, "Move Featured Artists")) is null ? 0 : edits.Count;
    }

    // ---------- Songs as they are added ----------

    /// <summary>Added songs whose artists weren't looked at yet (UI thread only).</summary>
    private readonly HashSet<long> _added = [];
    private Timer? _guestTimer;
    /// <summary>How long after the last song was added, so an album is done as one. The tests make it shorter.</summary>
    internal TimeSpan GuestDelay { get; set; } = TimeSpan.FromSeconds(2);
    /// <summary>For the tests.</summary>
    internal Task GuestWork { get; private set; } = Task.CompletedTask;

    private void NoteAdded(IReadOnlyCollection<long> ids)
    {
        if (!_settings.MoveFeaturedArtists) return;
        _added.UnionWith(ids);
        LookAtAddedLater();
    }

    private void LookAtAddedLater()
    {
        _guestTimer ??= new Timer(_ => _ui.Post(LookAtAdded), null, Timeout.Infinite, Timeout.Infinite);
        try { _guestTimer.Change(GuestDelay, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }   // closing
    }

    private void LookAtAdded()
    {
        if (_added.Count == 0) return;
        // A scan, an import or a sync still works with these files; and one save at a time.
        if (_isScanning || IsBusyWithDevices || !GuestWork.IsCompleted) { LookAtAddedLater(); return; }
        var ids = _added.ToHashSet();
        _added.Clear();
        GuestWork = MoveAddedAsync(ids);
    }

    private async Task MoveAddedAsync(HashSet<long> ids)
    {
        var moved = await MoveGuestsAsync(ids);
        if (moved == 0) return;
        Activity = $"Moved featured artists into the names of {TimeFormat.Count(moved, "new song", "new songs")}";
        ClearActivityLater(6);
    }
}

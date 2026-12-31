using DockHouse.Core.Tags;
using DockHouse.Presentation.Cd;
using DockHouse.Presentation.Mvvm;
using DockHouse.Presentation.Services;

namespace DockHouse.Presentation.ViewModels;

/// <summary>File ▸ Library Checkup…: the window finds things, and its buttons are the tools the rest of DockHouse uses.</summary>
public sealed partial class MainViewModel
{
    public RelayCommand LibraryCheckupCommand { get; private set; } = null!;

    /// <summary>What is ignored there; the app gives one that is saved.</summary>
    public CheckupIgnored CheckupIgnored { get; set; } = new(null);

    private IAlbumLookup? _albumLookup;

    /// <summary>Hooks up Look Up All. Nothing is looked up before it is chosen.</summary>
    public void AttachAlbumLookup(IAlbumLookup lookup) => _albumLookup = lookup;

    private async Task LookUpAllAsync(IReadOnlyList<AlbumAsk> albums, IReadOnlySet<long> ignoredSongs)
    {
        TagEditResult? saved = null;
        using var all = new LookUpAllViewModel(_library, _ui, albums, new LookUpAllTools(_albumLookup!, ignoredSongs, LookUpCover, async (edits, covers, wrote) =>
            saved = await SaveAsync("Saving what was looked up…", () => _editor.ApplyAlbumsAsync(edits, covers, "Look Up All", wrote)), _onCoverError));
        var looking = all.StartAsync();
        _ui.ShowLookUpAll(all);
        all.Dispose();
        await looking;
        TellWaitingCovers(saved);
    }

    private void OpenLibraryCheckup()
    {
        var tools = new CheckupTools(
            GetInfo: GetInfoAsync,
            LookUpCover: _coverSearch is null ? null : songs => LookUpAlbumArtAsync(songs.ToList()),
            ChooseCover: songs => ChooseAlbumArtAsync(songs.ToList()),
            Remove: RemoveFromLibraryAsync) { LookUpAll = _albumLookup is null ? null : LookUpAllAsync, MoveGuests = MoveGuestsAsync, Lyrics = _lyricsBulk, LookUpLyrics = LookUpMissingLyrics };
        using var checkup = new LibraryCheckupViewModel(_library, _ui, CheckupIgnored, tools, isScanning: () => _isScanning);
        void OnChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(IsScanning)) checkup.ScanningChanged();
        }
        PropertyChanged += OnChanged;
        try
        {
            _ = checkup.CheckAgainAsync();
            _ui.ShowLibraryCheckup(checkup);
        }
        finally { PropertyChanged -= OnChanged; }
    }
}

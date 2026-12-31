using DockHouse.Core.Playlists;
using DockHouse.Presentation.Mvvm;

namespace DockHouse.Presentation.ViewModels;

/// <summary>Playlist files: File > Import Playlist… and a playlist's Export Playlist….</summary>
public sealed partial class MainViewModel
{
    public RelayCommand ImportPlaylistCommand { get; private set; } = null!;
    public RelayCommand ExportPlaylistCommand { get; private set; } = null!;

    private void CreatePlaylistFileCommands()
    {
        ImportPlaylistCommand = new RelayCommand(() => _ = ImportPlaylistAsync());
        ExportPlaylistCommand = new RelayCommand(p => _ = ExportPlaylistAsync(p as SourceItem ?? _selectedSource));
    }

    internal async Task ImportPlaylistAsync()
    {
        const string title = "Import Playlist";
        if (_ui.PickPlaylistFile(title) is not { } path) return;
        PlaylistFileMatch match;
        try
        {
            match = await Task.Run(() => PlaylistFile.Match(PlaylistFile.Read(path), Path.GetDirectoryName(Path.GetFullPath(path))!, _library.Snapshot()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _ui.ShowError(title, $"DockHouse couldn't read that playlist: {e.Message.Trim().TrimEnd('.')}.");
            return;
        }
        var missing = match.NotFound.Select(e => e.Label).ToList();
        if (match.Songs.Count == 0)
        {
            if (missing.Count == 0) _ui.ShowError(title, "There are no songs in that playlist file.");
            else _ui.ShowMessageWithList(title, "None of its songs are in your library, so no playlist was made. Add the music to your library first, then import it again.",
                NotFoundHeader(missing.Count), missing);
            return;
        }
        var playlist = _library.CreatePlaylist(Path.GetFileNameWithoutExtension(path));
        _library.AddToPlaylist(playlist.Id, match.Songs);
        _ui.Post(() =>
        {
            if (Playlists.FirstOrDefault(p => p.PlaylistId == playlist.Id) is { } item) SelectedSource = item;
        });
        if (missing.Count > 0)
            _ui.ShowMessageWithList(title, $"“{playlist.Name}” was imported with {match.Songs.Count:N0} of its {match.Songs.Count + missing.Count:N0} songs. The others aren't in your library.",
                NotFoundHeader(missing.Count), missing);
    }

    private static string NotFoundHeader(int n) => n == 1 ? "1 song wasn't found" : $"{n:N0} songs weren't found";

    internal async Task ExportPlaylistAsync(SourceItem? item)
    {
        const string title = "Export Playlist";
        if (item is not { IsPlaylist: true }) return;
        if (_ui.PickPlaylistSaveFile(title, PlaylistFile.FileName(item.Name)) is not { } path) return;
        try
        {
            await Task.Run(() => PlaylistFile.Save(path, _library.GetPlaylistTracks(item.PlaylistId)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ui.ShowError(title, $"DockHouse couldn't save the playlist: {e.Message.Trim().TrimEnd('.')}.");
        }
    }
}

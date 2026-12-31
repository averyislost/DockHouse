using DockHouse.Core.Models;
using DockHouse.Core.Util;
using DockHouse.Presentation.Lyrics;
using DockHouse.Presentation.Mvvm;

namespace DockHouse.Presentation.ViewModels;

/// <summary>The two tabs of the panel on the right: Up Next and Lyrics.</summary>
public sealed partial class MainViewModel
{
    public LyricsViewModel Lyrics { get; private set; } = null!;

    private void CreateLyrics()
    {
        Lyrics = new LyricsViewModel(_settings, SaveSettings, _ui.Post, SeekTo, _editor);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PositionSeconds)) Lyrics.SetPosition(PositionSeconds);
            else if (e.PropertyName == nameof(NowPlayingTrack)) Lyrics.ShowSong(NowPlayingTrack);
            else if (e.PropertyName is nameof(ShowUpNext) or nameof(ShowsLyrics)) Lyrics.SetActive(ShowUpNext && ShowsLyrics);
        };
        Lyrics.SetActive(ShowUpNext && ShowsLyrics);
    }

    public void AttachLyrics(ILyricsLookup lookup, LyricsStore store, Action<string, Exception> onError) 
    {
        Lyrics.Attach(lookup, store, onError);
        _lyricsBulk = new LyricsBulkLookup(_library, _editor, lookup, store, () => _isScanning || IsBusyWithDevices, onError);
        _lyricsBulk.Changed += ShowLyricsBulk;
    }

    // ---------- By itself (Edit menu) ----------

    public RelayCommand ToggleLookUpLyricsCommand { get; private set; } = null!;
    public bool LooksUpLyrics => _settings.LookUpLyrics;

    private void ToggleLookUpLyrics()
    {
        if (!Lyrics.LooksUpAutomatically && !_ui.Confirm("Look Up Lyrics Automatically",
            "This changes your music files.\n\nWhile the Lyrics tab is open, DockHouse looks for the lyrics of each playing song that has none, and saves them into its file. "
            + "For that it sends the song's name, artist, album and length to LRCLIB (lrclib.net), a free lyrics website.\n\n"
            + "To look up many songs at once, use File > Library Checkup.")) return;
        Lyrics.LooksUpAutomatically = !Lyrics.LooksUpAutomatically;
        OnPropertyChanged(nameof(LooksUpLyrics));
    }

    // ---------- Many songs (Library Checkup) ----------

    private LyricsBulkLookup? _lyricsBulk;
    /// <summary>For the tests.</summary>
    internal LyricsBulkLookup? LyricsBulk => _lyricsBulk;
    private string? _lyricsActivity;

    private void LookUpMissingLyrics(IReadOnlyList<Track> songs)
    {
        var minutes = songs.Count * 1.5 / 60;
        var time = minutes < 1.5 ? "about a minute" : minutes < 90 ? $"about {Math.Round(minutes):0} minutes" : $"about {Math.Round(minutes / 60):0} hours";
        if (!_ui.Confirm("Look Up Lyrics", $"Look up the lyrics of {TimeFormat.Count(songs.Count, "song", "songs")}? This changes your music files.\n\n"
            + "DockHouse sends each song's name, artist, album and length to LRCLIB (lrclib.net), a free lyrics website, and saves the lyrics it finds into the song's file. "
            + "Your iPod gets them at the next sync, which copies those songs again. Edit > Undo doesn't take them back.\n\n"
            + $"This may take {time}, because LRCLIB limits how fast songs can be looked up. You can close Library Checkup and keep using DockHouse meanwhile, and stop it here at any time.")) return;
        _lyricsBulk!.Start(songs);
    }

    /// <summary>In the status bar, unless something else is said there.</summary>
    private void ShowLyricsBulk()
    {
        if (Activity is not null && Activity != _lyricsActivity) return;
        Activity = _lyricsActivity = _lyricsBulk!.Text;
        if (!_lyricsBulk.IsRunning) ClearActivityLater(8);
    }

    public bool ShowsLyrics
    {
        get => _settings.PanelShowsLyrics;
        set
        {
            if (_settings.PanelShowsLyrics == value) return;
            _settings.PanelShowsLyrics = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowsQueue));
        }
    }

    public bool ShowsQueue { get => !ShowsLyrics; set => ShowsLyrics = !value; }
}

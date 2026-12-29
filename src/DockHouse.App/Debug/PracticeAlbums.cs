#if DEBUG
using DockHouse.Core.Models;
using DockHouse.Presentation.Cd;

namespace DockHouse.App.Practice;

/// <summary>Look Up All in the practice mode: made-up answers from the songs themselves, nothing goes online.</summary>
public sealed class PracticeAlbums : IAlbumLookup
{
    private readonly ICoverSearch _covers = PracticeCd.MadeUpCovers(TimeSpan.Zero);

    public async Task<AlbumAnswer?> LookUpAsync(AlbumAsk ask, CancellationToken ct)
    {
        // Thousands of albums (DOCKHOUSE_DEBUG_LIBRARY) come fast, to try the list.
        await Task.Delay(Environment.GetEnvironmentVariable("DOCKHOUSE_DEBUG_LIBRARY") is { Length: > 0 } ? 1 : 300, ct).ConfigureAwait(false);
        if (ask.Album.Contains("Not Online")) return new AlbumAnswer(null);
        var other = ask.Album.Contains("Ferry");   // one that needs a look: another length and spelling
        var songs = ask.Songs.Select((s, i) => new AlbumSong(1, s.TrackNumber > 0 ? s.TrackNumber : i + 1, s.DisplayTitle, ask.Artist, (int)s.DurationMs + (other && i == 0 ? 30_000 : 0))).ToList();
        var release = new AlbumRelease("00000000-0000-4000-8000-000000000001", null, other ? ask.Album + " (Live)" : ask.Album, ask.Artist, 2004, "Indie Rock", true, 1, songs);
        byte[]? cover = null;
        if (ask.WantsCover) await _covers.SearchAsync(new CoverQuestion(ask.Artist, ask.Album), c => cover ??= c.Picture, ct).ConfigureAwait(false);
        return new AlbumAnswer(AlbumMatching.Best(ask, [release]), cover);
    }
}
#endif

using DockHouse.Core.Models;

namespace DockHouse.Presentation.Sync;

/// <summary>
/// Choices saved before artists and albums were linked (Dec 2026). Then a ticked artist also meant songs they only
/// appear on, and artists and albums were ticked apart. Also choices saved before albums without an album artist were joined
/// (<see cref="Track.SharedAlbumArtist"/>), when each piece was ticked by itself. Converted once, without changing which songs are chosen.
/// </summary>
public static class IpodSelectionUpgrade
{
    /// <summary>
    /// <paramref name="old"/> in today's form; the same object when it already is, or while the library is empty (there
    /// is nothing to compare with yet).
    /// </summary>
    public static IpodSelection Upgrade(IReadOnlyList<Track> tracks, IpodSelection old)
    {
        if (tracks.Count == 0) return old;
        if (old.ArtistsLinked) return old.AlbumsJoined ? old : Join(tracks, old);
        var tree = new IpodSelectionTree(tracks);
        var before = OldSongs(tracks, old);

        var result = old.Clone();
        (result.ArtistsLinked, result.AlbumsJoined) = (true, true);
        var albums = new HashSet<string>(old.AlbumKeys, StringComparer.OrdinalIgnoreCase);
        if (tracks.All(t => albums.Contains(t.AlbumKey) || albums.Contains(t.UnjoinedAlbumKey))) result = tree.SetEverything(result, on: true);
        var after = tree.Songs(result);
        // What only the old rule chose: songs an artist is a guest on.
        result.SongIds = [.. result.SongIds, .. before.Where(id => !after.Contains(id))];
        DropPieces(tracks, tree, result);
        return tree.Normalise(result);
    }

    private static IpodSelection Join(IReadOnlyList<Track> tracks, IpodSelection old)
    {
        var joined = tracks.Where(t => t.SharedAlbumArtist is not null).ToList();
        if (joined.Count == 0) return old;
        var tree = new IpodSelectionTree(tracks);
        var result = old.Clone();
        result.AlbumsJoined = true;
        var artists = new HashSet<string>(old.Artists.Select(a => a.Trim()), StringComparer.OrdinalIgnoreCase);
        var albums = new HashSet<string>(old.AlbumKeys, StringComparer.OrdinalIgnoreCase);
        result.SongIds = [.. result.SongIds.Union(joined.Where(t => artists.Contains(t.UnjoinedAlbumArtist.Trim()) || albums.Contains(t.UnjoinedAlbumKey)).Select(t => t.Id))];
        DropPieces(tracks, tree, result);
        return tree.Normalise(result);
    }

    /// <summary>Takes out the ticks of pieces that are no album any more; their songs are ticked one by one instead.</summary>
    private static void DropPieces(IReadOnlyList<Track> tracks, IpodSelectionTree tree, IpodSelection selection)
    {
        var pieces = tracks.Where(t => t.SharedAlbumArtist is not null).Select(t => t.UnjoinedAlbumKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        selection.AlbumKeys.RemoveAll(k => pieces.Contains(k) && tree.Album(k) is null);
    }

    /// <summary>The songs the old rule chose by artist and album (playlists and genres work as they did).</summary>
    private static HashSet<long> OldSongs(IReadOnlyList<Track> tracks, IpodSelection old)
    {
        var artists = new HashSet<string>(old.Artists, StringComparer.OrdinalIgnoreCase);
        var albums = new HashSet<string>(old.AlbumKeys, StringComparer.OrdinalIgnoreCase);
        var songs = old.SongIds.ToHashSet();
        foreach (var t in tracks)
            if (artists.Contains(t.Artist) || artists.Contains(t.EffectiveAlbumArtist) || albums.Contains(t.AlbumKey) || albums.Contains(t.UnjoinedAlbumKey)) songs.Add(t.Id);
        return songs;
    }
}

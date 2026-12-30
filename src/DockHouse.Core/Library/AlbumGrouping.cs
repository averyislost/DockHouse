using System.Text.RegularExpressions;
using DockHouse.Core.Models;

namespace DockHouse.Core.Library;

/// <summary>
/// Finds albums whose files name no album artist though their songs have different artists (many soundtracks), and gives those songs a
/// common one, <see cref="Track.SharedAlbumArtist"/>, so they are one album here and on the iPod. The files and the saved library don't
/// change. An album artist in a file always wins. The rest goes by evidence, and in doubt songs stay apart:
/// <list type="bullet">
/// <item>wherever the songs are (iTunes keeps one album in a folder per artist), their track numbers must make up an album (<see cref="Strong"/>);</item>
/// <item>in a folder that holds nothing else, less will do (<see cref="Likely"/>), but not for names many albums have ("Greatest Hits");</item>
/// <item>an artist's songs with guests ("Ann feat. Bob") belong with the artist's others.</item>
/// </list>
/// Not thread-safe: <see cref="MusicLibrary"/> calls it under its lock.
/// </summary>
public sealed partial class AlbumGrouping
{
    private sealed record Place(string Album, string Folder, int FolderDisc);

    private readonly Dictionary<long, Place> _places = [];
    private readonly Dictionary<string, Dictionary<long, Track>> _albums = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Folder → the album names in it, with how many songs each has.</summary>
    private readonly Dictionary<string, Dictionary<string, int>> _folders = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\s*[\(\[]?\s*\b(feat|ft|featuring)\b\.?\s.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Guest();
    [GeneratedRegex(@"^(.*?)[\s\-_.,\(\[]*\b(?:cd|dis[ck])[\s\-_.#]*(\d{1,2})[\)\]]?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex DiscFolder();
    [GeneratedRegex(@"^(the |my )?((very )?best( of)?|(greatest )?hits|live|unplugged|mtv unplugged|acoustic|(original )?((motion picture|movie|film|game) )?(soundtrack|score)|ost|demos?|demo tape|ep|singles?|sessions?|collection|essentials?|anthology|gold|remix(es)?|covers|b-sides|christmas|mix(tape)?|playlist|bonus tracks|(unknown|untitled|new|no)( album)?|self[- ]titled|misc(ellaneous)?|various( artists)?|music|albums?|downloads?|youtube|other|none|n/a|[\(\[]?non-album (tracks|songs)[\)\]]?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex CommonName();

    /// <summary>A name or title without its guest: "Amy (feat. Bob)" → "Amy".</summary>
    public static string WithoutGuest(string text) => Guest().Replace(text, "") is { Length: > 0 } bare ? bare.Trim() : text.Trim();

    /// <summary>Call after songs were added or their tags changed.</summary>
    public void Changed(IEnumerable<Track> songs)
    {
        var look = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in songs)
        {
            Leave(t, look);
            if (!t.IsMusic || t.Album.Trim() is not { Length: > 0 } album)
            {
                (t.SharedAlbumArtist, t.SharedCompilation, t.OneArtist) = (null, null, null);
                if (!t.IsMusic) continue;
                album = "";
            }
            var (folder, disc) = FolderOf(t.Path);
            _places[t.Id] = new Place(album, folder, disc);
            if (!_folders.TryGetValue(folder, out var names)) _folders[folder] = names = new(StringComparer.OrdinalIgnoreCase);
            names[album] = names.GetValueOrDefault(album) + 1;
            if (names[album] == 1 && names.Count == 2) look.UnionWith(names.Keys);   // the folder isn't one album's any more
            if (!_albums.TryGetValue(album, out var its)) _albums[album] = its = [];
            its[t.Id] = t;
            look.Add(album);
        }
        LookAt(look);
    }

    /// <summary>Call after songs were removed.</summary>
    public void Removed(IEnumerable<Track> songs)
    {
        var look = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in songs) Leave(t, look);
        LookAt(look);
    }

    private void Leave(Track t, HashSet<string> look)
    {
        if (!_places.Remove(t.Id, out var was)) return;
        if (_albums.TryGetValue(was.Album, out var its) && its.Remove(t.Id) && its.Count == 0) _albums.Remove(was.Album);
        look.Add(was.Album);
        if (!_folders.TryGetValue(was.Folder, out var names)) return;
        if (--names[was.Album] > 0) return;
        names.Remove(was.Album);
        if (names.Count == 1) look.UnionWith(names.Keys);   // the folder is one album's again
        if (names.Count == 0) _folders.Remove(was.Folder);
    }

    /// <summary>The folder a song is in and the disc that folder is: "Movie\CD2" and "Movie (Disc 2)" are disc 2 of "Movie".</summary>
    private static (string Folder, int Disc) FolderOf(string path)
    {
        var folder = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileName(folder);
        if (DiscFolder().Match(name) is not { Success: true } disc) return (folder, 0);
        var parent = Path.GetDirectoryName(folder) ?? "";
        return (disc.Groups[1].Length == 0 ? parent : Path.Combine(parent, disc.Groups[1].Value), int.Parse(disc.Groups[2].ValueSpan));
    }

    private void LookAt(HashSet<string> albums)
    {
        foreach (var name in albums)
            if (name.Length > 0 && _albums.TryGetValue(name, out var songs)) Look(name, songs.Values);
    }

    /// <summary>A song as the rules see it. <paramref name="Artist"/> is without guests.</summary>
    private sealed record Song(Track Track, string Folder, int Disc, string Artist, bool NamesNobody)
    {
        /// <summary>The album artist it gets, or null.</summary>
        public string? Shared { get; set; }
        public string AlbumArtist => (Shared ?? (NamesNobody ? Track.Artist : Track.Compilation && string.IsNullOrWhiteSpace(Track.AlbumArtist) ? Track.VariousArtists : Track.AlbumArtist)).Trim();
        public bool IsVarious => Same(AlbumArtist, Track.VariousArtists);
        public bool IsMarked => Track.Compilation || (NamesNobody && Shared == Track.VariousArtists);
    }

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static bool Same(string a, string b) => Names.Equals(a, b);

    private void Look(string name, IReadOnlyCollection<Track> tracks)
    {
        // Nearly every album: one artist throughout, nothing to work out.
        var one = tracks.First();
        if (tracks.All(t => t.Artist == one.Artist && t.AlbumArtist == one.AlbumArtist && t.Compilation == one.Compilation))
        {
            var marked = one.Compilation && string.IsNullOrWhiteSpace(one.AlbumArtist);
            foreach (var t in tracks) (t.SharedAlbumArtist, t.SharedCompilation, t.OneArtist) = (null, null, marked ? "" : null);
            return;
        }

        var songs = tracks.OrderBy(t => t.Path, StringComparer.Ordinal).Select(t =>
        {
            var place = _places[t.Id];
            return new Song(t, place.Folder, t.DiscNumber > 0 ? t.DiscNumber : Math.Max(1, place.FolderDisc), WithoutGuest(t.Artist),
                string.IsNullOrWhiteSpace(t.AlbumArtist) && !t.Compilation);
        }).ToList();
        var common = CommonName().IsMatch(name);
        bool OwnFolder(string folder) => !common && _folders[folder].Count == 1;

        foreach (var folder in songs.GroupBy(s => s.Folder, Names)) JoinTheNamed(folder.ToList(), OwnFolder(folder.Key));
        var open = songs.Where(s => s is { NamesNobody: true, Shared: null }).ToList();
        // Beside songs that do name an album artist, they must fit in with those too.
        bool FitWithTheNamed(List<Song> its)
        {
            var folders = its.Select(s => s.Folder).ToHashSet(Names);
            var beside = songs.Where(s => folders.Contains(s.Folder)).ToList();
            return beside.All(s => s.NamesNobody) || Fits(Copies(beside));
        }
        if (Strong(open) && FitWithTheNamed(open)) Join(open);
        else
            foreach (var folder in open.GroupBy(s => s.Folder, Names))
            {
                var its = folder.ToList();
                if ((Strong(its) || (OwnFolder(folder.Key) && Likely(its))) && FitWithTheNamed(its)) Join(its);
            }
        KeepApart(songs);
        JoinGuests(songs);

        foreach (var album in songs.GroupBy(s => s.AlbumArtist, Names))
        {
            // The iPod splits an album whose songs aren't all marked, or all not: then they get what most have.
            var marked = album.Count(s => s.IsMarked);
            bool? mark = marked == 0 || marked == album.Count() ? null : album.First().IsVarious || marked * 2 >= album.Count();
            foreach (var s in album) (s.Track.SharedAlbumArtist, s.Track.SharedCompilation, s.Track.OneArtist) = (s.Shared, mark, null);
            if (album.First().IsVarious) KeepTheirArtist(album.ToList());
        }
    }

    /// <summary>Marked albums that are really by one artist aren't sent to the iPod as "Various Artists".</summary>
    private static void KeepTheirArtist(List<Song> songs)
    {
        if (songs.Any(s => !string.IsNullOrWhiteSpace(s.Track.AlbumArtist))) return;
        var artists = songs.GroupBy(s => s.Artist, Names).Select(g => g.ToList()).ToList();
        // Several artists: only when each has an album of their own of this name, whose numbers clash with the others'.
        if (artists.Count > 1 && (Fits(Copies(songs)) || artists.Any(a => a.Count < 3 || !Fits(Copies(a))))) return;
        foreach (var its in artists)
        {
            var same = its.All(s => s.Track.Artist == its[0].Track.Artist);
            foreach (var s in its) s.Track.OneArtist = same ? "" : s.Artist.Length > 0 ? its[0].Artist : null;
        }
    }

    /// <summary>A few songs without an album artist among an album's others that all have the same one get that one.</summary>
    private static void JoinTheNamed(List<Song> folder, bool ownFolder)
    {
        var named = folder.Where(s => !s.NamesNobody).ToList();
        if (named.Count == 0 || named.Count == folder.Count || named.Count * 2 < folder.Count) return;
        if (named.Any(s => !Same(s.AlbumArtist, named[0].AlbumArtist)) || !(ownFolder ? Fits(Copies(folder)) : Strong(folder))) return;
        foreach (var s in folder.Where(s => s.NamesNobody)) s.Shared = named[0].AlbumArtist;
    }

    private static void Join(List<Song> songs)
    {
        var most = songs.GroupBy(s => s.Artist, Names).MaxBy(g => g.Count())!;
        var artist = most.Key.Length > 0 && most.Count() * 2 > songs.Count ? most.Key : Track.VariousArtists;
        foreach (var s in songs) s.Shared = artist;
    }

    /// <summary>Two albums of one name that are both by various artists can't be told apart by name ("Soundtrack" of two films):
    /// songs that would mix them aren't joined.</summary>
    private static void KeepApart(List<Song> songs)
    {
        var various = songs.Where(s => s.IsVarious).ToList();
        var folders = various.GroupBy(s => s.Folder, Names).Select(g => Copies(g).Count).ToList();
        if (folders.Count < 2) return;
        var all = Copies(various);
        if (all.Count == folders.Max() || Fits(all)) return;
        // Those beside marked songs of their own album stay with them.
        foreach (var folder in various.GroupBy(s => s.Folder, Names).Where(g => g.All(s => s.NamesNobody)))
            foreach (var s in folder) s.Shared = null;
    }

    private static void JoinGuests(List<Song> songs)
    {
        foreach (var artist in songs.Where(s => s.Artist.Length > 0).GroupBy(s => s is { NamesNobody: true, Shared: null } ? s.Artist : WithoutGuest(s.AlbumArtist), Names))
        {
            var open = artist.Where(s => s is { NamesNobody: true, Shared: null }).ToList();
            if (open.Count == 0 || artist.All(s => s.AlbumArtist == open[0].AlbumArtist)) continue;
            var name = artist.FirstOrDefault(s => !s.NamesNobody || s.Shared is not null)?.AlbumArtist ?? artist.Key;
            if (Same(name, artist.Key)) foreach (var s in open) s.Shared = name;
        }
    }

    /// <summary>The songs with a second copy of the same one left out.</summary>
    private static List<Song> Copies(IEnumerable<Song> songs) =>
        songs.DistinctBy(s => (s.Disc, s.Track.TrackNumber, s.Track.Artist.Trim().ToLowerInvariant(), s.Track.DisplayTitle.Trim().ToLowerInvariant())).ToList();

    /// <summary>Every song has a number of its own, out of the same total (or none says one), disc by disc.</summary>
    private static bool Fits(List<Song> songs) => songs.All(s => s.Track.TrackNumber > 0) && songs.GroupBy(s => s.Disc).All(disc =>
        disc.Select(s => s.Track.TrackNumber).Distinct().Count() == disc.Count()
        && disc.Select(s => s.Track.TrackCount).Distinct().Count() == 1
        && (disc.First().Track.TrackCount == 0 || disc.Max(s => s.Track.TrackNumber) <= disc.First().Track.TrackCount));

    /// <summary>Whether no disc misses a song before its last.</summary>
    private static bool IsRun(List<Song> songs) => songs.GroupBy(s => s.Disc).All(disc => disc.Max(s => s.Track.TrackNumber) == disc.Count());

    /// <summary>How many songs the album has by its totals, 0 when unknown.</summary>
    private static int Total(List<Song> songs) => songs.GroupBy(s => s.Disc).Select(disc => disc.First().Track.TrackCount).ToList() is var totals && totals.Contains(0) ? 0 : totals.Sum();

    /// <summary>Discs of one artist each are more likely albums of their own.</summary>
    private static bool ArtistPerDisc(List<Song> songs) =>
        songs.GroupBy(s => s.Disc).ToList() is { Count: > 1 } discs && discs.All(d => d.Select(s => s.Artist).Distinct(Names).Count() == 1);

    /// <summary>Numbers that several albums wouldn't have by chance: a whole album, or a good part of one by many artists.</summary>
    private static bool Strong(List<Song> all)
    {
        var songs = Copies(all);
        var artists = songs.Select(s => s.Artist).Distinct(Names).Count();
        if (artists < 2 || songs.Count < 5 || !Fits(songs) || ArtistPerDisc(songs)) return false;
        var total = Total(songs);
        return total > 0 ? songs.Count == total || (artists >= 4 && songs.Count * 2 >= total) : artists >= 4 && songs.Count >= 6 && IsRun(songs);
    }

    /// <summary>Enough for songs that have a folder to themselves.</summary>
    private static bool Likely(List<Song> all)
    {
        var songs = Copies(all);
        var artists = songs.GroupBy(s => s.Artist, Names).Select(g => g.Count()).ToList();
        if (artists.Count < 2 || ArtistPerDisc(songs)) return false;
        if (Fits(songs)) return artists.Count > 2 || IsRun(songs) || songs.Count * 2 >= Total(songs) && Total(songs) > 0;
        // Albums of several artists in one folder: most artists have several songs. On a compilation most have one.
        if (artists.Count(n => n > 1) * 2 > artists.Count) return false;
        // … or one of them has many: maybe an album of theirs, beside a compilation of the same name.
        if (artists.Any(n => n >= 4)) return false;
        // Without numbers; but many with and many without look like two albums.
        var without = songs.Count(s => s.Track.TrackNumber <= 0);
        if (without > 0) return artists.Count > 2 && Math.Min(without, songs.Count - without) < 4;
        // Numbers used twice: discs that don't say which they are. One album says its totals everywhere or nowhere.
        if (songs.Select(s => s.Track.TrackCount > 0).Distinct().Count() > 1) return false;
        var discs = songs.GroupBy(s => (s.Disc, s.Track.TrackNumber)).Max(g => g.Count());
        return discs is > 1 and < 5 && songs.Count >= 8 && artists.Count >= 6 && songs.Select(s => s.Track.TrackCount).Distinct().Count() <= discs;
    }
}

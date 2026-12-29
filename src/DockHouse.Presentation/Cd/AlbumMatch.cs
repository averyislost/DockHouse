using System.Globalization;
using System.Text.RegularExpressions;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.Presentation.ArtistPhotos;

namespace DockHouse.Presentation.Cd;

/// <summary>A release that a search by artist and album gave.</summary>
/// <param name="Shape">How many songs each disc has ("12" or "10+9").</param>
internal sealed record AlbumHit(string ReleaseId, string? GroupId, string Title, string Artist, int Songs, string Shape, bool Official);

/// <summary>A song of a release.</summary>
public sealed record AlbumSong(int Disc, int Number, string Title, string Artist, int LengthMs = 0);

/// <summary>A release with its songs. <paramref name="Year"/>: the album's first release, not this edition's.</summary>
public sealed record AlbumRelease(string Id, string? GroupId, string Title, string Artist, int Year, string Genre, bool HasCover, int Discs, IReadOnlyList<AlbumSong> Songs);

/// <summary>An album of the library to look up: a guest's songs ("Amy feat. Bob") are with the others.</summary>
public sealed record AlbumAsk(string Artist, string Album, IReadOnlyList<Track> Songs, bool WantsCover)
{
    /// <summary>Without an artist or an album name there is nothing to ask.</summary>
    public bool IsEnough => !string.IsNullOrWhiteSpace(Artist) && !string.IsNullOrWhiteSpace(Album)
        && ArtistNames.Plain(Artist) != "unknownartist" && ArtistNames.Plain(Album) != "unknownalbum";
}

/// <summary>How a release fits an album of the library.</summary>
/// <param name="Pairs">Library song (id) → the release's song.</param>
/// <param name="Reasons">Why a person should look at it; none = a good match.</param>
/// <param name="OtherEditions">There are editions that may number or name the songs differently.</param>
public sealed record AlbumMatch(AlbumRelease Release, IReadOnlyDictionary<long, AlbumSong> Pairs, IReadOnlyList<string> Reasons, bool OtherEditions = false)
{
    public bool IsGood => Reasons.Count == 0;
}

/// <summary>The rules of Look Up All: which release an album is, and which of its songs is which. Pure.</summary>
public static partial class AlbumMatching
{
    /// <summary>Lengths of the same recording may differ this much.</summary>
    public const int LengthToleranceMs = 5000;

    [GeneratedRegex(@"\s*[\(\[]?\s*\b(feat|ft|featuring)\b\.?\s.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Guest();

    /// <summary>A name or title without its guest: "Amy (feat. Bob)" → "Amy".</summary>
    public static string WithoutGuest(string text) => Guest().Replace(text, "") is { Length: > 0 } bare ? bare.Trim() : text.Trim();

    private static string Key(string title) => ArtistNames.Plain(WithoutGuest(title));

    /// <summary>The library's albums as they are asked for.</summary>
    public static List<(string Key, List<Track> Songs)> Group(IEnumerable<Track> songs)
    {
        var groups = new Dictionary<string, List<Track>>();
        var order = new List<(string, List<Track>)>();
        foreach (var t in songs)
        {
            var key = $"{ArtistOf(t)}\u001f{t.Album.Trim()}".ToLowerInvariant();
            if (!groups.TryGetValue(key, out var list)) order.Add((key, groups[key] = list = []));
            list.Add(t);
        }
        return order;
    }

    public static string ArtistOf(Track t) => string.IsNullOrWhiteSpace(t.AlbumArtist) && !t.Compilation ? WithoutGuest(t.Artist) : t.EffectiveAlbumArtist.Trim();

    /// <summary>The releases worth fetching, best first, one of each shape: editions with the same discs number their songs alike.</summary>
    internal static List<AlbumHit> Rank(AlbumAsk ask, IEnumerable<AlbumHit> hits)
    {
        var expected = Math.Max(ask.Songs.Count, ask.Songs.Max(s => s.DiscNumber) <= 1 ? ask.Songs.Max(s => Math.Max(s.TrackNumber < 100 ? s.TrackNumber : 0, s.TrackCount < 100 ? s.TrackCount : 0)) : 0);
        return hits.Where(h => ArtistNames.SameTitle(h.Title, ask.Album))
            .OrderByDescending(h => Same(h.Artist, ask.Artist)).ThenByDescending(h => Same(h.Title, ask.Album)).ThenByDescending(h => h.Official)
            .ThenByDescending(h => h.Songs >= ask.Songs.Count).ThenBy(h => Math.Abs(h.Songs - expected))
            .DistinctBy(h => (h.GroupId, h.Shape)).ToList();
    }

    internal static bool Same(string a, string b) => ArtistNames.Plain(a) == ArtistNames.Plain(b);

    /// <summary>Pairs the songs with a release's; null = it is another album (less than half of them are on it).</summary>
    public static AlbumMatch? Fit(AlbumAsk ask, AlbumRelease release)
    {
        var pairs = new Dictionary<long, AlbumSong>();
        var free = release.Songs.ToList();
        var loose = new List<string>();
        void Pair(Track song, AlbumSong with)
        {
            pairs[song.Id] = with;
            free.Remove(with);
        }
        static bool SamePlace(Track t, AlbumSong s) => t.TrackNumber == s.Number && Math.Max(1, t.DiscNumber) == s.Disc;
        static bool LengthsFit(Track t, AlbumSong s) => t.DurationMs <= 0 || s.LengthMs <= 0 || Math.Abs(t.DurationMs - s.LengthMs) <= LengthToleranceMs;

        // By title; two songs called the same go by their place, then by their length.
        foreach (var song in ask.Songs.Where(s => !string.IsNullOrWhiteSpace(s.Title)).OrderByDescending(s => release.Songs.Any(r => SamePlace(s, r) && Key(r.Title) == Key(s.Title))))
            if (free.Where(r => Key(r.Title) == Key(song.Title)).OrderByDescending(r => SamePlace(song, r)).ThenBy(r => Math.Abs(r.LengthMs - song.DurationMs)).FirstOrDefault() is { } same)
                Pair(song, same);
        // Without a title: by number.
        foreach (var song in ask.Songs.Where(s => string.IsNullOrWhiteSpace(s.Title) && s.TrackNumber > 0))
            if (free.FirstOrDefault(r => SamePlace(song, r)) is { } there) Pair(song, there);
        // Another title in the same place with the same length: probably it, but a person should look.
        foreach (var song in ask.Songs.Where(s => !pairs.ContainsKey(s.Id) && s.TrackNumber > 0 && s.DurationMs > 0))
            if (free.FirstOrDefault(r => SamePlace(song, r) && r.LengthMs > 0 && LengthsFit(song, r)) is { } maybe)
            {
                Pair(song, maybe);
                loose.Add($"“{song.DisplayTitle}” is called “{maybe.Title}” there.");
            }
        if (pairs.Count * 2 < ask.Songs.Count || pairs.Count == 0) return null;

        var reasons = new List<string>();
        if (!Same(release.Artist, ask.Artist)) reasons.Add($"The artist is “{release.Artist}” there.");
        if (!Same(release.Title, ask.Album)) reasons.Add($"The album is called “{release.Title}” there.");
        var missing = ask.Songs.Where(s => !pairs.ContainsKey(s.Id)).ToList();
        if (missing.Count > 0) reasons.Add(missing.Count == 1 ? $"“{missing[0].DisplayTitle}” isn't on it." : $"{missing.Count} of {ask.Songs.Count} songs aren't on it.");
        if (loose.Count > 0) reasons.Add(loose.Count == 1 ? loose[0] : $"{loose.Count} songs have other titles there.");
        var lengths = ask.Songs.Where(s => pairs.TryGetValue(s.Id, out var p) && !LengthsFit(s, p)).ToList();
        if (lengths.Count > 0) reasons.Add(lengths.Count == 1 ? $"“{lengths[0].DisplayTitle}” has another length there." : $"{lengths.Count} songs have other lengths there.");
        return new AlbumMatch(release, pairs, reasons);
    }

    /// <summary>The best of the releases that were fetched. When another one fits as well but would fill in something else, a person should look.</summary>
    /// <param name="unseen">Releases that may fit as well weren't fetched.</param>
    public static AlbumMatch? Best(AlbumAsk ask, IReadOnlyList<AlbumRelease> releases, bool unseen = false, bool otherEditions = false)
    {
        var fits = releases.Select(r => Fit(ask, r)).OfType<AlbumMatch>().ToList();
        if (fits.Count == 0) return null;
        var best = fits.OrderByDescending(f => f.IsGood).ThenByDescending(f => f.Pairs.Count).ThenBy(f => f.Reasons.Count)
            .ThenBy(f => Math.Abs(f.Release.Songs.Count - ask.Songs.Count)).First();
        if (!best.IsGood) return best with { OtherEditions = otherEditions || fits.Count > 1 };
        var mine = AlbumSuggestions.For(ask.Songs, best, replace: false);
        if (fits.Any(f => f.IsGood && f != best && !AlbumSuggestions.Same(mine, AlbumSuggestions.For(ask.Songs, f, replace: false))))
            best = best with { Reasons = ["Another edition or album fits too, with other details."] };
        else if (unseen) best = best with { Reasons = ["There are more editions of it than DockHouse compares."] };
        return best with { OtherEditions = otherEditions || fits.Count > 1 };
    }
}

/// <summary>What a match changes in each song. Pure.</summary>
public static class AlbumSuggestions
{
    /// <param name="replace">Also where the song says something else; else only what is empty.</param>
    /// <param name="skip">Songs to leave alone: their missing details were ignored in the checkup.</param>
    public static Dictionary<long, TagEdit> For(IReadOnlyList<Track> songs, AlbumMatch match, bool replace, Func<Track, bool>? skip = null)
    {
        var release = match.Release;
        var all = songs.All(s => match.Pairs.ContainsKey(s.Id));
        var edits = new Dictionary<long, TagEdit>();
        string? Text(string now, string there) => string.IsNullOrWhiteSpace(there) ? null
            : string.IsNullOrWhiteSpace(now) || (replace && Written(now) != Written(there)) ? there.Trim() : null;
        int? Number(int now, int there) => there > 0 && (now <= 0 || (replace && now != there)) ? there : null;
        foreach (var t in songs)
        {
            if (!match.Pairs.TryGetValue(t.Id, out var song) || skip?.Invoke(t) == true) continue;
            var edit = new TagEdit
            {
                Title = Text(t.Title, song.Title), Artist = Text(t.Artist, song.Artist), Genre = Text(t.Genre, release.Genre),
                AlbumArtist = all ? Text(t.AlbumArtist, release.Artist) : null, Album = replace ? Text(t.Album, release.Title) : null,
                Year = Number(t.Year, release.Year), TrackNumber = Number(t.TrackNumber, song.Number),
                // "Disc 1" says nothing about an album with one disc.
                DiscNumber = release.Discs > 1 ? Number(t.DiscNumber, song.Disc) : null,
            };
            // A sort field belongs to the name it was written for.
            if (edit.Title is not null && t.SortTitle.Length > 0) edit.SortTitle = "";
            if (edit.Artist is not null && t.SortArtist.Length > 0) edit.SortArtist = "";
            if (edit.AlbumArtist is not null && t.SortAlbumArtist.Length > 0) edit.SortAlbumArtist = "";
            if (edit.Album is not null && t.SortAlbum.Length > 0) edit.SortAlbum = "";
            if (!edit.IsEmpty) edits[t.Id] = edit;
        }
        return edits;
    }

    /// <summary>MusicBrainz writes ’ and ‐ where most files have ' and -: no reason to change a title.</summary>
    private static string Written(string text) => text.Trim().Replace('’', '\'').Replace('‘', '\'').Replace('“', '"').Replace('”', '"').Replace('‐', '-').Replace('–', '-').Replace("…", "...");

    /// <summary>The changes in words, field by field: "Year: none → 1999".</summary>
    public static IEnumerable<(string Field, string Now, string Then)> Changes(Track t, TagEdit e)
    {
        static string N(int n) => n > 0 ? n.ToString(CultureInfo.InvariantCulture) : "";
        if (e.Title is { } title) yield return ("Title", t.Title, title);
        if (e.Artist is { } artist) yield return ("Artist", t.Artist, artist);
        if (e.AlbumArtist is { } albumArtist) yield return ("Album artist", t.AlbumArtist, albumArtist);
        if (e.Album is { } album) yield return ("Album", t.Album, album);
        if (e.TrackNumber is { } number) yield return ("Track", N(t.TrackNumber), N(number));
        if (e.DiscNumber is { } disc) yield return ("Disc", N(t.DiscNumber), N(disc));
        if (e.Year is { } year) yield return ("Year", N(t.Year), N(year));
        if (e.Genre is { } genre) yield return ("Genre", t.Genre, genre);
    }

    internal static bool Same(Dictionary<long, TagEdit> a, Dictionary<long, TagEdit> b)
    {
        static (string?, string?, string?, string?, int?, int?, int?, string?) Of(TagEdit e) => (e.Title, e.Artist, e.AlbumArtist, e.Album, e.TrackNumber, e.DiscNumber, e.Year, e.Genre);
        return a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out var y) && Of(x.Value) == Of(y));
    }
}

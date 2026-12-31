using System.Text.RegularExpressions;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;

namespace DockHouse.Core.Library;

/// <summary>
/// Moves a guest from the artist into the song's name: "Song" by "Ann feat. Bob" becomes "Song ft. Bob" by "Ann", so lists of artists hold
/// main artists only. Only feat., ft. and featuring count: "Hootie &amp; the Blowfish" and "Drake; Future" stay as they are. Pure; the edits are
/// for the files (Library Checkup, the Edit menu's setting), <see cref="ForIpod"/> only for what one iPod gets.
/// </summary>
public static partial class FeaturedArtists
{
    /// <summary>"Little Feat" is a band, and what follows "&amp;" carries on the name ("Little Feat &amp; Friends").</summary>
    [GeneratedRegex(@"^(?<main>.*?\S)\s*(?<open>[\(\[])?(?<=[\s\(\[,;])(?<!\blittle\s+)(?:feat|ft|featuring)(?:\.\s*|\s+)(?<guest>[^\s&+,;].*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Named();

    [GeneratedRegex(@"\s*[,;&+/]\s*|\s+(?:and|with|x)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Between();

    /// <summary>What may stand after the album artist's name in a list of artists, and before it.</summary>
    [GeneratedRegex(@"^(?:\s*[,;&+/]|\s+(?:and|with|x|vs\.?)\s|\s*[\s\(\[](?:feat|ft|featuring)[\s\.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OthersFollow();

    [GeneratedRegex(@"(?:[,;&+/]\s*|\s(?:and|with|x|vs\.?|featuring)\s+|[\s\(\[](?:feat|ft)(?:\.\s*|\s+))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OthersBefore();

    /// <summary>
    /// The artist to list a song under: the album artist when <paramref name="artist"/> names them together with others ("Drake; Future" on
    /// an album by Drake), else the artist as it is. Someone else's song on the album keeps its own artist.
    /// </summary>
    public static string UnderAlbumArtist(string artist, string albumArtist)
    {
        var album = albumArtist.Trim();
        if (album.Length == 0 || artist.Trim().Length <= album.Length) return artist;
        for (var i = artist.IndexOf(album, StringComparison.OrdinalIgnoreCase); i >= 0; i = artist.IndexOf(album, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var (before, after) = (artist[..i], artist[(i + album.Length)..].TrimEnd(' ', ')', ']'));
            if ((before.Trim().Length == 0 || OthersBefore().IsMatch(before)) && (after.Length == 0 || OthersFollow().IsMatch(after))) return album;
        }
        return artist;
    }

    /// <summary>The main artist and the guest; null when no guest is named.</summary>
    private static (string Main, string Guest)? Split(string artist)
    {
        if (!artist.Contains("ft", StringComparison.OrdinalIgnoreCase) && !artist.Contains("feat", StringComparison.OrdinalIgnoreCase)) return null;
        if (Named().Match(artist.Trim()) is not { Success: true } m) return null;
        var (main, guest) = (m.Groups["main"].Value, m.Groups["guest"].Value);
        if (m.Groups["open"].Value is { Length: > 0 } open)
        {
            var end = Closing(guest, open[0]);
            if (end >= 0) (main, guest) = ($"{main} {guest[(end + 1)..].Trim()}", guest[..end]);
        }
        main = main.TrimEnd(' ', ',', ';', '-', '/', '(', '[');
        guest = guest.Trim();
        return main.Length == 0 || guest.Length == 0 ? null : (main, guest);
    }

    /// <summary>Where the bracket that is already open ends; -1 = it doesn't.</summary>
    private static int Closing(string text, char open)
    {
        var close = open == '(' ? ')' : ']';
        var depth = 1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == open) depth++;
            else if (text[i] == close && --depth == 0) return i;
        }
        return -1;
    }

    /// <summary>Whether the text names every one of the guests, in any order.</summary>
    private static bool Names(string text, string guest) =>
        Between().Split(guest).Where(g => g.Length > 0).All(g => Regex.IsMatch(text, $@"(?<!\w){Regex.Escape(g)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    private static string Main(string artist) => Split(artist)?.Main ?? artist;

    /// <summary>The new name and artist; null = nothing to move. A guest the name has already isn't added again.</summary>
    public static (string Title, string Artist)? Move(string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(title) || Split(artist) is not { } s) return null;
        return (Names(title, s.Guest) ? title : $"{title.TrimEnd()} ft. {s.Guest}", s.Main);
    }

    /// <summary>What to change in <paramref name="songs"/>. An album artist loses its guest only when all the album's songs in the
    /// <paramref name="library"/> are among them and name the guest themselves: nothing is lost, and the album stays one.</summary>
    public static Dictionary<long, TagEdit> Edits(IEnumerable<Track> songs, IEnumerable<Track> library)
    {
        static (string, string) Album(Track t) => (t.AlbumArtist.Trim().ToLowerInvariant(), t.Album.Trim().ToLowerInvariant());
        var chosen = songs.Where(t => t.IsMusic).DistinctBy(t => t.Id).ToList();
        var ids = chosen.Select(t => t.Id).ToHashSet();
        var whole = library.Where(t => t.IsMusic && Split(t.AlbumArtist) is not null).GroupBy(Album)
            .Where(a => Split(a.First().AlbumArtist) is { } s && a.All(t => ids.Contains(t.Id) && Names($"{t.Title}\n{t.Artist}", s.Guest))).Select(a => a.Key).ToHashSet();

        var edits = new Dictionary<long, TagEdit>();
        foreach (var t in chosen)
        {
            var edit = new TagEdit();
            if (Move(t.Title, t.Artist) is { } moved)
            {
                if (moved.Title != t.Title) edit.Title = moved.Title;
                edit.Artist = moved.Artist;
                if (Split(t.SortArtist) is { } sort) edit.SortArtist = sort.Main;
            }
            if (Split(t.AlbumArtist) is { } album && whole.Contains(Album(t)))
            {
                edit.AlbumArtist = album.Main;
                if (Split(t.SortAlbumArtist) is { } sort) edit.SortAlbumArtist = sort.Main;
            }
            if (!edit.IsEmpty) edits[t.Id] = edit;
        }
        return edits;
    }

    /// <summary>The song as an iPod with "Move featured artists to song names" gets it: a copy, or the song itself when there is nothing to
    /// move. Its album artist never keeps a guest, as nothing is lost here.</summary>
    public static Track ForIpod(Track t)
    {
        if (!t.IsMusic) return t;
        var moved = Move(t.DisplayTitle, t.Artist);
        if (moved is null && Split(t.AlbumArtist) is null && Split(t.SharedAlbumArtist ?? "") is null && Split(t.OneArtist ?? "") is null) return t;
        var copy = t.Clone();
        if (moved is { } m) (copy.Title, copy.Artist) = (m.Title, m.Artist);
        (copy.AlbumArtist, copy.SortArtist, copy.SortAlbumArtist) = (Main(t.AlbumArtist), Main(t.SortArtist), Main(t.SortAlbumArtist));
        copy.SharedAlbumArtist = t.SharedAlbumArtist is { } shared ? Main(shared) : null;
        copy.OneArtist = t.OneArtist is { } one ? Main(one) : null;
        copy.InvalidateCaches();
        return copy;
    }

    /// <summary><paramref name="t"/> with the names the library has for it, for rules that go by those (an album's own format).</summary>
    public static Track AsInLibrary(Track t, Track original)
    {
        if (ReferenceEquals(t, original)) return t;
        var copy = t.Clone();
        copy.CopyTagsFrom(original);
        (copy.SharedAlbumArtist, copy.SharedCompilation, copy.OneArtist) = (original.SharedAlbumArtist, original.SharedCompilation, original.OneArtist);
        copy.InvalidateCaches();
        return copy;
    }
}

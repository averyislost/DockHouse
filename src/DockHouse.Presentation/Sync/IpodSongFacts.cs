using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.IPod.ITunesDb;

namespace DockHouse.Presentation.Sync;

/// <summary>Pure helpers that describe a song the way the sync compares it: match key, tag hash, audio key.</summary>
public static class IpodSongFacts
{
    private const char Separator = '\u001f';

    /// <summary>
    /// Title, artist and album folded so harmless differences (case, spacing, full-width letters) don't matter:
    /// each part NFKC-normalised, lower-cased, whitespace collapsed and trimmed. Null counts as empty.
    /// "Song" by "Ann feat. Bob" and "Song ft. Bob" by "Ann" are the same song (<see cref="FeaturedArtists"/>): the iPod may have either.
    /// </summary>
    public static string MatchKey(string? title, string? artist, string? album)
    {
        if (FeaturedArtists.Move(title ?? "", artist ?? "") is { } moved) (title, artist) = moved;
        return string.Join(Separator, Fold(title), Fold(artist), Fold(album));
    }

    /// <summary>The match key of a library song (display title, artist, album).</summary>
    public static string MatchKey(Track t) => MatchKey(t.DisplayTitle, t.Artist, t.Album);

    /// <summary>The match key of a song on the iPod.</summary>
    public static string MatchKey(IpodTrack t) => MatchKey(t.Title, t.Artist, t.Album);

    /// <summary>
    /// The match key of the song as DockHouse sends it, under its album artist alone (<see cref="IpodArtist"/>). Null = it is sent under its own artist.
    /// </summary>
    internal static string? SentKey(Track t) => IpodArtist(t) is var artist && artist != t.Artist ? MatchKey(t.DisplayTitle, artist, t.Album) : null;

    internal static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var normal = s.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        return string.Join(' ', normal.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// A fingerprint of every tag value DockHouse sends to the iPod (the fields <see cref="IpodTrackMapper.ToIpodSong"/>
    /// fills, plus Sound Check). Changing any of them changes the hash; nothing else does.
    /// </summary>
    public static string TagHash(Track t)
    {
        var fields = new[]
        {
            t.DisplayTitle, IpodArtist(t), t.Album, IpodAlbumArtist(t), IpodGenre(t.Genre), t.Composer,
            t.SortTitle, IpodSortArtist(t), t.SortAlbum, t.SortAlbumArtist,
            Num(t.Year), Num(t.TrackNumber), Num(t.TrackCount), Num(t.DiscNumber), Num(t.DiscCount),
            t.IsOnCompilation ? "1" : "0",
            t.SoundCheckDb?.ToString("R", CultureInfo.InvariantCulture) ?? "",
        };
        if (!t.IsMusic) fields = [.. fields, t.Kind.ToString()];   // only then, so music sent by older versions keeps its hash
        // Length-prefixed so a value containing the separator can't make two different tag sets look the same.
        var text = string.Join(Separator, fields.Select(f => $"{f.Length}:{f}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static string Num(int v) => Math.Max(0, v).ToString(CultureInfo.InvariantCulture);

    /// <summary>What the audio file looks like: format|sampleRate|bitrate|durationSeconds. A change means the file itself changed.</summary>
    public static string AudioKey(Track t) => $"{t.Format}|{t.SampleRate}|{t.Bitrate}|{t.DurationMs / 1000}";

    /// <summary>An update that sets every tag field DockHouse sends (for "update in place").</summary>
    /// <remarks>
    /// Album artist and the four sort tags are left alone on the iPod when the library's are blank (decision: "keep the
    /// iPod's value"), so values another app filled in, like "CunninLynguists, The", aren't wiped.
    /// </remarks>
    public static IpodTrackUpdate ToUpdate(Track t, uint trackId)
    {
        static uint U(int v) => (uint)Math.Max(0, v);
        return new IpodTrackUpdate(trackId)
        {
            Title = t.DisplayTitle,
            Artist = IpodArtist(t),
            Album = t.Album,
            AlbumArtist = KeepIpodIfBlank(IpodAlbumArtist(t)),
            Genre = IpodGenre(t.Genre),
            Composer = t.Composer,
            SortTitle = KeepIpodIfBlank(t.SortTitle),
            SortArtist = KeepIpodIfBlank(IpodSortArtist(t)),
            SortAlbum = KeepIpodIfBlank(t.SortAlbum),
            SortAlbumArtist = KeepIpodIfBlank(t.SortAlbumArtist),
            Year = U(t.Year),
            TrackNumber = U(t.TrackNumber),
            TotalTracks = U(t.TrackCount),
            DiscNumber = U(t.DiscNumber),
            TotalDiscs = U(t.DiscCount),
            Compilation = t.IsOnCompilation,
            NormalizationGainDb = t.SoundCheckDb,
            ClearNormalization = t.SoundCheckDb is null,
            Kind = IpodTrackMapper.KindOf(t),
            Show = t.Kind == MediaKind.Podcast ? t.Album : null,
        };
    }

    /// <summary>
    /// The artist the iPod gets. Its Artists menu goes by this alone, so "Drake; Future" would be an artist of its own beside "Drake": on
    /// Drake's album the song goes under Drake (averyislost, Dec 31 2026). The library and the music files keep the full name.
    /// </summary>
    public static string IpodArtist(Track t) => t.IsMusic ? FeaturedArtists.UnderAlbumArtist(t.Artist, IpodAlbumArtist(t)) : t.Artist;

    /// <summary>The sort tag that goes with <see cref="IpodArtist"/>: one for "Drake; Future" would keep the song apart.</summary>
    public static string IpodSortArtist(Track t) =>
        string.IsNullOrWhiteSpace(t.SortArtist) || IpodArtist(t) is var artist && artist == t.Artist ? t.SortArtist
        : string.IsNullOrWhiteSpace(t.SortAlbumArtist) ? IpodArtist(t) : t.SortAlbumArtist;

    /// <summary>
    /// The album artist the iPod gets. It groups an album's songs by this or else by each song's own artist, compilations too, so a
    /// song whose album is by various artists, or was joined under one (<see cref="Track.SharedAlbumArtist"/>), always names one. A marked
    /// album all by one artist doesn't become "Various Artists" (<see cref="Track.OneArtist"/>).
    /// A classic without a list of albums in its database shows all songs of one album name as one album, whatever is sent here.
    /// </summary>
    public static string IpodAlbumArtist(Track t) =>
        string.IsNullOrWhiteSpace(t.AlbumArtist) && t.IsMusic && (t.Compilation || t.SharedAlbumArtist is not null) ? t.OneArtist ?? t.EffectiveAlbumArtist : t.AlbumArtist;

    /// <summary>Null ("leave the iPod's value as it is") when the library's tag is blank.</summary>
    public static string? KeepIpodIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// The genre the iPod gets: only the first of several ("Hip hop; Reggae; Rock" → "Hip hop"), so the iPod's Genres
    /// menu doesn't fill up with combinations (averyislost's choice; the library keeps them all).
    /// </summary>
    public static string IpodGenre(string? genre) => GenreText.First(genre);
}

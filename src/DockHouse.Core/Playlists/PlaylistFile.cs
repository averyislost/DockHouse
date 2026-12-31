using System.Globalization;
using System.Text;
using DockHouse.Core.Library;
using DockHouse.Core.Models;

namespace DockHouse.Core.Playlists;

/// <summary>One song in a playlist file: where it says the song is, and what its #EXTINF line says about it.</summary>
/// <param name="Seconds">0 or less = not said.</param>
/// <param name="Name">"Artist - Title", or "".</param>
public sealed record PlaylistFileEntry(string Location, int Seconds, string Name)
{
    /// <summary>For the list of songs that weren't found.</summary>
    public string Label => Name.Length > 0 ? Name : Location;
}

/// <summary>What a playlist file gives with this library: the songs in the file's order, and the entries that aren't in it.</summary>
public sealed record PlaylistFileMatch(IReadOnlyList<long> Songs, IReadOnlyList<PlaylistFileEntry> NotFound);

/// <summary>Playlist files (.m3u and .m3u8), as most players write and read them. Never changes a music file.</summary>
public static class PlaylistFile
{
    /// <summary>A bigger file isn't a playlist.</summary>
    private const long MaxBytes = 32L << 20;

    // ---------- Writing ----------

    /// <summary>The file's text. Songs under <paramref name="folder"/> (the file's own) get a path from there, so the folder can be moved as one.</summary>
    public static string Write(IEnumerable<Track> songs, string folder)
    {
        var text = new StringBuilder("#EXTM3U\r\n");
        foreach (var t in songs)
        {
            var name = string.IsNullOrWhiteSpace(t.Artist) ? t.DisplayTitle : $"{t.Artist} - {t.DisplayTitle}";
            text.Append(CultureInfo.InvariantCulture, $"#EXTINF:{(t.DurationMs + 500) / 1000},{OneLine(name)}\r\n");
            var path = LocationFor(t.Path, folder);
            // A name that starts with # would be read as a remark.
            text.Append(path.StartsWith('#') ? ".\\" + path : path).Append("\r\n");
        }
        return text.ToString();
    }

    /// <summary>Writes the file as UTF-8, beside itself first, so a file already there is replaced whole or not at all.</summary>
    public static void Save(string path, IEnumerable<Track> songs)
    {
        path = Path.GetFullPath(path);
        var bytes = new UTF8Encoding(false).GetBytes(Write(songs, Path.GetDirectoryName(path)!));
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            AtomicFile.WriteTemp(temp, s => s.Write(bytes));
            AtomicFile.Swap(temp, path);
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>A playlist's name as a file name.</summary>
    public static string FileName(string playlist)
    {
        var bad = Path.GetInvalidFileNameChars();
        var name = new string(playlist.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return (name.Length == 0 ? "Playlist" : name) + ".m3u8";
    }

    private static string LocationFor(string path, string folder)
    {
        var relative = Path.GetRelativePath(folder, path);
        return Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal) ? path : relative;
    }

    private static string OneLine(string s) => s.ReplaceLineEndings(" ").Trim();

    // ---------- Reading ----------

    /// <exception cref="InvalidDataException">It is far too big for a playlist, or holds something else.</exception>
    public static IReadOnlyList<PlaylistFileEntry> Read(string path)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("the file is too big to be a playlist");
        return Parse(Decode(File.ReadAllBytes(path)));
    }

    /// <summary>UTF-8 (with or without a mark) or UTF-16 with one; anything else is this PC's own older character set, as older players wrote.</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (Array.IndexOf(bytes, (byte)0) >= 0) throw new InvalidDataException("the file isn't a playlist");
        var start = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, start, bytes.Length - start); }
        catch (DecoderFallbackException) { return (CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.Latin1).GetString(bytes); }
    }

    public static IReadOnlyList<PlaylistFileEntry> Parse(string text)
    {
        var entries = new List<PlaylistFileEntry>();
        var (seconds, name) = (0, "");
        foreach (var raw in text.Split('\n', '\r'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                if (!line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase)) continue;
                var info = line["#EXTINF:".Length..];
                var comma = info.IndexOf(',');
                name = comma < 0 ? "" : info[(comma + 1)..].Trim();
                // The length can be followed by name="value" pairs.
                var length = (comma < 0 ? info : info[..comma]).Trim().Split(' ')[0];
                seconds = double.TryParse(length, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s is > 0 and < 1_000_000 ? (int)Math.Round(s) : 0;
                continue;
            }
            entries.Add(new PlaylistFileEntry(line, seconds, name));
            (seconds, name) = (0, "");
        }
        return entries;
    }

    // ---------- Finding the songs ----------

    /// <summary>
    /// Finds the entries among the library's songs: by the whole path; else by the end of the path (a library that moved, another PC);
    /// else by artist, title and length. When more than one song fits equally well, none is taken.
    /// </summary>
    /// <param name="folder">The playlist file's folder, where its relative paths start.</param>
    public static PlaylistFileMatch Match(IReadOnlyList<PlaylistFileEntry> entries, string folder, IReadOnlyList<Track> library)
    {
        var byPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in library) byPath.TryAdd(t.Path, t);
        var byFile = library.ToLookup(t => Path.GetFileName(t.Path), StringComparer.OrdinalIgnoreCase);
        var byName = library.Where(t => !string.IsNullOrWhiteSpace(t.Artist) && !string.IsNullOrWhiteSpace(t.Title))
            .ToLookup(t => $"{t.Artist.Trim()} - {t.Title.Trim()}", StringComparer.OrdinalIgnoreCase);

        var songs = new List<long>();
        var missing = new List<PlaylistFileEntry>();
        foreach (var e in entries)
        {
            var path = FullPath(e.Location, folder);
            var song = path is null ? null : byPath.GetValueOrDefault(path) ?? ByEnd(e, path, byFile[Path.GetFileName(path)].ToList());
            song ??= OnlyOne(byName[e.Name].Where(t => LengthFits(e, t)));
            if (song is null) missing.Add(e);
            else songs.Add(song.Id);
        }
        return new PlaylistFileMatch(songs, missing);
    }

    /// <summary>Null for a web address or something that isn't a path.</summary>
    private static string? FullPath(string location, string folder)
    {
        try
        {
            if (location.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(new Uri(location).LocalPath);
            return location.Contains("://", StringComparison.Ordinal) ? null : Path.GetFullPath(location, folder);
        }
        catch (Exception e) when (e is ArgumentException or UriFormatException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    /// <summary>The song whose path ends most like this one. The file name alone ("01 Intro.mp3") is only enough with the right length.</summary>
    private static Track? ByEnd(PlaylistFileEntry e, string path, IReadOnlyList<Track> sameName)
    {
        if (sameName.Count == 0) return null;
        var parts = Parts(path);
        var scored = sameName.Select(t => (Song: t, Same: SameEnd(parts, Parts(t.Path)))).ToList();
        var best = scored.Max(s => s.Same);
        if (OnlyOne(scored.Where(s => s.Same == best).Select(s => s.Song)) is not { } song) return null;
        return best >= 2 && LengthFits(e, song) || e.Seconds > 0 && LengthFits(e, song) ? song : null;
    }

    private static string[] Parts(string path) => path.Split('\\', '/');

    private static int SameEnd(string[] a, string[] b)
    {
        var n = 0;
        while (n < a.Length && n < b.Length && a[^(n + 1)].Equals(b[^(n + 1)], StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    /// <summary>True too when either length isn't known.</summary>
    private static bool LengthFits(PlaylistFileEntry e, Track t) => e.Seconds <= 0 || t.DurationMs <= 0 || Math.Abs(e.Seconds * 1000L - t.DurationMs) <= 3000;

    private static Track? OnlyOne(IEnumerable<Track> songs)
    {
        var two = songs.Take(2).ToList();
        return two.Count == 1 ? two[0] : null;
    }
}

using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DockHouse.Core.Models;
using DockHouse.Presentation.Cd;

namespace DockHouse.Presentation.Lyrics;

public enum LyricsOutcome { Found, Instrumental, NotFound, Unavailable }

/// <param name="Text">Timed lyrics when there are any, else plain ones; null unless <see cref="LyricsOutcome.Found"/>.</param>
public sealed record LyricsAnswer(LyricsOutcome Outcome, string? Text = null, bool IsTimed = false);

/// <summary>Finds a song's lyrics online.</summary>
public interface ILyricsLookup
{
    Task<LyricsAnswer> FindAsync(Track song, CancellationToken ct);
}

/// <summary>
/// LRCLIB (lrclib.net), a free lyrics database that needs no key. It is sent the song's name, artist, album and length, nothing else; asked one thing
/// at a time, and left alone for as long as it asks when it is busy. DockHouse only reads: it never sends lyrics there.
/// </summary>
public sealed partial class LrclibClient(HttpMessageHandler handler, LookupOptions? options = null) : ILyricsLookup, IDisposable
{
    private const string Site = "https://lrclib.net/api/";
    // A busy answer isn't asked again here: the wait it wants (Retry-After) can be long, and is kept in _notBefore.
    private readonly LookupOptions _options = Quiet(options ?? new LookupOptions());
    private readonly LookupHttp _http = new(handler, Quiet(options ?? new LookupOptions()));
    private DateTimeOffset _notBefore;

    private static LookupOptions Quiet(LookupOptions o) =>
        new() { Timeout = o.Timeout, Spacing = o.Spacing, BusyRetries = 0, Now = o.Now, Delay = o.Delay, Version = o.Version };

    /// <summary>What it has on one song.</summary>
    private sealed record Record(string Title, string Artist, double Seconds, bool Instrumental, string? Plain, string? Timed);

    public async Task<LyricsAnswer> FindAsync(Track song, CancellationToken ct)
    {
        var artist = Main(song.Artist);
        if (song.Title.Trim().Length == 0 || artist.Length == 0) return new LyricsAnswer(LyricsOutcome.NotFound);
        if (_options.Now() < _notBefore) return new LyricsAnswer(LyricsOutcome.Unavailable);

        var seconds = Math.Round(song.DurationMs / 1000.0);
        var title = Main(song.Title);
        var query = $"track_name={Esc(title)}&artist_name={Esc(artist)}";
        var exact = query + (song.Album.Trim().Length > 0 ? $"&album_name={Esc(song.Album.Trim())}" : "") + (seconds is >= 1 and <= 3600 ? $"&duration={seconds:0}" : "");

        var (answer, failed) = await AskAsync("get?" + exact, ct).ConfigureAwait(false);
        if (failed) return new LyricsAnswer(LyricsOutcome.Unavailable);
        var best = answer.FirstOrDefault(r => Fits(r, title, artist, seconds));
        if (best is not { Timed: not null } and not { Instrumental: true })
        {
            // Another edition's entry may have what this one lacks.
            (answer, failed) = await AskAsync("search?" + query, ct).ConfigureAwait(false);
            if (failed && best is null) return new LyricsAnswer(LyricsOutcome.Unavailable);
            var others = answer.Where(r => Fits(r, title, artist, seconds)).OrderBy(r => Math.Abs(r.Seconds - seconds)).ToList();
            best = others.FirstOrDefault(r => r.Timed is not null) ?? best ?? others.FirstOrDefault(r => r.Plain is not null) ?? others.FirstOrDefault();
        }
        return best switch
        {
            { Timed: { } timed } => new LyricsAnswer(LyricsOutcome.Found, timed, true),
            { Plain: { } plain } => new LyricsAnswer(LyricsOutcome.Found, plain),
            { Instrumental: true } => new LyricsAnswer(LyricsOutcome.Instrumental),
            _ => new LyricsAnswer(LyricsOutcome.NotFound),
        };
    }

    private async Task<(IReadOnlyList<Record> Records, bool Failed)> AskAsync(string what, CancellationToken ct)
    {
        var r = await _http.GetAsync(Site + what, "application/json", ct).ConfigureAwait(false);
        if (r.Busy)
        {
            // A little more than it asks for, so that everybody it sent away doesn't come back at once.
            var wait = r.RetryAfter is { } asked && asked > TimeSpan.Zero ? asked : TimeSpan.FromSeconds(30);
            _notBefore = _options.Now() + wait * (1 + Random.Shared.NextDouble() * 0.3);
            return ([], true);
        }
        if (r.NotFound || r.Status == HttpStatusCode.BadRequest) return ([], false);
        if (!r.Ok) return ([], true);
        try
        {
            using var json = JsonDocument.Parse(r.Body!);
            return (json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.EnumerateArray().Select(Read).ToList() : [Read(json.RootElement)], false);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return ([], true); }
    }

    private static Record Read(JsonElement e)
    {
        string? Text(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
        return new Record(Text("trackName") ?? "", Text("artistName") ?? "", e.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0,
            e.TryGetProperty("instrumental", out var i) && i.ValueKind == JsonValueKind.True, Text("plainLyrics"), Text("syncedLyrics"));
    }

    /// <summary>The same song at the same length: another version's words, or their times, would be wrong.</summary>
    private static bool Fits(Record r, string title, string artist, double seconds) =>
        Loose(r.Title) == Loose(title) && (Loose(r.Artist) is var theirs && Loose(artist) is var ours && (theirs == ours || theirs.StartsWith(ours, StringComparison.Ordinal)))
        && (seconds <= 0 || r.Seconds <= 0 || Math.Abs(r.Seconds - seconds) <= 3);

    [GeneratedRegex(@"\s*(?:[\(\[]\s*(?:feat|ft|featuring)\b.*|\b(?:feat\.|ft\.|featuring\b|feat\b)\s.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Guests();

    /// <summary>Without "feat. Somebody".</summary>
    private static string Main(string name) => Guests().Replace(name, "").Trim() is { Length: > 0 } main ? main : name.Trim();

    /// <summary>Letters and digits only. A name with none (all signs) stays as it is.</summary>
    private static string Loose(string name)
    {
        var letters = new string(Main(name).Normalize(System.Text.NormalizationForm.FormKC).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return letters.Length > 0 ? letters : name.Trim();
    }

    private static string Esc(string s) => Uri.EscapeDataString(s);

    public void Dispose() => _http.Dispose();
}

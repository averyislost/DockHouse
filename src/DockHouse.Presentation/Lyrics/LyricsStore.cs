using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DockHouse.Core.Library;
using DockHouse.Core.Models;

namespace DockHouse.Presentation.Lyrics;

/// <summary>Lyrics looked up before: a text file each in the data folder, by artist, title and length, so they stay with a song that moves. The
/// words also go into the song's file; these keep the times, which an iPod would show as text. Deleting the folder only forgets the times.</summary>
public sealed class LyricsStore(string folder)
{
    private string PathOf(Track song) => Path.Combine(folder, KeyOf(song) + ".lrc");

    private static string KeyOf(Track song) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{song.Artist.Trim().ToLowerInvariant()}\n{song.Title.Trim().ToLowerInvariant()}\n{(song.DurationMs + 500) / 1000}")))[..32].ToLowerInvariant();

    // ---------- Songs LRCLIB had nothing for, so that a look-up of the whole library doesn't ask about them again soon ----------

    private sealed record Miss(LyricsOutcome Outcome, DateTime Asked);
    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromDays(30);
    private readonly Lock _lock = new();
    private Dictionary<string, Miss>? _missed;
    private string MissedFile => Path.Combine(folder, "not-found.json");

    private Dictionary<string, Miss> Misses()
    {
        if (_missed is not null) return _missed;
        try { _missed = File.Exists(MissedFile) ? JsonSerializer.Deserialize<Dictionary<string, Miss>>(File.ReadAllText(MissedFile)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return _missed ??= [];
    }

    /// <summary>What LRCLIB said in the last month, when it had no lyrics; null = not asked, or they were found.</summary>
    public LyricsOutcome? Missed(Track song)
    {
        lock (_lock) return Misses().TryGetValue(KeyOf(song), out var miss) && miss is not null && DateTime.UtcNow - miss.Asked < AskAgainAfter ? miss.Outcome : null;
    }

    public void NoteMissed(Track song, LyricsOutcome outcome)
    {
        lock (_lock) Misses()[KeyOf(song)] = new Miss(outcome, DateTime.UtcNow);
    }

    /// <summary>Only a memory: when it can't be saved, they are asked about again.</summary>
    public void SaveMissed()
    {
        string text;
        lock (_lock)
        {
            if (_missed is null) return;
            text = JsonSerializer.Serialize(_missed.Where(m => m.Value is not null && DateTime.UtcNow - m.Value.Asked < AskAgainAfter).ToDictionary());
        }
        Save(MissedFile, text);
    }

    public string? Load(Track song) => Load(PathOf(song));

    /// <summary>The lyrics the song's file had before a look-up replaced them; null = it had none.</summary>
    public string? LoadOriginal(Track song) => Load(OriginalOf(song));

    private string OriginalOf(Track song) => PathOf(song) + ".original";

    /// <summary>Null forgets them. False when they couldn't be kept: then nothing may be replaced.</summary>
    public bool SaveOriginal(Track song, string? text)
    {
        if (text is not null) return Save(OriginalOf(song), text);
        Delete(OriginalOf(song));
        return true;
    }

    private static string? Load(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>False when it couldn't be kept (they still show this time).</summary>
    public bool Save(Track song, string text) => Save(PathOf(song), text);

    private bool Save(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var temp = path + ".tmp";
            AtomicFile.WriteTemp(temp, s => s.Write(new UTF8Encoding(false).GetBytes(text)));
            AtomicFile.Swap(temp, path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Remove(Track song)
    {
        Delete(PathOf(song));
        Delete(OriginalOf(song));
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

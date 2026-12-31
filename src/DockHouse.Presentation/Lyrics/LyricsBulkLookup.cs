using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.Core.Util;
using DockHouse.Presentation.ViewModels;

namespace DockHouse.Presentation.Lyrics;

/// <summary>
/// Library Checkup's look-up for many songs: one after the other, in the background, also after that window is closed. Never replaces lyrics a file has.
/// What is found is kept at once in the data folder, and goes into the music files some songs at a time, never while <paramref name="mustWait"/>
/// (a sync, an import or a scan works with them). For the UI thread; the file work is done off it.
/// </summary>
public sealed class LyricsBulkLookup(MusicLibrary library, TagEditor files, ILyricsLookup lookup, LyricsStore store, Func<bool> mustWait, Action<string, Exception> onError)
{
    /// <summary>Files are written in groups, so that lists, checks and the iPod page don't start over for every song.</summary>
    internal const int GroupSize = 20;
    /// <summary>LRCLIB couldn't be reached this often in a row: enough.</summary>
    private const int Tries = 3;
    /// <summary>For the tests: how long before asking again, and before looking whether the files are free.</summary>
    internal TimeSpan AskAgain { get; set; } = TimeSpan.FromSeconds(60);
    internal TimeSpan LookAgain { get; set; } = TimeSpan.FromSeconds(1);

    private CancellationTokenSource? _stop;
    private long _writing;
    private int _done, _of, _found, _failed;

    /// <summary>Raised on the UI thread for every song, at the start and at the end.</summary>
    public event Action? Changed;
    public bool IsRunning => _stop is not null;
    /// <summary>How far it is, or how it ended; "" before the first time.</summary>
    public string Text { get; private set; } = "";
    /// <summary>For the tests.</summary>
    internal Task Work { get; private set; } = Task.CompletedTask;

    /// <summary>The library is being told about lyrics this put into a song.</summary>
    internal bool IsWriting(IReadOnlyCollection<long> ids) => ids.Count == 1 && Volatile.Read(ref _writing) is not 0 and var id && ids.Contains(id);

    /// <summary>What it said about a song in the last weeks; "" = not asked, or there were lyrics.</summary>
    public string NoteOf(Track song) => store.Missed(song) switch { null => "", LyricsOutcome.Instrumental => "Instrumental", _ => "Not on LRCLIB" };

    /// <summary>The songs worth asking about: not those asked lately without luck, unless there are no others.</summary>
    public IReadOnlyList<Track> Worth(IReadOnlyList<Track> songs) => songs.Where(s => store.Missed(s) is null).ToList() is { Count: > 0 } fresh ? fresh : songs;

    public void Start(IReadOnlyList<Track> songs)
    {
        if (IsRunning || songs.Count == 0) return;
        _stop = new CancellationTokenSource();
        (_done, _of, _found, _failed) = (0, songs.Count, 0, 0);
        Work = RunAsync(songs.Select(s => s.Id).ToList(), _stop.Token);
    }

    public void Stop() => _stop?.Cancel();

    private void Say(string text)
    {
        Text = text;
        Changed?.Invoke();
    }

    private void SayProgress() =>
        Say($"Looking up lyrics: {_done:N0} of {_of:N0}, {_found:N0} found");

    private async Task RunAsync(List<long> ids, CancellationToken ct)
    {
        var group = new List<(Track Song, LyricsText Lyrics, string Text)>();
        var end = "";
        try
        {
            SayProgress();
            foreach (var id in ids)
            {
                ct.ThrowIfCancellationRequested();
                if (library.Get(id) is { } song && await FindAsync(song, ct) is { } found)
                {
                    _found++;
                    group.Add(found);
                }
                _done++;
                if (group.Count >= GroupSize) await WriteAsync(group, ct);
                SayProgress();
            }
        }
        catch (OperationCanceledException) { end = "Stopped. "; }
        catch (UnreachableException) { end = "The lyrics service can't be reached right now, so DockHouse stopped. "; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            onError("Looking up lyrics", e);
            end = "Something went wrong, so DockHouse stopped. ";
        }
        // After Stop too, but then without waiting for a sync: those are kept, and are written the next time.
        try { await WriteAsync(group, ct); }
        catch (OperationCanceledException) { end = "Stopped. "; }
        store.SaveMissed();
        _stop!.Dispose();
        _stop = null;
        Say($"{end}Found lyrics for {_found:N0} of {TimeFormat.Count(_done, "song", "songs")}."
            + (_failed > 0 ? $" {TimeFormat.Count(_failed, "file", "files")} couldn't be changed." : ""));
    }

    private sealed class UnreachableException : Exception;

    /// <summary>Null = nothing for this song. Kept in the data folder when it returns.</summary>
    private async Task<(Track, LyricsText, string)?> FindAsync(Track song, CancellationToken ct)
    {
        // The file may have got some since, or the library doesn't know yet; and an earlier look-up's may not be in the file.
        var (skip, kept) = await Task.Run(() => (!File.Exists(song.Path) || LyricsViewModel.InFile(song, files) is not null, store.Load(song)), ct);
        if (skip) return null;
        if (LyricsText.Parse(kept) is { } before) return (song, before, kept!);
        for (var tries = 1; ; tries++)
        {
            LyricsAnswer answer;
            try { answer = await Task.Run(() => lookup.FindAsync(song, ct), ct); }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            {
                onError("Looking up lyrics", e);
                answer = new LyricsAnswer(LyricsOutcome.Unavailable);
            }
            if (LyricsText.Parse(answer.Text) is { } lyrics)
            {
                await Task.Run(() => store.Save(song, answer.Text!), CancellationToken.None);
                return (song, lyrics, answer.Text!);
            }
            if (answer.Outcome != LyricsOutcome.Unavailable)
            {
                store.NoteMissed(song, answer.Outcome == LyricsOutcome.Instrumental ? LyricsOutcome.Instrumental : LyricsOutcome.NotFound);
                if (_done % 50 == 49) store.SaveMissed();
                return null;
            }
            if (tries == Tries) throw new UnreachableException();
            Say($"The lyrics service is busy or can't be reached. Trying again soon: {_done:N0} of {_of:N0}, {_found:N0} found");
            await Task.Delay(AskAgain, ct);
        }
    }

    private async Task WriteAsync(List<(Track Song, LyricsText Lyrics, string Text)> group, CancellationToken ct)
    {
        try
        {
            foreach (var (song, lyrics, text) in group)
            {
                while (mustWait())
                {
                    ct.ThrowIfCancellationRequested();
                    if (!Text.StartsWith("Waiting")) Say($"Waiting to save lyrics until DockHouse is done with your music files: {_found:N0} found");
                    await Task.Delay(LookAgain, ct);
                }
                Volatile.Write(ref _writing, song.Id);
                if (!await LyricsViewModel.KeepAsync(files, store, song, lyrics, text, replace: false)) _failed++;
            }
        }
        finally
        {
            Volatile.Write(ref _writing, 0);
            group.Clear();
        }
    }
}

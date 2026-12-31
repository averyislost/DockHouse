#if DEBUG
using DockHouse.Core.Models;
using DockHouse.Presentation.Lyrics;

namespace DockHouse.App.Practice;

/// <summary>The practice mode's lyrics: made-up lines, one every three seconds, whatever the song. Nothing goes online.</summary>
public sealed class PracticeLyrics : ILyricsLookup
{
    public async Task<LyricsAnswer> FindAsync(Track song, CancellationToken ct)
    {
        await Task.Delay(500, ct).ConfigureAwait(false);
        var lines = Enumerable.Range(0, 60).Select(i => $"[{i * 3 / 60:00}:{i * 3 % 60:00}.00]" + (i % 9 == 8 ? "" : i % 4 == 2
            ? $"Made-up line {i + 1}, a longer one that needs a second row in the panel" : $"Made-up line {i + 1}"));
        return new LyricsAnswer(LyricsOutcome.Found, string.Join("\n", lines), true);
    }
}
#endif

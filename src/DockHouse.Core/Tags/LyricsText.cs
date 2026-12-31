using System.Globalization;
using System.Text.RegularExpressions;

namespace DockHouse.Core.Tags;

/// <param name="StartMs">When the line is sung; null in lyrics without times.</param>
public sealed record LyricLine(long? StartMs, string Text);

/// <summary>A song's lyrics as lines, read from plain text or LRC ("[01:23.45]Words", the usual form of timed lyrics).</summary>
public sealed partial record LyricsText(IReadOnlyList<LyricLine> Lines, bool IsTimed)
{
    [GeneratedRegex(@"\G\s*\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex Stamp();

    /// <summary>Times inside a line, word by word.</summary>
    [GeneratedRegex(@"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>")]
    private static partial Regex WordStamp();

    /// <summary>"[ar:Somebody]", "[offset:+250]": about the file, not sung. "[Chorus]" has no colon and is kept.</summary>
    [GeneratedRegex(@"^\s*\[(ar|al|ti|au|by|re|ve|la|id|length|offset|tool|lr)\s*:(.*)\]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Header();

    /// <summary>Null when there is nothing to show.</summary>
    public static LyricsText? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var plain = new List<string>();
        var timed = new List<LyricLine>();
        long offset = 0;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (Header().Match(raw) is { Success: true } header)
            {
                if (header.Groups[1].Value.Equals("offset", StringComparison.OrdinalIgnoreCase)
                    && long.TryParse(header.Groups[2].Value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var o) && Math.Abs(o) < 600_000) offset = o;
                continue;
            }
            var starts = new List<long>();
            var at = 0;
            while (Stamp().Match(raw, at) is { Success: true } m)
            {
                starts.Add(Ms(m));
                at = m.Index + m.Length;
            }
            var words = WordStamp().Replace(raw[at..], "").Trim();
            plain.Add(words);
            foreach (var start in starts) timed.Add(new LyricLine(start, words));
        }
        if (timed.Count >= 2 && timed.Any(l => l.Text.Length > 0))
            // A positive offset means the words come sooner.
            return new LyricsText(timed.Select(l => l with { StartMs = Math.Max(0, l.StartMs!.Value - offset) }).OrderBy(l => l.StartMs).ToList(), true);
        var first = plain.FindIndex(l => l.Length > 0);
        return first < 0 ? null : new LyricsText(plain.Skip(first).Take(plain.FindLastIndex(l => l.Length > 0) - first + 1).Select(l => new LyricLine(null, l)).ToList(), false);
    }

    /// <summary>The words alone, as they go into a song's file: an iPod shows whatever stands there, times too.</summary>
    public string Words => string.Join("\n", Lines.Select(l => l.Text)).Trim('\n');

    /// <summary>The same words, whatever their times and empty lines.</summary>
    public bool SameWords(LyricsText? other) =>
        other is not null && Lines.Select(l => l.Text).Where(l => l.Length > 0).SequenceEqual(other.Lines.Select(l => l.Text).Where(l => l.Length > 0));

    /// <summary>The lines as LRC text (plain text when they have no times), for <see cref="Parse"/> to read again.</summary>
    public static string Write(IEnumerable<LyricLine> lines) => string.Join("\n", lines.Select(l =>
        (l.StartMs is { } ms ? string.Create(CultureInfo.InvariantCulture, $"[{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000:000}]") : "") + l.Text.ReplaceLineEndings(" ").Trim()));

    private static long Ms(Match m)
    {
        var part = m.Groups[3].Value;
        var ms = part.Length == 0 ? 0 : int.Parse(part.PadRight(3, '0'), CultureInfo.InvariantCulture);
        return (long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) * 1000 + ms;
    }

    /// <summary>The line being sung at this moment: the last one that has started; -1 before the first, or without times.</summary>
    public int LineAt(long ms)
    {
        if (!IsTimed) return -1;
        var (low, high) = (0, Lines.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Lines[middle].StartMs <= ms) low = middle + 1;
            else high = middle;
        }
        return low - 1;
    }
}

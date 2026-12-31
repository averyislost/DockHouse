using DockHouse.Core.Models;
using DockHouse.IPod.ITunesDb;

namespace DockHouse.Presentation.Sync;

/// <summary>How iPod songs line up with library songs. Duplicates are never guessed: they come back as ambiguous.</summary>
public sealed class IpodMatchResult
{
    public List<(IpodTrack Ipod, Track Track)> Linked { get; } = [];
    /// <summary>iPod songs with no library candidate.</summary>
    public List<IpodTrack> NotInLibrary { get; } = [];
    public List<(IpodTrack Ipod, IReadOnlyList<Track> Candidates)> Ambiguous { get; } = [];
}

/// <summary>Matches iPod songs to library songs by title, artist, album (folded) and length within 2 seconds.</summary>
public static class IpodMatcher
{
    /// <summary>Longest length difference that still counts as the same song.</summary>
    public const int LengthToleranceMs = 2000;

    public static IpodMatchResult Match(IReadOnlyList<Track> library, IReadOnlyList<IpodTrack> ipod)
    {
        var (byKey, bySentKey) = (new Dictionary<string, List<Track>>(), new Dictionary<string, List<Track>>());
        static void Add(Dictionary<string, List<Track>> to, string key, Track track)
        {
            if (!to.TryGetValue(key, out var list)) to[key] = list = [];
            list.Add(track);
        }
        foreach (var track in library)
        {
            Add(byKey, IpodSongFacts.MatchKey(track), track);
            if (IpodSongFacts.SentKey(track) is { } sent) Add(bySentKey, sent, track);
        }

        var candidates = ipod.Select(p => (Song: p, Found: CandidatesFor(p, byKey))).ToList();
        // A song sent under its album artist alone is looked for by that name only when nothing has the library's own.
        if (bySentKey.Count > 0)
        {
            var taken = candidates.SelectMany(c => c.Found).Select(t => t.Id).ToHashSet();
            candidates = candidates.Select(c => c.Found.Count > 0 ? c : (c.Song, CandidatesFor(c.Song, bySentKey).Where(t => !taken.Contains(t.Id)).ToList())).ToList();
        }
        // A library song claimed by two or more iPod songs is a duplicate: neither claimant is linked.
        var claims = candidates.Where(c => c.Found.Count == 1).GroupBy(c => c.Found[0].Id).ToDictionary(g => g.Key, g => g.Count());

        var result = new IpodMatchResult();
        foreach (var (song, found) in candidates)
        {
            if (found.Count == 0) result.NotInLibrary.Add(song);
            else if (found.Count == 1 && claims[found[0].Id] == 1) result.Linked.Add((song, found[0]));
            else result.Ambiguous.Add((song, found));
        }
        return result;
    }

    private static List<Track> CandidatesFor(IpodTrack song, Dictionary<string, List<Track>> byKey)
    {
        if (!byKey.TryGetValue(IpodSongFacts.MatchKey(song), out var same)) return [];
        return same.Where(t => Math.Abs(t.DurationMs - (long)song.LengthMs) <= LengthToleranceMs).ToList();
    }
}

namespace DockHouse.Presentation.Cd;

/// <summary>What was found for an album. Match null = nothing with that name.</summary>
/// <param name="CoverFailed">There is a cover, but it couldn't be loaded.</param>
public sealed record AlbumAnswer(AlbumMatch? Match, byte[]? Cover = null, bool CoverFailed = false);

/// <summary>Looks up one album of the library for Look Up All.</summary>
public interface IAlbumLookup
{
    /// <summary>Null = no answer (offline, busy). Only the caller's own cancel throws.</summary>
    Task<AlbumAnswer?> LookUpAsync(AlbumAsk ask, CancellationToken ct);
}

/// <summary>
/// On MusicBrainz: one search by artist and album (the only names sent; songs are compared here), then the release that fits best, and
/// others only when they could change the answer. It shares the app's clients, so it keeps to their one request a second; a CD goes first.
/// </summary>
public sealed class AlbumLookup(MusicBrainzClient musicBrainz, ICoverLookup covers, Func<TimeSpan, CancellationToken, Task>? delay = null) : IAlbumLookup
{
    internal const int MaxReleases = 4;
    /// <summary>While none has these songs: some artists have several albums of one name.</summary>
    internal const int MaxTries = 8;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<AlbumAnswer?> LookUpAsync(AlbumAsk ask, CancellationToken ct)
    {
        await AfterCds(ct).ConfigureAwait(false);
        if (await musicBrainz.FindReleasesAsync(ask.Artist, ask.Album, ct).ConfigureAwait(false) is not { } hits) return null;

        var ranked = AlbumMatching.Rank(ask, hits);
        var releases = new List<AlbumRelease>();
        AlbumHit? good = null;
        var (unseen, others, fits) = (false, false, false);
        // A number or title that is to be filled in may depend on the edition; year and genre belong to the album.
        var byEdition = ask.Songs.Any(s => s.TrackNumber <= 0 || string.IsNullOrWhiteSpace(s.Title));
        var elsewhere = new HashSet<string?>();
        while (ranked.Count > 0)
        {
            // An album whose songs are others comes last with its other editions.
            var hit = ranked.Find(h => !elsewhere.Contains(h.GroupId)) ?? ranked[0];
            ranked.Remove(hit);
            if (good is not null)
            {
                if (hit.Songs < ask.Songs.Count || !AlbumMatching.Same(hit.Artist, ask.Artist) || !AlbumMatching.Same(hit.Title, ask.Album)) continue;
                others = true;
                if (hit.GroupId == good.GroupId && !byEdition) continue;
            }
            if (releases.Count >= (fits ? MaxReleases : MaxTries))
            {
                unseen = good is not null;
                break;
            }
            await AfterCds(ct).ConfigureAwait(false);
            var (answered, release) = await musicBrainz.ReleaseAsync(hit.ReleaseId, ct).ConfigureAwait(false);
            if (!answered) return null;
            if (release is null) continue;
            releases.Add(release);
            var fit = AlbumMatching.Fit(ask, release);
            if (fit is null) elsewhere.Add(hit.GroupId);
            else fits = true;
            if (good is null && fit is { IsGood: true }) good = hit;
        }

        var match = AlbumMatching.Best(ask, releases, unseen, others);
        if (match is null || !ask.WantsCover) return new AlbumAnswer(match);
        var cover = await covers.FrontCoverAsync(match.Release.Id, ct, match.Release.GroupId).ConfigureAwait(false);
        return new AlbumAnswer(match, cover, cover is null && match.Release.HasCover);
    }

    private async Task AfterCds(CancellationToken ct)
    {
        while (musicBrainz.IsBusyWithCd) await _delay(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
    }
}

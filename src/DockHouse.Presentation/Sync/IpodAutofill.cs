using DockHouse.Core.Formats;
using DockHouse.Core.Models;

namespace DockHouse.Presentation.Sync;

/// <summary>The songs DockHouse picked for an iPod the library doesn't fit on. Saved in the iPod's notes, so that nothing changes by itself until the next mix.</summary>
public sealed class IpodMix
{
    /// <summary>1, 2, 3…: decides the shuffle.</summary>
    public int Number { get; set; }
    public DateTime MadeUtc { get; set; }
    /// <summary>Its sync went through: the next time the iPod is connected gets a new one. False: a stopped sync goes on with this one.</summary>
    public bool Finished { get; set; }
    /// <summary>The format settings it was picked for: another format makes room for more songs, or fewer.</summary>
    public string Format { get; set; } = "";
    /// <summary>Library ids, those most worth keeping first.</summary>
    public List<long> Songs { get; set; } = [];

    public IpodMix Clone(bool finished) => new() { Number = Number, MadeUtc = MadeUtc, Finished = finished, Format = Format, Songs = [.. Songs] };
}

/// <summary>What the page shows of a mix.</summary>
/// <param name="Better">The best format in which the whole library would fit, or null.</param>
public sealed record IpodMixFacts(int Songs, int Of, IpodFormatChoice? Better);

/// <param name="Mix">Null: everything fits (or can't be helped), and the plan is the usual one.</param>
public sealed record IpodAutofillResult(IpodSyncInput Input, IpodSyncPlan Plan, IReadOnlyList<IpodFormatOption> Options, IpodMixFacts? Mix);

/// <summary>
/// "Entire library" on an iPod too small for it (averyislost, Dec 31 2026): half of the room goes to the most played songs, half changes with every mix. It only steps
/// in when the sync wouldn't fit at all; then it keeps to the 10% that should stay free. Audiobooks and podcasts go first, and songs that aren't
/// in the library, that wait in Review or that were paired by hand are never its business. Pure, but for the time on a new mix.
/// </summary>
public static class IpodAutofill
{
    /// <param name="plan"><see cref="IpodSyncPlanner.Plan"/>, or what a test puts in its place.</param>
    /// <param name="doneMix">The number of the finished mix the iPod came with: that one is over. Null = none.</param>
    public static IpodAutofillResult Plan(IpodSyncInput input, Func<IpodSyncInput, IpodSyncPlan> plan, IpodFormatRules rules, int? doneMix, DateTime nowUtc)
    {
        var usual = plan(input);
        var (songs, other) = IpodFormatAdvisor.AfterSync(usual, input.Library, input.Ipod, input.Record, input.Unticked);
        var capacity = input.Ipod.CapacityBytes;
        var plain = new IpodAutofillResult(input, usual, IpodFormatAdvisor.Options(songs, rules, capacity, other), null);
        if (input.Mode != IpodSyncMode.EntireLibrary) return plain;

        // What is unticked in a mix's preview mustn't change which songs are in it: the picking looks at the library without those unticks.
        var all = usual;
        // (Planned once more only when they may be what makes it fit.)
        var held = usual.Add.Where(a => a.Item.Unticked).Sum(a => a.Item.Bytes)
            + usual.ReplaceAudio.Concat(usual.Reconvert).Concat(usual.Repair).Where(r => r.Item.Unticked).Sum(r => r.Item.Bytes);
        if (usual.FreeAfter - held < IpodSyncPlan.SpaceReserve && input.Unticked.Any(IsPickersOwn))
        {
            var whole = input with { Unticked = input.Unticked.Where(k => !IsPickersOwn(k)).ToHashSet() };
            all = plan(whole);
            (songs, other) = IpodFormatAdvisor.AfterSync(all, input.Library, input.Ipod, input.Record, whole.Unticked);
        }
        var picker = new Picker(input, all, songs, other, doneMix, nowUtc);
        var chosen = all.Fits ? null : picker.Pick(rules, FormatKey(input.FormatSettings));
        var options = (ReferenceEquals(all, usual) ? plain.Options : IpodFormatAdvisor.Options(songs, rules, capacity, other)).Select(o =>
        {
            if (o.Choice == rules.Main) return chosen is null ? o : o with { Songs = picker.Music(chosen), Of = picker.MusicCount };
            // Over the 10% that should stay free, but everything still goes on.
            if (o.Overflow <= (long)(capacity * IpodFormatAdvisor.FreeShare) - IpodSyncPlan.SpaceReserve) return o;
            var settings = input.FormatSettings is { } s ? s with { ConvertTo = IpodFormatChoices.Key(o.Choice) } : null;
            return picker.Pick(rules.WithMain(o.Choice), FormatKey(settings)) is { } pick ? o with { Songs = picker.Music(pick), Of = picker.MusicCount } : o;
        }).ToList();
        if (chosen is null) return plain with { Options = options };

        var mixed = input with { Chosen = chosen.Songs.Concat(picker.Always).ToHashSet(), Autofill = chosen };
        return new IpodAutofillResult(mixed, plan(mixed), options, new IpodMixFacts(picker.Music(chosen), picker.MusicCount,
            options.FirstOrDefault(o => o is { Recommended: true, Fits: true })?.Choice));
    }

    private static bool IsPickersOwn(string key) => !key.StartsWith("remove:", StringComparison.Ordinal) && !key.StartsWith("gone:", StringComparison.Ordinal) && key != IpodSyncPlanner.UnusedCoversKey;

    private static string FormatKey(IpodFormatSettings? s) => s is null ? "" : s.ConvertTo + string.Concat(s.Overrides
        .Select(o => $"|{o.PlaylistId}{o.AlbumKey}={o.ConvertTo}").Order(StringComparer.Ordinal));

    private sealed class Picker
    {
        private readonly IReadOnlyList<IpodFormatSong> _music, _always;
        private readonly long _capacity, _other;
        private readonly IpodMix? _last;
        private readonly bool _goesOn;
        private readonly DateTime _now;
        private readonly HashSet<long> _saved, _newSongs, _musicIds;
        /// <summary>The steady half's order, and the fresh half's.</summary>
        private readonly List<IpodFormatSong> _steady, _fresh;

        /// <summary>Goes on the iPod whatever the mix: audiobooks, podcasts, songs paired by hand.</summary>
        public IReadOnlyList<long> Always { get; }
        public int MusicCount { get; }

        public Picker(IpodSyncInput input, IpodSyncPlan all, IReadOnlyList<IpodFormatSong> songs, long other, int? doneMix, DateTime now)
        {
            (_capacity, _other, _now) = (input.Ipod.CapacityBytes, other, now);
            var paired = (input.Record?.Songs ?? []).Where(l => l.HandPaired).Select(l => l.LibraryTrackId).Concat(input.ReviewPairs.Values).ToHashSet();
            songs = songs.Select(s => s with { Song = IpodTrackMapper.WithFileAlacFacts(s.Song) }).ToList();
            _always = songs.Where(s => !s.Song.IsMusic || paired.Contains(s.Song.Id)).ToList();
            _music = songs.Where(s => s.Song.IsMusic && !paired.Contains(s.Song.Id)).ToList();
            Always = _always.Select(s => s.Song.Id).ToList();
            MusicCount = songs.Count(s => s.Song.IsMusic);
            _musicIds = _music.Select(s => s.Song.Id).ToHashSet();

            _last = input.Record?.Mix;
            _goesOn = _last is not null && !(_last.Finished && _last.Number == doneMix);
            _saved = _last?.Songs.ToHashSet() ?? [];
            _newSongs = _last is null ? [] : _music.Where(s => s.Song.DateAddedUtc > _last.MadeUtc && !_saved.Contains(s.Song.Id)).Select(s => s.Song.Id).ToHashSet();

            // With the plays and ratings made on the iPod since, which this sync brings.
            var heard = all.PlaysAndRatings.GroupBy(p => p.Song.Id).ToDictionary(g => g.Key, g => g.First().Outcome.Library);
            var place = (_last?.Songs ?? []).Select((id, i) => (id, i)).GroupBy(x => x.id).ToDictionary(g => g.Key, g => g.First().i);
            var number = _goesOn ? _last!.Number : (_last?.Number ?? 0) + 1;
            ulong Shuffle(IpodFormatSong s) => Mixed((ulong)s.Song.Id * 0x9E3779B97F4A7C15UL ^ Mixed((ulong)number));
            (int Plays, int Rating) Liked(IpodFormatSong s) => heard.TryGetValue(s.Song.Id, out var h) ? (h.PlayCount, h.Rating) : (s.Song.PlayCount, s.Song.Rating);
            _steady = _music.Select(s => (Song: s, Liked: Liked(s))).OrderByDescending(x => x.Liked.Plays).ThenByDescending(x => x.Liked.Rating).ThenBy(x => x.Song.OnIpodBytes is null)
                .ThenBy(x => place.GetValueOrDefault(x.Song.Song.Id, int.MaxValue)).ThenBy(x => Shuffle(x.Song)).Select(x => x.Song).ToList();
            _fresh = _music.OrderByDescending(s => _newSongs.Contains(s.Song.Id)).ThenBy(s => s.OnIpodBytes is not null).ThenBy(Shuffle).ToList();
            Number = number;
        }

        private int Number { get; }

        /// <summary>The songs for this format; null when not even the audiobooks and podcasts, or no music at all, would fit.</summary>
        public IpodMix? Pick(IpodFormatRules rules, string format)
        {
            var sizes = new Dictionary<long, long>();
            long Size(IpodFormatSong s)
            {
                if (sizes.TryGetValue(s.Song.Id, out var known)) return known;
                var plan = rules.PlanFor(s.Song);
                return sizes[s.Song.Id] = s.SentAgain(plan) ? FormatInfo.EstimateIpodBytes(s.Song, plan) : s.OnIpodBytes!.Value;
            }
            var always = _always.Sum(Size);
            var room = (long)Math.Floor(_capacity * (1 - IpodFormatAdvisor.FreeShare)) - _other - always;
            if (room <= 0) return null;

            var picked = new List<long>();
            var taken = new HashSet<long>();
            long used = 0;
            void Fill(IEnumerable<IpodFormatSong> songs, long upTo)
            {
                foreach (var s in songs)
                {
                    if (taken.Contains(s.Song.Id) || used + Size(s) > upTo) continue;
                    used += Size(s);
                    taken.Add(s.Song.Id);
                    picked.Add(s.Song.Id);
                }
            }

            if (_goesOn)
            {
                var byId = _music.ToDictionary(s => s.Song.Id);
                var kept = _last!.Songs.Distinct().Where(byId.ContainsKey).Select(id => byId[id]).ToList();
                var sameFormat = _last.Format == format;
                // Sizes were only estimated before the sync: a mix that is on the iPod stays as it is while it fits at all.
                if (sameFormat && _newSongs.Count == 0 && kept.Sum(Size) + always + _other <= _capacity - IpodSyncPlan.SpaceReserve) return _last.Clone(_last.Finished);
                Fill(_fresh.Where(s => _newSongs.Contains(s.Song.Id)), room / 2);
                var added = picked.ToList();
                Fill(kept, room);
                if (!sameFormat) Fill(_fresh, room);
                // The new ones belong to the fresh half: behind the steady ones in the order of what to keep.
                picked = [.. picked.Skip(added.Count), .. added];
            }
            else
            {
                Fill(_steady, room / 2);
                Fill(_fresh, room);
            }
            return picked.Count == 0 ? null : new IpodMix { Number = Number, MadeUtc = _now, Format = format, Songs = picked };
        }

        /// <summary>How many songs that is, with the ones paired by hand.</summary>
        public int Music(IpodMix mix) => mix.Songs.Count(_musicIds.Contains) + _always.Count(s => s.Song.IsMusic);

        /// <summary>SplitMix64: the same numbers on every PC, unlike .NET's own hash codes.</summary>
        private static ulong Mixed(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }
    }
}

using System.Globalization;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Playlists;

public static class SmartPlaylistEvaluator
{
    /// <param name="seed">Decides the random order: the same seed always gives the same songs (<see cref="Seed"/>).</param>
    /// <param name="last">Songs to use only when the others run out, for a random order (New Mix).</param>
    public static IReadOnlyList<Track> Evaluate(IEnumerable<Track> tracks, SmartRules rules, DateTime nowUtc, long seed = 0, IReadOnlySet<long>? last = null)
    {
        var tests = rules.Rules.Select(r => Test(r, nowUtc)).ToArray();
        var matches = tracks.Where(t => tests.Length == 0 || (rules.MatchAll ? tests.All(test => test(t)) : tests.Any(test => test(t)))).ToList();
        var most = rules.LimitMinutes is > 0 ? long.MaxValue : rules.Limit is > 0 and var limit ? limit : long.MaxValue;
        var time = rules.LimitMinutes is > 0 and var minutes ? minutes * 60_000L : long.MaxValue;
        if (matches.Count <= most && (time == long.MaxValue || matches.All(t => t.DurationMs > 0) && matches.Sum(t => t.DurationMs) <= time)) return Order(matches, rules.LimitOrder, keepAll: true, seed, last);
        var ordered = Order(matches, rules.LimitOrder, keepAll: false, seed, last);
        if (time == long.MaxValue) return ordered.Take((int)most).ToList();

        // By time: a random mix skips what doesn't fit; "highest rated" stops there, or it wouldn't be the highest rated.
        var (picked, left) = (new List<Track>(), time);
        foreach (var t in ordered.Where(t => t.DurationMs > 0))
        {
            if (t.DurationMs > left)
            {
                if (rules.LimitOrder != SmartLimitOrder.Random) break;
                continue;
            }
            picked.Add(t);
            left -= t.DurationMs;
        }
        return picked;
    }

    /// <summary>A playlist's own shuffle: each New Mix has another.</summary>
    public static long Seed(Playlist p) => (long)Scramble((ulong)p.Id * 1_000_003 + (ulong)p.Mix);

    private static ulong Scramble(ulong x)   // SplitMix64
    {
        x += 0x9E3779B97F4A7C15;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EB;
        return x ^ (x >> 31);
    }

    /// <summary>The names in "Rock; Metal".</summary>
    public static string[] Names(string list) => list.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The years in "1970-1979; 1994"; null if a part isn't a year or a range.</summary>
    public static IReadOnlyList<(int From, int To)>? YearRanges(string list)
    {
        var ranges = new List<(int, int)>();
        foreach (var part in Names(list))
        {
            var ends = part.Split('-', '\u2013');
            if (ends.Length > 2 || !int.TryParse(ends[0], NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var from)
                || !int.TryParse(ends[^1], NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var to)) return null;
            ranges.Add(from <= to ? (from, to) : (to, from));
        }
        return ranges.Count > 0 ? ranges : null;
    }

    /// <summary>One rule, prepared once for many songs.</summary>
    private static Func<Track, bool> Test(SmartRule rule, DateTime nowUtc)
    {
        if (rule.Operator is not (SmartOperator.IsAnyOf or SmartOperator.IsNoneOf)) return t => Matches(t, rule, nowUtc);
        var none = rule.Operator == SmartOperator.IsNoneOf;
        if (rule.Field == SmartField.Year)
        {
            if (YearRanges(rule.Value) is not { } ranges) return _ => false;
            return t => t.Year > 0 ? ranges.Any(r => t.Year >= r.From && t.Year <= r.To) != none : none;
        }
        var names = Names(rule.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return t =>
        {
            var value = TextOf(t, rule.Field);
            return (value.Contains(';') ? Names(value).Any(names.Contains) : names.Contains(value.Trim())) != none;
        };
    }

    public static bool Matches(Track t, SmartRules rules, DateTime nowUtc)
    {
        if (rules.Rules.Count == 0) return true;
        return rules.MatchAll
            ? rules.Rules.All(r => Matches(t, r, nowUtc))
            : rules.Rules.Any(r => Matches(t, r, nowUtc));
    }

    public static bool Matches(Track t, SmartRule rule, DateTime nowUtc)
    {
        if (rule.Operator is SmartOperator.IsAnyOf or SmartOperator.IsNoneOf) return Test(rule, nowUtc)(t);
        switch (rule.Field)
        {
            case SmartField.LastPlayed:
                return MatchDate(t.LastPlayedUtc, rule, nowUtc);
            case SmartField.DateAdded:
                return MatchDate(t.DateAddedUtc, rule, nowUtc);
            case SmartField.Year:
                return MatchNumber(t.Year, rule);
            case SmartField.Rating:
                return MatchNumber(t.Stars, rule);
            case SmartField.PlayCount:
                return MatchNumber(t.PlayCount, rule);
            case SmartField.SkipCount:
                return MatchNumber(t.SkipCount, rule);
            case SmartField.Duration:
                return MatchNumber(t.DurationMs / 1000.0, rule);
            case SmartField.Compilation:
                var want = rule.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || rule.Value.Trim() == "1";
                return rule.Operator == SmartOperator.IsNot ? t.Compilation != want : t.Compilation == want;
            default:
                return MatchText(TextOf(t, rule.Field), rule);
        }
    }

    private static string TextOf(Track t, SmartField field) => field switch
    {
        SmartField.Title => t.DisplayTitle,
        SmartField.Artist => t.Artist,
        SmartField.AlbumArtist => t.EffectiveAlbumArtist,
        SmartField.Album => t.Album,
        SmartField.Genre => t.Genre,
        SmartField.Composer => t.Composer,
        SmartField.Format => FormatInfo.ShortName(t.Format),
        _ => "",
    };

    private static bool MatchText(string value, SmartRule rule)
    {
        var v = rule.Value ?? "";
        return rule.Operator switch
        {
            SmartOperator.Contains => value.Contains(v, StringComparison.OrdinalIgnoreCase),
            SmartOperator.DoesNotContain => !value.Contains(v, StringComparison.OrdinalIgnoreCase),
            SmartOperator.Is => string.Equals(value.Trim(), v.Trim(), StringComparison.OrdinalIgnoreCase),
            SmartOperator.IsNot => !string.Equals(value.Trim(), v.Trim(), StringComparison.OrdinalIgnoreCase),
            SmartOperator.StartsWith => value.StartsWith(v, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static bool MatchNumber(double value, SmartRule rule)
    {
        if (!double.TryParse(rule.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var target)) return false;
        return rule.Operator switch
        {
            SmartOperator.Is => Math.Abs(value - target) < 0.0001,
            SmartOperator.IsNot => Math.Abs(value - target) >= 0.0001,
            SmartOperator.AtLeast => value >= target,
            SmartOperator.AtMost => value <= target,
            _ => false,
        };
    }

    private static bool MatchDate(DateTime? value, SmartRule rule, DateTime nowUtc)
    {
        if (!double.TryParse(rule.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var days)) return false;
        var cutoff = nowUtc - TimeSpan.FromDays(days);
        return rule.Operator switch
        {
            SmartOperator.InTheLastDays => value is DateTime d && d >= cutoff,
            // "Not played in the last 180 days" includes songs that were never played.
            SmartOperator.NotInTheLastDays => value is not DateTime d2 || d2 < cutoff,
            _ => false,
        };
    }

    private static List<Track> Order(List<Track> items, SmartLimitOrder order, bool keepAll, long seed, IReadOnlySet<long>? last)
    {
        IEnumerable<Track> sorted = order switch
        {
            SmartLimitOrder.MostPlayed => items.OrderByDescending(t => t.PlayCount),
            SmartLimitOrder.LeastPlayed => items.OrderBy(t => t.PlayCount),
            SmartLimitOrder.HighestRated => items.OrderByDescending(t => t.Rating).ThenByDescending(t => t.PlayCount),
            SmartLimitOrder.MostRecentlyAdded => items.OrderByDescending(t => t.DateAddedUtc),
            SmartLimitOrder.MostRecentlyPlayed => items.OrderByDescending(t => t.LastPlayedUtc ?? DateTime.MinValue),
            SmartLimitOrder.LeastRecentlyPlayed => items.OrderBy(t => t.LastPlayedUtc ?? DateTime.MinValue),
            // Each song's place comes from its id, so the others keep theirs when one comes or goes.
            _ => keepAll ? items : items.OrderBy(t => last?.Contains(t.Id) == true).ThenBy(t => Scramble((ulong)t.Id ^ (ulong)seed)),
        };
        return sorted.ToList();
    }
}

public static class SmartPlaylistPresets
{
    public static IEnumerable<(string name, SmartRules rules)> All()
    {
        yield return ("Top Rated", new SmartRules
        {
            Rules = { new SmartRule(SmartField.Rating, SmartOperator.AtLeast, "4") },
        });
        yield return ("Recently Added", new SmartRules
        {
            Rules = { new SmartRule(SmartField.DateAdded, SmartOperator.InTheLastDays, "30") },
            Limit = 500,
            LimitOrder = SmartLimitOrder.MostRecentlyAdded,
        });
        yield return ("Recently Played", new SmartRules
        {
            Rules = { new SmartRule(SmartField.LastPlayed, SmartOperator.InTheLastDays, "14") },
            Limit = 100,
            LimitOrder = SmartLimitOrder.MostRecentlyPlayed,
        });
        yield return ("Top 25 Most Played", new SmartRules
        {
            Rules = { new SmartRule(SmartField.PlayCount, SmartOperator.AtLeast, "1") },
            Limit = 25,
            LimitOrder = SmartLimitOrder.MostPlayed,
        });
        yield return ("Not Played in 6 Months", new SmartRules
        {
            Rules =
            {
                new SmartRule(SmartField.Rating, SmartOperator.AtLeast, "4"),
                new SmartRule(SmartField.LastPlayed, SmartOperator.NotInTheLastDays, "180"),
            },
            Limit = 300,
            LimitOrder = SmartLimitOrder.Random,
        });
    }
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Playlists;

/// <summary>What a description became.</summary>
/// <param name="Rules">At most one rule per field and direction: the editor knows them by that.</param>
/// <param name="NotUsed">The person's own words that mean nothing here, or name nothing in the library.</param>
/// <param name="Notes">Whole sentences about words that were understood but couldn't be used.</param>
public sealed record PlaylistWordsResult(IReadOnlyList<SmartRule> Rules, int? Limit, int? LimitMinutes, SmartLimitOrder? Order, string Name,
    IReadOnlyList<string> NotUsed, IReadOnlyList<string> Notes)
{
    public bool IsEmpty => Rules.Count == 0 && Limit is null && LimitMinutes is null && Order is null;
}

/// <summary>The library's genres and artists, prepared once for reading many descriptions.</summary>
public sealed class PlaylistNames
{
    private const int LongestName = 8;
    private readonly Dictionary<string, HashSet<string>> _genresWith = [];
    private readonly Dictionary<string, HashSet<string>> _genresCalled = [];
    private readonly Dictionary<string, HashSet<string>> _artists = [];

    public PlaylistNames(IEnumerable<Track> tracks)
    {
        var (genres, artists) = (new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        foreach (var t in tracks)
        {
            if (t.Genre.Length > 0) genres.UnionWith(SmartPlaylistEvaluator.Names(t.Genre));
            if (t.Artist.Length > 0) artists.UnionWith(SmartPlaylistEvaluator.Names(t.Artist));
        }
        foreach (var genre in genres)
            // "Hip-Hop/Rap" and "Trip-Hop, Downtempo" are several genres in one name.
            foreach (var piece in genre.Split([',', '/', '|', '[', ']'], StringSplitOptions.RemoveEmptyEntries).Append(genre)) Add(_genresCalled, Key(piece), genre);
        foreach (var genre in genres)
        {
            var words = PlaylistWords.Fold(genre).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var from = 0; from < words.Length; from++)
                for (var to = from + 1; to <= words.Length; to++)
                    if (Means(words, from, to)) Add(_genresWith, string.Concat(words[from..to]), genre);
        }
        foreach (var artist in artists)
        {
            var key = Key(artist);
            Add(_artists, key, artist);
            if (artist.StartsWith("The ", StringComparison.OrdinalIgnoreCase)) Add(_artists, Key(artist[4..]), artist);
        }
    }

    /// <summary>Whether these words of a genre's name stand for it. One word alone must be its last ("punk" in Ska punk) or a genre here itself:
    /// "trip" isn't Trip Hop, or a road trip would be.</summary>
    private bool Means(string[] words, int from, int to)
    {
        if (words[from..to].All(PlaylistWords.IsSmall)) return false;
        return to - from > 1 || _genresCalled.ContainsKey(words[from]) || to == words.Length && words[from] is not ("hop" or "wave" or "other");
    }

    private static void Add(Dictionary<string, HashSet<string>> to, string key, string name)
    {
        if (key.Length == 0) return;
        if (!to.TryGetValue(key, out var names)) to[key] = names = new(StringComparer.OrdinalIgnoreCase);
        names.Add(name);
    }

    /// <summary>Without spaces, so that "hiphop", "hip hop" and "Hip-Hop" are the same.</summary>
    internal static string Key(string name) => PlaylistWords.Fold(name).Replace(" ", "");

    /// <summary>Every genre with these words in its name.</summary>
    internal IReadOnlyCollection<string> GenresWith(string key) => _genresWith.GetValueOrDefault(key) ?? [];
    /// <summary>Genres that are called exactly this.</summary>
    internal IReadOnlyCollection<string> GenresCalled(string name) => _genresCalled.GetValueOrDefault(Key(name)) ?? [];
    internal IReadOnlyCollection<string> Artists(string key) => _artists.GetValueOrDefault(key) ?? [];
    internal static int MostWords => LongestName;
}

/// <summary>
/// Turns plain words into a smart playlist's rules: a fixed range of English phrases, worked out here, nothing sent anywhere. Phrases with a
/// form of their own (lengths, years, plays…) are taken out first, each marked as used; what is left is looked up as genre, mood or artist.
/// </summary>
public static class PlaylistWords
{
    private static readonly HashSet<string> Small = [.. ("a about all an and any are around as at be bunch but for from genre get give good i in include including is it just kind like lots make me mix music "
        + "my of on only or play playlist please plus some something song songs stuff that the then things to track tracks tune tunes type want was were which with worth long").Split(' ').Except(["like", "good"])];

    internal static bool IsSmall(string word) => Small.Contains(word);

    /// <summary>Artists with a name like these need "by": the word alone more likely means something else.</summary>
    private static readonly HashSet<string> NeedsBy = [.. ("air bad beach best big car clean cold cool dance day dinner down drive driving easy fast fun great happy hard heart heavy home hot late live loud love low morning new night old party quiet "
        + "rain road sleep slow soft spring summer sun train trip winter yes young").Split(' ')];

    private const string Number = @"(?:\d+(?:\.\d+)?|an?|one|two|three|four|five|six|seven|eight|nine|ten|twelve|fifteen|twenty|thirty|forty|fifty|sixty|ninety)";
    private const string Songs = "(?:songs?|tracks?|tunes?|music)";
    private const string Heard = "(?:played|heard|listened to)";
    private const string Decade = @"(?:(?:19|20)\d0s|\d0s|fifties|sixties|seventies|eighties|nineties|noughties)";
    private const string Year = @"(?:(?:19|20)\d\d)";
    private static readonly string Time = $@"(?:(?<half>half an? hour|half hour)|(?<h>{Number}) hours?(?<andhalf> and a half)|(?<h>{Number}) and a half hours|(?<h>{Number}) ?(?:hours?|hrs?|h)(?: (?:and )?(?<m>{Number}) ?(?:minutes?|mins?|m))?|(?<m>{Number}) ?(?:minutes?|mins?))";
    private static readonly string Period = $@"(?:(?:in|within|during|for|over|since) )?(?:the )?(?:(?:this|last|past|previous) )?(?:(?<n>{Number}) )?(?<u>days?|weeks?|months?|years?|today)";

    private static readonly Dictionary<string, double> Numbers = new()
    {
        ["a"] = 1, ["an"] = 1, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["twelve"] = 12,
        ["fifteen"] = 15, ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50, ["sixty"] = 60, ["ninety"] = 90,
    };

    private static readonly (string Pattern, SmartLimitOrder Order, string Name)[] Orders =
    [
        ("least recently played", SmartLimitOrder.LeastRecentlyPlayed, "Long Unplayed"), ("most recently played", SmartLimitOrder.MostRecentlyPlayed, "Recently Played"),
        ("newest|latest|most recently added", SmartLimitOrder.MostRecentlyAdded, "Newest"), ("least played", SmartLimitOrder.LeastPlayed, "Least Played"),
        ("most played", SmartLimitOrder.MostPlayed, "Most Played"), ("(?:highest|best|top) rated", SmartLimitOrder.HighestRated, "Highest Rated"),
    ];

    /// <summary>Lower case, no accents, "&amp;" as "and"; everything but letters, digits and "$" is a space.</summary>
    public static string Fold(string text) => Read(text).Folded;

    /// <summary>The folded text, and for each of its characters where it came from.</summary>
    private static (string Folded, List<int> From) Read(string text)
    {
        var (sb, from) = (new StringBuilder(text.Length + 8), new List<int>(text.Length + 8));
        void Put(string s, int at) { foreach (var c in s) if (c != ' ' || sb.Length > 0 && sb[^1] != ' ') { sb.Append(c); from.Add(at); } }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var betweenNumbers = i > 0 && i < text.Length - 1 && char.IsDigit(text[i + 1]) && (char.IsDigit(text[i - 1]) || text[i - 1] is 's' or 'S' && i > 1 && char.IsDigit(text[i - 2]));
            if (c is '\'' or '\u2019' or '\u2018') continue;   // 90's, I've
            if (c == '&') Put(" and ", i);
            else if (c == '+') Put(" plus ", i);
            else if (c is '-' or '\u2013' && betweenNumbers) Put(" to ", i);
            else if (c == '.' && betweenNumbers) Put(".", i);
            else if (c is ',' or ';' or '.' or '!' or '?' or ':') Put(" ", i);
            else if (char.IsLetterOrDigit(c) || c == '$')
                foreach (var d in c < 128 ? c.ToString() : c.ToString().Normalize(NormalizationForm.FormD))
                {
                    if (CharUnicodeInfo.GetUnicodeCategory(d) != UnicodeCategory.NonSpacingMark) Put(char.ToLowerInvariant(d).ToString(), i);
                }
            else Put(" ", i);
        }
        while (sb.Length > 0 && sb[^1] == ' ') { sb.Length--; from.RemoveAt(from.Count - 1); }
        return (sb.ToString(), from);
    }

    public static PlaylistWordsResult Parse(string? description, PlaylistNames names) => new Reader(description ?? "", names).Read();

    private sealed class Reader(string description, PlaylistNames names)
    {
        private const char Used = '|';
        private readonly List<int> _from = [];
        private char[] _text = [];
        private readonly List<SmartRule> _rules = [];
        private readonly List<string> _notes = [];
        private readonly List<string> _years = [], _notYears = [], _yearNames = [], _otherNames = [];
        private int? _limit, _minutes, _yearsFrom;
        private SmartLimitOrder? _order;

        public PlaylistWordsResult Read()
        {
            var (folded, from) = PlaylistWords.Read(description.Length > 500 ? description[..500] : description);
            _text = folded.ToCharArray();
            _from.AddRange(from);
            Plays();
            Lengths();
            Years();
            Ratings();
            var (moods, genres, artists) = Names();
            YearRules();

            var parts = new[] { moods.Select(m => m.Name), _yearNames, genres.Select(Title) }.SelectMany(p => p).Distinct().ToList();
            var name = string.Join(" ", parts);
            if (artists.Count > 0) name = (name.Length > 0 ? name + " by " : "") + string.Join(" & ", artists.Take(3));
            if (name.Length == 0) name = _otherNames.FirstOrDefault() ?? "My Mix";
            return new(_rules, _limit, _minutes, _order, name.Length > 60 ? name[..60].TrimEnd() : name, Left(), _notes);
        }

        // ---------- Taking phrases out ----------

        private void Take(string pattern, Func<Match, bool> use)
        {
            // Again from the start after each one, as the text changes.
            for (var at = 0; ;)
            {
                var m = Regex.Match(new string(_text)[at..], $@"(?<![^ ])(?:{pattern})(?![^ ])", RegexOptions.CultureInvariant);
                if (!m.Success) return;
                var start = at + m.Index;
                if (use(m)) Mark(start, m.Length);
                at = start + Math.Max(1, m.Length);
                if (at >= _text.Length) return;
            }
        }

        private void Mark(int start, int length)
        {
            for (var i = start; i < start + length; i++) if (_text[i] != ' ') _text[i] = Used;
        }

        private static double Value(string number) => Numbers.TryGetValue(number, out var n) ? n : double.Parse(number, CultureInfo.InvariantCulture);
        private static string Text(double n) => n.ToString(CultureInfo.InvariantCulture);

        private bool Add(SmartField field, SmartOperator op, string value, string? name = null)
        {
            if (_rules.Any(r => r.Field == field)) return false;   // said twice: the second is shown as not used
            _rules.Add(new SmartRule(field, op, value));
            if (name is not null) _otherNames.Add(name);
            return true;
        }

        private static string Days(Match m)
        {
            var count = m.Groups["n"].Success ? Value(m.Groups["n"].Value) : 1;
            return Text(Math.Max(1, Math.Round(count * m.Groups["u"].Value.TrimEnd('s') switch { "week" => 7, "month" => 30, "year" => 365, _ => 1 })));
        }

        private void Plays()
        {
            foreach (var (pattern, order, name) in Orders)
                Take($"(?:my |the )?(?:{pattern})(?: first)?", _ =>
                {
                    if (_order is not null) return false;
                    _order = order;
                    _otherNames.Add(name);
                    return true;
                });
            Take($"(?:(?:ive|i have|i|been) )*never (?:been )?{Heard}|unplayed", _ => Add(SmartField.PlayCount, SmartOperator.Is, "0", "Never Played"));
            Take($"(?:{Songs} )?(?:nothing|not|no {Songs}|havent|have not|hasnt|i havent|i have not)(?: (?:that|ive|i|have|been))* {Heard} {Period}",
                m => Add(SmartField.LastPlayed, SmartOperator.NotInTheLastDays, Days(m), "Not Played Lately"));
            Take($"(?:(?:that|ive|i|have|been) )*{Heard} {Period}", m => Add(SmartField.LastPlayed, SmartOperator.InTheLastDays, Days(m), "Played Lately"));
            Take("recently played", _ => Add(SmartField.LastPlayed, SmartOperator.InTheLastDays, "30", "Recently Played"));
            Take($"not added {Period}", m => Add(SmartField.DateAdded, SmartOperator.NotInTheLastDays, Days(m)));
            Take($"added {Period}", m => Add(SmartField.DateAdded, SmartOperator.InTheLastDays, Days(m), "Recently Added"));
            Take("recently added", _ => Add(SmartField.DateAdded, SmartOperator.InTheLastDays, "30", "Recently Added"));
        }

        private static double Minutes(Match m)
        {
            if (m.Groups["half"].Success) return 30;
            var minutes = m.Groups["h"].Success ? Value(m.Groups["h"].Value) * 60 : 0;
            if (m.Groups["andhalf"].Success || m.Value.Contains("and a half")) minutes += 30;
            return minutes + (m.Groups["m"].Success ? Value(m.Groups["m"].Value) : 0);
        }

        private void Lengths()
        {
            const string less = "under|below|less than|shorter than|up to|at most|no longer than|no more than", more = "over|above|more than|longer than|at least|no shorter than";
            bool Song(Match m, SmartOperator op) => Minutes(m) > 0 && Add(SmartField.Duration, op, Text(Math.Round(Minutes(m) * 60)));
            // "Songs" decides: each song's length, not the playlist's.
            Take($"(?:nothing|no {Songs}) (?:{more}) {Time}", m => Song(m, SmartOperator.AtMost));
            Take($"(?:nothing|no {Songs}) (?:{less}) {Time}", m => Song(m, SmartOperator.AtLeast));
            Take($"{Songs}(?: that are| of)? (?:{less}) {Time}(?: each| long)*|(?:{less}) {Time} each", m => Song(m, SmartOperator.AtMost));
            Take($"{Songs}(?: that are| of)? (?:{more}) {Time}(?: each| long)*|(?:{more}) {Time} each", m => Song(m, SmartOperator.AtLeast));
            bool Whole(double minutes)
            {
                if (_minutes is not null || _limit is not null || minutes < 1 || minutes > 100_000) return false;
                _minutes = (int)Math.Round(minutes);
                return true;
            }
            Take($"(?:(?:{less}|max|maximum|roughly) )?{Time}(?: long)?(?! songs| tracks)", m => Whole(Minutes(m)));
        }

        private static (int First, int Last) Decades(string word)
        {
            var first = word switch
            {
                "fifties" => 1950, "sixties" => 1960, "seventies" => 1970, "eighties" => 1980, "nineties" => 1990, "noughties" => 2000,
                { Length: 5 } => int.Parse(word[..4]),
                _ => int.Parse(word[..2]) is var d && d >= 30 ? 1900 + d : 2000 + d,
            };
            return (first, first + 9);
        }

        private static (int First, int Last) Years(string word) => char.IsLetter(word[0]) || word[^1] == 's' ? Decades(word) : (int.Parse(word), int.Parse(word));

        private void Years()
        {
            var one = $"(?:{Decade}|{Year})";
            const string the = "(?:the |early the )?";
            bool Range(int first, int last, bool not, string name)
            {
                if (last < first) (first, last) = (last, first);
                (not ? _notYears : _years).Add(first == last ? $"{first}" : $"{first}-{last}");
                if (!not) _yearNames.Add(name);
                return true;
            }
            Take($"between {the}(?<a>{one}) and {the}(?<b>{one})|(?:from )?{the}(?<a>{one}) (?:to|through|until|till) {the}(?<b>{one})",
                m => Range(Years(m.Groups["a"].Value).First, Years(m.Groups["b"].Value).Last, false, $"{m.Groups["a"].Value}-{m.Groups["b"].Value}"));
            // From 1, not 0: a song without a year is never "before 2000".
            Take($"(?:from )?(?:before|pre|older than|earlier than) {the}(?<a>{one})", m => Range(1, Years(m.Groups["a"].Value).First - 1, false, "Before " + m.Groups["a"].Value));
            Take($"(?:up to|until|till) {the}(?<a>{one})", m => Range(1, Years(m.Groups["a"].Value).Last, false, "Up to " + m.Groups["a"].Value));
            bool From(int year)
            {
                if (_yearsFrom is not null) return false;
                _yearsFrom = year;
                _yearNames.Add($"{year} and Later");
                return true;
            }
            Take($"(?:from )?(?:after|newer than|later than) {the}(?<a>{one})", m => From(Years(m.Groups["a"].Value).Last + 1));
            Take($"since {the}(?<a>{one})|(?:from )?{the}(?<a>{one}) (?:on|onwards?|and (?:later|newer|up|after))", m => From(Years(m.Groups["a"].Value).First));
            Take($"(?:no|not|nothing from|without|except)(?: from)? {the}(?<a>{one})", m => Range(Years(m.Groups["a"].Value).First, Years(m.Groups["a"].Value).Last, true, ""));
            Take($"(?<a>{one})", m => Range(Years(m.Groups["a"].Value).First, Years(m.Groups["a"].Value).Last, false, m.Value.Length > 0 && char.IsLetter(m.Value[0]) ? Title(m.Value) : m.Value));
        }

        private void YearRules()
        {
            if (_yearsFrom is { } from && _years.Count == 0) _rules.Add(new(SmartField.Year, SmartOperator.AtLeast, $"{from}"));
            else if (_years.Count > 0) _rules.Add(new(SmartField.Year, SmartOperator.IsAnyOf, string.Join("; ", _years.Concat(_yearsFrom is { } f ? [$"{f}-9999"] : []).Distinct())));
            if (_notYears.Count > 0) _rules.Add(new(SmartField.Year, SmartOperator.IsNoneOf, string.Join("; ", _notYears.Distinct())));
        }

        private void Ratings()
        {
            bool Stars(Match m, SmartOperator op) => Value(m.Groups["n"].Value) is >= 1 and <= 5 and var n && n == Math.Floor(n) && Add(SmartField.Rating, op, Text(n), $"{n} Stars");
            Take("unrated|not rated|no (?:rating|stars)|without (?:a rating|stars)", _ => Add(SmartField.Rating, SmartOperator.Is, "0", "Unrated"));
            Take($"(?:at least )(?<n>{Number}) stars?|(?<n>{Number}) stars? (?:(?:and|or) )?(?:up|more|above|higher|better|plus)|(?<n>{Number}) plus stars?|(?<n>{Number}) (?:or|to) (?:5|five) stars?", m => Stars(m, SmartOperator.AtLeast));
            Take($"(?<n>{Number}) stars?", m => Stars(m, SmartOperator.Is));
            Take("(?:my )?favou?rites?", _ => Add(SmartField.Rating, SmartOperator.AtLeast, "4", "Favourites"));
            // "25 songs", also with words between: "50 rock songs". Years, lengths and stars are taken by now.
            Take($@"(?:top )?(?<n>\d{{1,4}}|ten|twelve|fifteen|twenty|thirty|forty|fifty|sixty|ninety)(?= (?:[^ ]+ ){{0,5}}?{Songs})|top (?<n>\d{{1,4}})(?= \|)", m =>
            {
                if (_limit is not null || _minutes is not null || Value(m.Groups["n"].Value) < 1) return false;
                if (m.Value.StartsWith("top ", StringComparison.Ordinal) && _order is null) return false;   // top by what?
                _limit = (int)Value(m.Groups["n"].Value);
                return true;
            });
        }

        // ---------- Genres, moods and artists ----------

        private (List<(string Name, string Word)> Moods, List<string> Genres, List<string> Artists) Names()
        {
            var words = new List<(int Start, int Length, string Word)>();
            for (var i = 0; i < _text.Length;)
            {
                var end = Array.IndexOf(_text, ' ', i);
                if (end < 0) end = _text.Length;
                words.Add((i, end - i, new string(_text, i, end - i)));
                i = end + 1;
            }
            var (moods, notMoods, genres, notGenres, artists, notArtists) = (new List<(string Name, string Word)>(), new List<(string Name, string Word)>(), new List<string>(), new List<string>(), new List<string>(), new List<string>());
            var (genreNames, notGenreNames) = (new List<string>(), new List<string>());
            var (not, by) = (false, false);
            for (var i = 0; i < words.Count; i++)
            {
                var word = words[i].Word;
                if (word is "or" or "nor" or "and" && i > 0) continue;   // "no country or rap" is no to both
                if (word is "like" or "similar")
                {
                    // "Like Bonobo" isn't understood: the name must not become "by Bonobo".
                    var skip = i + (i + 1 < words.Count && words[i + 1].Word == "to" ? 2 : 1);
                    i = Math.Max(i, skip + Longest(words, skip, (k, _) => names.Artists(k).Count > 0) - 1);
                    (not, by) = (false, false);
                    continue;
                }
                if (word is "no" or "not" or "without" or "except" or "nothing")
                {
                    not = true;
                    by = i + 1 < words.Count && words[i + 1].Word == "by";
                    var to = by ? i + 1 : i;
                    if (Found(to + 1)) for (var k = i; k <= to; k++) Mark(words[k].Start, words[k].Length);
                    i = to;
                    continue;
                }
                if (word == "by") { by = true; if (Found(i + 1)) Mark(words[i].Start, words[i].Length); continue; }
                var n = Look(i, out var use);
                if (n == 0)
                {
                    // "No polka or rap" is no to rap too, also when there is no polka in the library.
                    var goesOn = not && words.Skip(i + 1).Take(2).Any(w => w.Word is "or" or "nor");
                    if (!goesOn && word is not ("the" or "any" or "music" or "songs")) (not, by) = (false, false);
                    continue;
                }
                use!();
                Mark(words[i].Start, words[i + n - 1].Start + words[i + n - 1].Length - words[i].Start);
                i += n - 1;

                bool Found(int at) => (at < words.Count && words[at].Word == "the" ? Look(at + 1, out _) : 0) + (at < words.Count ? Look(at, out _) : 0) > 0;
            }

            int Look(int at, out Action? use)
            {
                var (no, artistOnly) = (not, by);
                use = null;
                if (at >= words.Count) return 0;
                var artist = Longest(words, at, (k, count) => names.Artists(k).Count > 0 && (artistOnly || count > 1 || !IsSmall(words[at].Word) && !NeedsBy.Contains(words[at].Word)));
                var mood = artistOnly ? 0 : Longest(words, at, (k, _) => Mood(k) is not null);
                var genre = artistOnly ? 0 : Longest(words, at, (k, _) => names.GenresWith(Alias(k)).Count > 0);
                string KeyOf(int count) => string.Concat(words.Skip(at).Take(count).Select(w => w.Word));
                if (mood > 0 && mood >= artist && mood >= genre) { var found = Mood(KeyOf(mood))!; var said = string.Join(' ', words.Skip(at).Take(mood).Select(w => w.Word)); use = () => (no ? notMoods : moods).Add((found, said)); return mood; }
                if (genre > 0 && genre >= artist)
                {
                    var key = Alias(KeyOf(genre));
                    var said = string.Join(' ', words.Skip(at).Take(genre).Select(w => w.Word));
                    use = () => { (no ? notGenres : genres).AddRange(names.GenresWith(key)); (no ? notGenreNames : genreNames).Add(said); };
                    return genre;
                }
                if (artist > 0) { var key = KeyOf(artist); use = () => (no ? notArtists : artists).AddRange(names.Artists(key)); return artist; }
                return 0;
            }

            if (genres.Count > 0 && moods.Count > 0)
            {
                foreach (var (_, word) in moods) _notes.Add($"\u201c{word}\u201d wasn\u2019t used: you named a genre.");
                moods.Clear();
            }
            foreach (var (list, into) in new[] { (moods, genres), (notMoods, notGenres) })
                foreach (var (name, word) in list.ToList())
                {
                    var found = MoodGenres.All.First(m => m.Name == name).Genres.SelectMany(names.GenresCalled).ToList();
                    into.AddRange(found);
                    if (found.Count > 0) continue;
                    _notes.Add($"\u201c{word}\u201d wasn\u2019t used: your library has none of its genres.");
                    list.Remove((name, word));
                }
            void List(SmartField field, SmartOperator op, List<string> values)
            {
                if (values.Count > 0) _rules.Add(new(field, op, string.Join("; ", values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))));
            }
            List(SmartField.Genre, SmartOperator.IsAnyOf, genres);
            List(SmartField.Genre, SmartOperator.IsNoneOf, notGenres);
            List(SmartField.Artist, SmartOperator.IsAnyOf, artists);
            List(SmartField.Artist, SmartOperator.IsNoneOf, notArtists);
            return (moods, genreNames, artists.Distinct().ToList());
        }

        private static string Alias(string key) => key switch { "rnb" => "randb", "dnb" or "drumnbass" => "drumandbass", "altrock" => "alternativerock", _ => key };

        private static string? Mood(string key) => MoodGenres.All.FirstOrDefault(m => m.Words.Any(w => w.Replace(" ", "") == key)).Name;

        /// <summary>How many words from <paramref name="at"/> on make the longest name that fits, or 0.</summary>
        private static int Longest(List<(int Start, int Length, string Word)> words, int at, Func<string, int, bool> fits)
        {
            var most = 0;
            var key = "";
            for (var n = 1; n <= PlaylistNames.MostWords && at + n <= words.Count; n++)
            {
                if (words[at + n - 1].Word[0] == Used) break;
                key += words[at + n - 1].Word;
                if (fits(key, n)) most = n;
            }
            return most;
        }

        private static string Title(string text) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text);

        /// <summary>The words nothing was made of, as the person wrote them; neighbours together.</summary>
        private List<string> Left()
        {
            var list = new List<string>();
            int? first = null;
            var last = 0;
            for (var i = 0; i < _text.Length;)
            {
                var end = Array.IndexOf(_text, ' ', i);
                if (end < 0) end = _text.Length;
                var word = new string(_text, i, end - i);
                if (word[0] != Used && !IsSmall(word)) { first ??= _from[i]; last = _from[end - 1]; }
                else if (first is { } f) { list.Add(description[f..(last + 1)]); first = null; }
                i = end + 1;
            }
            if (first is { } g) list.Add(description[g..(last + 1)]);
            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}

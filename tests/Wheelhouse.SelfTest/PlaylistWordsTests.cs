using System.Diagnostics;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playlists;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>Playlists from a description: the phrases, the new rule conditions, limits by time, and songs that stay put.</summary>
public static class PlaylistWordsTests
{
    private static Track Song(long id, string genre = "", string artist = "", int year = 0, int seconds = 200, int stars = 0, int plays = 0) => new()
    {
        Id = id, Path = $@"C:\made-up\{id}.flac", Title = $"Song {id}", Genre = genre, Artist = artist, Year = year, DurationMs = seconds * 1000L, Rating = stars * 20, PlayCount = plays,
        DateAddedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    private static readonly PlaylistNames Names = new(
    [
        Song(1, "Hip hop", "Drake"), Song(2, "Hip-Hop/Rap", "Future"), Song(3, "Rock", "The Beatles"), Song(4, "Alternative Rock", "Beyoncé"), Song(5, "Pop", "A$AP Rocky"),
        Song(6, "Pop punk", "Blink-182"), Song(7, "R&B; Soul", "Bonobo"), Song(8, "Country", "Party"), Song(9, "Trip-Hop, Downtempo, Drum And Bass", "Drake; Future"), Song(10, "Metal", "Simon & Garfunkel"),
        Song(11, "Funk", "Earth, Wind & Fire"), Song(12, "Trip Hop", "Live"),
    ]);

    private static string Rule(SmartRule r) => $"{r.Field} {r.Operator} {r.Value}";

    /// <summary>Everything a description became, on one line.</summary>
    private static string Say(string words)
    {
        var r = PlaylistWords.Parse(words, Names);
        var parts = r.Rules.Select(Rule).Order(StringComparer.Ordinal).ToList();
        if (r.LimitMinutes is { } m) parts.Add($"{m} min");
        if (r.Limit is { } n) parts.Add($"{n} songs");
        if (r.Order is { } o) parts.Add($"by {o}");
        if (r.NotUsed.Count > 0) parts.Add("? " + string.Join(", ", r.NotUsed));
        return string.Join(" | ", parts);
    }

    public static async Task RunAsync(Check t)
    {
        Console.WriteLine("playlists from words:");
        Phrases(t);
        Moods(t);
        Conditions(t);
        TimeLimit(t);
        StayPut(t);
        await Editor(t);
        await MainWindow(t);
        Speed(t);
    }

    private static void Phrases(Check t)
    {
        const string hipHop = "Genre IsAnyOf Hip hop; Hip-Hop/Rap", rock = "Genre IsAnyOf Alternative Rock; Rock";
        foreach (var (words, expected) in new[]
        {
            // The playlist's length
            ("90 minutes", "90 min"), ("2 hours", "120 min"), ("an hour and a half", "90 min"), ("half an hour", "30 min"), ("1 hour 20 minutes", "80 min"), ("90min of rock", rock + " | 90 min"),
            ("25 songs", "25 songs"), ("50 rock songs", rock + " | 50 songs"), ("two and a half hours", "150 min"), ("about 45 minutes long", "45 min"),
            // Each song's
            ("songs under 4 minutes", "Duration AtMost 240"), ("tracks over 10 minutes", "Duration AtLeast 600"), ("no songs longer than 5 minutes", "Duration AtMost 300"),
            ("2 hours of songs under 4 minutes", "Duration AtMost 240 | 120 min"),
            // Genres
            ("rock or metal", "Genre IsAnyOf Alternative Rock; Metal; Rock"), ("no country", "Genre IsNoneOf Country"), ("hip-hop", hipHop), ("HIPHOP", hipHop), ("hip hop", hipHop), ("rap", "Genre IsAnyOf Hip-Hop/Rap"),
            ("rnb", "Genre IsAnyOf R&B"), ("R&B", "Genre IsAnyOf R&B"), ("rock, no country or metal", rock + " | Genre IsNoneOf Country; Metal"), ("pop punk", "Genre IsAnyOf Pop punk"),
            ("rock, no polka or metal", rock + " | Genre IsNoneOf Metal | ? no polka"), ("no death polka or metal", "Genre IsNoneOf Metal | ? no death polka"), ("no polka, 90s metal", "Genre IsAnyOf Metal | Year IsAnyOf 1990-1999 | ? no polka"),
            // Artists
            ("by Bonobo", "Artist IsAnyOf Bonobo"), ("Bonobo", "Artist IsAnyOf Bonobo"), ("by Drake or Future", "Artist IsAnyOf Drake; Future"), ("no Drake", "Artist IsNoneOf Drake"), ("rock but nothing by Drake", "Artist IsNoneOf Drake | " + rock),
            ("beyonce", "Artist IsAnyOf Beyoncé"), ("beatles", "Artist IsAnyOf The Beatles"), ("by the beatles", "Artist IsAnyOf The Beatles"), ("blink 182", "Artist IsAnyOf Blink-182"), ("simon and garfunkel", "Artist IsAnyOf Simon & Garfunkel"),
            ("asap rocky", "? asap rocky"), ("a$ap rocky", "Artist IsAnyOf A$AP Rocky"), ("by Party", "Artist IsAnyOf Party"), ("earth, wind & fire", "Artist IsAnyOf Earth, Wind & Fire"),
            // Years
            ("90s", "Year IsAnyOf 1990-1999"), ("90's", "Year IsAnyOf 1990-1999"), ("the nineties", "Year IsAnyOf 1990-1999"), ("2010s", "Year IsAnyOf 2010-2019"), ("00s", "Year IsAnyOf 2000-2009"), ("1994", "Year IsAnyOf 1994"), ("from 1994", "Year IsAnyOf 1994"),
            ("1985 to 1995", "Year IsAnyOf 1985-1995"), ("1985-1995", "Year IsAnyOf 1985-1995"), ("between 1985 and 1995", "Year IsAnyOf 1985-1995"), ("70s and 90s", "Year IsAnyOf 1970-1979; 1990-1999"), ("70s-90s", "Year IsAnyOf 1970-1999"),
            ("before 2000", "Year IsAnyOf 1-1999"), ("since 2010", "Year AtLeast 2010"), ("after 2010", "Year AtLeast 2011"), ("from 2010 onwards", "Year AtLeast 2010"), ("no 80s", "Year IsNoneOf 1980-1989"),
            // Ratings
            ("4 stars and up", "Rating AtLeast 4"), ("4+ stars", "Rating AtLeast 4"), ("at least 3 stars", "Rating AtLeast 3"), ("5 stars", "Rating Is 5"), ("my favourites", "Rating AtLeast 4"), ("favorites", "Rating AtLeast 4"), ("unrated", "Rating Is 0"), ("7 stars", "? 7 stars"),
            // Plays and dates
            ("never played", "PlayCount Is 0"), ("songs I've never heard", "PlayCount Is 0"), ("not played in 6 months", "LastPlayed NotInTheLastDays 180"), ("nothing I've heard this month", "LastPlayed NotInTheLastDays 30"),
            ("songs I haven't heard in a year", "LastPlayed NotInTheLastDays 365"), ("played this week", "LastPlayed InTheLastDays 7"), ("added this month", "DateAdded InTheLastDays 30"), ("added in the last 2 weeks", "DateAdded InTheLastDays 14"),
            // Order
            ("25 most played songs", "25 songs | by MostPlayed"), ("top 25 most played", "25 songs | by MostPlayed"), ("newest rock", rock + " | by MostRecentlyAdded"), ("highest rated 90s", "Year IsAnyOf 1990-1999 | by HighestRated"),
            // Together, in any order
            ("90s rock or metal for 90 minutes, nothing I've heard this month", "Genre IsAnyOf Alternative Rock; Metal; Rock | LastPlayed NotInTheLastDays 30 | Year IsAnyOf 1990-1999 | 90 min"),
            ("nothing I've heard this month, 90 minutes, metal or 90s rock", "Genre IsAnyOf Alternative Rock; Metal; Rock | LastPlayed NotInTheLastDays 30 | Year IsAnyOf 1990-1999 | 90 min"),
            ("Please make me a playlist of some rock songs", rock),
            // Not understood
            ("polka", "? polka"), ("rock with loud guitars", rock + " | ? loud guitars"), ("like Bonobo", "? like Bonobo"), ("early 90s", "Year IsAnyOf 1990-1999 | ? early"), ("by Nobody Known", "? by Nobody Known"),
            ("fast hip hop", hipHop + " | ? fast"), ("top 25", "? top 25"), ("90 minutes or 2 hours", "90 min | ? 2 hours"),
            ("music for a road trip", "? road trip"), ("rock with live drums", rock + " | ? live drums"), ("by Live", "Artist IsAnyOf Live"), ("punk", "Genre IsAnyOf Pop punk"),
            // Odd input
            ("", ""), ("   ", ""), ("!!! ??", ""), ("|| rock", rock), ("9", "? 9"), ("99999999999999999999 minutes", "? 99999999999999999999 minutes"), ("0 minutes", "? 0 minutes"), ("by", "? by"), ("no", "? no"), ("日本", "? 日本"),
        }) t.Equal($"words: {words}", expected, Say(words));
        t.True("words: half-typed and odd texts do no harm", new[] { "90 minutes of upbeat 90s music, nothing I've heard this month", "no by like not", "&+-–'’$%" }
            .All(s => Enumerable.Range(0, s.Length + 1).All(n => PlaylistWords.Parse(s[..n], Names) is not null)));
        t.Equal("words: names", "90s Hip Hop|Upbeat 90s|Rock by Drake|Never Played|My Mix",
            string.Join("|", new[] { "hip hop from the 90s", "90s upbeat", "rock by Drake", "never played", "90 minutes" }.Select(w => PlaylistWords.Parse(w, Names).Name)));
    }

    private static void Moods(Check t)
    {
        t.Equal("moods: whole genre names only, no Pop punk", "Genre IsAnyOf Funk; Pop", Say("upbeat"));
        t.Equal("moods: a genre inside a list of them", "Genre IsAnyOf Soul; Trip Hop; Trip-Hop, Downtempo, Drum And Bass", Say("chill"));
        var both = PlaylistWords.Parse("upbeat hip hop", Names);
        t.True("moods: a genre wins, and it says so", both.Rules.Single().Value == "Hip hop; Hip-Hop/Rap" && both.Notes.Single() == "“upbeat” wasn’t used: you named a genre.");
        var none = PlaylistWords.Parse("sad 90s", Names);
        t.True("moods: none of its genres here", none.Rules.Single().Field == SmartField.Year && none.Notes.Single().Contains("none of its genres") && none.Name == "90s");
        t.Equal("moods: not that one", "Genre IsNoneOf Funk; Pop", Say("nothing happy"));
    }

    private static void Conditions(Check t)
    {
        bool Is(Track s, SmartField f, SmartOperator op, string value) => SmartPlaylistEvaluator.Matches(s, new SmartRule(f, op, value), DateTime.UtcNow);
        var two = Song(1, "Hip hop; Reggae", "Drake; Future", 1994);
        t.True("any of: one of several genres is enough", Is(two, SmartField.Genre, SmartOperator.IsAnyOf, "rock; REGGAE") && !Is(two, SmartField.Genre, SmartOperator.IsAnyOf, "Hip"));
        t.True("none of: all have to be outside", !Is(two, SmartField.Genre, SmartOperator.IsNoneOf, "Reggae") && Is(two, SmartField.Genre, SmartOperator.IsNoneOf, "Rock"));
        t.True("years: ranges and single ones", Is(two, SmartField.Year, SmartOperator.IsAnyOf, "1970-1979; 1994") && !Is(two, SmartField.Year, SmartOperator.IsAnyOf, "1995 - 1999"));
        var noYear = Song(2);
        t.True("years: an unknown one is in no range", !Is(noYear, SmartField.Year, SmartOperator.IsAnyOf, "0-3000") && Is(noYear, SmartField.Year, SmartOperator.IsNoneOf, "1980-1989"));
        t.True("years: nonsense matches nothing", !Is(two, SmartField.Year, SmartOperator.IsAnyOf, "nineties") && SmartPlaylistEvaluator.YearRanges("1-2-3") is null && SmartPlaylistEvaluator.YearRanges("") is null);
    }

    private static void TimeLimit(Check t)
    {
        var songs = Enumerable.Range(1, 300).Select(i => Song(i, seconds: 120 + i * 37 % 300, stars: i % 6)).ToList();
        var random = new SmartRules { LimitMinutes = 90 };
        var mix = SmartPlaylistEvaluator.Evaluate(songs, random, DateTime.UtcNow, 7);
        t.True("time: close to it, never over", mix.Sum(s => s.DurationMs) is <= 90 * 60_000 and > 87 * 60_000);
        t.True("time: the same seed, the same songs", mix.SequenceEqual(SmartPlaylistEvaluator.Evaluate(songs.AsEnumerable().Reverse(), random, DateTime.UtcNow, 7)) && !mix.SequenceEqual(SmartPlaylistEvaluator.Evaluate(songs, random, DateTime.UtcNow, 8)));
        var best = SmartPlaylistEvaluator.Evaluate(songs, new SmartRules { LimitMinutes = 30, LimitOrder = SmartLimitOrder.HighestRated }, DateTime.UtcNow);
        t.True("time: highest rated stays the highest rated", best.All(s => s.Stars == 5) && best.Sum(s => s.DurationMs) <= 30 * 60_000);
        t.Equal("time: less music than asked is all of it", 300, SmartPlaylistEvaluator.Evaluate(songs, new SmartRules { LimitMinutes = 10_000 }, DateTime.UtcNow).Count);
        t.Equal("time: a song of unknown length is left out", 0, SmartPlaylistEvaluator.Evaluate([Song(1, seconds: 0)], new SmartRules { LimitMinutes = 5 }, DateTime.UtcNow).Count);
        var ten = new SmartRules { Limit = 10 };
        var before = SmartPlaylistEvaluator.Evaluate(songs, ten, DateTime.UtcNow, 7);
        t.True("shuffle: a new song moves at most one out", SmartPlaylistEvaluator.Evaluate(songs.Append(Song(301)), ten, DateTime.UtcNow, 7).Count(before.Contains) >= 9);
    }

    private static void StayPut(Check t)
    {
        var folder = Path.Combine(Path.GetTempPath(), "WheelhouseWords-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = new MusicLibrary(new LibraryStore(folder));
            library.AddOrUpdateFromScan(Enumerable.Range(1, 60).Select(i => Song(0, i <= 40 ? "Rock" : "Pop") is var s ? Named(s, i) : s).ToArray());
            static Track Named(Track s, int i) { s.Path = $@"C:\made-up\{i}.flac"; s.Title = $"Song {i}"; return s; }
            string Songs(long id) => string.Join(",", library.GetPlaylistTracks(id).Select(x => x.Id));

            var rules = new SmartRules { Rules = { new(SmartField.Genre, SmartOperator.IsAnyOf, "Rock") }, Limit = 15 };
            var made = library.CreatePlaylist("Rock mix", rules, "15 rock songs");
            var first = Songs(made.Id);
            t.True("stays: 15 songs, the same every time", library.GetPlaylistTracks(made.Id).Count == 15 && Songs(made.Id) == first);
            library.AddOrUpdateFromScan([Named(Song(0, "Rock"), 61)]);
            t.Equal("stays: a new song changes nothing", first, Songs(made.Id));
            library.AddToPlaylist(made.Id, [1]);
            library.RemoveFromPlaylist(made.Id, library.GetPlaylistTracks(made.Id).Select(x => x.Id).ToList());
            t.Equal("stays: nothing is added or dropped by hand", first, Songs(made.Id));
            library.SetSmartRules(made.Id, new SmartRules { Rules = { new(SmartField.Genre, SmartOperator.IsAnyOf, "Rock") }, Limit = 15 }, "15 songs of rock");
            t.Equal("stays: saving the same rules is no new mix", first, Songs(made.Id));

            var old = library.GetPlaylistTracks(made.Id).ToHashSet();
            t.True("new mix: other songs", library.NewMix(made.Id) && library.GetPlaylistTracks(made.Id) is { Count: 15 } mix && !mix.Any(old.Contains));
            old = library.GetPlaylistTracks(made.Id).ToHashSet();
            library.SetSmartRules(made.Id, new SmartRules { Rules = { new(SmartField.Genre, SmartOperator.IsAnyOf, "Rock") }, Limit = 30 }, "30 rock songs");
            library.NewMix(made.Id);
            t.Equal("new mix: too few others, so some of the old", 30, library.GetPlaylistTracks(made.Id).Count);

            var ordinary = library.CreatePlaylist("Ordinary", new SmartRules { Limit = 5 });
            var shown = Songs(ordinary.Id);
            t.True("ordinary: the same songs each time it is shown, others after New Mix", Songs(ordinary.Id) == shown && library.NewMix(ordinary.Id) && Songs(ordinary.Id) != shown);

            var last = Songs(made.Id);
            library.Dispose();
            var file = File.ReadAllText(Path.Combine(folder, "library.json"));
            t.True("saved: nothing an earlier Wheelhouse can't read", !file.Contains("AnyOf") && !file.Contains("NoneOf") && file.Contains("\"List\":true"));
            library = new MusicLibrary(new LibraryStore(folder));
            var again = library.Playlists.First(p => p.Id == made.Id);
            t.True("stays: after a restart too", Songs(made.Id) == last && again.Words == "30 rock songs" && again.Mix == 2 && again.Rules is { Limit: 30 } kept && kept.Rules[0].Operator == SmartOperator.IsAnyOf);

            library.SetSmartRules(made.Id, new SmartRules { Rules = { new(SmartField.Genre, SmartOperator.IsAnyOf, "Polka") } }, "polka");
            t.True("new mix: nothing fits, nothing changes", !library.NewMix(made.Id) && library.Playlists.First(p => p.Id == made.Id).Mix == 2);
            library.SetSmartRules(made.Id, rules);
            t.True("without words it is an ordinary smart playlist", library.Playlists.First(p => p.Id == made.Id) is { Words: null, TrackIds.Count: 0 } && library.GetPlaylistTracks(made.Id).Count == 15);
            library.Dispose();
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    private static MusicLibrary Library(string folder)
    {
        var library = new MusicLibrary(new LibraryStore(folder));
        library.AddOrUpdateFromScan(Enumerable.Range(1, 90).Select(i =>
        {
            var s = Song(0, i <= 40 ? "Rock" : i <= 60 ? "Metal" : i <= 80 ? "Pop" : "Alternative Rock; Pop", i % 2 == 0 ? "Drake" : "Future", 1960 + i, 180);
            (s.Path, s.Title) = ($@"C:\made-up\{i}.flac", $"Song {i}");
            return s;
        }).ToArray());
        return library;
    }

    private static async Task Editor(Check t)
    {
        var folder = Path.Combine(Path.GetTempPath(), "WheelhouseWords-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var library = Library(folder);
            SmartPlaylistEditorViewModel New() => new(library, new FakeUi(), "Untitled Smart Playlist", null, isNew: true);
            static async Task Type(SmartPlaylistEditorViewModel e, string words) { e.Words = words; await e.WaitForCountAsync(); }
            static string Rows(SmartPlaylistEditorViewModel e) => string.Join(" | ", e.ToRules().Rules.Select(Rule));
            const string rock = "Genre IsAnyOf Alternative Rock; Rock";

            var ed = New();
            await ed.WaitForCountAsync();
            t.True("editor: an empty box is today's editor", ed is { CanSave: true, WordsToSave: null, HasWordsNote: false } && ed.Rules.Count == 1 && ed.MatchText == "Currently matches 90 songs" && !ed.CanRemoveRules && ed.FooterText.StartsWith("Updates"));
            ed.Words = "rock for 60 minutes";
            t.True("editor: Create waits until the words are read", !ed.CanSave);
            await ed.WaitForCountAsync();
            t.Equal("editor: the words become rules", rock, Rows(ed));
            t.True("editor: the limit, the name and the footer follow", ed is { LimitEnabled: true, LimitText: "1", CanSave: true, Name: "Rock" } && ed.LimitUnit.Value == LimitUnit.Hours && ed.ToRules() is { LimitMinutes: 60, Limit: null } && ed.FooterText.Contains("New Mix"));
            t.Equal("editor: what it finds and takes", "50 songs match. The playlist takes 20 of them, 60 minutes.", ed.MatchText);
            await Type(ed, "rock for 90 minutes, 1970s, polka");
            t.True("editor: more words, more rules, and what wasn't used", Rows(ed) == rock + " | Year IsAnyOf 1970-1979" && ed.LimitText == "90" && ed.WordsNote.Contains("\u201cpolka\u201d") && ed.Name == "1970s Rock");
            t.Equal("editor: less than asked says so", "Only 30 minutes match, 10 songs", ed.MatchText);

            ed.Rules[0].Text = "Rock; Pop";
            ed.RemoveRuleCommand.Execute(ed.Rules[1]);
            ed.LimitText = "20";
            ed.Name = "Mine";
            await Type(ed, "metal for 2 hours, 1970s, by Drake");
            t.Equal("editor: what was changed or removed by hand stays so", "Genre IsAnyOf Rock; Pop | Artist IsAnyOf Drake", Rows(ed));
            t.True("editor: also the limit and the name, and it says why", ed is { LimitText: "20", Name: "Mine" } && ed.WordsNote.Contains("You changed Genre by hand"));
            await Type(ed, "metal, 1980s");
            t.Equal("editor: another year than the one removed is new", "Genre IsAnyOf Rock; Pop | Year IsAnyOf 1980-1989", Rows(ed));

            ed = New();
            await Type(ed, "polka");
            t.True("editor: nothing understood, nothing to create", !ed.CanSave && ed.ToRules().Rules.Count == 0 && ed.Rules.Count == 1 && ed.MatchText == "Nothing to choose songs by yet");
            await Type(ed, "25 songs");
            t.True("editor: a length alone is enough", ed.CanSave && ed.ToRules() is { Limit: 25, Rules.Count: 0 });
            await Type(ed, "never played, 5 stars");
            t.True("editor: no songs, no playlist", !ed.CanSave && ed.MatchText == "No songs match");
            await Type(ed, "");
            t.True("editor: emptied again", ed is { CanSave: true, WordsToSave: null, LimitEnabled: false, Name: "Untitled Smart Playlist" } && ed.Rules.Count == 1);

            ed = New();
            ed.Words = "rock"; ed.Words = "metal"; ed.Words = "pop";
            await ed.WaitForCountAsync();
            t.Equal("editor: only the last typing counts", "Genre IsAnyOf Pop", Rows(ed));

            var saved = new SmartRules { Rules = { new(SmartField.Genre, SmartOperator.IsAnyOf, "Alternative Rock; Rock"), new(SmartField.Year, SmartOperator.IsAnyOf, "1970-1975") }, LimitMinutes = 60 };
            ed = new(library, new FakeUi(), "Old", saved, isNew: false, "rock from the 1970s, 60 minutes, by Drake");
            await ed.WaitForCountAsync();
            t.True("editor: a saved one opens as it was", ed.ToRules().SameAs(saved) && ed is { CanSave: true, Name: "Old" } && ed.WordsToSave is not null);
            await Type(ed, "metal from the 1980s, 60 minutes, by Drake");
            t.Equal("editor: its hand-made changes are known again", "Genre IsAnyOf Metal | Year IsAnyOf 1970-1975", Rows(ed));
            t.Equal("editor: and its name stays", "Old", ed.Name);

            var row = new SmartRuleRowViewModel(new(SmartField.Genre, SmartOperator.IsAnyOf, "Rock; al"), _ => ["Rock", "Alternative Rock; Pop", "Metal"]);
            row.Text = "Rock; alt";
            row.AcceptSuggestion();
            t.Equal("editor: a suggestion fills in the last name of a list", "Rock; Alternative Rock", row.Text);
            row.Field = SmartRuleRowViewModel.FieldChoices.First(f => f.Value == SmartField.Album);
            t.True("editor: only some fields have lists", !row.IsList && row.Operators.All(o => o.Value is not (SmartOperator.IsAnyOf or SmartOperator.IsNoneOf)));
            var year = new SmartRuleRowViewModel(new(SmartField.Year, SmartOperator.IsAnyOf, "1970-1979; 1994"));
            t.True("editor: years in a list", year.IsValid && year.ToRule().Value == "1970-1979; 1994");
            year.Text = "seventies";
            t.True("editor: not a year", !year.IsValid);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    private static async Task MainWindow(Check t)
    {
        var folder = Path.Combine(Path.GetTempPath(), "WheelhouseWords-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var library = Library(folder);
            var ui = new FakeUi();
            var store = new SettingsStore(folder);
            var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), new FakePlayer(), ui, store.Load(), store);
            static async Task Until(Func<bool> done) { for (var i = 0; i < 250 && !done(); i++) await Task.Delay(20); }
            ui.OnSmartEditor = e => { e.Words = "20 rock songs"; e.WaitForCountAsync().Wait(); return e.CanSave; };
            vm.NewSmartPlaylistCommand.Execute(null);
            await Until(() => vm.SelectedSource?.IsSmart == true && vm.Tracks.Count == 20);
            var item = vm.SelectedSource!;
            string Shown() => string.Join(",", vm.Tracks.Select(r => r.Track.Id));
            t.True("window: made, opened and with New Mix", item.Name == "Rock" && vm.Tracks.Count == 20 && vm.ShowNewMix);
            var before = Shown();
            vm.SearchText = "Song 1";
            await Until(() => vm.Tracks.Count < 20);
            vm.SearchText = "";
            await Until(() => vm.Tracks.Count == 20);
            t.Equal("window: the same songs after a search", before, Shown());
            t.Equal("window: the iPod gets the same ones", before, string.Join(",", library.GetPlaylistTracks(item.PlaylistId).Select(x => x.Id)));
            vm.NewMixCommand.Execute(null);
            await Until(() => Shown() != before && vm.Tracks.Count == 20);
            t.True("window: New Mix shows others", vm.Tracks.Count == 20 && !vm.Tracks.Any(r => before.Split(',').Contains(r.Track.Id.ToString())));

            library.Remove(library.Snapshot().Where(x => x.Genre.Contains("Rock")).Select(x => x.Id).ToList());
            await Until(() => vm.EmptyList is not null);
            t.True("window: an emptied mix offers New Mix", vm.EmptyList?.Action == EmptyListAction.NewMix);
            vm.NewMixCommand.Execute(null);
            await Until(() => ui.Errors.Count > 0);
            t.Equal("window: with nothing left to pick it says so", 1, ui.Errors.Count);

            var plain = library.CreatePlaylist("Plain", new SmartRules());
            await Until(() => vm.Playlists.Any(p => p.PlaylistId == plain.Id));
            t.True("window: no New Mix where it would change nothing", !vm.HasNewMix(vm.Playlists.First(p => p.PlaylistId == plain.Id)) && !vm.HasNewMix(vm.MusicSource));
            vm.Dispose();
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    private static void Speed(Check t)
    {
        var genres = Enumerable.Range(0, 200).Select(i => $"Style {i} rock").ToArray();
        var songs = Enumerable.Range(1, 50_000).Select(i => Song(i, genres[i % 200], $"Artist {i % 5000}", 1960 + i % 60)).ToList();
        var clock = Stopwatch.StartNew();
        var names = new PlaylistNames(songs);
        var prepared = clock.ElapsedMilliseconds;
        clock.Restart();
        var r = PlaylistWords.Parse("90 minutes of 90s rock by Artist 12 or Artist 40, nothing I've heard this month", names);
        var read = clock.ElapsedMilliseconds;
        clock.Restart();
        var found = SmartPlaylistEvaluator.Evaluate(songs, new SmartRules { Rules = [.. r.Rules], LimitMinutes = r.LimitMinutes }, DateTime.UtcNow, 1);
        t.True("speed: 50,000 songs", prepared < 1500 && read < 200 && clock.ElapsedMilliseconds < 700 && found.Count > 0, $"names {prepared} ms, words {read} ms, songs {clock.ElapsedMilliseconds} ms");
    }
}

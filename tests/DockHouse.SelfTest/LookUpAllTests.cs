using System.Net;
using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.Presentation.Cd;
using DockHouse.Presentation.ViewModels;
using static DockHouse.SelfTest.LibraryViewsTests;

namespace DockHouse.SelfTest;

/// <summary>Library Checkup ▸ Look Up All: matching, what is filled in, the window's logic and saving. Made-up answers and songs only.</summary>
public static class LookUpAllTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("look up all:");
        Matching(t);
        Suggesting(t);
        Online(t).GetAwaiter().GetResult();
        Saving(t);
        RealFiles(t);
        Big(t);
        OneThread.Run(() => InWindow(t));
        OneThread.Run(() => FromCheckup(t));
    }

    private static AlbumRelease Release(string title, string artist, params AlbumSong[] songs) =>
        new("00000000-0000-4000-8000-000000000001", "g1", title, artist, 1999, "Rock", false, Math.Max(1, songs.Select(s => s.Disc).DefaultIfEmpty(1).Max()), songs);
    private static AlbumSong S(int number, string title, int seconds = 200, int disc = 1, string artist = "Amy") => new(disc, number, title, artist, seconds * 1000);
    private static AlbumAsk Ask(params Track[] songs) => new(AlbumMatching.ArtistOf(songs[0]), songs[0].Album, songs, true);
    private static Track Bare(long id, int number, string title, string album = "First")
    {
        var song = Song(id, "Amy", album, number, title);
        song.Title = title;   // Song names an untitled one
        return song;
    }

    private static void Matching(Check t)
    {
        string Why(AlbumAsk ask, AlbumRelease release) => AlbumMatching.Fit(ask, release) is { } m ? string.Join(" ", m.Reasons) : "another album";
        var ask = Ask(Bare(1, 1, "One"), Bare(2, 2, "Two"));
        t.Equal("match: the same names, lengths within 5 s", "", Why(ask, Release("First", "Amy", S(1, "One", 204), S(2, "Two", 196))));
        t.Equal("match: capitals, accents and signs don't matter", "", Why(Ask(Bare(1, 1, "Dont Stop"), Bare(2, 2, "Café")), Release("FIRST!", "Amý", S(1, "Don’t Stop"), S(2, "Cafe"))));
        t.Equal("match: a guest in the title or not", "", Why(Ask(Bare(1, 1, "One (feat. Bob)"), Bare(2, 2, "Two")), Release("First", "Amy", S(1, "One"), S(2, "Two ft. Cat"))));
        t.Equal("match: some of its songs are enough", "", Why(ask, Release("First", "Amy", S(1, "One"), S(2, "Two"), S(3, "Three"))));
        t.Equal("match: another length needs a look", "“Two” has another length there.", Why(ask, Release("First", "Amy", S(1, "One"), S(2, "Two", 206))));
        t.Equal("match: an unknown length says nothing", "", Why(ask, Release("First", "Amy", S(1, "One", 0), S(2, "Two", 0))));
        t.Equal("match: another ending needs a look", "The album is called “First (Live)” there.", Why(ask, Release("First (Live)", "Amy", S(1, "One"), S(2, "Two"))));
        t.Equal("match: a live song isn't the studio one", "“One” isn't on it.", Why(ask, Release("First", "Amy", S(1, "One (Live)", 300), S(2, "Two"))));
        t.Equal("match: another artist needs a look", "The artist is “The Amy” there.", Why(ask, Release("First", "The Amy", S(1, "One"), S(2, "Two"))));
        t.Equal("match: another title in the same place with the same length needs a look", "“Two” is called “Zwei” there.", Why(ask, Release("First", "Amy", S(1, "One"), S(2, "Zwei"))));
        t.Equal("match: other songs, another album", "another album", Why(ask, Release("First", "Amy", S(1, "Red", 100), S(2, "Blue", 90))));

        var untitled = AlbumMatching.Fit(Ask(Bare(1, 1, "One"), Bare(2, 2, "")), Release("First", "Amy", S(1, "One"), S(2, "Two")));
        t.True("match: a song without a title goes by its number", untitled is { IsGood: true } && untitled.Pairs[2].Title == "Two");
        t.Equal("match: neither title nor number", "“2-0 2” isn't on it.".Replace("2-0 2", Bare(2, 0, "").DisplayTitle), Why(Ask(Bare(1, 1, "One"), Bare(2, 0, "")), Release("First", "Amy", S(1, "One"), S(2, "Two"))));
        Track a = Bare(1, 1, "Intro"), b = Bare(2, 1, "Intro");
        (a.DiscNumber, b.DiscNumber) = (2, 1);
        var twice = AlbumMatching.Fit(Ask(a, b), Release("First", "Amy", S(1, "Intro"), S(1, "Intro", disc: 2)))!;
        t.True("match: two songs called the same go by their disc", twice.IsGood && twice.Pairs[1].Disc == 2 && twice.Pairs[2].Disc == 1);

        // Two editions that number the songs differently.
        var numberless = Ask(Bare(1, 0, "One"), Bare(2, 0, "Two"));
        AlbumRelease one = Release("First", "Amy", S(1, "One"), S(2, "Two")), other = Release("First", "Amy", S(1, "Two"), S(2, "One"), S(3, "Three"));
        t.True("editions: that would fill in other numbers need a look", AlbumMatching.Best(numberless, [other, one]) is { IsGood: false } m1 && m1.Release == one);
        t.True("editions: that would fill in the same don't", AlbumMatching.Best(ask, [other, one]) is { IsGood: true, OtherEditions: true } m2 && m2.Release == one);
        t.True("editions: more than were compared", AlbumMatching.Best(ask, [one], unseen: true) is { IsGood: false });
        t.True("editions: none fits", AlbumMatching.Best(ask, [Release("First", "Amy", S(1, "Red", 90))]) is null);

        AlbumHit Hit(string id, string title, int songs, string artist = "Amy", string group = "g", bool official = true) => new(id, group, title, artist, songs, songs.ToString(), official);
        t.Equal("rank: the same name and number of songs first, one of each shape", "b,a,d",
            string.Join(",", AlbumMatching.Rank(ask, [Hit("a", "First", 12), Hit("b", "First", 2), Hit("b2", "First", 2), Hit("c", "First (Deluxe)", 2), Hit("x", "Firsts", 2), Hit("d", "First", 2, official: false, group: "h")]).Select(h => h.ReleaseId)));

        Track guest = Song(3, "Amy feat. Bob", "First", 3), comp = Song(4, "Cat", "Hits", 1);
        (guest.AlbumArtist, comp.AlbumArtist, comp.Compilation) = ("", "", true);
        var groups = AlbumMatching.Group([Bare(1, 1, "One"), guest, comp]);
        t.True("albums: a guest's song is with the others; a compilation is Various Artists", groups.Count == 2 && groups[0].Songs.Count == 2 && AlbumMatching.ArtistOf(comp) == "Various Artists");
        t.True("albums: enough to go on", ask.IsEnough && !(ask with { Album = " " }).IsEnough && !(ask with { Artist = "Unknown Artist" }).IsEnough);
        t.Equal("albums: a name that only looks like a guest stays", "Leftover|Defeat", AlbumMatching.WithoutGuest("Leftover") + "|" + AlbumMatching.WithoutGuest("Defeat"));
    }

    private static string Text(Track song, TagEdit? edit) => edit is null ? "" : string.Join(", ", AlbumSuggestions.Changes(song, edit).Select(c => $"{c.Field} {c.Now}>{c.Then}"));

    private static void Suggesting(Check t)
    {
        var release = Release("First", "Amy", S(1, "Don’t"), S(2, "Two", artist: "Amy feat. Bob"));
        Track full = Bare(1, 9, "don't"), empty = Bare(2, 2, "");
        (full.Genre, full.Year, full.Artist) = ("Pop", 2010, "Amy");
        (empty.Artist, empty.AlbumArtist, empty.TrackCount) = ("", "Amy", 0);
        var ask = Ask(full, empty);
        var match = AlbumMatching.Fit(ask, release)!;
        var fill = AlbumSuggestions.For(ask.Songs, match, replace: false);
        t.Equal("fill in: only what is empty", "Title >Two, Artist >Amy feat. Bob, Year >1999, Genre >Rock", Text(empty, fill.GetValueOrDefault(2)));
        t.True("fill in: a complete song isn't touched; no totals, no \"disc 1\"", !fill.ContainsKey(1) && fill[2] is { TrackCount: null, DiscCount: null, DiscNumber: null });
        var replace = AlbumSuggestions.For(ask.Songs, match, replace: true);
        t.Equal("replace: also what differs", "Title don't>Don’t, Track 9>1, Year 2010>1999, Genre Pop>Rock", Text(full, replace[1]));
        full.Title = "Don't";
        t.Equal("replace: another kind of apostrophe is no difference", "Track 9>1, Year 2010>1999, Genre Pop>Rock", Text(full, AlbumSuggestions.For(ask.Songs, match, true)[1]));
        t.True("skip: ignored songs are left alone", AlbumSuggestions.For(ask.Songs, match, true, s => s.Id == 1).Keys.SequenceEqual([2L]));

        Track x = Bare(1, 1, "Don't"), y = Bare(2, 5, "Elsewhere");
        (x.AlbumArtist, y.AlbumArtist) = ("", "");
        t.True("album artist: only when every song was matched", AlbumSuggestions.For([x, y], AlbumMatching.Fit(Ask(x, y), release)!, false)[1].AlbumArtist is null
            && AlbumSuggestions.For([x], AlbumMatching.Fit(Ask(x), release)!, false)[1].AlbumArtist == "Amy");
        x.SortTitle = "Dont";
        var renamed = AlbumMatching.Fit(Ask(x), Release("The First", "Amy", S(1, "Dont")))!;
        t.True("replace: the album's name, and a sort field goes with its name", AlbumSuggestions.For([x], renamed, true)[1] is { Album: "The First", Title: "Dont", SortTitle: "" } && AlbumSuggestions.For([x], renamed, false)[1].Album is null);
        var two = Bare(7, 1, "Late");
        t.Equal("disc: filled in for an album with several", 2, AlbumSuggestions.For([two], AlbumMatching.Fit(Ask(two), Release("First", "Amy", S(1, "Early"), S(1, "Late", disc: 2)))!, false)[7].DiscNumber);
    }

    // ---------- MusicBrainz' answers ----------

    private const string A = "00000000-0000-4000-8000-00000000000a", B = "00000000-0000-4000-8000-00000000000b", G = "00000000-0000-4000-8000-0000000000aa";
    private const string By = """ "artist-credit":[{"name":"Amy","artist":{"id":"x","name":"Amy"}}] """;
    private static string Hits(params (string Id, string Group, int Songs)[] hits) => "{\"releases\":[" + string.Join(",", hits.Select(h =>
        """{"id":"ID","title":"First","status":"Official",BY,"release-group":{"id":"GROUP"},"track-count":COUNT,"media":[{"format":"CD","track-count":COUNT}]}"""
            .Replace("BY", By).Replace("ID", h.Id).Replace("GROUP", h.Group).Replace("COUNT", h.Songs.ToString()))) + "]}";
    private static string Full(string id, string group, params string[] titles) => """
        {"id":"ID","title":"First","date":"2011-01-01",BY,"cover-art-archive":{"front":true},
         "release-group":{"id":"GROUP","first-release-date":"1999-05-01","genres":[{"name":"indie rock","count":3}]},
         "media":[{"position":1,"track-count":COUNT,"tracks":[TRACKS]}]}
        """.Replace("BY", By).Replace("ID", id).Replace("GROUP", group).Replace("COUNT", titles.Length.ToString()).Replace("TRACKS", string.Join(",", titles.Select((x, i) =>
            """{"position":N,"title":"TITLE","length":null,"recording":{"title":"TITLE","length":200000}}""".Replace("N,", $"{i + 1},").Replace("TITLE", x))));

    private static async Task Online(Check t)
    {
        var http = new CdLookupTests.FakeHttp();
        var clock = new CdLookupTests.FakeClock();
        http.Clock = clock;
        var options = new LookupOptions { Now = () => clock.Now, Delay = clock.Delay };
        using var client = new MusicBrainzClient(http, options);
        using var art = new CoverArtClient(http, options);
        var lookup = new AlbumLookup(client, art, clock.Delay);
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1];
        var search = Hits((A, G, 2), (B, G, 3));
        var down = false;
        http.Respond = (url, _) => Task.FromResult(down ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : url.Contains("coverartarchive") ? CdLookupTests.FakeHttp.Bytes(jpeg) : url.Contains("query=") ? CdLookupTests.FakeHttp.Json(search)
            : url.Contains(A) ? CdLookupTests.FakeHttp.Json(Full(A, G, "One", "Two")) : url.Contains(B) ? CdLookupTests.FakeHttp.Json(Full(B, G, "Two", "One", "Three")) : new HttpResponseMessage(HttpStatusCode.NotFound));

        var ask = Ask(Bare(1, 1, "One", "First (Deluxe)"), Bare(2, 2, "Two", "First (Deluxe)")) with { Album = "First" };
        var found = await lookup.LookUpAsync(ask, default);
        var release = found?.Match?.Release;
        t.True("online: the album's first year, its genre, lengths from the recording", release is { Year: 1999, Genre: "Indie Rock", HasCover: true, Discs: 1 } && release.Songs[1] is { Number: 2, Title: "Two", Artist: "Amy", LengthMs: 200_000 });
        t.True("online: a good match with its cover, in three requests", found is { Match.IsGood: true, Match.OtherEditions: true, Cover.Length: 5 } && http.Requests.Count == 3, string.Join(" ", http.Requests.Select(r => r.Url)));
        t.True("online: a second apart, and no song names are sent", http.Requests[1].At - http.Requests[0].At >= TimeSpan.FromSeconds(1) && http.Requests.All(r => !r.Url.Contains("One") && !r.Url.Contains("Two")));

        http.Requests.Clear();
        await lookup.LookUpAsync(ask with { WantsCover = false }, default);
        t.Equal("online: no cover is asked for when there is one", 2, http.Requests.Count);
        http.Requests.Clear();
        var numberless = await lookup.LookUpAsync(Ask(Bare(1, 0, "One"), Bare(2, 0, "Two")) with { WantsCover = false }, default);
        t.True("online: missing numbers: the other edition is looked at too, and it numbers them differently", numberless is { Match.IsGood: false } && http.Requests.Count == 3);

        search = Hits((A, G, 2), (B, B, 3));
        http.Requests.Clear();
        await lookup.LookUpAsync(ask with { WantsCover = false }, default);
        t.Equal("online: another album of the same name is looked at too", 3, http.Requests.Count);
        // Several albums of one name: the sixth has the songs. Another edition of the first waits until the others were tried.
        string Id(int n) => $"00000000-0000-4000-8000-{n:D12}";
        var usual = http.Respond;
        search = Hits([(Id(1), "g1", 2), (Id(9), "g1", 3), .. Enumerable.Range(2, 5).Select(n => (Id(n), "g" + n, 4))]);
        http.Respond = (url, x) => Enumerable.Range(1, 9).FirstOrDefault(n => url.Contains(Id(n))) is > 0 and var at
            ? Task.FromResult(CdLookupTests.FakeHttp.Json(at == 6 ? Full(Id(6), "g6", "One", "Two") : Full(Id(at), "g" + at, "Red", "Blue").Replace("200000", "90000"))) : usual(url, x);
        http.Requests.Clear();
        t.True("online: several albums of one name", (await lookup.LookUpAsync(ask with { WantsCover = false }, default))?.Match?.Release.Id == Id(6) && http.Requests.Count == 7, http.Requests.Count.ToString());
        http.Respond = usual;
        search = """{"releases":[]}""";
        t.True("online: nothing with that name", await lookup.LookUpAsync(ask, default) is { Match: null, Cover: null });
        search = "not json";
        t.True("online: a damaged answer is nothing found", await lookup.LookUpAsync(ask, default) is { Match: null });
        down = true;
        t.True("online: no answer", await lookup.LookUpAsync(ask, default) is null);
        t.True("online: damaged releases", MusicBrainzClient.ParseAlbum("[]"u8.ToArray()) is null && MusicBrainzClient.ParseAlbum("""{"id":"x","media":[{"tracks":[1,{}]}]}"""u8.ToArray()) is { Songs.Count: 1 });
    }

    // ---------- Saving ----------

    private static void Saving(Check t)
    {
        using var library = new MusicLibrary(null);
        library.AddOrUpdateFromScan([Bare(0, 1, "One"), Bare(0, 2, "Two"), Bare(0, 3, "Three")]);
        var songs = library.Snapshot().OrderBy(s => s.TrackNumber).ToList();
        var pictures = new Dictionary<string, IReadOnlyList<SongPicture>>();
        var tagged = new List<string>();
        var editor = new TagEditor(library, s => tagged.Add(s.Title), s => tagged.Add(s.Title), (track, change) =>
        {
            var old = pictures.GetValueOrDefault(track.Path) ?? [];
            pictures[track.Path] = change(old);
            return old;
        });
        var wrote = 0;
        var result = editor.ApplyAlbumsAsync(new Dictionary<long, TagEdit> { [songs[0].Id] = new() { Year = 1999 }, [songs[1].Id] = new() { Genre = "Rock" } },
            new Dictionary<long, byte[]> { [songs[1].Id] = [1], [songs[2].Id] = [1] }, "Look Up All", () => wrote++).Result;
        string Now() => string.Join(" ", songs.Select(s => library.Get(s.Id)!).Select(s => $"{s.Year}{s.Genre}{(s.HasEmbeddedArtwork ? "+" : "")}"));
        t.True("save: details and covers of different songs", Now() == "1999 0Rock+ 0+" && result is { Succeeded: 3, Failures.Count: 0 } && wrote == 4 && editor.UndoDescription == "Look Up All", Now());
        library.Update([songs[2].Id], s => s.Rating = 80);   // from an iPod, say
        tagged.Clear();
        editor.Undo();
        t.True("save: one undo; a song that only got a cover keeps the rest", Now() == "0 0 0" && !editor.CanUndo && library.Get(songs[2].Id)!.Rating == 80 && tagged.Order().SequenceEqual(["One", "Two"]) && pictures.Values.All(p => p.Count == 0), Now());
        editor.ApplyAlbumsAsync(new Dictionary<long, TagEdit>(), new Dictionary<long, byte[]> { [songs[0].Id] = [1] }, "Look Up All").Wait();
        editor.Undo();
        t.True("save: covers alone, undone", Now() == "0 0 0" && !editor.CanUndo);
    }

    /// <summary>Copies of a made-up tone: details in one, details and a cover in the next, only a cover in the last.</summary>
    private static void RealFiles(Check t)
    {
        var folder = Directory.CreateTempSubdirectory("dockhouse-look-up-all-").FullName;
        try
        {
            var source = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Playback"), "*.m4a").Order().First();
            var paths = Enumerable.Range(1, 3).Select(i => Path.Combine(folder, $"{i}.m4a")).ToList();
            foreach (var path in paths) File.Copy(source, path);
            using var library = new MusicLibrary(null);
            library.AddOrUpdateFromScan(paths.Select(p => TagReader.Read(p)).ToList());
            var ids = paths.Select(p => library.Snapshot().Single(s => s.Path == p).Id).ToList();
            string Files() => string.Join(" ", paths.Select(p => TagReader.Read(p)).Select(s => $"{s.Year}/{s.Genre}/{s.Title}/{s.HasEmbeddedArtwork}"));
            var before = Files();
            byte[] cover = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
            var editor = new TagEditor(library);
            var result = editor.ApplyAlbumsAsync(new Dictionary<long, TagEdit> { [ids[0]] = new() { Year = 1999, Genre = "Rock" }, [ids[1]] = new() { Year = 1999 } },
                new Dictionary<long, byte[]> { [ids[1]] = cover, [ids[2]] = cover }, "Look Up All").Result;
            var saved = paths.Select(p => TagReader.Read(p)).ToList();
            t.True("real files: details and covers are inside", result is { Succeeded: 3, Failures.Count: 0 } && saved[0] is { Year: 1999, Genre: "Rock" } && saved[1].Year == 1999
                && paths.Skip(1).All(p => ArtworkExtractor.TryGetImageBytes(p)?.AsSpan().SequenceEqual(cover) == true), Files());
            t.True("real files: the library knows their new sizes", paths.Zip(ids).All(x => library.Get(x.Second)!.FileSize == new FileInfo(x.First).Length));
            editor.Undo();
            t.Equal("real files: one undo takes everything out", before, Files());
        }
        finally { Directory.Delete(folder, true); }
    }

    // ---------- The window ----------

    /// <summary>Answers by album name; "down" and "wait" are in its hands.</summary>
    private sealed class FakeLookup : IAlbumLookup
    {
        public readonly List<string> Asked = [];
        public readonly HashSet<string> Down = [];
        public string? WaitAt;
        public Func<AlbumAsk, AlbumAnswer> Answer = ask => new AlbumAnswer(AlbumMatching.Best(ask, [Release(ask.Album, ask.Artist, ask.Songs.Select((s, i) => S(i + 1, s.Title)).ToArray())]), ask.WantsCover ? [5] : null);
        public async Task<AlbumAnswer?> LookUpAsync(AlbumAsk ask, CancellationToken ct)
        {
            lock (Asked) Asked.Add(ask.Album);
            if (ask.Album == WaitAt) await Task.Delay(Timeout.Infinite, ct);
            return Down.Contains(ask.Album) ? null : Answer(ask);
        }
    }

    private static async Task InWindow(Check t)
    {
        using var library = new MusicLibrary(null);
        library.AddOrUpdateFromScan(new[] { "A", "B", "C", "D", "E" }.Select(a => Bare(0, 1, "Song " + a, a)).ToList());
        var ui = new FakeUi();
        var lookup = new FakeLookup();
        var saves = new List<(IReadOnlyDictionary<long, TagEdit> Edits, IReadOnlyDictionary<long, byte[]> Covers)>();
        AlbumAsk Of(string album, bool cover = true) => Ask(library.Snapshot().Where(s => s.Album == album).Select(s => s.Clone()).ToArray()) with { WantsCover = cover };
        byte[]? picked = null;
        LookUpAllViewModel Open(params AlbumAsk[] asks) => new(library, ui, asks, new LookUpAllTools(lookup, new HashSet<long>(), _ => picked, (e, c, _) =>
        {
            saves.Add((e, c));
            library.Update(e.Keys, s => e[s.Id].ApplyTo(s));
            return Task.FromResult<TagEditResult?>(new TagEditResult { Succeeded = e.Count });
        }));
        static string Rows(LookUpAllViewModel vm) => string.Join(" | ", vm.Rows.Select(r => r switch { LookUpHeading h => "# " + h.Text, LookUpAlbum a => (a.IsTicked ? "x " : "") + a.Title, LookUpSong s => "- " + s.Changes, _ => "?" }));

        lookup.Answer = ask => ask.Album switch
        {
            "B" => new AlbumAnswer(AlbumMatching.Best(ask, [Release("B (Live)", "Amy", S(1, "Song B"))])),
            "C" => new AlbumAnswer(null),
            _ => new AlbumAnswer(AlbumMatching.Best(ask, [Release(ask.Album, "Amy", S(1, "Song " + ask.Album))]), ask.WantsCover ? [5] : null),
        };
        var vm = Open(Of("A"), Of("B", false), Of("C"), new AlbumAsk("", "X", [Bare(99, 1, "Lost", "X")], false));
        await vm.StartAsync();
        t.Equal("window: grouped; only good matches are ticked", "# Good match (1) | x A | # Please check (1) | B | # Not found (1) | C | # Not enough to go on (1) | X", Rows(vm));
        t.True("window: says so, nothing saved", vm.ApplyText == "Apply to 1 Album" && vm.Status.StartsWith("Looked up 3 albums") && saves.Count == 0 && !vm.CanTryAgain);
        var (a, b, c) = (vm.Rows.OfType<LookUpAlbum>().First(), vm.Rows.OfType<LookUpAlbum>().ElementAt(1), vm.Rows.OfType<LookUpAlbum>().ElementAt(2));
        t.True("window: what changes, in words", a.Summary == "1 song: year, genre. New cover." && b.Note == "The album is called “B (Live)” there.", a.Summary + b.Note);
        a.OpenCommand.Execute(null);
        t.Equal("window: opened, its songs", "- Year: none → 1999  ·  Genre: none → Rock", Rows(vm).Split(" | ")[2]);
        a.OpenCommand.Execute(null);
        c.OtherCoverCommand.Execute(null);
        t.True("window: Other Cover, cancelled", !c.CanTick && !c.IsTicked);
        picked = [7];
        c.OtherCoverCommand.Execute(null);
        t.True("window: a cover for an album that wasn't found can be saved", c is { CanTick: true, IsTicked: true } && vm.ApplyText == "Apply to 2 Albums");
        a.IsTicked = false;
        vm.Replace = true;
        t.True("window: replace: an untick stays, more to check is listed", !a.IsTicked && b.Summary.Contains("album"), b.Summary);
        vm.Replace = false;
        a.IsTicked = true;

        ui.ConfirmAnswer = false;
        t.True("window: closing asks first", !vm.CanClose() && ui.Confirms[^1].Message.Contains("2 albums"));
        // Meanwhile: A got a genre and a cover elsewhere.
        var idA = a.Ask.Songs[0].Id;
        library.Update([idA], s => (s.Genre, s.HasEmbeddedArtwork) = ("Jazz", true));
        vm.ApplyCommand.Execute(null);
        await vm.Work;
        t.True("apply: worked out again from what the songs say now", saves.Single() is var save && save.Edits.Single() is { Value: { Year: 1999, Genre: null } } && save.Covers.Single() is { Value: [7] });
        t.True("apply: the saved ones leave the list", Rows(vm) == "# Please check (1) | B | # Not enough to go on (1) | X" && vm.Status.StartsWith("Saved 2 songs in 2 albums") && !vm.ApplyCommand.CanExecute(null), Rows(vm) + vm.Status);
        t.True("window: nothing ticked, nothing to ask", vm.CanClose() && ui.Confirms.Count == 1);
        vm.Dispose();

        // A song that left, and one that moved to another album.
        library.Update([idA], s => (s.Genre, s.Year, s.HasEmbeddedArtwork) = ("", 0, false));
        saves.Clear();
        vm = Open(Of("A"), Of("D"));
        await vm.StartAsync();
        library.Update([idA], s => s.Album = "Elsewhere");
        library.Remove([library.Snapshot().Single(s => s.Album == "D").Id]);
        vm.ApplyCommand.Execute(null);
        await vm.Work;
        t.True("apply: songs that left or moved are left alone", saves.Count == 0);
        vm.Dispose();

        // Stop, and go on.
        lookup.Answer = _ => new AlbumAnswer(null);
        lookup.Asked.Clear();
        lookup.WaitAt = "C";
        vm = Open(Of("B"), Of("C"), Of("E"));
        var running = vm.StartAsync();
        for (var i = 0; i < 250 && lookup.Asked.Count < 2; i++) await Task.Delay(20);
        t.True("stop: while it looks, Apply is off", vm.IsLooking && !vm.ApplyCommand.CanExecute(null) && vm.Status.StartsWith("Looking up album 2 of 3"), vm.Status);
        vm.StopCommand.Execute(null);
        await running;
        t.True("stop: what was found stays", Rows(vm) == "# Not found (1) | B" && vm.CanTryAgain && vm.Status == "Stopped. 2 albums are left.", Rows(vm) + vm.Status);
        lookup.WaitAt = null;
        vm.TryAgainCommand.Execute(null);
        await vm.Work;
        t.True("stop: Try Again does the rest only", string.Join(",", lookup.Asked) == "B,C,C,E" && !vm.CanTryAgain);
        vm.Dispose();

        // Offline.
        lookup.Asked.Clear();
        lookup.Down.UnionWith(["B", "C", "E"]);
        vm = Open(Of("B"), Of("C"), Of("E"), Of("Elsewhere"));
        await vm.StartAsync();
        t.True("offline: stops after three in a row, and says so", lookup.Asked.Count == 3 && vm.Rows.Count == 0 && vm.Status.StartsWith("MusicBrainz didn't answer") && vm.Status.Contains("4 albums"), vm.Status);
        lookup.Down.Clear();
        lookup.Down.Add("C");
        vm.TryAgainCommand.Execute(null);
        await vm.Work;
        t.True("offline: one that failed is left for later", vm.Rows.OfType<LookUpAlbum>().Count() == 3 && vm.CanTryAgain && vm.Status.Contains("1 album is left"), vm.Status);
        vm.Dispose();

        // Closing stops it.
        lookup.WaitAt = "B";
        vm = Open(Of("B"));
        running = vm.StartAsync();
        vm.Dispose();
        t.True("closing stops the look-up", await Task.WhenAny(running, Task.Delay(5000)) == running);
    }

    private static async Task FromCheckup(Check t)
    {
        var songs = new List<Track> { Bare(0, 1, "One"), Bare(0, 2, "Two"), Bare(0, 1, "Only", "Second"), Bare(0, 1, "Fine", "Done") };
        (songs[1].Genre, songs[1].Year) = ("Folk", 1980);
        (songs[2].Genre, songs[2].Year, songs[3].Genre, songs[3].Year) = ("Pop", 2000, "Pop", 2000);
        using var rig = new Rig(songs, TagEditor.LibraryOnly);
        foreach (var s in rig.Library.Snapshot()) rig.Library.Update([s.Id], x => x.HasEmbeddedArtwork = x.Album != "Second");
        var lookup = new FakeLookup();
        LibraryCheckupViewModel? checkup = null;
        rig.Ui.OnLibraryCheckup = w => checkup = w;
        rig.Vm.LibraryCheckupCommand.Execute(null);
        t.True("checkup: no button without the service", !checkup!.ShowsLookUpAll);

        rig.Vm.AttachAlbumLookup(lookup);
        Task? work = null;
        LookUpAllViewModel? all = null;
        var shown = "";
        async Task Use(CheckupKind kind, Action<LookUpAllViewModel> act)
        {
            var open = new LibraryCheckupViewModel(rig.Library, rig.Ui, rig.Vm.CheckupIgnored, new CheckupTools(_ => Task.CompletedTask, null, _ => Task.CompletedTask, _ => Task.CompletedTask)
            {
                LookUpAll = async (asks, ignored) => { shown = string.Join(",", asks.Select(a => $"{a.Album}:{a.Songs.Count}{(a.WantsCover ? "+cover" : "")}")) + "/" + ignored.Count; await Task.CompletedTask; },
            });
            await open.CheckAgainAsync();
            open.SelectedCheck = open.Checks.Single(c => c.Kind == kind);
            act(null!);
            open.LookUpAllCommand.Execute(null);
            await open.Work;
            open.Dispose();
        }
        await Use(CheckupKind.MissingDetails, _ => { });
        t.Equal("checkup: whole albums with something missing", "First:2/0", shown);
        await Use(CheckupKind.MissingCovers, _ => { });
        t.Equal("checkup: albums without a cover", "Second:1+cover/0", shown);

        // From the menu to the saved song, with the app's own tools.
        rig.Ui.OnLookUpAll = vm =>
        {
            all = vm;
            SpinWait.SpinUntil(() => lookup.Asked.Count > 0, 5000);
        };
        rig.Ui.OnLibraryCheckup = w => work = Go(w);
        async Task Go(LibraryCheckupViewModel w)
        {
            using var own = new LibraryCheckupViewModel(rig.Library, rig.Ui, rig.Vm.CheckupIgnored, w.Tools);
            await own.CheckAgainAsync();
            own.SelectedCheck = own.Checks.Single(c => c.Kind == CheckupKind.MissingDetails);
            t.True("checkup: the button is there", own.ShowsLookUpAll && own.LookUpAllCommand.CanExecute(null));
            own.LookUpAllCommand.Execute(null);
            await own.Work;
        }
        rig.Vm.LibraryCheckupCommand.Execute(null);
        await work!;
        t.True("checkup: it opens the window for that album; closing it saves nothing", all is not null && lookup.Asked.Contains("First") && rig.Library.Snapshot().Single(s => s.Title == "One").Year == 0 && !rig.Vm.CanUndo);
    }

    private static void Big(Check t)
    {
        using var library = new MusicLibrary(null);
        var asks = Enumerable.Range(1, 5000).Select(i => Ask(Enumerable.Range(1, 12).Select(n => Bare(i * 100 + n, n, $"Song {n}", $"Album {i}")).ToArray())).ToList();
        using var vm = new LookUpAllViewModel(library, new FakeUi(), asks.Select(a => a with { Artist = "" }).ToList(), new LookUpAllTools(new FakeLookup(), new HashSet<long>(), _ => null, (_, _, _) => Task.FromResult<TagEditResult?>(null)));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        ((LookUpAlbum)vm.Rows[1]).OpenCommand.Execute(null);
        t.True($"5,000 albums: bringing the list up to date takes {watch.ElapsedMilliseconds} ms", vm.Rows.Count == 5001 && watch.ElapsedMilliseconds < 200);
    }
}

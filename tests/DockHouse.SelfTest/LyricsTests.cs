using System.Net;
using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.Presentation.Cd;
using DockHouse.Presentation.Lyrics;
using DockHouse.Presentation.Services;
using DockHouse.Presentation.ViewModels;
using static DockHouse.SelfTest.CdLookupTests;

namespace DockHouse.SelfTest;

/// <summary>The Lyrics tab: reading timed and plain lyrics, the line being sung, and the look-up. Made-up words and a made-up server only.</summary>
public static class LyricsTests
{
    public static async Task RunAsync(Check t)
    {
        Console.WriteLine("lyrics:");
        Reading(t);
        await Client(t);
        await Tab(t);
        await InFiles(t);
        await Bulk(t);
        Jumps(t);
    }

    private static void Reading(Check t)
    {
        static string Show(LyricsText? l) => l is null ? "null" : string.Join("|", l.Lines.Select(x => (x.StartMs is { } ms ? ms + ":" : "") + x.Text));
        t.Equal("lyrics: plain text keeps its empty lines and [Chorus], not the ones around it", "One||[Chorus]|Two", Show(LyricsText.Parse("\r\n\nOne\n\n[Chorus]\rTwo\n\n")));
        t.Equal("lyrics: times, in any of the usual forms, sorted", "500:a|61230:b|62000:c|3600000:d",
            Show(LyricsText.Parse("[ti:x]\n[01:02]c\n[00:00.5] a\n[1:01.23]b\n[60:00.000]d")));
        t.Equal("lyrics: a line sung twice", "1000:La|5000:Mid|9000:La", Show(LyricsText.Parse("[00:01.00][00:09.00]La\n[00:05.00]Mid")));
        t.Equal("lyrics: word times go, an offset counts", "0:start|750:one two", Show(LyricsText.Parse("[offset:+250]\n[00:01.00]<00:01.00>one <00:01.50>two\n[00:00.10]start")));
        t.True("lyrics: nothing to show", LyricsText.Parse(null) is null && LyricsText.Parse(" \n ") is null && LyricsText.Parse("[ar:x]\n[00:01.00]\n[00:02.00]") is null);
        var l = LyricsText.Parse("[00:01.00]a\n[00:02.00]b\n[00:02.00]c\n[00:04.00]d")!;
        t.Equal("lyrics: the line at a moment", "-1,0,0,2,2,3,3", string.Join(",", new long[] { 999, 1000, 1999, 2000, 3999, 4000, 99999 }.Select(l.LineAt)));
        t.Equal("lyrics: written and read again they are the same", "1230:a b||3725004:c", Show(LyricsText.Parse(LyricsText.Write([new(1230, "a\r\nb "), new(3725004, "c")]))).Replace("|", "||"));
        t.Equal("lyrics: no line without times", -1, LyricsText.Parse("a\nb")!.LineAt(5000));
    }

    private static Track Song(string title = "Paper Boats", string artist = "The Lamplighters", long id = 7) =>
        new() { Id = id, Title = title, Artist = artist, Album = "Harbour & Hill", DurationMs = 200_400, Path = @"C:\made-up\x.mp3" };

    private static string Entry(string title, string artist, double seconds, string? plain, string? timed, bool instrumental = false) =>
        System.Text.Json.JsonSerializer.Serialize(new { id = 1, trackName = title, artistName = artist, albumName = "x", duration = seconds, instrumental, plainLyrics = plain, syncedLyrics = timed });

    private static async Task Client(Check t)
    {
        async Task<(LyricsAnswer Answer, FakeHttp Http)> Ask(Track song, Func<string, HttpResponseMessage> answer)
        {
            var clock = new FakeClock();
            var http = new FakeHttp { Clock = clock, Respond = (url, _) => Task.FromResult(answer(url)) };
            using var client = new LrclibClient(http, new LookupOptions { Now = () => clock.Now, Delay = clock.Delay });
            return (await client.FindAsync(song, default), http);
        }
        HttpResponseMessage None() => new(HttpStatusCode.NotFound);

        var (a, h) = await Ask(Song("Paper Boats (feat. Mo)"), _ => FakeHttp.Json(Entry("Paper Boats", "The Lamplighters", 200, "p", "[00:01.00]a")));
        t.True("look-up: timed lyrics from the first answer, one request", a is { Outcome: LyricsOutcome.Found, IsTimed: true, Text: "[00:01.00]a" } && h.Requests.Count == 1);
        t.Equal("look-up: only name, artist, album and length are sent",
            "https://lrclib.net/api/get?track_name=Paper%20Boats&artist_name=The%20Lamplighters&album_name=Harbour%20%26%20Hill&duration=200", h.Requests[0].Url);
        t.True("look-up: names DockHouse and its page, no cookies", h.Requests[0].UserAgent.StartsWith("DockHouse/") && h.Requests[0].UserAgent.Contains(LookupOptions.ProjectPage) && !h.Requests[0].HasCookie);

        (a, h) = await Ask(Song(), url => url.Contains("/get?") ? None() : FakeHttp.Json("[" + string.Join(",",
            Entry("Paper Boats (Live)", "The Lamplighters", 200, "live", "[00:01.00]live"), Entry("Paper Boats", "Somebody Else", 200, "other", "[00:01.00]other"),
            Entry("Paper Boats", "The Lamplighters", 260, "long", "[00:01.00]long"), Entry("paper boats!", "Lamplighters", 200, "odd", null), Entry("Paper boats", "the lamplighters feat. Mo", 202, "right", "[00:01.00]right")) + "]"));
        t.Equal("look-up: the search takes only the same song at the same length", "[00:01.00]right", a.Text);
        (a, _) = await Ask(Song(), url => FakeHttp.Json(url.Contains("/get?") ? Entry("Paper Boats", "The Lamplighters", 200, "plain", null) : "[]"));
        t.True("look-up: plain lyrics when nobody has timed ones", a is { Outcome: LyricsOutcome.Found, IsTimed: false, Text: "plain" });
        (a, _) = await Ask(Song(), _ => FakeHttp.Json(Entry("Paper Boats", "The Lamplighters", 200, null, null, true)));
        t.True("look-up: an instrumental", a.Outcome == LyricsOutcome.Instrumental);
        (a, h) = await Ask(Song(), _ => None());
        t.True("look-up: not there, asked twice at most", a.Outcome == LyricsOutcome.NotFound && h.Requests.Count == 2);
        (a, _) = await Ask(Song(), _ => FakeHttp.Json("<html>"));
        t.True("look-up: nonsense is no answer", a.Outcome == LyricsOutcome.Unavailable);
        (a, h) = await Ask(Song(artist: ""), _ => None());
        t.True("look-up: a song without an artist isn't asked about", a.Outcome == LyricsOutcome.NotFound && h.Requests.Count == 0);
        (_, h) = await Ask(Song("Six ft Under"), _ => None());
        t.True("look-up: \"ft\" inside a name isn't a guest", h.Requests[0].Url.Contains("track_name=Six%20ft%20Under&"));

        var c = new FakeClock();
        var busy = new FakeHttp { Clock = c, Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromSeconds(60)) } }) };
        using var shy = new LrclibClient(busy, new LookupOptions { Now = () => c.Now, Delay = c.Delay });
        a = await shy.FindAsync(Song(), default);
        await shy.FindAsync(Song(), default);
        t.True("look-up: a busy server isn't asked again before the time it gives", a.Outcome == LyricsOutcome.Unavailable && busy.Requests.Count == 1);
        await c.Delay(TimeSpan.FromSeconds(79), default);
        await shy.FindAsync(Song(), default);
        t.True("look-up: and is after it", busy.Requests.Count == 2);
    }

    private sealed class FakeLookup : ILyricsLookup
    {
        public LyricsAnswer Answer = new(LyricsOutcome.NotFound);
        public int Asked;
        public TaskCompletionSource? Gate;
        public async Task<LyricsAnswer> FindAsync(Track song, CancellationToken ct)
        {
            Asked++;
            if (Gate is { } g) await g.Task.WaitAsync(ct);
            return Answer;
        }
    }

    private static async Task Tab(Check t)
    {
        var folder = Directory.CreateTempSubdirectory("dockhouse-lyrics-").FullName;
        try
        {
            var (settings, saves, seeks) = (new AppSettings(), 0, new List<double>());
            var look = new FakeLookup();
            var store = new LyricsStore(Path.Combine(folder, "Lyrics"));
            LyricsViewModel New()
            {
                var made = new LyricsViewModel(settings, () => saves++, a => a(), seeks.Add);
                made.Attach(look, store, (_, _) => { });
                return made;
            }
            async Task Show(LyricsViewModel v, Track? s) { v.ShowSong(s); await v.Pending; }

            var vm = New();
            var song = Song();
            song.Path = Path.Combine(folder, "song.mp3");
            await Show(vm, song);
            t.True("tab: nothing is read or asked while it can't be seen", !vm.HasLines && vm.Pending.IsCompleted && look.Asked == 0);
            vm.SetActive(true);
            await vm.Pending;
            t.True("tab: no lyrics: says so and offers the look-up, sending nothing", vm.Message == "This song's file has no lyrics." && vm.CanLookUp && look.Asked == 0 && !vm.LooksUpAutomatically);

            look.Answer = new(LyricsOutcome.Found, "[00:01.00]one\n[00:03.00]two\n[00:05.00]three", true);
            vm.LookUpCommand.Execute(null);
            await vm.Pending;
            t.True("tab: found: shown and kept", vm.Lines.Count == 3 && vm.IsTimed && !vm.CanLookUp && vm.CanEdit && store.Load(song) == look.Answer.Text);
            vm.SetPosition(3.2);
            t.True("tab: the line being sung is marked, only that one", vm.CurrentIndex == 1 && vm.Lines.Single(l => l.IsCurrent).Text == "two");
            vm.SetPosition(0);
            t.True("tab: back at the start none is", vm.CurrentIndex == -1 && !vm.Lines.Any(l => l.IsCurrent));
            vm.GoToCommand.Execute(vm.Lines[2]);
            t.True("tab: a click on a line goes there", seeks.SequenceEqual([5.0]));

            var again = New();
            again.SetActive(true);
            await Show(again, song);
            t.True("tab: they are there next time, without asking", again.Lines.Count == 3 && look.Asked == 1);
            File.WriteAllText(Path.Combine(folder, "song.lrc"), "[00:01.00]beside\n[00:02.00]it");
            await Show(again, null);
            await Show(again, song);
            t.True("tab: a .lrc beside the song comes first", again.Lines[0].Text == "beside" && again.Source.Contains(".lrc"));
            File.WriteAllText(Path.Combine(folder, "song.lrc"), "plain\nwords");
            await Show(again, null);
            await Show(again, song);
            t.True("tab: but timed ones beat plain ones", again.IsTimed && again.Source == "From LRCLIB");
            again.EditCommand.Execute(null);
            again.EditRemoveCommand.Execute(null);
            again.SaveEditCommand.Execute(null);
            await again.Pending;
            t.True("tab: Remove forgets the looked-up ones only", again.Lines[0].Text == "plain" && store.Load(song) is null && File.Exists(Path.Combine(folder, "song.lrc")));
            t.True("tab: plain ones have no line to mark or click, and can be edited", !again.Lines[0].IsTimed && again.CanEdit && again.Source.Contains(".lrc"));
            await Show(again, null);

            var other = Song("Second", id: 8);
            other.Path = Path.Combine(folder, "other.mp3");
            look.Answer = new(LyricsOutcome.Unavailable);
            await Show(again, other);
            again.LookUpCommand.Execute(null);
            await again.Pending;
            t.True("tab: no connection says so, and can be tried again", again.Message!.Contains("can't be reached") && again.CanLookUp);

            look.Gate = new();
            look.Answer = new(LyricsOutcome.Found, "[00:01.00]late\n[00:02.00]late", true);
            again.LookUpCommand.Execute(null);
            var late = again.Pending;
            t.True("tab: says that it is looking", again.Message == "Looking up lyrics…" && !again.CanLookUp);
            await Show(again, null);
            look.Gate.SetResult();
            await late;
            t.True("tab: an answer for a song that is gone isn't shown", !again.HasLines && again.Message == "Play a song to see its lyrics.");
            look.Gate = null;

            (look.Asked, look.Answer) = (0, new(LyricsOutcome.NotFound));
            await Show(again, Song("Third", id: 9));
            again.LooksUpAutomatically = true;
            await again.Pending;
            t.True("tab: automatic: asks for the song on screen, and is remembered", look.Asked == 1 && saves == 1 && settings.LookUpLyrics);
            await Show(again, Song("Fourth", id: 10));
            await again.Pending;
            await Show(again, Song("Third", id: 9));
            await again.Pending;
            t.True("tab: automatic: every song once", look.Asked == 2);
            again.SetActive(false);
            await Show(again, Song("Fifth", id: 11));
            t.True("tab: automatic: not while the tab is hidden", look.Asked == 2);
            again.SetActive(true);
            await again.Pending;   // read
            await again.Pending;   // asked
            await Show(again, new Track { Id = 12, Title = "Talk", Artist = "Show", KindChoice = MediaKind.Podcast, Path = song.Path });
            await Show(again, new Track { Id = -3, Title = "CD song", Artist = "Band", Path = @"cd:D:\#1" });
            await again.Pending;
            t.True("tab: automatic: never for a podcast or a CD", !again.CanLookUp && look.Asked == 3);   // 3: "Fifth", once it could be seen
            again.LooksUpAutomatically = false;
            await Editing(t, New(), store, look, Show);
        }
        finally { Directory.Delete(folder, true); }

        using var rig = new LibraryViewsTests.Rig([LibraryViewsTests.Song(1, "Ann", "Red", 1, "Go")]);
        rig.Vm.ShowsLyrics = true;
        t.True("panel: the two tabs are one choice, saved", !rig.Vm.ShowsQueue && rig.Vm.Settings.PanelShowsLyrics);
        rig.Vm.ShowUpNext = false;
        rig.Vm.PlayFrom(rig.Library.Snapshot(), 0, "x");
        rig.Vm.ShowUpNext = true;
        await rig.Vm.Lyrics.Pending;
        t.True("panel: the playing song's lyrics once it opens; no look-up offered without one", rig.Vm.Lyrics.Message == "This song's file has no lyrics." && !rig.Vm.Lyrics.OffersLookUp);
    }

    /// <summary>Correcting looked-up lyrics: only DockHouse's copy, and never lost to the next song or the automatic look-up.</summary>
    private static async Task Editing(Check t, LyricsViewModel vm, LyricsStore store, FakeLookup look, Func<LyricsViewModel, Track?, Task> show)
    {
        var (song, next) = (Song("To fix", id: 21), Song("Next", id: 22));
        store.Save(song, "[offset:+500]\n[00:01.50]onetwo\n[00:03.50]\n[00:05.50]three");
        vm.SetActive(true);
        await show(vm, next);
        t.True("edit: not without looked-up lyrics", !vm.CanEdit && !vm.EditCommand.CanExecute(null));
        await show(vm, song);
        vm.EditCommand.Execute(null);
        t.True("edit: a box for each line", vm.IsEditing && !vm.CanEdit && vm.EditLines.Select(l => l.Text).SequenceEqual(["onetwo", "", "three"]) && vm.EditTitle.Contains("To fix"));
        vm.EditLines[0].Text = "changed";
        vm.CancelEditCommand.Execute(null);
        t.True("edit: Cancel changes nothing", !vm.IsEditing && vm.Lines[0].Text == "onetwo" && store.Load(song)!.StartsWith("[offset"));

        vm.EditCommand.Execute(null);
        vm.EditLines[0].Text = "one two";
        var kept = false;
        vm.PropertyChanged += (_, e) => kept |= e.PropertyName == nameof(vm.Lines) && vm.KeepsPlace;
        vm.SaveEditCommand.Execute(null);
        t.True("edit: Save shows the words, with their times as before", !vm.IsEditing && kept && !vm.KeepsPlace && vm.Lines.Select(l => (l.StartMs, l.Text)).SequenceEqual([(1000L, "one two"), (3000L, ""), (5000L, "three")]));
        t.Equal("edit: and says whose they are", "Edited by you", vm.Source);
        await show(vm, next);
        await show(vm, song);
        t.True("edit: they are there next time", vm.Lines[0].Text == "one two" && vm.Lines[2].StartMs == 5000 && vm.Source == "Edited by you" && vm.CanEdit);

        vm.EditCommand.Execute(null);
        vm.EditLines[2].Text = "3";
        await show(vm, next);
        t.True("edit: goes on when the next song starts", vm.IsEditing && vm.EditTitle.Contains("To fix"));
        vm.SaveEditCommand.Execute(null);
        t.True("edit: and is saved for its own song", !vm.IsEditing && !vm.HasLines && store.Load(next) is null && store.Load(song)!.EndsWith("]3"));

        await show(vm, song);
        vm.EditCommand.Execute(null);
        foreach (var l in vm.EditLines) l.Text = " ";
        vm.SaveEditCommand.Execute(null);
        t.True("edit: no words left isn't saved, and says so", vm.IsEditing && vm.EditNote is not null && store.Load(song)!.EndsWith("]3"));
        vm.CancelEditCommand.Execute(null);
        t.True("edit: and the note goes", vm.EditNote is null && vm.HasLines);

        store.Save(next, "plain\nwords");
        await show(vm, null);
        await show(vm, next);
        vm.EditCommand.Execute(null);
        vm.EditLines[0].Text = "Plain";
        vm.SaveEditCommand.Execute(null);
        (look.Asked, look.Answer) = (0, new(LyricsOutcome.Found, "[00:01.00]timed\n[00:02.00]ones", true));
        vm.LooksUpAutomatically = true;
        await vm.Pending;
        t.True("edit: the automatic look-up doesn't replace them", look.Asked == 0 && vm.Lines[0].Text == "Plain" && !vm.IsTimed);
        vm.LooksUpAutomatically = false;
        await InEditor(t, vm, store, look, show);
    }

    /// <summary>Look Up, Remove and Restore in the editor: nothing changes before Save.</summary>
    private static async Task InEditor(Check t, LyricsViewModel vm, LyricsStore store, FakeLookup look, Func<LyricsViewModel, Track?, Task> show)
    {
        var (song, next) = (Song("Draft", id: 31), Song("After", id: 32));
        store.Save(song, "mine\nhere");
        (look.Asked, look.Answer) = (0, new(LyricsOutcome.Found, "[00:01.00]found\n[00:02.00]ones", true));
        await show(vm, song);
        t.True("editor: a song with lyrics has the look-up only in there", !vm.CanLookUp && !vm.CanEditLookUp && !vm.CanEditRemove && vm.CanEdit);
        vm.EditCommand.Execute(null);
        vm.EditLookUpCommand.Execute(null);
        await vm.Pending;
        t.True("editor: Look Up fills the boxes, and keeps nothing yet", look.Asked == 1 && vm.EditLines.Select(l => (l.StartMs, l.Text)).SequenceEqual([(1000L, "found"), (2000L, "ones")])
            && vm.EditNote!.Contains("Save") && vm.Lines[0].Text == "mine" && store.Load(song) == "mine\nhere");
        vm.CancelEditCommand.Execute(null);
        t.True("editor: Cancel after it: as before", !vm.IsEditing && vm.EditNote is null && vm.Lines[0].Text == "mine" && store.Load(song) == "mine\nhere");

        vm.EditCommand.Execute(null);
        vm.EditRemoveCommand.Execute(null);
        t.True("editor: Remove empties the boxes only", vm.EditLines.Count == 0 && !vm.CanEditRemove && store.Load(song) is not null && vm.Lines.Count == 2);
        vm.EditLookUpCommand.Execute(null);
        await vm.Pending;
        t.True("editor: Look Up still works after Remove", vm.EditLines.Count == 2 && vm.CanEditRemove);

        look.Answer = new(LyricsOutcome.Unavailable);
        vm.EditLines[0].Text = "typed";
        vm.EditLookUpCommand.Execute(null);
        await vm.Pending;
        t.True("editor: a failed look-up leaves the boxes alone", vm.EditLines[0].Text == "typed" && vm.EditNote!.Contains("can't be reached") && vm.CanEditLookUp);

        look.Gate = new();
        look.Answer = new(LyricsOutcome.Found, "late\nones", false);
        vm.EditLookUpCommand.Execute(null);
        var late = vm.Pending;
        t.True("editor: nothing to press but Cancel meanwhile", !vm.CanEditLookUp && !vm.CanEditRemove && !vm.SaveEditCommand.CanExecute(null) && vm.CancelEditCommand.CanExecute(null));
        vm.CancelEditCommand.Execute(null);
        vm.EditCommand.Execute(null);
        look.Gate.SetResult();
        await late;
        look.Gate = null;
        t.True("editor: an answer after Cancel goes nowhere", vm.EditLines[0].Text == "mine" && vm.EditNote is null && vm.CanEditLookUp);

        look.Answer = new(LyricsOutcome.Found, "[00:01.00]found\n[00:02.00]ones", true);
        await show(vm, next);
        vm.EditLookUpCommand.Execute(null);
        await vm.Pending;
        vm.SaveEditCommand.Execute(null);
        await vm.Pending;
        t.True("editor: the next song started: Look Up and Save are for the song it was opened with", !vm.HasLines && store.Load(next) is null && store.Load(song)!.StartsWith("[00:01"));
        await show(vm, song);
        t.True("editor: saved as found: from LRCLIB", vm.IsTimed && vm.Source == "From LRCLIB");
        vm.EditCommand.Execute(null);
        vm.SaveEditCommand.Execute(null);
        await vm.Pending;
        t.True("editor: Save without a change changes nothing", !vm.IsEditing && vm.Source == "From LRCLIB");
        vm.EditCommand.Execute(null);
        vm.EditRemoveCommand.Execute(null);
        vm.LooksUpAutomatically = true;
        look.Asked = 0;
        vm.SaveEditCommand.Execute(null);
        await vm.Pending;
        t.True("editor: Remove and Save: gone, and not brought back by itself; the look-up is offered", !vm.HasLines && store.Load(song) is null && look.Asked == 0 && vm.CanLookUp);
        vm.LooksUpAutomatically = false;
    }

    /// <summary>A click in the timeline is told apart from playing on.</summary>
    private static void Jumps(Check t)
    {
        var folder = Directory.CreateTempSubdirectory("dockhouse-lyrics-jump-").FullName;
        try
        {
            var store = new LyricsStore(folder);
            var song = Song("Jump", id: 41);
            store.Save(song, "[00:10.00]one\n[00:20.00]two\n[00:30.00]three");
            var vm = new LyricsViewModel(new AppSettings(), () => { }, a => a(), _ => { });
            vm.Attach(new FakeLookup(), store, (_, _) => { });
            vm.SetActive(true);
            vm.ShowSong(song);
            vm.Pending.Wait();
            var at = new List<int>();
            vm.Jumped += () => at.Add(vm.CurrentIndex);
            for (var s = 0.0; s < 12; s += 0.25) vm.SetPosition(s);
            t.True("jump: playing on isn't one", at.Count == 0 && vm.CurrentIndex == 0);
            foreach (var s in new[] { 31.0, 22.0, 25.0, 2.0 }) vm.SetPosition(s);
            t.True("jump: forward, back, within a line and to before the first one, each with its line marked at once", at.SequenceEqual([2, 1, 1, -1]), string.Join(",", at));
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>Library Checkup's look-up of many songs, on real files.</summary>
    private static async Task Bulk(Check t)
    {
        var folder = Directory.CreateTempSubdirectory("dockhouse-lyrics-bulk-").FullName;
        try
        {
            using var library = new MusicLibrary(null);
            var files = new TagEditor(library);
            Track Add(string name)
            {
                var path = Path.Combine(folder, name + ".mp3");
                IpodSyncRunnerTests.WriteMp3(path, name.Length);
                library.AddOrUpdateFromScan([TagReader.Read(path)]);
                var id = library.GetByPath(path)!.Id;
                files.Apply([id], new TagEdit { Title = name, Artist = "Band", Album = "Harbour" });
                return library.Get(id)!;
            }
            string? Inside(Track s) => TagReader.ReadLyrics(s.Path);
            var songs = Enumerable.Range(1, 45).Select(n => Add($"Song {n:00}")).ToList();
            await files.ChangeLyricsAsync(songs[0].Id, _ => "own", null);   // the list may be older than the file
            File.Delete(songs[1].Path);
            var store = new LyricsStore(Path.Combine(folder, "Lyrics"));
            store.Save(songs[2], "[00:01.00]earlier");
            var asked = new List<string>();
            var unreachable = 0;
            var (busy, most) = (false, 0);
            LyricsBulkLookup? bulk = null;
            var look = new Answering(s =>
            {
                asked.Add(s.Title);
                most = Math.Max(most, songs.Count(x => File.Exists(x.Path) && Inside(x) is not null));
                return s.Title switch
                {
                    "Song 05" => new(LyricsOutcome.NotFound), "Song 06" => new(LyricsOutcome.Instrumental),
                    "Song 07" when unreachable++ < 2 => new(LyricsOutcome.Unavailable),
                    _ => new(LyricsOutcome.Found, $"[00:01.00]words of {s.Title}", true),
                };
            });
            LyricsBulkLookup New(ILyricsLookup l) => new(library, files, l, store, () => busy, (_, _) => { }) { AskAgain = TimeSpan.FromMilliseconds(5), LookAgain = TimeSpan.FromMilliseconds(5) };
            bulk = New(look);
            var known = new List<bool>();
            library.Changed += (_, e) => known.Add(bulk.IsWriting(e.TrackIds));
            bulk.Start(songs);
            t.True("bulk: says how far it is", bulk.IsRunning && bulk.Text.StartsWith("Looking up lyrics: 0 of 45"));
            await bulk.Work;
            t.Equal("bulk: and how it ended", "Found lyrics for 41 of 45 songs.", bulk.Text);
            t.True("bulk: one with lyrics, a missing file and an earlier look-up aren't asked about", !asked.Contains("Song 01") && !asked.Contains("Song 02") && !asked.Contains("Song 03") && Inside(songs[0]) == "own" && Inside(songs[2]) == "earlier");
            t.True("bulk: the words are in the files, the times beside them", songs.Skip(7).All(s => Inside(s) == $"words of {s.Title}" && library.Get(s.Id)!.HasLyrics && store.Load(s)!.StartsWith("[00:01")));
            t.True("bulk: busy: asked again, and found", asked.Count(a => a == "Song 07") == 3 && Inside(songs[6]) is not null);
            t.True("bulk: the checkup knows which changes are its own", known.Count == 41 && known.All(k => k) && !bulk.IsWriting([songs[8].Id]));

            t.True("bulk: what wasn't found has a note, also the next time DockHouse runs", new LyricsStore(Path.Combine(folder, "Lyrics")) is var later && later.Missed(songs[4]) == LyricsOutcome.NotFound
                && later.Missed(songs[5]) == LyricsOutcome.Instrumental && bulk.NoteOf(songs[4]) == "Not on LRCLIB" && bulk.NoteOf(songs[5]) == "Instrumental" && bulk.NoteOf(songs[7]) == "");
            var more = Add("Song 46");
            t.True("bulk: those are left out of the next one, unless there is nothing else", bulk.Worth([songs[4], songs[5], more]).Single().Id == more.Id && bulk.Worth([songs[4], songs[5]]).Count == 2);

            // A sync works with the files.
            busy = true;
            bulk.Start([more]);
            await Task.Delay(80);
            t.True("bulk: waits for a sync before it writes, and says so", bulk.IsRunning && bulk.Text.StartsWith("Waiting") && Inside(more) is null && store.Load(more) is not null);
            bulk.Stop();
            await bulk.Work;
            t.True("bulk: stopped meanwhile: not written, not lost", !bulk.IsRunning && bulk.Text.StartsWith("Stopped. ") && Inside(more) is null && store.Load(more) is not null);
            busy = false;
            var before = asked.Count;
            bulk.Start([more]);
            await bulk.Work;
            t.True("bulk: written the next time, without asking again", asked.Count == before && Inside(more) == "words of Song 46");

            var last = Enumerable.Range(47, 5).Select(n => Add($"Song {n}")).ToList();
            bulk = New(new Answering(s => { if (s.Title == "Song 49") bulk!.Stop(); return new(LyricsOutcome.Found, "words", false); }));
            bulk.Start(last);
            await bulk.Work;
            t.True("bulk: Stop keeps what was found", Inside(last[0]) == "words" && Inside(last[1]) == "words" && Inside(last[4]) is null && bulk.Text.StartsWith("Stopped. "), bulk.Text);
            bulk = New(new Answering(_ => new(LyricsOutcome.Unavailable)));
            bulk.Start(last.Skip(3).ToList());
            await bulk.Work;
            t.True("bulk: no connection: gives up and says so", bulk.Text.Contains("can't be reached") && bulk.NoteOf(last[4]) == "");
            File.SetAttributes(last[4].Path, FileAttributes.ReadOnly);
            bulk = New(new Answering(_ => new(LyricsOutcome.Found, "words", false)));
            bulk.Start([last[4]]);
            await bulk.Work;
            File.SetAttributes(last[4].Path, FileAttributes.Normal);
            t.True("bulk: a file that can't be changed is counted", bulk.Text.EndsWith("1 file couldn't be changed."), bulk.Text);
        }
        finally { Directory.Delete(folder, true); }

        // In the app: the menu item and Library Checkup.
        using var rig = new LibraryViewsTests.Rig([LibraryViewsTests.Song(1, "Ann", "Red", 1, "Go"), LibraryViewsTests.Song(2, "Ann", "Red", 2, "Stay")], TagEditor.LibraryOnly);
        var data = Directory.CreateTempSubdirectory("dockhouse-lyrics-app-").FullName;
        try
        {
            rig.Vm.AttachLyrics(new Answering(s => s.Title == "Go" ? new(LyricsOutcome.Found, "words", false) : new(LyricsOutcome.NotFound)), new LyricsStore(data), (_, _) => { });
            rig.Ui.ConfirmAnswer = false;
            rig.Vm.ToggleLookUpLyricsCommand.Execute(null);
            t.True("menu: asks before turning it on", !rig.Vm.LooksUpLyrics && rig.Ui.Confirms[^1].Message.Contains("changes your music files") && rig.Ui.Confirms[^1].Message.Contains("LRCLIB"));
            rig.Ui.ConfirmAnswer = true;
            rig.Vm.ToggleLookUpLyricsCommand.Execute(null);
            var questions = rig.Ui.Confirms.Count;
            t.True("menu: on", rig.Vm.LooksUpLyrics && rig.Vm.Settings.LookUpLyrics);
            rig.Vm.ToggleLookUpLyricsCommand.Execute(null);
            t.True("menu: off, without a question", !rig.Vm.LooksUpLyrics && rig.Ui.Confirms.Count == questions);

            LibraryCheckupViewModel? window = null;
            rig.Ui.OnLibraryCheckup = w => window = w;
            rig.Vm.LibraryCheckupCommand.Execute(null);   // the fake window closes at once
            var tools = window!.Tools;
            using var open = new LibraryCheckupViewModel(rig.Library, rig.Ui, rig.Vm.CheckupIgnored, tools, delay: TimeSpan.FromMilliseconds(10));
            await open.CheckAgainAsync();
            open.SelectedCheck = open.Checks.Single(c => c.Kind == Core.Library.CheckupKind.MissingLyrics);
            t.True("checkup: lists them, with a note on how long it takes", open.Rows.Count == 2 && open.LookUpLyricsText.StartsWith("Look Up All") && open.SelectedCheck.About.Contains("LRCLIB") && open.SelectedCheck.About.Contains("take a while"));
            rig.Ui.ConfirmAnswer = false;
            open.LookUpLyricsCommand.Execute(null);
            t.True("checkup: asks, says how long, and Cancel starts nothing", !rig.Vm.LyricsBulk!.IsRunning && rig.Ui.Confirms[^1].Message.Contains("2 songs") && rig.Ui.Confirms[^1].Message.Contains("about a minute"));
            rig.Ui.ConfirmAnswer = true;
            open.LookUpLyricsCommand.Execute(null);
            t.Equal("checkup: the button stops it meanwhile", "Stop Looking Up", open.LookUpLyricsText);
            await rig.Vm.LyricsBulk!.Work;
            for (var i = 0; i < 200 && (open.Rows.Count != 1 || open.IsChecking); i++) await Task.Delay(20);
            t.True("checkup: the found one leaves the list, the other says why it stays", open.Rows is [{ Title: "Stay", Note: "Not on LRCLIB" }] && open.StatusText == "Found lyrics for 1 of 2 songs." && open.LookUpLyricsText.StartsWith("Look Up All"), open.StatusText);
        }
        finally { Directory.Delete(data, true); }
    }

    private sealed class Answering(Func<Track, LyricsAnswer> answer) : ILyricsLookup
    {
        public Task<LyricsAnswer> FindAsync(Track song, CancellationToken ct) => Task.FromResult(answer(song));
    }

    /// <summary>Whether real files get the words, and only when they should: MP3 and M4A, the playing song, a read-only one, the way back.</summary>
    private static async Task InFiles(Check t)
    {
        var folder = Directory.CreateTempSubdirectory("dockhouse-lyrics-files-").FullName;
        try
        {
            using var library = new MusicLibrary(null);
            var m4a = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Playback"), "*.m4a").Order().First();
            Track Add(string name)
            {
                var path = Path.Combine(folder, name);
                if (name.EndsWith(".mp3")) IpodSyncRunnerTests.WriteMp3(path, name.Length);
                else File.Copy(m4a, path);
                library.AddOrUpdateFromScan([TagReader.Read(path)]);
                var id = library.GetByPath(path)!.Id;
                new TagEditor(library).Apply([id], new TagEdit { Title = Path.GetFileNameWithoutExtension(name), Artist = "Band", Album = "Harbour", TrackNumber = 3 });
                return library.Get(id)!;
            }
            string? Inside(Track s) => TagReader.ReadLyrics(s.Path);
            bool Known(Track s) => library.Get(s.Id) is { } now && now.LyricsHash == FileTagExtras.LyricsHash(Inside(s)) && now.FileSize == new FileInfo(s.Path).Length
                && now.FileModifiedUtc == new FileInfo(s.Path).LastWriteTimeUtc;
            var (look, files, settings) = (new FakeLookup(), new TagEditor(library), new AppSettings());
            var store = new LyricsStore(Path.Combine(folder, "Lyrics"));
            var vm = new LyricsViewModel(settings, () => { }, a => a(), _ => { }, files);
            vm.Attach(look, store, (_, _) => { });
            vm.SetActive(true);
            async Task Settle() { for (var before = (Task?)null; before != vm.Pending;) { before = vm.Pending; await before; } }
            async Task Show(Track? s) { vm.ShowSong(null); await Settle(); vm.ShowSong(s is null ? null : library.Get(s.Id)); await Settle(); }
            async Task Press(DockHouse.Presentation.Mvvm.RelayCommand c) { c.Execute(null); await Settle(); }
            async Task InEdit(DockHouse.Presentation.Mvvm.RelayCommand c) { await Press(vm.EditCommand); await Press(c); await Press(vm.SaveEditCommand); }
            const string timed = "[00:01.00]one\n[00:02.00]\n[00:03.00]żółw 海";

            foreach (var name in new[] { "a.mp3", "b.m4a" })
            {
                var s = Add(name);
                var audio = TagReader.Read(s.Path);
                look.Answer = new(LyricsOutcome.Found, timed, true);
                await Show(s);
                await Press(vm.LookUpCommand);
                t.Equal($"file {name}: a look-up puts the words in, without times", "one\n\nżółw 海", Inside(s)?.ReplaceLineEndings("\n"));
                var after = TagReader.Read(s.Path);
                t.True($"file {name}: the rest is as before, and a rescan sees nothing new", (after.Title, after.Artist, after.TrackNumber, after.DurationMs) == (audio.Title, audio.Artist, audio.TrackNumber, audio.DurationMs) && Known(s));
                await Show(s);
                t.True($"file {name}: still shown with times", vm.IsTimed && vm.Source == "From LRCLIB");
                vm.EditCommand.Execute(null);
                vm.EditLines[0].Text = "uno";
                await Press(vm.SaveEditCommand);
                t.True($"file {name}: an edit goes into the file, the times stay", Inside(s)!.StartsWith("uno") && Known(s) && vm.IsTimed && vm.Lines[0] is { Text: "uno", StartMs: 1000 });
                await Show(s);
                t.True($"file {name}: and is there next time", vm.IsTimed && vm.Lines[0].Text == "uno" && vm.Source == "Edited by you");
                await InEdit(vm.EditRemoveCommand);
                t.True($"file {name}: Remove takes them out of the file too", Inside(s) is null && Known(s) && !library.Get(s.Id)!.HasLyrics && !vm.HasLines && store.Load(s) is null);

                // Lyrics of its own.
                await files.ChangeLyricsAsync(s.Id, _ => "Old\nwords", null);
                (look.Asked, look.Answer) = (0, new(LyricsOutcome.Found, timed, true));
                vm.LooksUpAutomatically = true;
                await Show(s);
                t.True($"file {name}: its own lyrics are shown, and nothing is looked up by itself", look.Asked == 0 && vm.Lines.Select(l => l.Text).SequenceEqual(["Old", "words"]) && vm.Source == "From the song's file" && !vm.CanLookUp);
                vm.LooksUpAutomatically = false;
                vm.EditCommand.Execute(null);
                vm.EditLines[1].Text = "songs";
                await Press(vm.SaveEditCommand);
                t.True($"file {name}: its own can be edited", Inside(s)?.ReplaceLineEndings("\n") == "Old\nsongs" && Known(s) && store.Load(s) is null && vm.Source == "From the song's file");
                await Press(vm.EditCommand);
                await Press(vm.EditLookUpCommand);
                t.True($"file {name}: a look-up in the editor leaves the file alone", Inside(s)!.StartsWith("Old") && vm.EditLines[0].Text == "one" && vm.RemoveLabel == "Remove");
                vm.EditLines[0].Text = "first";
                await Press(vm.SaveEditCommand);
                t.True($"file {name}: until Save, corrections and all", Inside(s)!.StartsWith("first") && Known(s) && vm.IsTimed && vm.Source == "Edited by you");
                look.Answer = new(LyricsOutcome.Found, "[00:01.00]other\n[00:02.00]ones", true);
                await InEdit(vm.EditLookUpCommand);
                await Press(vm.EditCommand);
                t.True($"file {name}: Restore is offered", Inside(s)!.StartsWith("other") && vm.RemoveLabel == "Restore");
                await Press(vm.EditRemoveCommand);
                t.True($"file {name}: Restore shows the old ones first", vm.EditLines[0].Text == "Old" && vm.RemoveLabel == "Remove" && Inside(s)!.StartsWith("other"));
                await Press(vm.SaveEditCommand);
                t.True($"file {name}: and the original comes back, however often", Inside(s)?.ReplaceLineEndings("\n") == "Old\nsongs" && Known(s) && vm.Lines[0].Text == "Old" && store.LoadOriginal(s) is null);
                look.Answer = new(LyricsOutcome.NotFound);
                await Press(vm.EditCommand);
                await Press(vm.EditLookUpCommand);
                t.True($"file {name}: nothing found changes nothing", Inside(s)!.StartsWith("Old") && vm.EditLines[0].Text == "Old" && vm.EditNote == "LRCLIB has no lyrics for this song.");
                await Press(vm.CancelEditCommand);
                await InEdit(vm.EditRemoveCommand);
                t.True($"file {name}: its own can be removed", Inside(s) is null && Known(s) && !vm.HasLines && vm.CanLookUp);

                // A .lrc file beside it: corrections go into the song, the .lrc stays.
                var lrc = Path.ChangeExtension(s.Path, ".lrc");
                File.WriteAllText(lrc, "[00:01.00]beside\n[00:02.00]it");
                await Show(s);
                await Press(vm.EditCommand);
                t.True($"file {name}: a .lrc can be edited, not removed", vm.Source == "From the .lrc file" && !vm.CanEditRemove);
                vm.EditLines[1].Text = "me";
                await Press(vm.SaveEditCommand);
                await Show(s);
                t.True($"file {name}: that goes into the song, the .lrc stays as it was", Inside(s)?.ReplaceLineEndings("\n") == "beside\nme" && vm.Lines[1].Text == "me" && vm.IsTimed && vm.Source == "Edited by you" && File.ReadAllText(lrc).EndsWith("it"));
                await InEdit(vm.EditRemoveCommand);
                t.True($"file {name}: Remove brings the .lrc's back", Inside(s) is null && vm.Lines[1].Text == "it" && vm.Source == "From the .lrc file");
                File.Delete(lrc);
            }

            // The playing song: its file is open, as the player holds it.
            var playing = Add("playing.mp3");
            look.Answer = new(LyricsOutcome.Found, timed, true);
            using (new FileStream(playing.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                await Show(playing);
                await Press(vm.LookUpCommand);
                t.True("playing: shown at once, no complaint, the file waits", vm.IsTimed && vm.Message is null && Inside(playing) is null && files.PendingFileCount == 1);
                vm.EditCommand.Execute(null);
                vm.EditLines[0].Text = "while playing";
                await Press(vm.SaveEditCommand);
                await Show(playing);
                t.True("playing: an edit too, and it is what is shown meanwhile", !vm.IsEditing && vm.Lines[0].Text == "while playing" && vm.IsTimed && files.PendingFileCount == 1 && Inside(playing) is null);
            }
            files.RetryPendingWrites();
            t.True("playing: written once the next song plays", Inside(playing)!.StartsWith("while playing") && Known(playing) && files.PendingFileCount == 0);
            using (new FileStream(playing.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                await InEdit(vm.EditRemoveCommand);
                t.True("playing: Remove shows at once", !vm.HasLines && Inside(playing) is not null);
            }
            files.RetryPendingWrites();
            t.True("playing: and is done afterwards", Inside(playing) is null && Known(playing));

            // Looked up before DockHouse wrote into files.
            var earlier = Add("earlier.mp3");
            store.Save(earlier, timed);
            await Show(earlier);
            t.True("earlier look-ups go into the file when the song is shown", Inside(earlier)!.StartsWith("one") && Known(earlier) && vm.IsTimed);

            var locked = Add("locked.mp3");
            await files.ChangeLyricsAsync(locked.Id, _ => "Old", null);
            File.SetAttributes(locked.Path, FileAttributes.ReadOnly);
            try
            {
                await Show(locked);
                await InEdit(vm.EditLookUpCommand);
                t.True("read-only: the old ones stay, and it says so", vm.IsEditing && vm.Lines.Single().Text == "Old" && vm.EditNote!.Contains("couldn't be saved") && Inside(locked) == "Old" && store.Load(locked) is null);
                await Press(vm.CancelEditCommand);
                vm.EditCommand.Execute(null);
                vm.EditLines[0].Text = "New";
                await Press(vm.SaveEditCommand);
                t.True("read-only: an edit stays open, nothing lost", vm.IsEditing && vm.EditLines[0].Text == "New" && vm.EditNote!.Contains("read-only"));
                vm.CancelEditCommand.Execute(null);
            }
            finally { File.SetAttributes(locked.Path, FileAttributes.Normal); }
            t.True("no copies are left behind", Directory.GetFiles(folder, "*tmp*", SearchOption.AllDirectories).Length == 0);

            var practice = Add("practice.mp3");
            var bytes = File.ReadAllBytes(practice.Path);
            await TagEditor.LibraryOnly(library).ChangeLyricsAsync(practice.Id, _ => "x", "x");
            t.True("practice mode never touches a file", File.ReadAllBytes(practice.Path).AsSpan().SequenceEqual(bytes));
        }
        finally { Directory.Delete(folder, true); }
    }
}

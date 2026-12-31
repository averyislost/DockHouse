using DockHouse.Core.Formats;
using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;
using DockHouse.Presentation.Services;
using DockHouse.Presentation.Sync;
using DockHouse.Presentation.ViewModels;
using static DockHouse.SelfTest.IpodSyncRunnerTests;
using static DockHouse.SelfTest.LibraryViewsTests;

namespace DockHouse.SelfTest;

/// <summary>"Song" by "Ann feat. Bob" → "Song ft. Bob" by "Ann": the rule, Library Checkup, the Edit menu's setting and the iPod's own option.</summary>
public static class FeaturedArtistsTests
{
    public static void Run(Check t, string dir)
    {
        Console.WriteLine("featured artists:");
        Rule(t);
        WholeAlbums(t);
        Checkup(t);
        InTheApp(t);
        RealFile(t);
        OnTheIpod(t, dir);
        UnderAlbumArtist(t, dir);
        Page(t, dir).GetAwaiter().GetResult();
    }

    private static void Rule(Check t)
    {
        void Is(string title, string artist, string? becomes) =>
            t.Equal($"rule: {title} / {artist}", becomes, FeaturedArtists.Move(title, artist) is { } m ? $"{m.Title} / {m.Artist}" : null);
        Is("Song", "Ann feat. Bob", "Song ft. Bob / Ann");
        Is("Song", "Ann ft Bob", "Song ft. Bob / Ann");
        Is("Song", "Ann FEATURING Bob & Cy", "Song ft. Bob & Cy / Ann");
        Is("Song", "Ann ft.Bob", "Song ft. Bob / Ann");
        Is("Song", "Ann (feat. Bob)", "Song ft. Bob / Ann");
        Is("Song", "Ann [Feat. Bob (of Cy)]", "Song ft. Bob (of Cy) / Ann");
        Is("Song", "Ann (feat. Bob) & Dee", "Song ft. Bob / Ann & Dee");
        Is("Song", "Ann, feat. Bob", "Song ft. Bob / Ann");
        Is("Song (Remix)", "Ann feat. Bob", "Song (Remix) ft. Bob / Ann");
        Is("Song", "EPonym & Esta feat. Bob", "Song ft. Bob / EPonym & Esta");
        // The name says it already.
        Is("Song (feat. Bob)", "Ann feat. Bob", "Song (feat. Bob) / Ann");
        Is("Song ft. Bob and Cy", "Ann feat. BOB & Cy", "Song ft. Bob and Cy / Ann");
        Is("Song (feat. Cy)", "Ann feat. Bob", "Song (feat. Cy) ft. Bob / Ann");
        Is("Already Gone", "Ann feat. Al", "Already Gone ft. Al / Ann");
        // Nobody to move.
        foreach (var artist in new[] { "Ann", "Hootie & the Blowfish", "Drake; Future", "DJ Smokey, Mr. Sisco", "Little Feat", "Little Feat & Friends", "Daft Punk", "Defeat the Low", "Feat. Bob", "Ann feat.", "" })
            Is("Song", artist, null);
        Is("Song", "Little Feat feat. Bonnie Raitt", "Song ft. Bonnie Raitt / Little Feat");
        Is("Song ft. Bob", "Ann", null);
        Is("", "Ann feat. Bob", null);
        t.True("rule: done twice changes nothing more", FeaturedArtists.Move("Song ft. Bob", "Ann") is null);
    }

    private static Track Of(long id, string title, string artist, string albumArtist = "", string album = "Album")
    {
        var s = Song(id, artist, album, (int)id, title);
        s.AlbumArtist = albumArtist;
        return s;
    }

    private static string Text(IReadOnlyDictionary<long, TagEdit> edits) =>
        string.Join(" | ", edits.OrderBy(e => e.Key).Select(e => $"{e.Key}: {e.Value.Title ?? "-"} / {e.Value.Artist ?? "-"} / {e.Value.AlbumArtist ?? "-"}"));

    private static void WholeAlbums(Check t)
    {
        string Edits(params Track[] songs) => Text(FeaturedArtists.Edits(songs, songs));
        t.Equal("edits: only songs with a guest", "2: Two ft. Bob / Ann / -", Edits(Of(1, "One", "Ann"), Of(2, "Two", "Ann feat. Bob", "Ann")));
        t.Equal("edits: an album artist with the guest too", "1: One ft. Bob / Ann / Ann | 2: Two ft. Bob / Ann / Ann",
            Edits(Of(1, "One", "Ann feat. Bob", "Ann feat. Bob"), Of(2, "Two", "Ann feat. Bob", "Ann feat. Bob")));
        t.Equal("edits: … stays when a song would lose the guest, for the whole album", "1: One ft. Bob / Ann / -",
            Edits(Of(1, "One", "Ann feat. Bob", "Ann feat. Bob"), Of(2, "Two", "Ann", "Ann feat. Bob")));
        Track[] two = [Of(1, "One", "Ann feat. Bob", "Ann feat. Bob"), Of(2, "Two", "Ann feat. Bob", "Ann feat. Bob")];
        t.Equal("edits: … and when only some of the album is chosen, so it isn't split", "1: One ft. Bob / Ann / -", Text(FeaturedArtists.Edits([two[0]], two)));
        var sorted = Of(1, "One", "The Anns feat. Bob");
        sorted.SortArtist = "Anns, The feat. Bob";
        t.Equal("edits: the sort name goes along", "Anns, The", FeaturedArtists.Edits([sorted], [sorted]).GetValueOrDefault(1)?.SortArtist);
        var book = Of(1, "One", "Ann feat. Bob");
        book.KindChoice = MediaKind.Audiobook;
        t.Equal("edits: music only", "", Edits(book));
    }

    private static void Checkup(Check t)
    {
        var found = LibraryCheckup.GuestsInArtists(LibraryQuery.Albums([Of(1, "One", "Ann"), Of(2, "Two", "Ann feat. Bob")]));
        t.Equal("checkup: says what a song becomes", "Two: Becomes “Two ft. Bob” by Ann", string.Join(" | ", found.Select(f => $"{f.Title}: {f.Note}")));
    }

    private static void Until(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++) Thread.Sleep(10);
    }

    private static void InTheApp(Check t)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "dockhouse-guests-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var store = new SettingsStore(folder);
            var library = new MusicLibrary(null);
            var ui = new FakeUi { ConfirmAnswer = false };
            var written = new List<string>();
            var editor = new TagEditor(library, x => { lock (written) written.Add($"{x.Title} / {x.Artist}"); });
            var vm = new MainViewModel(library, new LibraryScanner(library), editor, new FakePlayer(), ui, store.Load(), store) { GuestDelay = TimeSpan.FromMilliseconds(30) };
            string Songs() => string.Join(" | ", library.Snapshot().OrderBy(s => s.TrackNumber).Select(s => $"{s.Title} / {s.Artist}"));

            t.True("setting: off at first", !vm.MovesFeaturedArtists);
            library.AddOrUpdateFromScan([Of(1, "One", "Ann feat. Bob")]);
            Thread.Sleep(150);
            t.Equal("setting: off, added songs stay as they are", "One / Ann feat. Bob", Songs());

            vm.ToggleMoveFeaturedArtistsCommand.Execute(null);
            t.True("setting: turning it on warns about the music files", !vm.MovesFeaturedArtists && ui.Confirms.Count == 1 && ui.Confirms[0].Message.StartsWith("This changes your music files."));
            ui.ConfirmAnswer = true;
            vm.ToggleMoveFeaturedArtistsCommand.Execute(null);
            Thread.Sleep(150);
            t.True("setting: on after a yes, saved, and nothing already there changes", vm.MovesFeaturedArtists && store.Load().MoveFeaturedArtists && Songs() == "One / Ann feat. Bob" && written.Count == 0);

            vm.IsScanning = true;
            library.AddOrUpdateFromScan([Of(2, "Two", "Ann feat. Cy"), Of(3, "Three", "Ann")]);
            Thread.Sleep(150);
            t.Equal("setting: waits for the scan", 0, written.Count);
            vm.IsScanning = false;
            Until(() => written.Count > 0 && vm.GuestWork.IsCompleted);
            t.Equal("setting: only the added song changes, in its file too", "One / Ann feat. Bob | Two ft. Cy / Ann | Three / Ann + Two ft. Cy / Ann", Songs() + " + " + string.Join(" | ", written));
            t.Equal("setting: Undo names it", "Move Featured Artists", editor.UndoDescription);
            editor.Undo();
            Thread.Sleep(150);
            t.Equal("setting: … and it isn't done again after Undo", "One / Ann feat. Bob | Two / Ann feat. Cy | Three / Ann", Songs());

            var asked = ui.Confirms.Count;
            vm.ToggleMoveFeaturedArtistsCommand.Execute(null);
            t.True("setting: turning it off asks nothing", !vm.MovesFeaturedArtists && ui.Confirms.Count == asked);

            // Library Checkup.
            written.Clear();
            void InCheckup(Action<LibraryCheckupViewModel> act)
            {
                ui.OnLibraryCheckup = c =>
                {
                    c.SelectedCheck = c.Checks.Single(x => x.Kind == CheckupKind.FeaturedArtists);
                    Until(() => !c.IsChecking && c.Rows.Count > 0);
                    act(c);
                    Until(() => c.Work.IsCompleted);
                };
                vm.LibraryCheckupCommand.Execute(null);
            }
            InCheckup(c => t.True("checkup: a section with its own button", c.Rows.Count == 2 && c.ShowsMoveGuests && c.MoveGuestsText.StartsWith("Move All") && c.MoveGuestsCommand.CanExecute(null), $"{c.Rows.Count}"));
            ui.ConfirmAnswer = false;
            InCheckup(c => c.MoveGuestsCommand.Execute(null));
            t.True("checkup: warns about the files; Cancel changes nothing", ui.Confirms[^1].Message.StartsWith("This changes the music files of 2 songs.") && written.Count == 0, ui.Confirms[^1].Message);
            ui.ConfirmAnswer = true;
            InCheckup(c =>
            {
                if (c.Rows.Count == 0) return;
                c.Select([c.Rows.First(r => r.Title == "Two")]);
                t.True("checkup: the button is for the chosen one", c.MoveGuestsText.StartsWith("Move Selected"));
                c.IgnoreCommand.Execute(null);
                Until(() => c.LastRefresh.IsCompleted);
                c.Select([]);
                c.MoveGuestsCommand.Execute(null);
            });
            t.Equal("checkup: Move All leaves the ignored one", "One ft. Bob / Ann | Two / Ann feat. Cy | Three / Ann", Songs());
            vm.Dispose();
        }
        finally { Remove(folder); }
    }

    private static void RealFile(Check t)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "dockhouse-guests-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var path = Path.Combine(folder, "one.mp3");
            WriteMp3(path, 1);
            var start = Of(1, "One", "Ann feat. Bob");
            start.Path = path;
            TagWriter.Write(start);
            using var library = new MusicLibrary(null);
            library.AddOrUpdateFromScan([TagReader.Read(path)]);
            var editor = new TagEditor(library);
            string InFile() => TagReader.Read(path) is var x ? $"{x.Title} / {x.Artist}" : "";
            t.Equal("file: before", "One / Ann feat. Bob", InFile());
            editor.ApplyEachAsync(FeaturedArtists.Edits(library.Snapshot(), library.Snapshot()), "Move").GetAwaiter().GetResult();
            t.Equal("file: changed", "One ft. Bob / Ann", InFile());
            editor.Undo();
            t.Equal("file: Undo puts it back", "One / Ann feat. Bob", InFile());
        }
        finally { Remove(folder); }
    }

    private static void Remove(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
    }

    /// <summary>"Drake; Future" on Drake's album goes under Drake on the iPod, whose Artists menu would list it apart (averyislost, Dec 31 2026).</summary>
    private static void UnderAlbumArtist(Check t, string dir)
    {
        foreach (var (artist, album, expected) in new[]
        {
            ("Drake; Future", "Drake", "Drake"), ("Drake, Future", "Drake", "Drake"), ("Drake & Future", "Drake", "Drake"), ("Drake/Future", "Drake", "Drake"),
            ("Drake feat. Future", "Drake", "Drake"), ("Drake (feat. Future)", "Drake", "Drake"), ("Drake x Future", "Drake", "Drake"), ("Future; Drake", "Drake", "Drake"),
            ("Future ft. Drake", "Drake", "Drake"), ("21 Savage; Drake; Future", "Drake", "Drake"), ("DRAKE; Future", "Drake", "Drake"),
            ("Tyler, The Creator; Frank Ocean", "Tyler, The Creator", "Tyler, The Creator"), ("Drake; 21 Savage; Travis Scott", "Drake; 21 Savage", "Drake; 21 Savage"),
            ("Drake", "Drake", "Drake"), ("drake", "Drake", "drake"), ("Future", "Drake", "Future"), ("Drake; Future", "", "Drake; Future"), ("Drake; Future", "Various Artists", "Drake; Future"),
            ("Drakeo; Future", "Drake", "Drakeo; Future"), ("Nick Drake", "Drake", "Nick Drake"), ("Drake Bell", "Drake", "Drake Bell"), ("Little Feat", "Little", "Little Feat"),
            ("Simon & Garfunkel", "Simon & Garfunkel", "Simon & Garfunkel"), ("Malcolm X", "Malcolm", "Malcolm X"), ("", "Drake", ""),
        })
            t.Equal($"under the album artist: \"{artist}\" on an album by \"{album}\"", expected, FeaturedArtists.UnderAlbumArtist(artist, album));

        using var r = MakeRig(dir, [1, 2], 2, withPlayCounts: false);
        var song = r.Songs[200];
        r.Library.Update([song.Id], x => (x.Title, x.Artist, x.AlbumArtist, x.Album, x.SortArtist) = ("Two", "Ann; Bob", "Ann", "Hers", "Ann; Bob"));
        var files = TreeHash(r.Scenario.Folder);
        var input = Input(r, noRecord: true);
        var plan = IpodSyncPlanner.Plan(input);
        t.True("under the album artist: synced", r.Runner.Run(r.Root, plan, input).Synced);
        var sent = IpodSnapshot.Read(r.Root).Database.Tracks.Single(x => x.Album == "Hers");
        t.Equal("under the album artist: what the iPod got, sort tag too", "Two / Ann / Ann / Ann", $"{sent.Title} / {sent.Artist} / {sent.AlbumArtist} / {sent.Strings.GetValueOrDefault(MhodType.SortArtist)}");
        t.True("under the album artist: the library and files keep the name", r.Library.Get(song.Id)!.Artist == "Ann; Bob" && TreeHash(r.Scenario.Folder) == files);
        plan = IpodSyncPlanner.Plan(Input(r));
        t.True("under the album artist: synced again, nothing to do", plan is { Add.Count: 0, Update.Count: 0, Remove.Count: 0 });
        plan = IpodSyncPlanner.Plan(Input(r, noRecord: true));
        t.True("under the album artist: known again without the notes, and nothing to change", plan is { Add.Count: 0, Update.Count: 0 }, $"{plan.Add.Count} {plan.Update.Count}");

        IpodTrack OnIpod(string artist, ulong id) => new()
        {
            Strings = new Dictionary<int, string> { [MhodType.Title] = "Two", [MhodType.Artist] = artist, [MhodType.Album] = "Hers" },
            LengthMs = (uint)song.DurationMs, DbTrackId = id,
        };
        // As an earlier version sent it: put right by one update.
        var had = OnIpod("Ann; Bob", 77);
        var now = OnIpod("Ann", 78);
        var library = new[] { r.Library.Get(song.Id)! };
        t.True("under the album artist: the older form matches and differs", IpodMatcher.Match(library, [had]).Linked.Count == 1
            && IpodSyncPlanner.DifferencesOnIpod(library[0], had).Any(d => d is ("artist", "Ann", "Ann; Bob")));
        t.True("under the album artist: with both forms there, the library's own name wins", IpodMatcher.Match(library, [now, had]) is { Linked: [{ Ipod.DbTrackId: 77 }], NotInLibrary.Count: 1, Ambiguous.Count: 0 });
    }

    private static void OnTheIpod(Check t, string dir)
    {
        t.Equal("ipod: a song matches in both forms", IpodSongFacts.MatchKey("Song", "Ann feat. Bob", "A"), IpodSongFacts.MatchKey("Song ft. Bob", "Ann", "A"));

        using var r = MakeRig(dir, [1, 2], 2, withPlayCounts: false);
        var guest = r.Songs[200];
        r.Library.Update([guest.Id], x => (x.Title, x.Artist, x.AlbumArtist, x.Album) = ("Two", "Ann feat. Bob", "Ann feat. Bob", "Hers"));
        var files = TreeHash(r.Scenario.Folder);
        var (on, off) = (new IpodSelection { GuestsInTitles = true }, new IpodSelection());
        var formatKeys = new HashSet<string>();
        (IpodSyncPlan Plan, IpodSyncResult Result) Sync(IpodSelection sel, bool noRecord = false)
        {
            var input = Input(r, noRecord: noRecord) with { Selection = sel, FormatFor = x => { lock (formatKeys) formatKeys.Add(x.AlbumKey); return FormatInfo.PlanForIpod(x); } };
            var plan = IpodSyncPlanner.Plan(input);
            return (plan, r.Runner.Run(r.Root, plan, input));
        }
        string Shown() => string.Join(" | ", IpodSnapshot.Read(r.Root).Database.Tracks.Where(x => x.Album == "Hers").Select(x => $"{x.Title} / {x.Artist} / {x.AlbumArtist}"));
        static string Counts(IpodSyncPlan p) => $"{p.Add.Count} added, {p.Update.Count} updated, {p.Remove.Count} removed, {p.Replacements.Count()} replaced, {p.Review.Count} to review";
        var none = "0 added, 0 updated, 0 removed, 0 replaced, 0 to review";

        var (plan, first) = Sync(off);
        t.Equal("ipod: off, sent as it is", "Two / Ann feat. Bob / Ann feat. Bob", Shown());
        t.True("ipod: … synced", first.Synced && plan.Add.Count == 2, first.Message);
        var review = plan.Review.Count;
        none = none.Replace("0 to review", $"{review} to review");

        (plan, first) = Sync(on);
        t.Equal("ipod: turned on, only that song is updated", none.Replace("0 updated", "1 updated"), Counts(plan));
        t.Equal("ipod: … and is under its main artist", "Two ft. Bob / Ann / Ann", Shown());
        t.True("ipod: … remembered for this iPod", r.Records.Load(Identity) is { Selection.GuestsInTitles: true });
        t.Equal("ipod: synced again, nothing to do", none, Counts(IpodSyncPlanner.Plan(Input(r))));
        t.True("ipod: the library stays as it is", r.Library.Get(guest.Id) is { Title: "Two", Artist: "Ann feat. Bob", AlbumArtist: "Ann feat. Bob" });
        t.True("ipod: … and so do the music files", TreeHash(r.Scenario.Folder) == files);
        t.True("ipod: an album's own format still finds the album", formatKeys.Contains(guest.AlbumKey) && !formatKeys.Contains("ann\u001fhers"), string.Join(", ", formatKeys));

        foreach (var (sel, name) in new[] { (on, "on"), (off, "off") })
            t.True($"ipod: known again without its notes ({name})", IpodSyncPlanner.Plan(Input(r, noRecord: true) with { Selection = sel }) is var p && p.Add.Count == 0, Counts(p));

        // The library cleaned up as well: the iPod has it like that already.
        r.Library.Update([guest.Id], x => FeaturedArtists.Edits([x], [x]).GetValueOrDefault(x.Id)?.ApplyTo(x));
        t.Equal("ipod: the library cleaned up too, nothing to send", none, Counts(IpodSyncPlanner.Plan(Input(r) with { Selection = on })));
        r.Library.Update([guest.Id], x => (x.Title, x.Artist, x.AlbumArtist) = ("Two", "Ann feat. Bob", "Ann feat. Bob"));
        Sync(off);
        t.Equal("ipod: turned off, it is as the library again", "Two / Ann feat. Bob / Ann feat. Bob", Shown());
    }

    private static async Task Page(Check t, string dir)
    {
        using var r = MakeRig(dir, [1, 2], 1, withPlayCounts: false);
        r.Library.Update([r.Songs[200].Id], x => (x.Title, x.Artist) = ("Two", "Ann feat. Bob"));
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        using (var page = TestPage.For(r, access, new PlanSpy()))
        {
            await TestPage.LoadAsync(page);
            t.True("page: off at first", !page.MovesGuests && page.Plan!.Add.Single().Song.Artist == "Ann feat. Bob");
            page.MovesGuests = true;
            await page.WhenIdleAsync();
            t.True("page: the preview shows the new name", page.Plan!.Add.Single().Song is { DisplayTitle: "Two ft. Bob", Artist: "Ann" });
            t.True("page: saved for this iPod", r.Records.Load(Identity) is { Selection.GuestsInTitles: true });
        }
        using var second = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(second);
        t.True("page: still on when opened again", second.MovesGuests);
    }
}

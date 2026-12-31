using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;
using DockHouse.Presentation.Sync;
using static DockHouse.SelfTest.IpodSyncRunnerTests;

namespace DockHouse.SelfTest;

/// <summary>Playlists the iPod keeps in files of its own (On-The-Go, saved Genius), and plays on it that can't be read. The expected bytes are
/// iOpenPod's (tests/tools/make_ipod_playlist_file_fixtures.py).</summary>
public static class IpodPlaylistFilesTests
{
    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("Playlists made on the iPod, and plays that can't be read:");
        var made = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "ipod-playlist-files.json")))!;
        LikeIOpenPod(t, dir, made);
        Damaged(t);
        OnTheGoSync(t, dir);
        NamesTaken(t, dir);
        GeniusSync(t, dir);
        await DamagedPlays(t, dir);
        await WaitingOnThePage(t, dir);
    }

    private static byte[] Bytes(JsonNode? node) => Convert.FromBase64String(node!.GetValue<string>());

    private static void LikeIOpenPod(Check t, string dir, JsonNode made)
    {
        void All(string name, JsonArray cases, Func<JsonNode, string?> wrong)
        {
            var problems = new List<string>();
            for (var i = 0; i < cases.Count; i++)
            {
                string? problem;
                try { problem = wrong(cases[i]!); }
                catch (Exception e) { problem = e.GetType().Name + " " + e.Message; }
                if (problem is not null) problems.Add($"{i}: {problem}");
            }
            t.True($"{name}: {cases.Count} cases are byte for byte iOpenPod's", cases.Count > 0 && problems.Count == 0, string.Join(" | ", problems.Take(6)));
        }
        string? Same(byte[]? got, byte[]? expected) => got is null || expected is null ? got is null && expected is null ? null : $"gone here: {got is null}, there: {expected is null}"
            : got.AsSpan().SequenceEqual(expected) ? null : $"{got.Length} bytes, {expected.Length} expected, different at {string.Join(",", Enumerable.Range(0, Math.Min(got.Length, expected.Length)).Where(i => got[i] != expected[i] && i is < 0x58 or > 0x6b).Take(8))}";

        List<ulong> Ids(JsonNode? list) => list!.AsArray().Select(i => ulong.Parse(i!.ToString())).ToList();
        All("On-The-Go files that stay", made["positions"]!.AsArray(), c => Same(IpodPlaylistFiles.FollowPlaces(Bytes(c["data"]), Ids(c["before"]), Ids(c["after"])), Bytes(c["result"])));
        All("saved Genius playlists", made["genius"]!.AsArray(), c => Same(GeniusPlaylistFile.Follow(Bytes(c["data"]), Ids(c["before"]), Ids(c["after"])), c["result"] is null ? null : Bytes(c["result"])));

        var guid = Hash58.ParseGuid("0123456789abcdef");
        string? Saved(byte[] start, JsonNode? files, JsonNode? remove, bool create, byte[] expected)
        {
            var root = MakeIpod(Hash58.Sign(start, guid));
            try
            {
                foreach (var (name, data) in files?.AsObject() ?? []) File.WriteAllBytes(InITunes(root, name), Bytes(data));
                var result = IpodLibrarySave.Open(root).Save(new IpodChangeSet
                {
                    Remove = remove!.AsArray().Select(i => (uint)i!.GetValue<int>()).ToList(), Playlists = create ? [new CreateIpodPlaylist("new", "Made at home", [2, 6], [])] : [],
                }, guid);
                if (Same(File.ReadAllBytes(InITunes(root, "iTunesDB")), expected) is { } different) return different;
                if (create && ITunesDbReader.Read(expected).Playlists.First(p => p.Name == "Made at home").PlaylistId != result.CreatedPlaylists.Values.Single()) return "another playlist's id";
                foreach (var (name, data) in files?.AsObject() ?? [])
                    if (File.Exists(InITunes(root, name)) || !File.ReadAllBytes(InITunes(root, name + ".bak")).AsSpan().SequenceEqual(Bytes(data))) return name + " isn't kept as .bak only";
                return null;
            }
            finally { Directory.Delete(root, true); }
        }
        All("saves with On-The-Go playlists", made["saves"]!.AsArray(), c => Saved(File.ReadAllBytes(Path.Combine(dir, c["start"]!.GetValue<string>())), c["files"], c["remove"],
            c["create"]!.GetValue<bool>(), IpodModelWriteTests.Unpack(c["result"]!.GetValue<string>())));
        foreach (var row in made["rows"]!.AsArray())
            All("Genius playlists in the song list", row!["cases"]!.AsArray(), c => Saved(IpodModelWriteTests.Unpack(row["start"]!.GetValue<string>()), null, c["remove"], false,
                Hash58.Sign(IpodModelWriteTests.Unpack(c["result"]!.GetValue<string>()), guid)));      // iOpenPod leaves a list it changed nothing in unsigned
    }

    private static string MakeIpod(byte[] database)
    {
        var root = Path.Combine(Path.GetTempPath(), "dockhouse-lists-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes"));
        File.WriteAllBytes(InITunes(root, "iTunesDB"), database);
        return root;
    }

    private static string InITunes(string root, string name) => Path.Combine(root, "iPod_Control", "iTunes", name);

    internal static byte[] OnTheGo(params int[] places)
    {
        var data = new byte[20 + places.Length * 4];
        "mhpo"u8.CopyTo(data);
        foreach (var (at, value) in new[] { (4, 20), (8, 4), (12, places.Length) }.Concat(places.Select((p, i) => (20 + i * 4, p)))) BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);
        return data;
    }

    internal static byte[] Genius(IReadOnlyList<ulong> songs, params int[] places) => Encoding.UTF8.GetBytes($"""
        <?xml version="1.0" encoding="UTF-8"?>
        <plist version="1.0"><dict>
        <key>version</key><integer>0</integer><key>name</key><string>Made up</string><key>savedIndex</key><integer>1</integer><key>DBTimestampMacOSDate</key><integer>5</integer>
        <key>seedTrackPersistentID</key><integer>{songs[places[0]]}</integer>
        <key>trackMasterIndexes</key><array>{string.Concat(places.Select(p => $"<integer>{p}</integer>"))}</array>
        <key>trackPersistentIDs</key><array>{string.Concat(places.Select(p => $"<integer>{songs[p]}</integer>"))}</array>
        </dict></plist>
        """);

    /// <summary>Files that can't be read, or are cut short anywhere, are refused as such: never another kind of error, never read wrong.</summary>
    private static void Damaged(Check t)
    {
        ulong[] before = [11, 12, 13, 14, 15], after = [15, 13, 11];
        var genius = Genius(before, 0, 2, 4);
        var binary = DockHouse.IPod.Nano.BinaryPlist.Write(new DockHouse.IPod.Nano.BinaryPlist.Dict
        {
            new("version", (Int128)0), new("name", "Größe"), new("savedIndex", (Int128)1), new("DBTimestampMacOSDate", (Int128)5), new("seedTrackPersistentID", (Int128)11),
            new("trackMasterIndexes", new List<object> { (Int128)0, (Int128)2 }), new("trackPersistentIDs", new List<object> { (Int128)11, (Int128)13 }),
        });
        var wrong = new List<string>();
        void Try(string what, Func<byte[], byte[]?> follow, byte[] whole, bool cutsMustFail)
        {
            for (var n = 1; n < whole.Length; n++)
            {
                var broken = (byte[])whole.Clone();
                broken[n] ^= 0x55;
                foreach (var (data, cut) in new[] { (whole[..n], true), (broken, false) })
                    try { if (follow(data) is not null && cut && cutsMustFail) wrong.Add($"{what} cut at {n} was read"); }
                    catch (InvalidDataException) { }
                    catch (Exception e) { wrong.Add($"{what} at {n}: {e.GetType().Name}"); }
            }
        }
        Try("binary", d => GeniusPlaylistFile.Follow(d, before, after), binary, true);
        Try("xml", d => GeniusPlaylistFile.Follow(d, before, after), genius[..^10], false);
        Try("on-the-go", d => IpodPlaylistFiles.FollowPlaces(d, before, after), OnTheGo(1, 2, 3), true);
        t.True("damaged playlist files are recognised as damaged", wrong.Count == 0, string.Join(" | ", wrong.Take(5)));

        var files = new IpodPlaylistFiles { Files = [("GeniusPlaylist_1.plist", genius), ("GeniusPlaylist_2.plist", [1, 2]), ("On-The-Go odd", [3]), ("OTGPlaylistInfo_3", OnTheGo(4))] };
        var same = files.Follow(before, [.. before, 99], before, [.. before, 99]);
        t.True("new songs at the end move nothing: every file stays, known or not", same is { Writes.Count: 0, Removals.Count: 0, SetAside.Count: 0 });
        var moved = files.Follow(before, after, before, after);
        t.True("songs moved: what can be followed is, the rest is set aside", moved.Writes.Select(w => w.Name).SequenceEqual(["GeniusPlaylist_1.plist", "OTGPlaylistInfo_3"])
            && moved.SetAside.SequenceEqual(["GeniusPlaylist_2.plist", "On-The-Go odd"]) && moved.Removals.Count == 0);
    }

    private static IpodSyncResult Sync(Rig r, bool dropPlays = false)
    {
        var input = Input(r) with { DropPlays = dropPlays };
        return r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
    }

    private static List<ulong> SongsOf(ITunesDatabase db, string name) => db.Playlists.First(p => p.Name == name).Items
        .Select(i => db.Tracks.Single(s => s.TrackId == i.TrackId).DbTrackId).ToList();

    private static void OnTheGoSync(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 2);
        t.True("on-the-go: a first sync works", Sync(r) is { Synced: true, Added: 2 } && Sync(r).Synced);      // the second one: plays brought over change the smart playlists
        var songs = IpodSnapshot.Read(r.Root).Database.Tracks.Select(s => s.DbTrackId).ToList();
        File.WriteAllBytes(InITunes(r.Root, "OTGPlaylistInfo"), OnTheGo(5, 0, 5, 3));
        File.WriteAllBytes(InITunes(r.Root, "OTGPlaylistInfo_1"), [1, 2, 3]);
        var snapshot = IpodSnapshot.Read(r.Root);
        t.True("on-the-go: nothing stands in the way of a sync, and the playlist is named", snapshot is { Blocker: null, DamagedOnTheGo: 1 } && snapshot.OnTheGo.SequenceEqual([("On-The-Go 1", 4)]), snapshot.Blocker);
        var plan = IpodSyncPlanner.Plan(Input(r));
        var section = IpodPreview.Sections(plan).SingleOrDefault(s => s.Kind == IpodPreviewKind.Playlists);
        t.True("on-the-go: the overview says what happens to them", !IpodPreview.IsEmpty(plan) && section is { Title: "Playlists: 1 to keep, 1 that can't be read" }
            && section.Lines.Any(l => l.Label == "Keep “On-The-Go 1” (4 songs)"), section?.Title);
        t.Equal("on-the-go: so does the next sync line", "Next sync: keep 1 On-The-Go playlist", IpodPreview.Summary(plan));

        // Song 6 (place 5) goes in the same sync, so everything after it moves.
        r.Library.Remove([r.Songs[1].Id]);
        var result = Sync(r);
        var after = IpodSnapshot.Read(r.Root);
        var left = new[] { 5, 0, 5, 3 }.Select(p => songs[p]).Where(id => after.Database.Tracks.Any(s => s.DbTrackId == id)).ToList();
        t.True("on-the-go: the sync works, with one line about the damaged one", result is { Synced: true, Removed: 1, Problems.Count: 1 }, result.Message + string.Join("|", result.Problems));
        t.True("on-the-go: it is an ordinary playlist with the right songs, without the one that went", left.Count == 3 && SongsOf(after.Database, "On-The-Go 1").SequenceEqual(left));
        t.True("on-the-go: the iPod's own files are only .bak copies now", !File.Exists(InITunes(r.Root, "OTGPlaylistInfo")) && File.Exists(InITunes(r.Root, "OTGPlaylistInfo.bak"))
            && !File.Exists(InITunes(r.Root, "OTGPlaylistInfo_1")) && File.Exists(InITunes(r.Root, "OTGPlaylistInfo_1.bak")));
        var next = IpodSyncPlanner.Plan(Input(r));
        var again = Sync(r);
        var last = IpodSnapshot.Read(r.Root).Database;
        t.True("on-the-go: the next sync has nothing to do, keeps it, and brings in nothing twice", next.OnTheGo.Count == 0 && IpodPreview.IsEmpty(next) && again is { Synced: true, Problems.Count: 0 }
            && last.Playlists.Count(p => p.Name!.StartsWith("On-The-Go", StringComparison.Ordinal)) == last.Playlists.Select(p => p.Dataset).Distinct().Count(d => d is 2 or 3), IpodPreview.Summary(next));

        // The iPod's own sign (the file without a number) is missing: these are old ones, not new playlists.
        File.WriteAllBytes(InITunes(r.Root, "OTGPlaylistInfo_2"), OnTheGo(1));
        t.True("on-the-go: numbered files alone aren't playlists to keep", IpodSnapshot.Read(r.Root) is { OnTheGo.Count: 0, Blocker: null } && Sync(r).Synced && File.Exists(InITunes(r.Root, "OTGPlaylistInfo_2")));
    }

    private static void NamesTaken(Check t, string dir)
    {
        var root = MakeIpod(File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb")));
        try
        {
            var guid = Hash58.ParseGuid("0123456789abcdef");
            for (var n = 1; n <= 2; n++)
            {
                File.WriteAllBytes(InITunes(root, "OTGPlaylistInfo"), OnTheGo(n));
                var saved = IpodLibrarySave.Open(root).Save(new IpodChangeSet(), guid);
                t.True($"on-the-go: playlist {n} made later gets the next free number", saved.OnTheGo.SequenceEqual([$"On-The-Go {n}"]), string.Join(",", saved.OnTheGo));
            }
            t.True("on-the-go: both are there", IpodSnapshot.Read(root).Database.Playlists.Select(p => p.Name).Where(n => n!.StartsWith("On-The-Go", StringComparison.Ordinal)).Distinct().Count() == 2);
            File.WriteAllBytes(InITunes(root, "OTGPlaylistInfo"), OnTheGo(0));
            var both = IpodLibrarySave.Open(root).Save(new IpodChangeSet { Playlists = [new CreateIpodPlaylist("new", "on-the-go 3", [2], [])] }, guid);
            t.True("on-the-go: a playlist sent in the same save keeps its name", both.OnTheGo.SequenceEqual(["On-The-Go 4"]), string.Join(",", both.OnTheGo));
        }
        finally { Directory.Delete(root, true); }
    }

    private static void GeniusSync(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 0);
        t.True("genius: a first sync works", Sync(r).Synced && Sync(r).Synced);
        var songs = IpodSnapshot.Read(r.Root).Database.Tracks.Select(s => s.DbTrackId).ToList();
        var file = Genius(songs, 0, 4, 7);
        File.WriteAllBytes(InITunes(r.Root, "GeniusPlaylist_1.plist"), file);
        File.WriteAllBytes(InITunes(r.Root, "GeniusPlaylist_2.plist"), [9, 9, 9]);
        t.True("genius: they don't stand in the way, and need no line", IpodSnapshot.Read(r.Root).Blocker is null && IpodPreview.IsEmpty(IpodSyncPlanner.Plan(Input(r))));
        t.True("genius: a sync that moves no song leaves both files alone", Sync(r) is { Synced: true, Problems.Count: 0 }
            && File.ReadAllBytes(InITunes(r.Root, "GeniusPlaylist_1.plist")).AsSpan().SequenceEqual(file) && File.Exists(InITunes(r.Root, "GeniusPlaylist_2.plist")));

        r.Library.Remove([r.Songs[1].Id]);
        var result = Sync(r);
        var now = IpodSnapshot.Read(r.Root).Database.Tracks.Select(s => s.DbTrackId).ToList();
        var text = File.ReadAllText(InITunes(r.Root, "GeniusPlaylist_1.plist"));
        var stay = new[] { 0, 4, 7 }.Select(p => songs[p]).Where(now.Contains).ToList();
        t.True("genius: after a song went, the file names the right songs at their new places", result is { Synced: true, Removed: 1 } && stay.Count >= 2
            && stay.All(id => text.Contains($"<integer>{id}</integer>") && text.Contains($"<integer>{now.IndexOf(id)}</integer>")), text);
        t.True("genius: one that can't be read is set aside and mentioned", result.Problems.Count == 1 && !File.Exists(InITunes(r.Root, "GeniusPlaylist_2.plist"))
            && File.Exists(InITunes(r.Root, "GeniusPlaylist_2.plist.bak")), string.Join("|", result.Problems));
    }

    private static async Task DamagedPlays(Check t, string dir)
    {
        foreach (var (what, files) in new (string, Dictionary<string, byte[]>)[]
        {
            ("a damaged Play Counts file", new() { ["Play Counts"] = File.ReadAllBytes(Path.Combine(dir, "play-counts.bin"))[..70] }),
            ("a Play Counts file that says nonsense", new() { ["Play Counts"] = [1, 2, 3] }),
            ("a file of another kind beside it", new() { ["Play Counts"] = File.ReadAllBytes(Path.Combine(dir, "play-counts.bin")), ["iTunesStats"] = [1, 2, 3, 4] }),
            ("only a file of another kind", new() { ["PlayCounts.old"] = [5] }),
        })
        {
            using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 1, withPlayCounts: false);
            foreach (var (name, data) in files) File.WriteAllBytes(InITunes(r.Root, name), data);
            var tree = TreeHash(r.Root);
            var refused = Sync(r);
            var expected = IpodSnapshot.Read(r.Root).Database.Tracks.Sum(s => (long)s.PlayCount);
            t.True($"{what}: a sync refuses, says how to go on and changes nothing", !refused.Synced && refused.Message.Contains("Sync without those plays") && TreeHash(r.Root) == tree, refused.Message);

            var spy = new PlanSpy();
            var ui = new FakeUi { ConfirmAnswer = false };
            using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy, ui: ui);
            await TestPage.LoadAsync(page);
            t.True($"{what}: the page explains it once, with the way on", page.PlaysNotice is not null && !page.CanSync && page.HasNotices && page.SyncWithoutPlaysCommand.CanExecute(null)
                && !page.Notices.Any(n => n.Contains("plays", StringComparison.Ordinal)), string.Join("|", page.Notices));
            page.SyncWithoutPlaysCommand.Execute(null);
            await page.WhenIdleAsync();
            t.True($"{what}: Cancel leaves it so", !page.CanSync && page.PlaysNotice is not null && ui.Confirms.Count == 1 && ui.Confirms[0].Message.Contains("will be lost"));
            ui.ConfirmAnswer = true;
            page.SyncWithoutPlaysCommand.Execute(null);
            await page.WhenIdleAsync();
            t.True($"{what}: after a yes it can sync, nothing changed yet", page.CanSync && page.PlaysNotice is null && page.Notices.Contains(IpodPageText.PlaysLeftOut) && spy.LastInput.DropPlays && TreeHash(r.Root) == tree,
                page.SyncOffReason);

            var result = Sync(r, dropPlays: true);
            t.True($"{what}: the sync finishes, keeps the files as .bak and in the backup", result is { Synced: true, Added: 1, Problems.Count: 0 } && files.All(f => !File.Exists(InITunes(r.Root, f.Key))
                && File.ReadAllBytes(InITunes(r.Root, f.Key + ".bak")).AsSpan().SequenceEqual(f.Value) && File.Exists(Path.Combine(result.BackupFolder!, "iPod_Control", "iTunes", f.Key))),
                result.Message + string.Join("|", result.Problems) + result.BackupFolder);
            t.True($"{what}: no play was made up, and the next sync is an ordinary one", IpodSnapshot.Read(r.Root) is { PlaysProblem: null, Blocker: null } s
                && s.Database.Tracks.Sum(x => (long)x.PlayCount) == expected && Sync(r).Synced);
        }

        // The choice is only about plays: it doesn't make a healthy file go unread.
        using var healthy = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 0);
        var plays = IpodSnapshot.Read(healthy.Root).Database.Tracks.Sum(s => (long)s.PlayCount);
        t.True("healthy plays are kept even with that choice", Sync(healthy, dropPlays: true).Synced && IpodSnapshot.Read(healthy.Root).Database.Tracks.Sum(s => (long)s.PlayCount) == plays && plays > 0);
    }

    private static async Task WaitingOnThePage(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 0);
        File.WriteAllBytes(InITunes(r.Root, "OTGPlaylistInfo"), OnTheGo(5, 0));
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("page: says that On-The-Go playlists become ordinary ones, and nothing stops the sync", page.CanSync && page.Notices.Contains(IpodPageText.OnTheGoWaiting(1)), page.SyncOffReason);
    }
}

using System.IO.Compression;
using System.Text.Json;
using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;
using DockHouse.IPod.Models;
using DockHouse.Presentation.Sync;
using static DockHouse.SelfTest.IpodSyncRunnerTests;

namespace DockHouse.SelfTest;

/// <summary>Set Up This iPod and Erase This iPod, on fake iPods in temp folders.</summary>
public static class IpodSetupTests
{
    private static readonly byte[] Guid8 = Convert.FromHexString(GuidHex);
    private static readonly IpodModelResult Classic = TestModels.Classic with { ConfirmedByIpod = true };
    private static IpodModelResult Model(string number) => IpodIdentifier.Identify(new IpodEvidence(number, null, null)) with { ConfirmedByIpod = true };

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("Setting up and erasing iPods (fake iPods):");
        SameAsIOpenPod(t);
        SetsUp(t, dir);
        SetUpRefusals(t, dir);
        ErasesMedia(t, dir);
        ErasesEverything(t, dir);
        NeverFollowsLinks(t, dir);
        Interrupted(t, dir);
        EraseRefusals(t, dir);
        Window(t);
        await SetUpPage(t, dir);
        await ErasePage(t, dir);
    }

    private static IpodSetup Setup(Rig r, IpodModelResult? model = null, IpodGuid? guid = null, IReadOnlyList<string>? usb = null, bool isIpod = true, bool noGuid = false) =>
        new(r.Records, _ => noGuid ? null : guid ?? new IpodGuid(GuidHex, "test", GuidCheck.Unchecked), _ => model ?? Classic, () => usb ?? [GuidHex.ToUpperInvariant()], _ => isIpod, r.BackupRoot);

    private static void SameAsIOpenPod(Check t)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "iPodEmpty.json")));
        var seen = 0;
        foreach (var generation in Enum.GetValues<IpodGeneration>())
        {
            var c = IpodModelCatalog.Capabilities(generation);
            if (!c!.Supported || c.UsesCompressedDatabase) continue;
            var key = $"{c.DatabaseVersion}|{c.Checksum.ToString().ToLowerInvariant()}|{c.Podcasts}";
            using var expected = new MemoryStream();
            using (var packed = new GZipStream(new MemoryStream(json.RootElement.GetProperty(key).GetProperty("data").GetBytesFromBase64()), CompressionMode.Decompress)) packed.CopyTo(expected);
            var ids = new Queue<ulong>([0x1122334455667788, 0x99AABBCCDDEEFF01, 0x0F1E2D3C4B5A6978]);
            var made = ITunesDbDocument.Empty("Größe iPod", c.DatabaseVersion, c.Podcasts, TimeSpan.Zero, ids.Dequeue).Write(c.Checksum == IpodChecksum.None ? null : Convert.FromHexString("0123456789abcdef"));
            t.True($"empty song list, {generation}: the same bytes as iOpenPod's", made.AsSpan().SequenceEqual(expected.ToArray()));
            seen++;
        }
        t.True("empty song list: every model that can be set up was compared", seen >= 14, seen.ToString());
        var here = ITunesDbDocument.Empty("x", 0x30, true, TimeSpan.FromHours(-8));
        t.True("empty song list: with the time zone, and its own ids each time", here.HeaderTimeZoneOffset == TimeSpan.FromHours(-8)
            && here.Root.U64(0x18) != ITunesDbDocument.Empty("x", 0x30, true, TimeSpan.Zero).Root.U64(0x18));
    }

    /// <summary>As after a restore: only what says which iPod it is.</summary>
    private static Rig Restored(string dir, int songs = 2)
    {
        var r = MakeRig(dir, Enumerable.Range(1, songs).ToList(), 0);
        Directory.Delete(Path.Combine(r.Root, "iPod_Control"), true);
        Directory.CreateDirectory(Path.Combine(r.Root, "iPod_Control", "Device"));
        return r;
    }

    private static void SetsUp(Check t, string dir)
    {
        foreach (var (name, model, signed) in new[] { ("classic", Classic, true), ("4th generation", Model("M9282"), false), ("video", Model("MA002"), false), ("3rd generation", Model("M8976"), false) })
        {
            using var r = Restored(dir);
            t.True($"set up, {name}: a model DockHouse knows", model.Kind == IpodModelKind.Recognised, model.Kind.ToString());
            // Notes from before the restore: their songs aren't on the iPod any more.
            r.Records.Save(Identity, new IpodDeviceRecord { Mode = IpodSyncMode.Selected, Selection = { Artists = ["Ann"] }, Songs = [new() { IpodPersistentId = 5, LibraryTrackId = r.Songs[1].Id }] });
            var setup = Setup(r, model);
            var look = setup.Look(r.Root);
            t.True($"set up, {name}: offered", look is { WhyNotSetUp: null, WhyNotErase: null, Identity: Identity }, look.WhyNotSetUp);
            var done = setup.SetUp(r.Root, Identity, " Möwe ", null);
            t.True($"set up, {name}: done", done is { Done: true, Problems.Count: 0 }, done.Message + string.Join("|", done.Problems));
            var bytes = File.ReadAllBytes(IpodSongList.PathOn(r.Root));
            var now = IpodSnapshot.Read(r.Root);
            t.True($"set up, {name}: an empty list with the name, signed only where needed", now.Database is { Tracks.Count: 0, Master.Name: "Möwe" } && now.Blocker is null
                && (signed ? Hash58.Verify(bytes, Guid8) : bytes[0x30] == 0));
            t.True($"set up, {name}: nothing else is left behind", Directory.GetFiles(r.Root, "*", SearchOption.AllDirectories).Length == 1 && !IpodTransaction.IsUnfinished(r.Root)
                && Directory.Exists(Path.Combine(r.Root, "iPod_Control", "Artwork")));
            var record = r.Records.Load(Identity)!;
            t.True($"set up, {name}: the notes forget the old songs and keep the choices", record.Songs.Count == 0 && record is { Mode: IpodSyncMode.Selected, Selection.Artists: ["Ann"] });

            var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked), _ => model, r.BackupRoot);
            var input = Input(r, noRecord: true);
            var synced = runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            var after = IpodSnapshot.Read(r.Root).Database;
            t.True($"set up, {name}: a sync then puts songs on it", synced.Synced && after.Tracks.Count == 2 && after.Tracks.All(s => File.Exists(IpodDevice.LocationToPath(r.Root, s.Location!))), synced.Message);
            t.True($"set up, {name}: a second time is refused", !setup.SetUp(r.Root, Identity, "x", null).Done && IpodSnapshot.Read(r.Root).Database.Tracks.Count == 2);
        }
    }

    private static void SetUpRefusals(Check t, string dir)
    {
        using var r = Restored(dir);
        void Refused(string name, IpodSetup setup, string identity = Identity)
        {
            var before = TreeHash(r.Root);
            var result = setup.SetUp(r.Root, identity, "x", null);
            t.True($"set up refused, nothing written: {name}", !result.Done && result.Message.Contains("Nothing was changed.") && TreeHash(r.Root) == before, result.Message);
        }
        Refused("a drive that isn't an iPod", Setup(r, isIpod: false));
        Refused("a model that can't be synced", Setup(r, TestModels.Unsupported));
        Refused("a nano with the new kind of list", Setup(r, Model("MC027")));
        Refused("a model only files speak for", Setup(r, TestModels.Classic));
        Refused("a model that isn't known", Setup(r, IpodModelResult.Unknown));
        Refused("no ID", Setup(r, noGuid: true));
        Refused("a classic whose ID isn't that of an iPod plugged in", Setup(r, usb: ["FEDCBA9876543210"]));
        Refused("another iPod at this letter", Setup(r), "guid:fedcba9876543210");
        t.True("an older iPod needs no such ID", Setup(r, Model("M9282"), usb: []).Look(r.Root).WhyNotSetUp is null);

        var music = Path.Combine(r.Root, "iPod_Control", "Music", "F00");
        Directory.CreateDirectory(music);
        File.WriteAllText(Path.Combine(music, "OLD.mp3"), "old");
        Refused("songs from before", Setup(r));
        t.True("songs from before: erasing is offered instead", Setup(r).Look(r.Root) is { WhyNotSetUp: IpodEraseText.Leftovers, WhyNotErase: null });
        var erased = Setup(r).Erase(r.Root, Identity, IpodEraseKind.MusicAndMedia, "iPod", null, default);
        t.True("songs from before: erasing works without a song list, and leaves one", erased is { Done: true, Problems.Count: 0, BackupFolder: null }
            && !File.Exists(Path.Combine(music, "OLD.mp3")) && IpodSnapshot.Read(r.Root).Database.Tracks.Count == 0, erased.Message);
    }

    /// <summary>A synced iPod with the person's own files on it.</summary>
    private static Rig Full(string dir)
    {
        var r = MakeRig(dir, [1, 2, 3], 1);
        File.WriteAllBytes(IpodSongList.PathOn(r.Root), ITunesDbDocument.Load(File.ReadAllBytes(IpodSongList.PathOn(r.Root))).Write(Guid8));
        var input = Input(r, noRecord: true);
        r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        foreach (var file in Own.Concat(Kept).Concat(MediaToo))
        {
            var full = Path.Combine(r.Root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, file);
        }
        return r;
    }

    private static readonly string[] Own = ["Photos/Photo Database", "Notes/list.txt", "My Files/deep/er/thesis.doc", "iPod_Control/iTunes/PhotosFolderName", "loose.txt", "iPod_Control/gamestats_WO/11004/en/stats", "iPod_Control/gamedata_RW/11004/savedgame"];
    private static readonly string[] Kept = ["iPod_Control/Device/SysInfo", ".rockbox/rockbox.ipod", "System Volume Information/x",
        "iPod_Control/Games_RO/11004/Manifest.plist", "iPod_Control/iTunes/IC-Info.sidb", "iPod_Control/iTunes/iTunesGameIDs",
        "iPod_Control/Tones/Beep.tone", "iPod_Control/iTunes/iTunesControl", "iPod_Control/iTunes/iTunesPrefs", "iPod_Control/iTunes/iTunesPrefs.plist",
        "Notes/Instructions", "Contacts/ipod_created_instructions.vcf", "Contacts/ipod_created_sample.vcf", ".metadata_never_index"];
    private static readonly string[] MediaToo = ["iPod_Control/iTunes/Play Counts", "iPod_Control/iTunes/OTGPlaylistInfo_1", "iPod_Control/Artwork/F1017_1.ithmb", "iPod_Control/Music/F03/VIDEO.m4v"];

    private static bool There(Rig r, params string[] files) => files.All(f => File.Exists(Path.Combine(r.Root, f)) && File.ReadAllText(Path.Combine(r.Root, f)) == f);
    private static bool Gone(Rig r, params string[] files) => files.All(f => !File.Exists(Path.Combine(r.Root, f)));
    private static bool NoMedia(Rig r) => Directory.GetFiles(Path.Combine(r.Root, "iPod_Control", "Music"), "*", SearchOption.AllDirectories).Length == 0
        && Directory.GetFiles(Path.Combine(r.Root, "iPod_Control", "Artwork"), "*", SearchOption.AllDirectories).Length == 0;

    private static void ErasesMedia(Check t, string dir)
    {
        using var r = Full(dir);
        var library = TreeHash(r.Scenario.Folder);
        var disk = Setup(r).LookAtDisk(r.Root);
        t.True("look: songs, and the person's own files apart; what always stays isn't listed", disk.MediaFiles.Count() == 14 && disk.Other.Select(f => f.Path).Order().SequenceEqual(Own.Order()),
            disk.MediaFiles.Count() + " " + string.Join("|", disk.Other.Select(f => f.Path)));
        var record = r.Records.Load(Identity)!;
        t.True("erase media: something is noted first", record.Songs.Count == 4);
        var done = Setup(r).Erase(r.Root, Identity, IpodEraseKind.MusicAndMedia, "Mein iPod", null, default);
        t.True("erase media: done, with a backup of the list first", done is { Done: true, Problems.Count: 0, BackupFolder: { } b } && IpodSnapshot.Read(b).Database.Tracks.Count == 13, done.Message + string.Join("|", done.Problems));
        t.True("erase media: an empty signed list with the name", IpodSnapshot.Read(r.Root) is { Database: { Tracks.Count: 0, Master.Name: "Mein iPod" }, Blocker: null, HasPendingPlayCounts: false }
            && Hash58.Verify(File.ReadAllBytes(IpodSongList.PathOn(r.Root)), Guid8));
        t.True("erase media: every song, video, cover and play is gone", NoMedia(r) && Gone(r, MediaToo));
        t.True("erase media: the person's own files stay", There(r, [.. Own, .. Kept]));
        t.True("erase media: the PC's music isn't touched", TreeHash(r.Scenario.Folder) == library);
        t.True("erase media: the notes forget the songs", r.Records.Load(Identity)!.Songs.Count == 0);
        var input = Input(r);
        var plan = IpodSyncPlanner.Plan(input);
        t.True("erase media: the next sync adds the library again", plan.Remove.Count == 0 && r.Runner.Run(r.Root, plan, input).Synced && IpodSnapshot.Read(r.Root).Database.Tracks.Count == 4);
        t.True("erase media: twice in a row works", Setup(r).Erase(r.Root, Identity, IpodEraseKind.MusicAndMedia, "x", null, default).Done
            && Setup(r).Erase(r.Root, Identity, IpodEraseKind.MusicAndMedia, "x", null, default) is { Done: true, Problems.Count: 0 });
    }

    private static void ErasesEverything(Check t, string dir)
    {
        using var r = Full(dir);
        File.SetAttributes(Path.Combine(r.Root, Own[1]), FileAttributes.ReadOnly | FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(r.Root, "Recordings")).FullName, "memo.wav"), "mine");
        File.WriteAllText(Path.Combine(r.Root, "Contacts", "mine.vcf"), "mine");
        var addOns = Directory.CreateDirectory(Path.Combine(r.Root, "iPod_Control", "Games_RO", "11010", "CustomCardbacks")).FullName;
        var done = Setup(r).Erase(r.Root, Identity, IpodEraseKind.Everything, "iPod", null, default);
        t.True("erase everything: games stay with their empty folders; their saved games and stats go, but not the folders for them", Directory.Exists(addOns)
            && There(r, Kept[3], Kept[4]) && Gone(r, Own[5], Own[6]) && Directory.Exists(Path.Combine(r.Root, "iPod_Control", "gamedata_RW", "11004")) && Directory.Exists(Path.Combine(r.Root, "iPod_Control", "gamestats_WO", "11004", "en")));
        t.True("erase everything: the person's own recordings and contacts go, the iPod's folders and samples stay",
            Directory.GetFileSystemEntries(Path.Combine(r.Root, "Recordings")).Length == 0 && Directory.GetFiles(Path.Combine(r.Root, "Contacts")).Length == 2);
        t.True("erase everything: done", done is { Done: true, Problems.Count: 0 }, done.Message + string.Join("|", done.Problems));
        t.True("erase everything: songs and own files are gone, read-only and hidden ones too", NoMedia(r) && Gone(r, [.. Own, .. MediaToo]));
        t.True("erase everything: the iPod's identity, games, Rockbox and Windows' folder stay", There(r, Kept));
        t.True("erase everything: only the usual folders are left", Directory.GetDirectories(r.Root).Select(Path.GetFileName).Order(StringComparer.Ordinal)
            .SequenceEqual(new[] { ".rockbox", "Calendars", "Contacts", "Notes", "Recordings", "System Volume Information", "iPod_Control" }.Order(StringComparer.Ordinal)),
            string.Join("|", Directory.GetDirectories(r.Root).Select(Path.GetFileName)));
        var input = Input(r);
        t.True("erase everything: it can be synced again", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced && IpodSnapshot.Read(r.Root).Database.Tracks.Count == 4);
    }

    private static void NeverFollowsLinks(Check t, string dir)
    {
        using var r = Full(dir);
        var outside = Directory.CreateDirectory(Path.Combine(r.Work, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "precious.txt"), "precious");
        var link = Path.Combine(r.Root, "Link");
        // A junction needs no special rights, unlike a symbolic link.
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
        t.True("links: the test has one", Directory.Exists(link) && new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint));
        t.True("links: not followed", Setup(r).Erase(r.Root, Identity, IpodEraseKind.Everything, "iPod", null, default).Done && File.Exists(Path.Combine(outside, "precious.txt")));
        Directory.Delete(link);
    }

    private static void Interrupted(Check t, string dir)
    {
        using (var r = Full(dir))
        {
            // Before the empty list is on the iPod: everything as it was, at every step.
            var before = TreeHash(r.Root);
            for (var step = 0; step < 4; step++)
            {
                var setup = Setup(r);
                var at = step;
                setup.BeforeStep = n => { if (n == at) throw new IOException("made-up failure"); };
                var failed = setup.Erase(r.Root, Identity, IpodEraseKind.Everything, "iPod", null, default);
                t.True($"interrupted at step {step}: nothing is changed", !failed.Done && failed.Message.Contains("couldn't be erased") && TreeHash(r.Root) == before, failed.Message);
            }
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            t.True("stopped before it starts: nothing is changed", Setup(r).Erase(r.Root, Identity, IpodEraseKind.Everything, "iPod", null, stop.Token) is { Done: false } s
                && s.Message == "Stopped. Nothing was changed." && TreeHash(r.Root) == before);
        }
        using (var r = Full(dir))
        {
            using var stop = new CancellationTokenSource();
            var setup = Setup(r);
            var deleted = 0;
            setup.DeleteFile = f => { File.Delete(f); if (++deleted == 3) stop.Cancel(); };
            var stopped = setup.Erase(r.Root, Identity, IpodEraseKind.MusicAndMedia, "iPod", null, stop.Token);
            t.True("stopped partway: it says so, and the list is empty", stopped is { Done: false, Message: IpodEraseText.Stopped } && deleted == 3 && IpodSnapshot.Read(r.Root).Database.Tracks.Count == 0
                && !NoMedia(r) && r.Records.Load(Identity)!.Songs.Count == 0);
            t.True("stopped partway: erasing again does the rest", Setup(r).Erase(r.Root, Identity, IpodEraseKind.MusicAndMedia, "iPod", null, default).Done && NoMedia(r) && There(r, Own));
        }
        using (var r = Full(dir))
        {
            var setup = Setup(r);
            setup.DeleteFile = f => { if (f.EndsWith("VIDEO.m4v")) throw new IOException("made-up damage"); File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); };
            var some = setup.Erase(r.Root, Identity, IpodEraseKind.Everything, "iPod", null, default);
            t.True("a file that can't be deleted is named, and the rest goes", some is { Done: true, Problems.Count: 2 } && some.Problems[0].StartsWith("1 file couldn't") && some.Problems[1].Contains(@"F03\VIDEO.m4v: made-up damage")
                && There(r, MediaToo[3]) && Gone(r, Own), string.Join("|", some.Problems));
        }
        using (var r = Full(dir))
        {
            var setup = Setup(r);
            var away = r.Root + "-away";
            setup.DeleteFile = _ => { Directory.Move(r.Root, away); throw new IOException("gone"); };
            var gone = setup.Erase(r.Root, Identity, IpodEraseKind.MusicAndMedia, "iPod", null, default);
            t.True("unplugged partway: it says what happened", !gone.Done && gone.Message.Contains("stopped partway (The iPod was disconnected)") && !Directory.Exists(r.Root), gone.Message);
            Directory.Move(away, r.Root);
            t.True("unplugged partway: the iPod still works", IpodSnapshot.Read(r.Root) is { NeedsRecovery: false, Database.Tracks.Count: 0 });
        }
    }

    private static void EraseRefusals(Check t, string dir)
    {
        using var r = Full(dir);
        var before = TreeHash(r.Root);
        void Refused(string name, IpodSetup setup, string identity = Identity)
        {
            var result = setup.Erase(r.Root, identity, IpodEraseKind.Everything, "x", null, default);
            t.True($"erase refused, nothing written: {name}", !result.Done && result.Message.Contains("Nothing was changed.") && TreeHash(r.Root) == before, result.Message);
        }
        Refused("a drive that isn't an iPod", Setup(r, isIpod: false));
        Refused("a model that can't be synced", Setup(r, TestModels.Unsupported));
        Refused("a nano with the new kind of list", Setup(r, Model("MC027")));
        Refused("a model only files speak for", Setup(r, TestModels.Classic));
        Refused("an ID that doesn't match", Setup(r, guid: new IpodGuid(GuidHex, "test", GuidCheck.Mismatch)));
        Refused("another iPod at this letter", Setup(r), "guid:fedcba9876543210");
        using (IpodWriterLock.Acquire(Identity)) Refused("another program is writing", Setup(r));
        File.WriteAllText(r.BackupRoot + "-file", "");
        var noBackup = new IpodSetup(r.Records, _ => new IpodGuid(GuidHex, "test", GuidCheck.MatchesSignature), _ => Classic, () => [], _ => true, r.BackupRoot + "-file");
        t.True("erase refused without a backup", !noBackup.Erase(r.Root, Identity, IpodEraseKind.Everything, "x", null, default).Done && TreeHash(r.Root) == before);
        File.WriteAllText(r.Records.PathFor(Identity), "damaged");
        foreach (var f in Directory.GetFiles(r.RecordFolder, "*.bak*")) File.Delete(f);
        t.True("damaged notes don't stop an erase", Setup(r).Erase(r.Root, Identity, IpodEraseKind.MusicAndMedia, "x", null, default).Done);
    }

    private static void Window(Check t)
    {
        var disk = new IpodDiskContents { Media = [new("iPod_Control/Music/F00/A.mp3", 1024), new("iPod_Control/Artwork/ArtworkDB", 1024)], Other = [new("Photos/a", 5), new("photos/b", 5), new("iPod_Control/x", 1)] };
        var window = new Presentation.ViewModels.IpodEraseViewModel("iPod", disk, 3, unsyncedPlays: true, hasRockbox: true);
        t.True("window: music and media to begin with, and nothing accepted yet", window.IsMedia && !window.IsEverything && !window.Accepted && window.ConfirmCommand.CanExecute(null));
        t.Equal("window: what music and media deletes", "1 song or video, playlists and covers|2 KB", window.MediaLine + "|" + window.MediaSize);
        t.Equal("window: what a full wipe deletes", "All of the above, plus photos, contacts, notes, saved games and your own files (3 files)", window.EverythingLine);
        t.Equal("window: the full wipe's size is everything together", DockHouse.Core.Util.TimeFormat.Size(2048 + 11), window.EverythingSize);
        t.Equal("window: the other folders are named in the tooltip", "Other files: Photos", window.OtherNames);
        var bare = new Presentation.ViewModels.IpodEraseViewModel("iPod", new IpodDiskContents { Media = [], Other = [] }, 0, false, false);
        t.True("window: an empty iPod", bare is { MediaLine: "Nothing to delete", OtherNames: null, Warnings.Count: 0 } && bare.EverythingLine.Contains("no other files"));
        t.True("window: songs only the iPod has and unsynced plays are warned about", window.Warnings.Count == 2 && window.Warnings[0].StartsWith("3 items on this iPod aren't") && window.Notes.Contains(IpodEraseText.RockboxNote));
        window.IsEverything = true;
        t.True("window: the other choice", window is { Kind: IpodEraseKind.Everything, IsMedia: false, Accepted: false, IsClosed: false });
        window.ConfirmCommand.Execute(null);
        t.True("window: accepted and closed", window.Accepted && window.IsClosed && !window.ConfirmCommand.CanExecute(null));
        t.True("window: without a song list it says so", new Presentation.ViewModels.IpodEraseViewModel("iPod", disk, null, false, false) is { Warnings: [IpodEraseText.UnknownSongs], Notes: [IpodEraseText.SoftwareNote] });
    }

    private static async Task SetUpPage(Check t, string dir)
    {
        using var r = Restored(dir);
        var ui = new FakeUi();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, [], setup: Setup(r)), new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(page);
        t.True("page, restored: offers to set it up", page is { NeedsSetup: true, ShowsSetUp: true, ShowsEraseInSetup: false, ShowsSyncButton: false, CanSync: false } && page.LoadProblem == IpodEraseText.NoSongList
            && page.ModelLine.StartsWith("iPod classic") && page.SetUpCommand.CanExecute(null), page.LoadProblem);
        await page.SetUpAsync();
        t.True("page, restored: no name, nothing happens", ui.Prompts.Count == 1 && page.NeedsSetup && !File.Exists(IpodSongList.PathOn(r.Root)));
        ui.PromptAnswer = "Blue";
        await page.SetUpAsync();
        await page.WhenIdleAsync();
        t.True("page, restored: set up, and ready to sync", page is { NeedsSetup: false, ShowsSyncButton: true, LoadProblem: null, Name: "Blue", CanSync: true, ResultIsProblem: false } && page.ResultText == IpodEraseText.SetUpDone,
            $"{page.LoadProblem} {page.Name} {page.SyncOffReason} {page.ResultText}");

        using var old = Restored(dir);
        Directory.CreateDirectory(Path.Combine(old.Root, "iPod_Control", "Music"));
        File.WriteAllText(Path.Combine(old.Root, "iPod_Control", "Music", "OLD.mp3"), "old");
        using var second = TestPage.For(old, TestAccess.For(old, old.Runner, [], setup: Setup(old)), new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(second);
        t.True("page, songs but no list: offers to erase instead", second is { NeedsSetup: true, ShowsSetUp: false, ShowsEraseInSetup: true } && !second.SetUpCommand.CanExecute(null) && second.EraseCommand.CanExecute(null)
            && second.LoadProblem == IpodEraseText.Leftovers);
        ui.OnIpodErase = w => { w.ConfirmCommand.Execute(null); };
        await second.EraseAsync();
        await second.WhenIdleAsync();
        t.True("page, songs but no list: erased, and ready to sync", second is { NeedsSetup: false, CanSync: true }, second.LoadProblem ?? second.SyncOffReason);

        using var nano = Restored(dir);
        using var third = TestPage.For(nano, TestAccess.For(nano, nano.Runner, [], setup: Setup(nano, Model("MC027"))), new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(third);
        t.True("page, a model it can't set up: says why, no buttons", third is { NeedsSetup: true, ShowsSetUp: false, ShowsEraseInSetup: false } && third.LoadProblem!.Contains(IpodEraseText.NewNano), third.LoadProblem);
    }

    private static async Task ErasePage(Check t, string dir)
    {
        using var r = Full(dir);
        var ui = new FakeUi();
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, [], setup: Setup(r))) { ChangeLook = l => l with { Model = Classic } };
        using var page = TestPage.For(r, access, new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(page);
        var before = TreeHash(r.Root);
        t.True("page: Erase… can be pressed", page.HasErase && page.EraseCommand.CanExecute(null) && page.EraseOffReason is null, page.EraseOffReason);
        await page.EraseAsync();
        t.True("page: Cancel changes nothing", ui.Erases.Count == 1 && TreeHash(r.Root) == before && page.ResultText is null);
        t.True("page: the window counts what the library doesn't have", ui.Erases[0].Warnings.Any(w => w.StartsWith("9 items on this iPod aren't")), string.Join("|", ui.Erases[0].Warnings));
        ui.OnIpodErase = w => { w.IsEverything = true; w.ConfirmCommand.Execute(null); };
        await page.EraseAsync();
        await page.WhenIdleAsync();
        t.True("page: erased, the page shows an empty iPod that can be synced", page is { ResultIsProblem: false, CanSync: true, IsSyncing: false } && page.ResultText!.StartsWith("Your iPod was erased (") && NoMedia(r) && Gone(r, Own),
            $"{page.ResultText} {page.SyncOffReason}");
        var last = TreeHash(r.Root);
        ui.OnIpodErase = w => { page.Dispose(); t.True("page: unplugged while the window is open, it closes", w.IsClosed && !w.Accepted); };
        await page.EraseAsync();
        t.True("page: and nothing is erased", TreeHash(r.Root) == last);
        using var plain = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
        await TestPage.LoadAsync(plain);
        t.True("page: without the feature there is no button", !plain.HasErase && !plain.EraseCommand.CanExecute(null));
    }
}

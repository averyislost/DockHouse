using System.Text;
using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;
using DockHouse.Presentation.Sync;
using static DockHouse.SelfTest.IpodSyncRunnerTests;

namespace DockHouse.SelfTest;

/// <summary>Giving the iPod another name, on a fake iPod in a temp folder. (Every other model: IpodModelSyncTests.)</summary>
public static class IpodRenameTests
{
    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("Renaming the iPod (fake iPod):");
        Labels(t);
        LikeIOpenPod(t, dir);
        OnlyTheName(t, dir);
        Renames(t, dir);
        PlaysStillCount(t, dir);
        Refusals(t, dir);
        await Page(t, dir);
        await Sidebar(t, dir);
    }

    private static string? NameOn(string root) => IpodSnapshot.Read(root).Database.Playlists.First(p => p.IsMaster).Name;

    private static void Labels(Check t)
    {
        t.Equal("drive name: a short one as it is", "Blue iPod", IpodVolumeLabel.For("Blue iPod"));
        t.Equal("drive name: at most 11 characters, no space at the end", "Big Travel", IpodVolumeLabel.For("Big Travel iPod"));
        t.Equal("drive name: accents and curly quotes become plain", "Zoe's", IpodVolumeLabel.For("Zoë’s"));
        t.Equal("drive name: characters FAT32 refuses are left out", "AC DC", IpodVolumeLabel.For("AC / DC?*"));
        t.True("drive name: nothing left = the drive keeps its name", IpodVolumeLabel.For("音楽") is null);
        t.True("drive name: only a whole drive is ever named", IpodVolumeLabel.IsWholeDrive(@"E:\") && IpodVolumeLabel.IsWholeDrive("E:") && !IpodVolumeLabel.IsWholeDrive(@"C:\Temp\ipod\")
            && !IpodVolumeLabel.IsWholeDrive(@"\\pc\ipod") && !IpodVolumeLabel.IsWholeDrive(""));
    }

    /// <summary>Against iOpenPod 2.1.4's own renames (tests/tools/make_ipod_rename_fixtures.py).</summary>
    private static void LikeIOpenPod(Check t, string dir)
    {
        byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(dir, $"mm-style{name}.itdb"));
        foreach (var (made, start, name) in new[]
        {
            (".device-name", "", "Blue iPod"), (".device-name-long", "", "Zoë’s très long 音楽 🎵 iPod name"),
            (".remove-3-then-device-name", ".remove-3", "Blue iPod"), (".pl-create-then-device-name", ".pl-create", "Blue iPod"),
            (".extra-ds2-mhod-then-device-name", ".extra-ds2-mhod", "Blue iPod"), (".ds2-mismatch-then-device-name", ".ds2-mismatch", "Blue iPod"),
            (".ds-order-2-3-then-device-name", ".ds-order-2-3", "Blue iPod"), (".ds-order-mismatch-then-device-name", ".ds-order-mismatch", "Blue iPod"),
        })
        {
            var d = ITunesDbDocument.Load(Bytes(start));
            d.Apply([], [], [], [], deviceName: name);
            var (written, expected) = (d.Write(Convert.FromHexString(GuidHex)), Bytes(made));
            t.True($"{made[1..]}: matches iOpenPod byte for byte", written.AsSpan().SequenceEqual(expected),
                $"{written.Length} / {expected.Length} bytes, first difference at {written.AsSpan().CommonPrefixLength(expected)}");
        }
    }

    /// <summary>Two names of the same length: the two song lists are the same but for the name's own bytes.</summary>
    private static void OnlyTheName(Check t, string dir)
    {
        var original = File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb"));
        byte[] Named(string name)
        {
            var d = ITunesDbDocument.Load(original);
            d.Apply([], [], [], [], deviceName: name);
            return d.Write();
        }
        var (a, b) = (Named("Alpha Ü"), Named("Omega 7"));
        t.True("song list: only the name's bytes differ", !a.SequenceEqual(b)
            && Encoding.Latin1.GetString(a).Replace(Encoding.Latin1.GetString(Encoding.Unicode.GetBytes("Alpha Ü")), Encoding.Latin1.GetString(Encoding.Unicode.GetBytes("Omega 7"))) == Encoding.Latin1.GetString(b));
        var (was, now) = (ITunesDbReader.Read(original), ITunesDbReader.Read(a));
        t.True("song list: every song and other playlist is as before", was.Tracks.Select(x => (x.DbTrackId, x.Title, x.Artist, x.Album, x.Location, x.PlayCount, x.Rating))
                .SequenceEqual(now.Tracks.Select(x => (x.DbTrackId, x.Title, x.Artist, x.Album, x.Location, x.PlayCount, x.Rating)))
            && was.Playlists.Where(p => !p.IsMaster).Select(p => (p.PlaylistId, p.Name)).Distinct().SequenceEqual(now.Playlists.Where(p => !p.IsMaster).Select(p => (p.PlaylistId, p.Name)).Distinct()));
        t.True("song list: every copy of the name changes", now.Playlists.Where(p => p.IsMaster).All(p => p.Name == "Alpha Ü"));
        foreach (var bad in new[] { "", "  ", "a\nb", "\uD800" })
        {
            var d = ITunesDbDocument.Load(original);
            var before = d.Write();
            var refused = false;
            try { d.Apply([], [], [], [], deviceName: bad); } catch (ArgumentException) { refused = true; }
            t.True("song list: a name that can't be used is refused, nothing changed", refused && d.Write().SequenceEqual(before));
        }
    }

    private static void Renames(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var input = Input(r, noRecord: true);
        t.True("rename: synced first", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced);
        var music = TreeHash(Path.Combine(r.Root, "iPod_Control", "Music"));
        var labels = new List<string>();
        var result = TestAccess.Renamer(r, label: (root, label) => labels.Add(root + "|" + label)).Rename(r.Root, Identity, "  Sam’s Travel iPod ");
        t.True("rename: done, and says so", result is { Done: true, Problems.Count: 0, Message: "Your iPod is now called \"Sam’s Travel iPod\"." }, result.Message + string.Join(" ", result.Problems));
        t.Equal("rename: the iPod has the name", "Sam’s Travel iPod", NameOn(r.Root));
        t.True("rename: the drive gets as much as fits", labels.SequenceEqual([r.Root + "|Sam's Trave"]), string.Join(",", labels));
        t.True("rename: a backup first, no music file touched", Directory.Exists(result.BackupFolder) && TreeHash(Path.Combine(r.Root, "iPod_Control", "Music")) == music);
        t.True("rename: signed for this iPod", Hash58.Verify(File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB")), Convert.FromHexString(GuidHex)));
        t.True("rename: the notes know the iPod as it is now", r.Records.Load(Identity)!.Fingerprint == IpodSnapshot.Read(r.Root).Fingerprint);
        var plan = IpodSyncPlanner.Plan(Input(r));
        t.True("rename: the next sync has nothing to do", plan.Add.Count + plan.Remove.Count + plan.Update.Count == 0);
        r.Library.Remove([r.Songs[1].Id]);
        input = Input(r);
        t.True("rename: a sync keeps the name", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced && NameOn(r.Root) == "Sam’s Travel iPod");
        var failed = TestAccess.Renamer(r, label: (_, _) => throw new UnauthorizedAccessException("Access denied")).Rename(r.Root, Identity, "Two");
        t.True("rename: a drive that keeps its name is only a note", failed is { Done: true, Problems.Count: 1 } && NameOn(r.Root) == "Two");
    }

    /// <summary>Plays waiting on the iPod are merged by the rename's save: the next sync must still bring them, once.</summary>
    private static void PlaysStillCount(Check t, string dir)
    {
        List<int> Plays(bool rename)
        {
            using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
            var input = Input(r, noRecord: true);
            r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            File.Copy(Path.Combine(dir, "play-counts.bin"), Path.Combine(r.Root, "iPod_Control", "iTunes", "Play Counts"));
            if (rename && !TestAccess.Renamer(r).Rename(r.Root, Identity, "New").Done) return [];
            for (var i = 0; i < 2; i++)
            {
                input = Input(r);
                r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            }
            return r.Library.Snapshot().OrderBy(s => s.Title, StringComparer.Ordinal).Select(s => s.PlayCount).ToList();
        }
        var (without, with) = (Plays(false), Plays(true));
        t.True("rename: plays waiting on the iPod still count, once", without.Sum() > 0 && with.SequenceEqual(without), $"{string.Join(",", without)} / {string.Join(",", with)}");
    }

    private static void Refusals(Check t, string dir)
    {
        using var r = MakeRig(dir, [1, 2], 0);
        var before = TreeHash(r.Root);
        void Refused(string name, IpodWorkResult result) =>
            t.True($"rename refused, nothing changed: {name}", !result.Done && result.Message.Contains("Nothing was changed.") && TreeHash(r.Root) == before, result.Message);
        Refused("a model that isn't supported", TestAccess.Renamer(r, model: TestModels.Unsupported).Rename(r.Root, Identity, "New"));
        Refused("another iPod at this letter", TestAccess.Renamer(r, new IpodGuid("fedcba9876543210", "test", GuidCheck.Unchecked)).Rename(r.Root, Identity, "New"));
        Refused("no name", TestAccess.Renamer(r).Rename(r.Root, Identity, "  "));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Refused("stopped", TestAccess.Renamer(r).Rename(r.Root, Identity, "New", null, stop.Token));
        Refused("not offered", new IpodAccess(r.Records, r.Runner, _ => null, _ => TestModels.Classic, _ => null).Rename(r.Root, Identity, "New", null, default));
    }

    private static async Task Page(Check t, string dir)
    {
        using var r = MakeRig(dir, [1, 2], 0);
        var ui = new FakeUi();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy(), ui: ui);
        t.True("page: Rename… waits for the iPod to be read", !page.RenameCommand.CanExecute(null));
        await TestPage.LoadAsync(page);
        var before = TreeHash(r.Root);
        var old = page.Name;
        await page.RenameAsync();
        ui.PromptAnswer = old;
        await page.RenameAsync();
        t.True("page: cancelled or the same name does nothing", ui.Prompts.Count == 2 && TreeHash(r.Root) == before && page.ResultText is null);
        ui.PromptAnswer = " Blue ";
        t.True("page: Rename… is on", page.RenameCommand.CanExecute(null));
        await page.RenameAsync();
        await page.WhenIdleAsync();
        t.True("page: shows the new name and how it went", page is { Name: "Blue", ResultIsProblem: false, IsSyncing: false, ShowsResult: true } && page.ResultText == "Your iPod is now called \"Blue\".", page.ResultText);
    }

    /// <summary>The drive's new name comes back from Windows: that is still the same iPod, so its page stays.</summary>
    private static async Task Sidebar(Check t, string dir)
    {
        using var r = MakeRig(dir, [1, 2], 0);
        using var s = MainViewModelDeviceTests.Make(r);
        s.Watcher.SetSeen(new IpodDriveSeen(r.Root, "Old"));
        var (item, page) = (s.Vm.DeviceSources[0], s.Pages[r.Root]);
        await page.WhenIdleAsync();
        s.Ui.PromptAnswer = "Blue iPod";
        t.True("sidebar: the menu finds the iPod's page", ReferenceEquals(s.Vm.IpodPageFor(item), page));
        await page.RenameAsync();
        await page.WhenIdleAsync();
        s.Watcher.SetSeen(new IpodDriveSeen(r.Root, "BLUE IPOD"));
        t.True("sidebar: the new name, the same page, its result still there", ReferenceEquals(s.Pages[r.Root], page) && ReferenceEquals(s.Vm.DeviceSources.Single(), item)
            && item.Name == "Blue iPod" && page.ResultText is not null, item.Name);
        s.Watcher.SetSeen(new IpodDriveSeen(r.Root, "Another"));
        t.True("sidebar: any other drive name is still another iPod", !ReferenceEquals(s.Pages[r.Root], page));
        await s.Pages[r.Root].WhenIdleAsync();
    }
}

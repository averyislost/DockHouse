using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.IPod.ArtworkDb;
using DockHouse.IPod.Device;
using DockHouse.Presentation.Sync;
using static DockHouse.SelfTest.IpodSyncRunnerTests;
using static DockHouse.SelfTest.IpodSyncScenario;

namespace DockHouse.SelfTest;

/// <summary>Covers that are gone from the iPod, and covers that can't be used: neither may stop a sync.</summary>
public static partial class IpodRepairTests
{
    private static string ArtworkOf(Rig r) => Path.Combine(r.Root, "iPod_Control", "Artwork");

    private static void SetCover(Rig r, int n, byte[] picture)
    {
        var song = r.Library.Get(r.Songs[n].Id)!;
        TagWriter.ChangePictures(song, old => TagWriter.WithFrontCover(old, picture));
        var file = new FileInfo(song.Path);
        r.Library.Update([song.Id], x => (x.FileSize, x.FileModifiedUtc) = (file.Length, file.LastWriteTimeUtc));
    }

    private static byte[] Png(Rig r, int seed)
    {
        var png = Path.Combine(r.Work, "cover.png");
        ArtworkTests.WritePng(png, ArtworkTests.Seeded(64, 64, seed));
        return File.ReadAllBytes(png);
    }

    private static IpodSyncInput WithCovers(Rig r, params string[] unticked) => Input(r, unticked: unticked.ToHashSet()) with { CoverHash = IpodSyncRunner.CoverHashOf };

    private static IpodSyncResult SyncCovers(Rig r, params string[] unticked)
    {
        var input = WithCovers(r, unticked);
        return r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
    }

    /// <summary>The iPod's songs and one new one, all in sync: 1 and 2 share a cover, 200 has another, 3 has none.</summary>
    private static Rig Covered(string dir)
    {
        var r = MakeRig(dir, AllSongs, newSongs: 1, withPlayCounts: false);
        Directory.Delete(ArtworkOf(r), true);      // the rig's cover list names picture files it doesn't have
        SetCover(r, 200, Png(r, 2));
        SyncCovers(r);
        foreach (var n in new[] { 1, 2 }) SetCover(r, n, Png(r, 1));      // a new cover for songs that were there already
        SyncCovers(r);
        return r;
    }

    private static ulong PidOf(Rig r, int n) => r.Records.Load(Identity)!.Songs.Single(l => l.LibraryTrackId == r.Songs[n].Id).IpodPersistentId;

    /// <summary>Every picture of song n's cover, read back from the iPod; null when it isn't all there.</summary>
    private static string? Pictures(Rig r, int n)
    {
        var song = OnIpod(r, PidOf(r, n))!;
        var image = ArtworkDbDocument.Parse(File.ReadAllBytes(Path.Combine(ArtworkOf(r), "ArtworkDB"))).Images.FirstOrDefault(i => i.ImageId == song.ArtworkIdRef);
        if (!song.HasArtwork || image is null) return null;
        try { return string.Join(" ", image.Thumbnails.Select(p => p.FormatId + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Ithmb.Read(ArtworkOf(r), p).Pixels)))); }
        catch (Exception e) when (e is IOException or InvalidDataException) { return null; }
    }

    private static readonly int[] HaveCovers = [1, 2, 200];

    private static void LostCovers(Check t, string dir)
    {
        var breaks = new (string What, Action<string> Break)[]
        {
            ("one picture file is gone", a => File.Delete(Path.Combine(a, "F1060_1.ithmb"))),
            ("every picture file is gone", a => { foreach (var f in Directory.GetFiles(a, "*.ithmb")) File.Delete(f); }),
            ("a picture file is empty", a => File.WriteAllBytes(Path.Combine(a, "F1055_1.ithmb"), [])),
            ("the whole cover folder is gone", a => Directory.Delete(a, true)),
            ("the cover list is gone, the pictures stay", a => File.Delete(Path.Combine(a, "ArtworkDB"))),
            ("the cover list has no covers", a => File.WriteAllBytes(Path.Combine(a, "ArtworkDB"), ArtworkDbDocument.CreateEmpty().Serialize())),
        };
        foreach (var (what, breakIt) in breaks)
        {
            using var r = Covered(dir);
            var before = HaveCovers.ToDictionary(n => n, n => Pictures(r, n));
            var healthy = before.Values.All(p => p is not null) && IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCovers(r)));
            breakIt(ArtworkOf(r));
            var plan = IpodSyncPlanner.Plan(WithCovers(r));
            var offered = plan.RepairCovers.Select(c => c.Song.Id).Order().SequenceEqual(HaveCovers.Select(n => r.Songs[n].Id).Order());
            var result = SyncCovers(r);
            var back = HaveCovers.All(n => Pictures(r, n) == before[n]);
            t.True($"covers: {what}: sent again, the same pictures, nothing left to do",
                healthy && offered && result is { Synced: true, Repaired: 3, Updated: 0, Problems.Count: 0 } && back && IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCovers(r))),
                $"healthy {healthy}, offered {offered} ({plan.RepairCovers.Count}), back {back}: {result.Message} {string.Join(" ", result.Problems)}");
        }

        using (var r = Covered(dir))
        {
            // Only the last picture is cut off: song 200's.
            SetCover(r, 200, Png(r, 3));
            SyncCovers(r);
            using (var f = File.OpenWrite(Path.Combine(ArtworkOf(r), "F1060_1.ithmb"))) f.SetLength(f.Length - 10);
            var plan = IpodSyncPlanner.Plan(WithCovers(r));
            t.True("covers: only the song whose picture is cut off", plan.RepairCovers is [{ } one] && one.Song.Id == r.Songs[200].Id && one.Item.Key == IpodSyncPlanner.CoverKey(one.Song.Id));
            var section = IpodPreview.Sections(plan)[0];
            t.True("covers: under Repairs, with a heading of their own", section.Kind == IpodPreviewKind.Repair && section.Lines is [{ Detail: "cover sent again", Group: IpodPageText.MissingCovers }]);
            t.True("covers: not on an iPod that can't show them", IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCovers(r) with { ShowsCovers = false })));

            r.Tags.ApplyAsync([r.Songs[200].Id], new TagEdit { Title = "New title" }).GetAwaiter().GetResult();
            var key = IpodSyncPlanner.CoverKey(r.Songs[200].Id);
            plan = IpodSyncPlanner.Plan(WithCovers(r));
            t.True("covers: with another change it is still one entry", plan is { RepairCovers.Count: 1, Update.Count: 0 });
            var result = SyncCovers(r, key);
            t.True("covers: unticked, the other change goes and the cover doesn't", result is { Synced: true, Updated: 1, Repaired: 0 } && OnIpod(r, PidOf(r, 200))!.Title == "New title" && Pictures(r, 200) is null, result.Message);
            plan = IpodSyncPlanner.Plan(WithCovers(r));
            t.True("covers: it is offered again, the title isn't sent twice", plan is { RepairCovers: [{ Item.Unticked: false }], Update.Count: 0 });

            // Its file is missing too: one entry, that brings the cover.
            File.Delete(IpodDevice.LocationToPath(r.Root, OnIpod(r, PidOf(r, 200))!.Location!));
            plan = IpodSyncPlanner.Plan(WithCovers(r));
            result = SyncCovers(r);
            t.True("covers: a missing song's new audio brings its cover", plan is { Repair.Count: 1, RepairCovers.Count: 0 } && result is { Synced: true, Repaired: 1 } && Pictures(r, 200) is not null, result.Message);
            t.True("covers: nothing left after all that", IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCovers(r))));
        }
        using (var r = Covered(dir))
        {
            // The iPod says it has none. DockHouse sent song 200 itself; song 1 it only found there.
            var was = Pictures(r, 200);
            IpodLibrarySave.Open(r.Root).Save(new IpodChangeSet { Covers = [.. new[] { 1, 200 }.Select(n => new IpodCoverChange(OnIpod(r, PidOf(r, n))!.TrackId, null))] }, Convert.FromHexString(GuidHex));
            var plan = IpodSyncPlanner.Plan(WithCovers(r));
            t.True("covers: one the iPod no longer shows is sent again", plan.RepairCovers is [{ } one] && one.Song.Id == r.Songs[200].Id && SyncCovers(r) is { Synced: true, Repaired: 1 } && Pictures(r, 200) == was);
            // The library has none any more.
            File.Delete(Path.Combine(ArtworkOf(r), "F1060_1.ithmb"));
            plan = IpodSyncPlanner.Plan(WithCovers(r) with { CoverHash = _ => null });
            t.True("covers: without one in the library nothing is said", plan.RepairCovers.Count == 0);
        }
    }

    /// <summary>Covers that can't be used, and cover lists DockHouse can't add to. Each of these stopped the whole sync before.</summary>
    private static void BadCoversNeverStopASync(Check t, string dir)
    {
        byte[] junk = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8];
        using (var r = MakeRig(dir, AllSongs, newSongs: 2, withPlayCounts: false))
        {
            Directory.Delete(ArtworkOf(r), true);
            SetCover(r, 200, junk);
            SetCover(r, 201, Png(r, 2));
            var result = SyncCovers(r);
            t.True("bad covers: a new song with one still goes, without it, and is named", result is { Synced: true, Added: 2, Problems.Count: 1 } && result.Problems[0].Contains(r.Songs[200].DisplayTitle)
                && Pictures(r, 201) is not null && !OnIpod(r, PidOf(r, 200))!.HasArtwork, result.Message + string.Join(" ", result.Problems));
            result = SyncCovers(r);
            t.True("bad covers: it isn't tried again, nor said again", result is { Synced: true, Problems.Count: 0 } && IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCovers(r))), string.Join(" ", result.Problems));
            r.Tags.ApplyAsync([r.Songs[200].Id], new TagEdit { Stars = 4 }).GetAwaiter().GetResult();
            result = SyncCovers(r);
            t.True("bad covers: not after a rating either", result is { Synced: true, Problems.Count: 0 }, string.Join(" ", result.Problems));
            SetCover(r, 201, junk);
            result = SyncCovers(r);
            t.True("bad covers: a changed one leaves the iPod's as it is", result is { Synced: true, Problems.Count: 1 } && Pictures(r, 201) is not null, result.Message);
            SetCover(r, 200, Png(r, 5));
            SetCover(r, 201, Png(r, 6));
            result = SyncCovers(r);
            t.True("bad covers: a good one afterwards is sent", result is { Synced: true, Problems.Count: 0 } && Pictures(r, 200) is not null && IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCovers(r))), string.Join(" ", result.Problems));
        }
        var lists = new (string What, Action<string> Break)[]
        {
            ("a damaged cover list", f => File.WriteAllBytes(f, File.ReadAllBytes(f)[..200])),
            ("a cover list that isn't one", f => File.WriteAllText(f, "this isn't a cover list at all")),
            ("an empty cover list file", f => File.WriteAllBytes(f, [])),
            ("a cover format DockHouse doesn't know", f => ChangeFormat(f, h => h.SetU32(0x10, 4242))),
            ("covers in another size", f => ChangeFormat(f, h => h.SetU32(0x14, 77))),
        };
        foreach (var (what, breakIt) in lists)
        {
            using var r = Covered(dir);
            var list = Path.Combine(ArtworkOf(r), "ArtworkDB");
            breakIt(list);
            var broken = File.ReadAllBytes(list);
            r.Tags.ApplyAsync([r.Songs[1].Id], new TagEdit { Title = "New title" }).GetAwaiter().GetResult();
            SetCover(r, 2, Png(r, 9));
            r.Library.Remove([r.Songs[3].Id]);
            var file = r.Scenario.File(300);
            WriteMp3(file.Path, 3);
            file.FileSize = new FileInfo(file.Path).Length;
            r.Library.AddOrUpdateFromScan([file]);
            r.Songs[300] = file;
            SetCover(r, 300, Png(r, 10));
            var result = SyncCovers(r);
            t.True($"cover list: {what} doesn't stop a sync, and is said", result is { Synced: true, Added: 1, Removed: 1, Problems.Count: 1 } && OnIpod(r, PidOf(r, 1))!.Title == "New title", result.Message + string.Join(" ", result.Problems));
            t.True($"cover list: {what} is left as it was", File.ReadAllBytes(list).AsSpan().SequenceEqual(broken));
            t.True($"cover list: {what}: the next sync works too", SyncCovers(r).Synced);
        }

        static void ChangeFormat(string file, Action<DockHouse.IPod.ITunesDb.Chunk> change)
        {
            var document = ArtworkDbDocument.Parse(File.ReadAllBytes(file));
            change(document.Dataset(3)!.Children[0]);
            File.WriteAllBytes(file, document.Serialize());
        }
    }

    /// <summary>Repairs that need more room than there is are left unticked, so the rest can sync.</summary>
    private static void NoRoomForRepairs(Check t, string dir)
    {
        using var r = Synced(dir, AllSongs);
        File.Delete(FileOf(r, 1));
        var input = Input(r);
        IpodSyncPlan With(long free, params string[] ticked) => IpodSyncPlanner.Plan(input with { Ipod = Free(input.Ipod, free), Ticked = ticked.ToHashSet() });
        var full = IpodSyncPlan.SpaceReserve;
        var plan = With(full + 1);
        t.True("no room: the repair is unticked, the reason is given, and the sync can go on", plan is { Fits: true, Repair: [{ Item.Unticked: true }], MissingWarning: IpodPageText.RepairsDontFit });
        t.True("no room: ticked by hand, it says how much is needed", With(full + 1, IpodSyncPlanner.RepairKey(r.Songs[1].Id)) is { Fits: false, Repair: [{ Item.Unticked: false }] });
        t.True("no room: with room it is ticked and nothing is said", With(full * 2) is { Fits: true, Repair: [{ Item.Unticked: false }], MissingWarning: null });
        t.True("no room: when it wouldn't fit without the repairs either, they aren't blamed", With(full - 1) is { Fits: false, MissingWarning: null });

        static IpodSnapshot Free(IpodSnapshot s, long free) => new()
        {
            Root = s.Root, Database = s.Database, Fingerprint = s.Fingerprint, NeedsRecovery = false, HasPendingPlayCounts = s.HasPendingPlayCounts,
            HeaderTimeZoneOffset = s.HeaderTimeZoneOffset, FreeBytes = free, CapacityBytes = s.CapacityBytes, Check = s.Check,
        };
    }
}

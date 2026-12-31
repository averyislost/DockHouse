using DockHouse.IPod.ArtworkDb;
using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;
using DockHouse.Presentation.Sync;
using static DockHouse.SelfTest.IpodSyncRunnerTests;

namespace DockHouse.SelfTest;

/// <summary>Clearing out covers that no song uses any more. iOpenPod has no such thing, so these checks have to carry it.</summary>
public static partial class IpodRepairTests
{
    private static IpodSyncInput WithCleanup(Rig r, long from = 1, params string[] unticked) =>
        WithCovers(r, unticked) with { CleanUpCoversFrom = from, CoverFormats = CoverArt.ClassicFormats };

    private static IpodSyncResult SyncCleaning(Rig r, long from = 1, params string[] unticked)
    {
        var input = WithCleanup(r, from, unticked);
        return r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
    }

    /// <summary>Like <see cref="Covered"/>, but the shared cover of songs 1 and 2 and the one of 200 were each replaced once: the old ones are unused.</summary>
    private static Rig WithUnused(string dir)
    {
        var r = Covered(dir);
        foreach (var n in new[] { 1, 2 }) SetCover(r, n, Png(r, 11));
        SyncCovers(r);
        SetCover(r, 200, Png(r, 12));
        SyncCovers(r);
        return r;
    }

    /// <summary>Every file of the iPod's Artwork folder, by name, as a fingerprint.</summary>
    private static string ArtworkState(Rig r) => string.Join("|", Directory.GetFiles(ArtworkOf(r)).Order(StringComparer.Ordinal)
        .Select(f => Path.GetFileName(f) + ":" + IpodTransaction.Sha256Of(f)));

    private static ArtworkDbDocument CoverList(Rig r) => ArtworkDbDocument.Parse(File.ReadAllBytes(Path.Combine(ArtworkOf(r), "ArtworkDB")));

    private static long PictureBytes(Rig r) => Directory.GetFiles(ArtworkOf(r), "*.ithmb").Sum(f => new FileInfo(f).Length);

    private static ArtworkCleanupPlan? Unused(Rig r) => IpodSnapshot.Read(r.Root).Check.UnusedCovers;

    private static byte[] SongList(Rig r) => File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB"));

    private static void UnusedCovers(Check t, string dir)
    {
        using (var r = Covered(dir))
            t.True("unused covers: an iPod whose covers are all in use has none, even without a limit", Unused(r) is null && IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCleanup(r, 0))));

        using (var r = WithUnused(dir))
        {
            var unused = Unused(r);
            var perCover = CoverArt.ClassicFormats.Sum(f => (long)f.Size);
            t.True("unused covers: exactly the two replaced ones", unused is { Unused.Count: 2 } && unused.BytesFreed == 2 * perCover, $"{unused?.Unused.Count}, {unused?.BytesFreed} of {perCover} each");
            var ids = HaveCovers.Select(n => OnIpod(r, PidOf(r, n))!.ArtworkIdRef).ToHashSet();
            t.True("unused covers: none that a song points at", unused is not null && !unused.Unused.Overlaps(ids));

            var plan = IpodSyncPlanner.Plan(WithCleanup(r, unused!.BytesFreed + 1));
            t.True("unused covers: just under the limit nothing is said", plan.CleanUpCovers is null && IpodPreview.IsEmpty(plan));
            t.True("unused covers: the usual limit is 100 MB", IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCovers(r) with { CoverFormats = CoverArt.ClassicFormats })) && ArtworkCleanup.Worthwhile == 100L * 1024 * 1024);
            plan = IpodSyncPlanner.Plan(WithCleanup(r, unused.BytesFreed));
            var section = IpodPreview.Sections(plan) is [var only] ? only : null;
            t.True("unused covers: at the limit it is one ticked line under Repairs", section is { Kind: IpodPreviewKind.Repair, Lines: [{ Ticked: true, Key: IpodSyncPlanner.UnusedCoversKey, Group: IpodPageText.UnusedCovers }] });
            t.True("unused covers: the summary says it", IpodPreview.Summary(plan).StartsWith("Next sync: free up ") && IpodPreview.SummaryLines(plan) is [{ Label: "Free up" }], IpodPreview.Summary(plan));
            t.True("unused covers: not on a model whose formats aren't these, or aren't known",
                IpodSyncPlanner.Plan(WithCleanup(r) with { CoverFormats = null }).CleanUpCovers is null && IpodSyncPlanner.Plan(WithCleanup(r) with { CoverFormats = CoverArt.ClassicFormats.Skip(1).ToList() }).CleanUpCovers is null);

            var state = ArtworkState(r);
            t.True("unused covers: unticked, nothing happens to them", SyncCleaning(r, 1, IpodSyncPlanner.UnusedCoversKey) is { Synced: true, Freed: 0, Problems.Count: 0 } && ArtworkState(r) == state);

            var input = WithCleanup(r);
            IpodSyncPlan Room(long free, params string[] ticked) => IpodSyncPlanner.Plan(input with { Ipod = WithFree(input.Ipod, free), Ticked = ticked.ToHashSet() });
            plan = Room(unused.BytesNeeded - 1);
            t.True("unused covers: too little room: unticked, with the reason", plan.CleanUpCovers is { Item.Unticked: true } && IpodPreview.Sections(plan)[0].Lines[0].Detail == IpodPageText.NoRoomForCovers(unused.BytesNeeded));
            t.True("unused covers: just enough room: ticked", Room(unused.BytesNeeded).CleanUpCovers is { Item.Unticked: false });
            t.True("unused covers: never a reason that a sync doesn't fit", Room(IpodSyncPlan.SpaceReserve) is { Fits: true, FreeAfter: IpodSyncPlan.SpaceReserve });

            // The real thing.
            var before = HaveCovers.ToDictionary(n => n, n => Pictures(r, n));
            var numbers = HaveCovers.Select(n => OnIpod(r, PidOf(r, n))!.ArtworkIdRef).ToList();
            var (size, songs, next) = (PictureBytes(r), SongList(r), CoverList(r).NextImageId);
            var result = SyncCleaning(r);
            t.True("unused covers: freed, and nothing else is reported", result is { Synced: true, Incomplete: false, Added: 0, Updated: 0, Removed: 0, Repaired: 0, Problems.Count: 0 } && result.Freed == unused.BytesFreed && size - PictureBytes(r) == result.Freed,
                result.Message + string.Join(" ", result.Problems));
            t.True("unused covers: every song shows the same picture under the same number", before.Values.All(p => p is not null) && HaveCovers.All(n => Pictures(r, n) == before[n])
                && HaveCovers.Select(n => OnIpod(r, PidOf(r, n))!.ArtworkIdRef).SequenceEqual(numbers));
            t.True("unused covers: songs that shared a cover still do", numbers[0] == numbers[1] && CoverList(r).Images.Count == 2);
            t.True("unused covers: the song list has the same bytes, new covers get a new number", SongList(r).AsSpan().SequenceEqual(songs) && CoverList(r).NextImageId == next);
            t.True("unused covers: nothing left to do, nothing left behind", IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCleanup(r, 0))) && !IpodTransaction.IsUnfinished(r.Root) && result.NewPlan is { CleanUpCovers: null });
            t.True("unused covers: the backup holds the old picture files", Directory.GetFiles(result.BackupFolder!, "*.ithmb", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) == size);
            t.True("unused covers: the result line says how much", IpodPageText.ResultLine(result, DateTime.Now, System.Globalization.CultureInfo.InvariantCulture).Contains(", freed "));

            // Life goes on.
            SetCover(r, 3, Png(r, 21));
            result = SyncCovers(r);
            t.True("unused covers: a new cover afterwards goes in as always", result is { Synced: true, Problems.Count: 0 } && Pictures(r, 3) is not null && HaveCovers.All(n => Pictures(r, n) == before[n]), result.Message);
        }

        // A song that leaves in the same sync, and a cover that is replaced in it: theirs go too.
        using (var r = WithUnused(dir))
        {
            var kept = Pictures(r, 1);
            r.Library.Remove([r.Songs[200].Id]);
            var result = SyncCleaning(r);
            t.True("unused covers: last in the sync, so a song removed in it leaves no cover", result is { Synced: true, Removed: 1, Freed: > 0, Problems.Count: 0 } && CoverList(r).Images.Count == 1 && Pictures(r, 1) == kept, result.Message);
        }

        // No cover left at all: the files go.
        using (var r = WithUnused(dir))
        {
            IpodLibrarySave.Open(r.Root).Save(new IpodChangeSet { Covers = [.. HaveCovers.Select(n => new IpodCoverChange(OnIpod(r, PidOf(r, n))!.TrackId, null))] }, Convert.FromHexString(GuidHex));
            var freed = ArtworkCleanup.Run(r.Root, CoverArt.ClassicFormats, r.Work);
            t.True("unused covers: with none in use the picture files go, the list stays", freed > 0 && PictureBytes(r) == 0 && Directory.GetFiles(ArtworkOf(r), "*.ithmb").Length == 0 && CoverList(r).Images.Count == 0);
            t.True("unused covers: covers can be sent again after that", SyncCovers(r) is { Synced: true } && Pictures(r, 200) is not null);
        }

        // Pictures in more than one file of a format; only the ones that change are touched.
        using (var r = WithUnused(dir))
        {
            var save = IpodLibrarySave.Open(r.Root);
            save.MaxIthmbFileBytes = 1;
            try { save.Save(new IpodChangeSet { Covers = [new IpodCoverChange(OnIpod(r, PidOf(r, 3))!.TrackId, Png(r, 31))] }, Convert.FromHexString(GuidHex)); } catch (ArgumentException) { }
            save = IpodLibrarySave.Open(r.Root);
            save.MaxIthmbFileBytes = 640 * 320;      // one picture of the largest format
            save.Save(new IpodChangeSet { Covers = [new IpodCoverChange(OnIpod(r, PidOf(r, 3))!.TrackId, Png(r, 31))] }, Convert.FromHexString(GuidHex));
            var before = HaveCovers.Append(3).ToDictionary(n => n, n => Pictures(r, n));
            var second = Path.Combine(ArtworkOf(r), "F1060_2.ithmb");
            var (there, was) = (File.Exists(second), File.Exists(second) ? IpodTransaction.Sha256Of(second) : "");
            var freed = ArtworkCleanup.Run(r.Root, CoverArt.ClassicFormats, r.Work);
            t.True("unused covers: a second picture file without unused covers stays as it is", there && freed > 0 && IpodTransaction.Sha256Of(second) == was && before.All(b => b.Value is not null && Pictures(r, b.Key) == b.Value));
        }
    }

    private static IpodSnapshot WithFree(IpodSnapshot s, long free) => new()
    {
        Root = s.Root, Database = s.Database, Fingerprint = s.Fingerprint, NeedsRecovery = false, HasPendingPlayCounts = s.HasPendingPlayCounts,
        HeaderTimeZoneOffset = s.HeaderTimeZoneOffset, FreeBytes = free, CapacityBytes = s.CapacityBytes, Check = s.Check,
    };

    /// <summary>Anything unclear about the covers: hands off, without a word, and the sync goes on.</summary>
    private static void UnclearCovers(Check t, string dir)
    {
        void Change(Rig r, Action<ArtworkDbDocument> change)
        {
            var document = CoverList(r);
            change(document);
            File.WriteAllBytes(Path.Combine(ArtworkOf(r), "ArtworkDB"), document.Serialize());
        }
        static Chunk Picture(Chunk row) => row.Children.First(c => c.Children.Count > 0).Children[0];
        uint InUse(Rig r) => OnIpod(r, PidOf(r, 200))!.ArtworkIdRef;
        var cases = new (string What, Action<Rig> Do)[]
        {
            ("a cover in use whose picture is cut off", r => { using var f = File.OpenWrite(Path.Combine(ArtworkOf(r), "F1060_1.ithmb")); f.SetLength(f.Length - 10); }),
            ("a picture file that is gone", r => File.Delete(Path.Combine(ArtworkOf(r), "F1055_1.ithmb"))),
            ("a cover list that is damaged", r => File.WriteAllBytes(Path.Combine(ArtworkOf(r), "ArtworkDB"), File.ReadAllBytes(Path.Combine(ArtworkOf(r), "ArtworkDB"))[..300])),
            ("a picture file the list doesn't name", r => File.WriteAllBytes(Path.Combine(ArtworkOf(r), "F1099_1.ithmb"), new byte[100])),
            ("a picture in a file with another kind of name", r => Change(r, d => Picture(d.Dataset(1)!.Children[0]).Children[0] = ArtworkDbDocument.NewStringMhod(3, ":Thumbs:F1055_1.ithmb", 2))),
            ("two pictures that overlap in part", r => Change(r, d => { var p = Picture(d.Dataset(1)!.Children[0]); p.SetU32(0x14, p.U32(0x14) + 100); })),
            ("a picture of another size", r => Change(r, d => { var p = Picture(d.Dataset(1)!.Children[0]); p.SetU32(0x18, p.U32(0x18) - 2); })),
            ("a format the list doesn't declare", r => Change(r, d => d.Dataset(3)!.Children.RemoveAt(0))),
            ("two covers with one number", r => Change(r, d => d.Dataset(1)!.Children[0].SetU32(0x10, InUse(r)))),
            ("a song whose cover isn't in the list", r => Change(r, d => d.Dataset(1)!.Children.RemoveAll(c => c.U32(0x10) == InUse(r)))),
            ("a photo album in the list", r => Change(r, d => d.Dataset(2)!.Children.Add(Chunk.Create("mhba", 148)))),
        };
        foreach (var (what, doIt) in cases)
        {
            using var r = WithUnused(dir);
            var offered = Unused(r) is not null;
            doIt(r);
            var state = ArtworkState(r);
            string? refused = null;
            try { ArtworkCleanup.Run(r.Root, CoverArt.ClassicFormats, r.Work); }
            catch (Exception e) { refused = e.Message; }
            t.True($"unclear covers: {what}: not offered, and not touched", offered && Unused(r) is null && refused is not null && ArtworkState(r) == state, $"offered before {offered}, now {Unused(r) is not null}, {refused}");
            t.True($"unclear covers: {what}: the sync still works", SyncCleaning(r).Synced);
        }

        // An unused cover that is broken itself is no reason to keep it.
        using (var r = WithUnused(dir))
        {
            var before = HaveCovers.ToDictionary(n => n, n => Pictures(r, n));
            var unused = Unused(r)!.Unused.First();
            Change(r, d => Picture(d.Dataset(1)!.Children.First(c => c.U32(0x10) == unused)).SetU32(0x14, 1_000_000_000));
            t.True("unclear covers: an unused one that is broken goes like the others", ArtworkCleanup.Run(r.Root, CoverArt.ClassicFormats, r.Work) > 0 && CoverList(r).Images.Count == 2 && HaveCovers.All(n => Pictures(r, n) == before[n]));
        }
    }

    /// <summary>Stopped, failed or unplugged at any point: the covers are as they were, the sync counts, and there is a line about it.</summary>
    private static void CleanupThatFails(Check t, string dir)
    {
        using var r = WithUnused(dir);
        var state = ArtworkState(r);
        var pictures = HaveCovers.ToDictionary(n => n, n => Pictures(r, n));
        var steps = 0;
        r.Runner.PrepareCoverCleanup = tx => { steps = tx.Writes.Count + tx.Removals.Count; throw new IOException("made up"); };
        SyncCleaning(r);
        var ok = new List<string>();
        for (var step = 0; step < steps; step++)
            foreach (var crash in new[] { false, true })
            {
                var at = step;
                r.Runner.PrepareCoverCleanup = tx => { tx.SimulateCrash = crash; tx.BeforePublishStep = i => { if (i == at) throw new IOException("made up"); }; };
                var result = SyncCleaning(r);
                if (crash) IpodTransaction.Recover(r.Root);      // what the next sync starts with
                if (result is not { Synced: true, Incomplete: false, Freed: 0 } || !result.Problems.Any(p => p.Contains("made up")) || ArtworkState(r) != state || IpodTransaction.IsUnfinished(r.Root))
                    ok.Add($"step {step}, crash {crash}: {result.Message} {string.Join(" ", result.Problems)}");
            }
        t.True($"cleanup: failing or unplugged at each of its {steps} steps leaves the covers as they were, and the sync counts", steps == CoverArt.ClassicFormats.Count + 1 && ok.Count == 0, string.Join("; ", ok));

        using var stop = new CancellationTokenSource();
        r.Runner.PrepareCoverCleanup = _ => stop.Cancel();
        var input = WithCleanup(r);
        var stopped = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input, null, stop.Token);
        t.True("cleanup: Stop leaves them too, and says so", stopped is { Synced: true, Incomplete: false, Freed: 0, Problems.Count: 1 } && stopped.Problems[0].Contains("stopped") && ArtworkState(r) == state, stopped.Message + string.Join(" ", stopped.Problems));

        // Another program changes a picture file, the cover list or the song list meanwhile.
        foreach (var name in new[] { "Artwork/F1060_1.ithmb", "Artwork/ArtworkDB", "iTunes/iTunesDB" })
        {
            var file = Path.Combine(r.Root, "iPod_Control", name.Replace('/', Path.DirectorySeparatorChar));
            var was = File.ReadAllBytes(file);
            r.Runner.PrepareCoverCleanup = _ => File.WriteAllBytes(file, [.. was, 0]);
            var result = SyncCleaning(r);
            var kept = File.ReadAllBytes(file).Length == was.Length + 1;
            File.WriteAllBytes(file, was);
            t.True($"cleanup: {name} changed meanwhile: nothing is swapped", result is { Synced: true, Freed: 0, Problems.Count: > 0 } && kept && ArtworkState(r) == state, result.Message);
        }
        r.Runner.PrepareCoverCleanup = null;
        t.True("cleanup: after all that it works, with the same pictures", SyncCleaning(r) is { Synced: true, Freed: > 0, Problems.Count: 0 } && HaveCovers.All(n => Pictures(r, n) == pictures[n]));
        t.True("cleanup: no files left on the PC", Directory.GetDirectories(Path.GetTempPath(), "dockhouse-covers-*").Length == 0);
    }
}

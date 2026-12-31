using System.Diagnostics;
using DockHouse.Core.Formats;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;
using DockHouse.Presentation.Sync;
using static DockHouse.SelfTest.IpodSyncRunnerTests;
using static DockHouse.SelfTest.IpodSyncScenario;

namespace DockHouse.SelfTest;

/// <summary>Song files that are gone from the iPod.</summary>
public static partial class IpodRepairTests
{
    private static readonly int[] AllSongs = Enumerable.Range(1, 12).ToArray();

    /// <summary>Where the fake iPod keeps song n (MakeRig).</summary>
    private static string FileOf(Rig r, int n) => Path.Combine(r.Root, "iPod_Control", "Music", $"F0{n % 4}", $"T{n:000}.mp3");

    /// <summary>Where song n is now, or null when its file isn't there.</summary>
    private static string? Now(Rig r, int n)
    {
        var path = IpodDevice.LocationToPath(r.Root, OnIpod(r, Pid(n))!.Location!);
        return File.Exists(path) ? path : null;
    }

    private static IpodCheck CheckOf(Rig r) => IpodSnapshot.Read(r.Root).Check;

    /// <summary>All that a repair must not change: every song's details, and every playlist's songs in order.</summary>
    private static string Rest(Rig r)
    {
        var db = IpodSnapshot.Read(r.Root).Database;
        var pid = db.Tracks.ToDictionary(x => x.TrackId, x => x.DbTrackId);
        return string.Join("\n", db.Tracks.Select(x => $"{x.DbTrackId:x} {x.Title} {x.Artist} {x.Album} {x.PlayCount} {x.Rating} {x.LastPlayedRaw} {x.DateAddedRaw} {x.SkipCount} {x.HasArtwork} {x.ArtworkIdRef}"))
            + "\n" + string.Join("\n", db.Playlists.GroupBy(p => p.PlaylistId).Select(g => $"{g.Key:x} {g.First().Name}: {string.Join(",", g.First().Items.Select(i => pid[i.TrackId].ToString("x")))}"));
    }

    /// <summary>A fake iPod synced once with these songs in the library.</summary>
    private static Rig Synced(string dir, IReadOnlyCollection<int> songs, bool withPlayCounts = false)
    {
        var r = MakeRig(dir, songs, 0, withPlayCounts);
        var input = Input(r, noRecord: true);
        r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        // The iPod's plays change the library's smart playlists, which go to the iPod next time.
        if (withPlayCounts) r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input = Input(r)), input);
        return r;
    }

    private static void TheCheck(Check t, string dir)
    {
        using var r = MakeRig(dir, [], 0, withPlayCounts: false);
        t.True("check: a healthy iPod has nothing wrong", CheckOf(r) is { MissingFiles.Count: 0, Unlisted.Count: 0, EmptyEntries.Count: 0, Unreadable: null });
        File.Delete(FileOf(r, 1));
        File.WriteAllBytes(FileOf(r, 2), []);
        File.WriteAllText(FileOf(r, 3), "another size than the list says");
        File.Move(FileOf(r, 5), FileOf(r, 5).Replace("T005.mp3", "t005.MP3"));
        t.True("check: gone and empty files are missing; another size, or other capitals, are fine",
            CheckOf(r).MissingFiles.SetEquals([Pid(1), Pid(2)]) && CheckOf(r).Unlisted.Count == 0);
        var folder = Path.GetDirectoryName(FileOf(r, 4))!;
        foreach (var name in new[] { "Extra.m4a", "notes.txt", "._T004.mp3", "Film.m4v" }) File.WriteAllText(Path.Combine(folder, name), "x");
        t.True("check: only a music file no song uses is unlisted", CheckOf(r).Unlisted.Select(f => Path.GetFileName(f.Path)).SequenceEqual(["Extra.m4a"]));

        var db = IpodSnapshot.Read(r.Root).Database;
        t.True("check: while an earlier sync is unfinished nothing is unlisted", IpodCheck.Run(r.Root, db, unfinished: true) is { Unlisted.Count: 0, MissingFiles.Count: 2 });
        const int crc = unchecked((int)0x80070017);
        var damaged = IpodCheck.Run(r.Root, db, false, _ => throw new IOException("Data error (cyclic redundancy check).", crc));
        t.True("check: a damaged disk is said, and nothing else is guessed", damaged is { Unreadable: not null, MissingFiles.Count: 0, Unlisted.Count: 0 });
        var partly = IpodCheck.Run(r.Root, db, false, _ => Broken());
        t.True("check: also when only one folder can't be read", partly is { Unreadable: not null, MissingFiles.Count: 0 });
        foreach (var e in new Exception[] { new UnauthorizedAccessException(), new IOException("The device is not ready."), new InvalidOperationException() })
            t.True($"check: any other trouble ({e.GetType().Name}) says nothing at all", IpodCheck.Run(r.Root, db, false, _ => throw e) is { Unreadable: null, MissingFiles.Count: 0, Unlisted.Count: 0 });
        t.True("check: an iPod that was just unplugged has no missing songs", IpodCheck.Run(Path.Combine(r.Work, "nowhere"), db, false).MissingFiles.Count == 0);

        Directory.Delete(Path.Combine(r.Root, "iPod_Control", "Music"), true);
        t.True("check: without its music folder every song is missing", CheckOf(r).MissingFiles.Count == 12);

        static IEnumerable<IpodMusicFile> Broken()
        {
            yield return new IpodMusicFile("x", 1);
            throw new IOException("The file or directory is corrupted and unreadable.", unchecked((int)0x80070570));
        }
    }

    private static void CheckSpeed(Check t, string dir)
    {
        const string root = @"C:\made-up-ipod";
        var files = Enumerable.Range(0, 20_000).Select(i => new IpodMusicFile(Path.Combine(root, "iPod_Control", "Music", $"F{i % 50:00}", $"{i:X4}.m4a"), 5_000_000)).ToList();
        var work = Directory.CreateTempSubdirectory("dockhouse-check-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(work, "iPod_Control", "Music"));
            var here = files.Select(f => f with { Path = f.Path.Replace(root, work) }).ToList();
            var real = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb")));
            var template = Enumerable.Range(0, 20_000).Select(i => new IpodTrack
            {
                TrackId = (uint)i + 1, DbTrackId = (ulong)i + 1, Strings = new Dictionary<int, string> { [MhodType.Location] = $":iPod_Control:Music:F{i % 50:00}:{i:X4}.m4a" },
            }).ToList();
            var db = new ITunesDatabase { Header = real.Header, DatasetTypes = [], Albums = [], Tracks = template, Playlists = [] };
            var clock = Stopwatch.StartNew();
            var check = IpodCheck.Run(work, db, false, _ => here);
            t.True("check: 20,000 songs are compared in well under half a second", check is { MissingFiles.Count: 0, Unlisted.Count: 0 } && clock.ElapsedMilliseconds < 500, $"{clock.ElapsedMilliseconds} ms, {check.MissingFiles.Count} missing");
        }
        finally { Directory.Delete(work, true); }
    }

    private static void MissingSongComesBack(Check t, string dir)
    {
        using var r = Synced(dir, AllSongs, withPlayCounts: true);
        var before = Rest(r);
        var others = AllSongs.Where(n => n is not 3 and not 4).ToDictionary(n => n, n => File.ReadAllText(Now(r, n)!));
        File.Delete(FileOf(r, 3));
        File.WriteAllBytes(FileOf(r, 4), []);
        var input = Input(r);
        var plan = IpodSyncPlanner.Plan(input);
        t.True("missing: both songs are repaired, ticked, and nothing else happens", plan is { Repair.Count: 2, Update.Count: 0, ReplaceAudio.Count: 0, Remove.Count: 0, Gone.Count: 0, Add.Count: 0, MissingWarning: null }
            && plan.Repair.All(x => !x.Item.Unticked) && plan.Repair[0].Item.Key == IpodSyncPlanner.RepairKey(r.Songs[3].Id));
        var sent = plan.Repair.Sum(x => x.Item.Bytes);
        t.True("missing: the lost files' old size isn't counted as room", sent > 0 && plan.FreeAfter == input.Ipod.FreeBytes - sent);
        var section = IpodPreview.Sections(plan)[0];
        t.True("missing: Repairs is the overview's first section", section is { Kind: IpodPreviewKind.Repair, Title: "Repairs", CanUntick: true } && section.Lines.All(l => l.Detail == "copied again" && l.Group == IpodPageText.MissingFiles));
        t.True("missing: the page names it", IpodPreview.Summary(plan) == "Next sync: repair 2" && IpodPreview.SummaryLines(plan) is [{ Label: "Repair", Count: "2" }], IpodPreview.Summary(plan) + " / " + string.Join(", ", IpodPreview.SummaryLines(plan)));
        var tree = IpodOverviewTree.Make([section])[0];
        t.True("missing: the heading says what is wrong, and how many", tree.Children is [{ Title: IpodPageText.MissingFiles, Detail: "2 songs", Ticked: true }]);

        var result = r.Runner.Run(r.Root, plan, input);
        t.True("missing: the sync says what it repaired", result is { Synced: true, Repaired: 2, Updated: 0, Added: 0, Removed: 0, Problems.Count: 0 }
            && result.Message == "Synced: 0 added, 0 updated, 0 removed, 2 repaired." && IpodPageText.ResultLine(result, DateTime.Now, System.Globalization.CultureInfo.InvariantCulture).Contains("removed 0, repaired 2."), result.Message);
        t.True("missing: the files are the library's", new[] { 3, 4 }.All(n => Now(r, n) is { } f && File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(r.Songs[n].Path))));
        t.True("missing: the empty file is gone", !File.Exists(FileOf(r, 4)) || Now(r, 4) == FileOf(r, 4));
        t.True("missing: plays, ratings, dates, covers and playlists are exactly as before", Rest(r) == before, string.Join(" | ", Rest(r).Split('\n').Except(before.Split('\n')).Concat(before.Split('\n').Except(Rest(r).Split('\n'))).Take(6)));
        t.True("missing: every other song's file is untouched", others.All(o => File.ReadAllText(Now(r, o.Key)!) == o.Value));
        t.True("missing: nothing is left to do", IpodPreview.IsEmpty(IpodSyncPlanner.Plan(Input(r))) && result.NewPlan is { } next && IpodPreview.IsEmpty(next));
    }

    private static void WhatIsOffered(Check t, string dir)
    {
        // Song 12 isn't in the library.
        using (var r = Synced(dir, AllSongs[..11]))
        {
            File.Delete(FileOf(r, 12));
            File.Delete(FileOf(r, 1));
            r.Tags.ApplyAsync([r.Songs[1].Id], new TagEdit { Title = "New title" }).GetAwaiter().GetResult();
            var plan = IpodSyncPlanner.Plan(Input(r));
            t.True("offered: a missing song with other changes is one entry, under Repairs", plan is { Repair.Count: 1, Update.Count: 0 });
            t.True("offered: the first sync kept song 12, so it isn't asked about", plan.Gone.Count + plan.Review.Count <= 1);

            var record = r.Records.Load(Identity)!;
            record.KeptUnmatched.Clear();
            r.Records.Save(Identity, record);
            var goneKey = IpodSyncPlanner.GoneKey(Pid(12));
            plan = IpodSyncPlanner.Plan(Input(r));
            t.True("offered: a missing song that isn't in the library can leave the list, unticked, and isn't in Review",
                plan is { Gone.Count: 1, Remove.Count: 0, Review.Count: 0, IsBigRemoval: false, Warning: null } && plan.Gone[0].Item is { Unticked: true, Bytes: 0 } && plan.Gone[0].Item.Key == goneKey);
            t.True("offered: that is the overview's last heading in Repairs", IpodOverviewTree.Make(IpodPreview.Sections(plan))[0].Children.Select(c => c.Title).SequenceEqual([IpodPageText.MissingFiles, IpodPageText.MissingAndNotInLibrary]));

            // The repair unticked: the title still goes.
            var input = Input(r, unticked: new HashSet<string> { IpodSyncPlanner.RepairKey(r.Songs[1].Id) });
            plan = IpodSyncPlanner.Plan(input);
            t.True("offered: unticked, the song's other changes go as usual", plan.Repair is [{ Item.Unticked: true }] && plan.Update is [{ Item.Unticked: false }]);
            var result = r.Runner.Run(r.Root, plan, input);
            t.True("offered: that sync works", result is { Synced: true, Updated: 1, Repaired: 0, Removed: 0 } && OnIpod(r, Pid(1))!.Title == "New title" && Now(r, 1) is null, result.Message);
            plan = IpodSyncPlanner.Plan(Input(r));
            t.True("offered: the repair is offered again, the title isn't sent twice", plan is { Repair.Count: 1, Update.Count: 0 } && !plan.Repair[0].Item.Unticked);
            t.True("offered: song 12, left alone, is remembered as kept", plan is { Gone.Count: 0, Kept.Count: 1, Review.Count: 0 }
                && IpodPreview.Sections(plan).Single(s => s.Kind == IpodPreviewKind.KeptOnIpod).Lines.Single().Detail == "its file is missing");

            // Ticked: it leaves the list.
            record = r.Records.Load(Identity)!;
            record.KeptUnmatched.Clear();
            r.Records.Save(Identity, record);
            input = Input(r) with { Ticked = new HashSet<string> { goneKey } };
            plan = IpodSyncPlanner.Plan(input);
            result = r.Runner.Run(r.Root, plan, input);
            t.True("offered: ticked, it leaves the iPod's list and nothing else does", result is { Synced: true, Removed: 1, Repaired: 1 } && OnIpod(r, Pid(12)) is null
                && IpodSnapshot.Read(r.Root).Database.Tracks.Count == 11 && plan.Warning is null, result.Message);
            t.True("offered: nothing is left to do", IpodPreview.IsEmpty(IpodSyncPlanner.Plan(Input(r))));
        }
        // A new audio file and a missing one at the same time; and one that can't be sent.
        using (var r = Synced(dir, AllSongs))
        {
            foreach (var n in new[] { 1, 2 }) File.Delete(FileOf(r, n));
            r.Library.Update([r.Songs[1].Id], x => (x.FileSize, x.Bitrate) = (x.FileSize + 1, x.Bitrate + 64));
            File.Delete(r.Songs[2].Path);
            var plan = IpodSyncPlanner.Plan(Input(r));
            t.True("offered: a changed audio file too is still one entry", plan.Repair is [{ } one] && one.Song.Id == r.Songs[1].Id && plan is { ReplaceAudio.Count: 0, Update.Count: 0 });
            t.True("offered: a song whose library file is gone as well is skipped, with the reason", plan.Skipped is [{ } skipped] && skipped.Song.Id == r.Songs[2].Id && skipped.Reason.Length > 0);
            var input = Input(r);
            t.True("offered: and doesn't stop the sync", r.Runner.Run(r.Root, plan, input) is { Synced: true, Repaired: 1 } && Now(r, 1) is not null && Now(r, 2) is null);
            t.True("offered: a song removed from the library is removed as always, freeing nothing",
                r.Library.Remove([r.Songs[2].Id]) is var _ && IpodSyncPlanner.Plan(Input(r)) is { Remove: [{ Item.Bytes: 0, Item.Unticked: false }], Gone.Count: 0, BytesToRemove: 0 });
        }
        // Found on the iPod in this very sync (no notes yet).
        using (var r = MakeRig(dir, AllSongs, 0, withPlayCounts: false))
        {
            File.Delete(FileOf(r, 7));
            var input = Input(r, noRecord: true);
            var plan = IpodSyncPlanner.Plan(input);
            t.True("offered: on a first sync too", plan.Repair is [{ } one] && one.Song.Id == r.Songs[7].Id
                && r.Runner.Run(r.Root, plan, input) is { Synced: true, Repaired: 1 } && IpodPreview.IsEmpty(IpodSyncPlanner.Plan(Input(r))));
        }
    }

    /// <summary>Over the limit: a disk may be failing, so nothing is copied unless the person asks.</summary>
    private static void ManyMissing(Check t, string dir)
    {
        var db = ITunesDbReader.Read(Convert.FromBase64String(File.ReadAllText(Path.Combine(dir, "captured-album-index-36.b64"))));
        var work = Directory.CreateTempSubdirectory("dockhouse-many-").FullName;
        try
        {
            var file = Path.Combine(work, "a.mp3");
            WriteMp3(file, 1);
            var size = new FileInfo(file).Length;
            var library = Enumerable.Range(1, 30).Select(i => new Track { Id = i, Path = file, FileSize = size, Title = "Song " + i, Artist = "A", Format = AudioFormat.Mp3, SampleRate = 44100, Bitrate = 128, DurationMs = 1000 }).ToList();
            var record = new IpodDeviceRecord();
            for (var i = 0; i < 30; i++) record.Songs.Add(LinkOf(library[i], db.Tracks[i].DbTrackId));
            IpodSyncPlan With(int missing, params string[] ticked)
            {
                var snap = Snapshot(db, 50_000_000_000);
                snap = new IpodSnapshot
                {
                    Root = snap.Root, Database = db, Fingerprint = "fp", NeedsRecovery = false, HasPendingPlayCounts = false, HeaderTimeZoneOffset = default, FreeBytes = snap.FreeBytes, CapacityBytes = snap.CapacityBytes,
                    Check = new IpodCheck { MissingFiles = db.Tracks.Take(missing).Select(x => x.DbTrackId).ToHashSet() },
                };
                return IpodSyncPlanner.Plan(new IpodSyncInput(library, [], library.Select(x => x.Id).ToHashSet(), snap, record, new HashSet<string>(), new Dictionary<ulong, ReviewChoice>(), _ => null) { Ticked = ticked.ToHashSet() });
            }
            t.True("many: 25 missing songs are repaired without further ado", With(25) is { Repair.Count: 25, MissingWarning: null } few && few.Repair.All(x => !x.Item.Unticked));
            var many = With(26);
            t.True("many: with 26 nothing is ticked, and the warning says how many",
                many.Repair.Count == 26 && many.Repair.All(x => x.Item.Unticked) && many.MissingWarning == "26 songs appear to be missing from this iPod. This can be a warning sign of disk failure. Select them under Repairs if you want to copy them again.");
            t.True("many: the page doesn't call that up to date", !IpodPreview.IsEmpty(many));
            var chosen = With(26, IpodSyncPlanner.RepairKey(1), IpodSyncPlanner.RepairKey(2));
            t.True("many: the ones the person ticks are copied, and the warning stays", chosen.Repair.Count(x => !x.Item.Unticked) == 2 && chosen.MissingWarning is not null);
            t.True("many: the warning also counts songs that aren't in the library", With(36).MissingWarning!.StartsWith($"{Math.Min(36, db.Tracks.Count)} songs", StringComparison.Ordinal));
        }
        finally { Directory.Delete(work, true); }
    }

    private static void SelectedMusic(Check t, string dir)
    {
        using var r = MakeRig(dir, AllSongs, 0, withPlayCounts: false);
        var chosen = new IpodSelection { AlbumKeys = [r.Songs[1].AlbumKey] };
        var on = AllSongs.Where(n => r.Songs[n].AlbumKey == r.Songs[1].AlbumKey).ToList();
        var off = AllSongs.First(n => !on.Contains(n));
        File.Delete(FileOf(r, 1));
        File.Delete(FileOf(r, off));
        var plan = IpodSyncPlanner.Plan(Input(r, IpodSyncMode.Selected, noRecord: true, selection: chosen));
        t.True("selected: only a chosen song is repaired; another one in the library is left alone", plan.Repair is [{ } one] && one.Song.Id == r.Songs[1].Id && plan is { Gone.Count: 0, Remove.Count: 0 });
    }

    private static void InBatches(Check t, string dir)
    {
        using (var r = Synced(dir, AllSongs))
        {
            foreach (var n in AllSongs[..7]) File.Delete(FileOf(r, n));
            var before = Rest(r);
            var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked), _ => TestModels.Classic, r.BackupRoot, batchSongs: 3);
            // Stopped after the first batch.
            using var stop = new CancellationTokenSource();
            var input = Input(r);
            var saves = 0;
            var result = runner.Run(r.Root, IpodSyncPlanner.Plan(input), input, new Inline(p => { if (p.Step.StartsWith("Saving DockHouse", StringComparison.Ordinal) && ++saves == 1) stop.Cancel(); }), stop.Token);
            t.True("batches: stopped after the first, its songs stay repaired", result is { Synced: true, Incomplete: true } && AllSongs[..7].Count(n => Now(r, n) is not null) == 3, result.Message);
            input = Input(r);
            var plan = IpodSyncPlanner.Plan(input);
            t.True("batches: the other four are still offered", plan is { Repair.Count: 4, ReplaceAudio.Count: 0, Update.Count: 0 });
            result = runner.Run(r.Root, plan, input);
            t.True("batches: the next sync does them in two saves", result is { Synced: true, Repaired: 4, Updated: 0, Incomplete: false } && AllSongs.All(n => Now(r, n) is not null) && Rest(r) == before, result.Message);
            t.True("batches: nothing is left to do", IpodPreview.IsEmpty(IpodSyncPlanner.Plan(Input(r))));
        }
        // Converted again; one can't be.
        using (var r = Synced(dir, AllSongs))
        {
            foreach (var n in new[] { 1, 2 }) File.Delete(FileOf(r, n));
            var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked), _ => TestModels.Classic, r.BackupRoot,
                new IpodSyncBatchTests.Mp3Converter(failId: r.Songs[2].Id), tempRoot: r.Work);
            IpodSyncInput Convert() => Input(r) with { FormatFor = s => s.Id == r.Songs[1].Id || s.Id == r.Songs[2].Id ? IpodSyncBatchTests.Mp3 : FormatInfo.PlanForIpod(s) };
            var input = Convert();
            var result = runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            t.True("converting: one that fails is listed and the rest is repaired", result is { Synced: true, Repaired: 1, Problems.Count: 1 } && Now(r, 1) is not null && Now(r, 2) is null, result.Message + string.Join(" ", result.Problems));
            t.True("converting: it is offered again", IpodSyncPlanner.Plan(Convert()) is { Repair: [{ Item.Unticked: false }], Update.Count: 0 });
        }
    }

    /// <summary>averyislost, Dec 31 2026: only large problems may stop a sync.</summary>
    private static void SmallTroubleNeverStopsASync(Check t, string dir)
    {
        using (var r = Synced(dir, AllSongs))
        {
            var input = Input(r);
            var plan = IpodSyncPlanner.Plan(input);
            File.Delete(FileOf(r, 6));
            var result = r.Runner.Run(r.Root, plan, input);
            t.True("never stops: a file that goes missing after the preview", result.Synced && result.NewPlan is { Repair.Count: 1 }, result.Message);
            input = Input(r);
            plan = IpodSyncPlanner.Plan(input);
            File.WriteAllText(FileOf(r, 6), "it is back");
            result = r.Runner.Run(r.Root, plan, input);
            t.True("never stops: a file that comes back after the preview", result.Synced && Now(r, 6) is not null && CheckOf(r).MissingFiles.Count == 0, result.Message);
        }
        using (var r = Synced(dir, AllSongs[..11]))
        {
            // Ticked to leave the list, but its file is there again: never deleted.
            var record = r.Records.Load(Identity)!;
            record.KeptUnmatched.Clear();
            r.Records.Save(Identity, record);
            var bytes = File.ReadAllBytes(FileOf(r, 12));
            File.Delete(FileOf(r, 12));
            var input = Input(r) with { Ticked = new HashSet<string> { IpodSyncPlanner.GoneKey(Pid(12)) } };
            var plan = IpodSyncPlanner.Plan(input);
            File.WriteAllBytes(FileOf(r, 12), bytes);
            var result = r.Runner.Run(r.Root, plan, input);
            t.True("never deletes: a song ticked as gone whose file is there again", plan.Gone is [{ Item.Unticked: false }] && result is { Synced: true, Removed: 0 } && Now(r, 12) is not null, result.Message);
        }
        using (var r = Synced(dir, AllSongs[..10]))
        {
            // One of everything at once.
            foreach (var n in new[] { 1, 11 }) File.Delete(FileOf(r, n));
            File.WriteAllBytes(FileOf(r, 2), []);
            File.WriteAllText(Path.Combine(r.Root, "iPod_Control", "Music", "F00", "Stray.mp3"), "stray");
            BreakSecondEntry(r, Mix);
            r.Library.Remove([r.Songs[3].Id]);
            var input = Input(r);
            var result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            t.True("never stops: one of everything at once", result is { Synced: true, Removed: 1, Problems.Count: 0 } && Now(r, 1) is not null && Now(r, 2) is not null, result.Message + string.Join(" ", result.Problems));
            t.True("never stops: a stray file is left where it is", File.Exists(Path.Combine(r.Root, "iPod_Control", "Music", "F00", "Stray.mp3")));
        }
        using (var r = Synced(dir, AllSongs))
        {
            // The whole music folder is gone: a sync still works, and says so.
            Directory.Delete(Path.Combine(r.Root, "iPod_Control", "Music"), true);
            var input = Input(r);
            var result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            t.True("never stops: the whole music folder gone", result is { Synced: true, Repaired: 12 } && AllSongs.All(n => Now(r, n) is not null), result.Message);
        }
    }

    private sealed class Inline(Action<IpodSyncProgress> report) : IProgress<IpodSyncProgress>
    {
        public void Report(IpodSyncProgress value) => report(value);
    }
}

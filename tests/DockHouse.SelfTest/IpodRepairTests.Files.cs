using DockHouse.Core.Tags;
using DockHouse.IPod.ArtworkDb;
using DockHouse.IPod.Device;
using DockHouse.Presentation.Sync;
using static DockHouse.SelfTest.IpodSyncRunnerTests;

namespace DockHouse.SelfTest;

/// <summary>Files on this PC that go wrong during a sync, and covers that can't be sent for now.</summary>
public static partial class IpodRepairTests
{
    private static void AddSong(Rig r, int n)
    {
        var track = r.Scenario.File(n);
        WriteMp3(track.Path, n);
        track.FileSize = new FileInfo(track.Path).Length;
        r.Library.AddOrUpdateFromScan([track]);
        r.Songs[n] = track;
    }

    private static string All(IpodSyncResult r) => r.Message + " | " + string.Join(" | ", r.Problems);

    private static void CoverTrouble(Check t, string dir)
    {
        // The iPod's cover list looks fine, but has no numbers left for a new cover: found out only while the change is made up.
        using (var r = Covered(dir))
        {
            var list = Path.Combine(ArtworkOf(r), "ArtworkDB");
            var good = File.ReadAllBytes(list);
            var document = ArtworkDbDocument.Parse(good);
            var last = document.Dataset(1)!.Children.Last(c => c.Marker == "mhii");
            var full = last.Clone();
            full.SetU32(0x10, uint.MaxValue);
            document.Dataset(1)!.Children.Add(full);
            File.WriteAllBytes(list, document.Serialize());
            var broken = File.ReadAllBytes(list);
            AddSong(r, 300);
            SetCover(r, 300, Png(r, 10));
            var result = SyncCovers(r);
            t.True("cover trouble: the song goes without its cover, and it is said", result is { Synced: true, Added: 1, Problems.Count: 1 } && result.Problems[0].Contains(r.Songs[300].DisplayTitle), All(result));
            t.True("cover trouble: the cover list is left as it was", File.ReadAllBytes(list).AsSpan().SequenceEqual(broken));
            t.True("cover trouble: the other covers are still there", HaveCovers.All(n => Pictures(r, n) is not null));
            File.WriteAllBytes(list, good);
            t.True("cover trouble: the cover is offered again", IpodSyncPlanner.Plan(WithCovers(r)).RepairCovers is [{ } one] && one.Song.Id == r.Songs[300].Id);
            result = SyncCovers(r);
            t.True("cover trouble: once the iPod can take it, it is sent", result is { Synced: true, Problems.Count: 0 } && Pictures(r, 300) is not null && IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCovers(r))), All(result));
        }
        using (var r = Covered(dir))
        {
            var list = Path.Combine(ArtworkOf(r), "ArtworkDB");
            var good = File.ReadAllBytes(list);
            File.WriteAllBytes(list, good[..200]);
            AddSong(r, 300);
            SetCover(r, 300, Png(r, 10));
            SyncCovers(r);
            var quiet = IpodSyncPlanner.Plan(WithCovers(r));
            t.True("damaged cover list: said once, not offered again while it is damaged", quiet is { RepairCovers.Count: 0, Update.Count: 0 } && SyncCovers(r).Problems.Count == 0,
                IpodPreview.Summary(quiet) + string.Join(" ", IpodPreview.Sections(quiet).Select(s => s.Kind + ": " + string.Join(",", s.Lines.Select(l => l.ToString())))));
            File.WriteAllBytes(list, good);
            t.True("damaged cover list: put right, the cover follows", SyncCovers(r) is { Synced: true, Problems.Count: 0 } && Pictures(r, 300) is not null);
        }
        // The cover was there for the preview, and can't be read at the sync.
        using (var r = Covered(dir))
        {
            var was = Pictures(r, 200);
            SetCover(r, 200, Png(r, 7));
            var input = WithCovers(r);
            var plan = IpodSyncPlanner.Plan(input);
            var song = r.Library.Get(r.Songs[200].Id)!;
            var file = File.ReadAllBytes(song.Path);
            using (new FileStream(song.Path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var result = r.Runner.Run(r.Root, plan, input);
                t.True("unreadable cover: the sync goes on, the iPod keeps the cover it has, and it is said", result is { Synced: true, Problems.Count: 1 } && Pictures(r, 200) == was, All(result));
            }
            var again = SyncCovers(r);
            t.True("unreadable cover: the next sync sends it", again is { Synced: true, Problems.Count: 0 } && Pictures(r, 200) is { } now && now != was && IpodPreview.IsEmpty(IpodSyncPlanner.Plan(WithCovers(r))), All(again));
        }
        // Read at the second try.
        using (var r = Covered(dir))
        {
            var song = r.Library.Get(r.Songs[200].Id)!;
            var held = new FileStream(song.Path, FileMode.Open, FileAccess.Read, FileShare.None);
            var release = Task.Run(() => { Thread.Sleep(60); held.Dispose(); });
            var (image, unreadable) = IpodTrackMapper.ReadCover(song);
            release.Wait();
            t.True("unreadable cover: read at the second try", image is { Length: > 0 } && !unreadable);
        }
    }

    private static void SongsThatVanish(Check t, string dir)
    {
        var ways = new (string What, string Reason, Action<string> Do)[]
        {
            ("is deleted", "its file is missing", File.Delete),
            ("becomes empty", "its file is empty", p => File.WriteAllBytes(p, [])),
            ("gets another size", "its file changed since the preview", p => File.AppendAllText(p, "more")),
        };
        foreach (var (what, reason, act) in ways)
        {
            using var r = MakeRig(dir, AllSongs, newSongs: 3, withPlayCounts: false);
            var gym = r.Library.CreatePlaylist("Gym");
            r.Library.AddToPlaylist(gym.Id, [r.Songs[1].Id, r.Songs[200].Id, r.Songs[201].Id, r.Songs[202].Id]);
            var input = Input(r, noRecord: true);
            var plan = IpodSyncPlanner.Plan(input);
            act(r.Songs[201].Path);
            var result = r.Runner.Run(r.Root, plan, input);
            var on = r.Records.Load(Identity)!.Playlists.Single(p => p.LibraryPlaylistId == gym.Id).IpodPlaylistId;
            t.True($"a new song {what} before the sync: named, the rest goes, its playlist too", result is { Synced: true, Incomplete: false, Added: 2, Problems.Count: 1 }
                && result.Problems[0].Contains(r.Songs[201].DisplayTitle) && result.Problems[0].Contains(reason) && Listed(r, on).Length == 3, All(result));
            t.True($"a new song {what}: nothing of it is on the iPod", CheckOf(r) is { MissingFiles.Count: 0, Unlisted.Count: 0 } && r.Records.Load(Identity)!.Songs.All(l => l.LibraryTrackId != r.Songs[201].Id));
            WriteMp3(r.Songs[201].Path, 1);
            r.Library.Update([r.Songs[201].Id], x => x.FileSize = new FileInfo(x.Path).Length);
            input = Input(r);
            result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            t.True($"a new song {what}: once it is back the next sync sends it", result is { Synced: true, Added: 1, Problems.Count: 0 } && Listed(r, on).Length == 4, All(result));
        }

        // While the files are being copied, after every check before it.
        foreach (var (what, act) in new (string, Action<string>)[]
        {
            ("is deleted", File.Delete),
            ("changes", p => { var b = File.ReadAllBytes(p); b[^1] ^= 1; File.WriteAllBytes(p, b); File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(5)); }),
        })
        {
            using var r = MakeRig(dir, AllSongs, newSongs: 3, withPlayCounts: false);
            var input = Input(r, noRecord: true);
            var plan = IpodSyncPlanner.Plan(input);
            var done = false;
            var result = r.Runner.Run(r.Root, plan, input, new Inline(p =>
            {
                if (done || p.Current != r.Songs[200].Title) return;
                done = true;
                act(r.Songs[202].Path);
            }));
            t.True($"a song {what} while others are copied: the rest goes and the iPod is whole", done && result is { Synced: true, Incomplete: false } && result.Added == 2 && result.Problems.Count == 1
                && CheckOf(r) is { MissingFiles.Count: 0, Unlisted.Count: 0 } && !IpodTransaction.IsUnfinished(r.Root), All(result));
        }

        using (var r = Synced(dir, AllSongs))
        {
            // New audio for a song that is on the iPod: without it, the iPod keeps the old file.
            r.Library.Update([r.Songs[4].Id], x => { x.DurationMs += 5000; x.Bitrate += 64; x.FileModifiedUtc = x.FileModifiedUtc.AddMinutes(1); });
            var old = Now(r, 4);
            var input = Input(r);
            var plan = IpodSyncPlanner.Plan(input);
            File.Delete(r.Songs[4].Path);
            var result = r.Runner.Run(r.Root, plan, input);
            t.True("new audio that vanishes: the iPod keeps the old file, and it is said", plan.ReplaceAudio.Count == 1 && result is { Synced: true, Problems.Count: 1 } && old is not null && Now(r, 4) == old, All(result));
        }
        using (var r = MakeRig(dir, AllSongs, newSongs: 5, withPlayCounts: false))
        {
            var input = Input(r, noRecord: true);
            var plan = IpodSyncPlanner.Plan(input);
            for (var n = 200; n < 205; n++) File.Delete(r.Songs[n].Path);
            var result = r.Runner.Run(r.Root, plan, input);
            t.True("the whole music drive goes away: one line for all of them, and the sync still ends well", result is { Synced: true, Added: 0, Problems.Count: 1 } && result.Problems[0].Contains("and 2 more"), All(result));
        }
        using (var r = MakeRig(dir, AllSongs, newSongs: 2, withPlayCounts: false))
        {
            // The iPod's own trouble is no reason to leave songs out one by one.
            var input = Input(r, noRecord: true);
            var plan = IpodSyncPlanner.Plan(input);
            var before = File.ReadAllBytes(IpodSongList.PathOn(r.Root));
            using var held = new FileStream(IpodSongList.PathOn(r.Root), FileMode.Open, FileAccess.Read, FileShare.Read);
            var result = r.Runner.Run(r.Root, plan, input);
            t.True("the iPod's song list can't be replaced: that still stops, with nothing changed", !result.Synced && File.ReadAllBytes(IpodSongList.PathOn(r.Root)).AsSpan().SequenceEqual(before) && CheckOf(r).Unlisted.Count == 0, All(result));
        }
    }
}

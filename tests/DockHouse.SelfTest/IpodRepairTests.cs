using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;
using DockHouse.Presentation.Sync;
using static DockHouse.SelfTest.IpodSyncRunnerTests;

namespace DockHouse.SelfTest;

/// <summary>What the normal sync finds broken on an iPod and repairs, on fake iPods in a temp folder.</summary>
public static partial class IpodRepairTests
{
    private const ulong Mix = 0xBBBB;

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("Repairs in the sync (fake iPod):");
        EmptyEntriesLikeIOpenPod(t, dir);
        EmptyEntriesNeverStopASync(t, dir);
        TheCheck(t, dir);
        CheckSpeed(t, dir);
        MissingSongComesBack(t, dir);
        WhatIsOffered(t, dir);
        ManyMissing(t, dir);
        SelectedMusic(t, dir);
        InBatches(t, dir);
        SmallTroubleNeverStopsASync(t, dir);
        LostCovers(t, dir);
        BadCoversNeverStopASync(t, dir);
        NoRoomForRepairs(t, dir);
        CoverTrouble(t, dir);
        SongsThatVanish(t, dir);
        UnusedCovers(t, dir);
        UnclearCovers(t, dir);
        CleanupThatFails(t, dir);
        await UnlistedFiles(t, dir);
        DeletingFiles(t, dir);
        await Task.CompletedTask;
    }

    // ---------- playlists with entries that name no song ----------

    /// <summary>Against iOpenPod 2.1.4 (tests/tools/make_ipod_tidy_fixtures.py): it keeps such entries, so it is given the tidied list.</summary>
    private static void EmptyEntriesLikeIOpenPod(Check t, string dir)
    {
        byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(dir, $"mm-style{name}.itdb"));
        foreach (var start in new[] { "", ".pl-create" })
        {
            var tidy = ITunesDbDocument.Load(Bytes(start + ".empty"));
            var gone = tidy.RemoveEmptyEntries();
            t.True($"empty entries{start}: one is taken out, counted once", gone.Count == 1 && gone[Mix] == 1);
            Same($"empty entries{start}: exactly that entry goes", tidy.Write(), ITunesDbDocument.Load(Bytes(start + ".tidied")).Write());
            foreach (var (change, edit) in new (string, Action<ITunesDbDocument>)[]
            {
                ("rename", d => d.SetPlaylist(Mix, "Mix Renamed", null)),
                ("reorder", d => d.SetPlaylist(Mix, null, [1, 11, 3])),
                ("remove-1", d => d.RemoveTracks([1])),
            })
            {
                var document = ITunesDbDocument.Load(Bytes(start + ".empty"));
                document.RemoveEmptyEntries();
                edit(document);
                Same($"empty entries{start}, then {change}: matches iOpenPod byte for byte", document.Write(Convert.FromHexString(GuidHex)), Bytes($"{start}.tidied-then-{change}"));
            }
        }
        // Every list without empty entries comes out as it went in.
        var changed = Directory.EnumerateFiles(dir, "*.itdb").Where(f => !f.EndsWith(".empty.itdb", StringComparison.Ordinal)).Where(f =>
        {
            var document = ITunesDbDocument.Load(File.ReadAllBytes(f));
            var before = document.Write();
            return document.RemoveEmptyEntries().Count > 0 || !document.Write().AsSpan().SequenceEqual(before);
        }).Select(Path.GetFileName).ToList();
        t.True("empty entries: every other song list stays the same to the byte", changed.Count == 0, string.Join(", ", changed));

        void Same(string name, byte[] made, byte[] expected) => t.True(name, made.AsSpan().SequenceEqual(expected),
            $"{made.Length} / {expected.Length} bytes, first difference at {made.AsSpan().CommonPrefixLength(expected)}");
    }

    /// <summary>A fake iPod whose playlist "Mix" has an entry for a song that doesn't exist.</summary>
    private static Rig WithEmptyEntry(string dir, IReadOnlyCollection<int> songs, int newSongs = 0)
    {
        var r = MakeRig(dir, songs, newSongs, withPlayCounts: false);
        File.Copy(Path.Combine(dir, "mm-style.empty.itdb"), Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB"), overwrite: true);
        return r;
    }

    private static uint[] Listed(Rig r, ulong playlist)
    {
        // As it really is on the iPod, not as DockHouse shows it.
        var db = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB")));
        return db.Playlists.First(p => p.PlaylistId == playlist).Items.Select(i => i.TrackId).ToArray();
    }

    private static void EmptyEntriesNeverStopASync(Check t, string dir)
    {
        var all = Enumerable.Range(1, 12).ToList();
        using (var r = WithEmptyEntry(dir, all))
        {
            var input = Input(r, noRecord: true);
            var plan = IpodSyncPlanner.Plan(input);
            t.True("empty entries: a sync with nothing else to do works and takes them out",
                r.Runner.Run(r.Root, plan, input) is { Synced: true, Problems.Count: 0 } && !Listed(r, Mix).Contains(99999u) && Listed(r, Mix).Length == 3);
            // Song 1 is on that playlist.
            File.Copy(Path.Combine(dir, "mm-style.empty.itdb"), Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB"), overwrite: true);
            r.Library.Remove([r.Songs[1].Id]);
            input = Input(r);
            var result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            t.True("empty entries: a song of that playlist can be removed", result is { Synced: true, Removed: 1 } && Listed(r, Mix).Length == 2, result.Message);
        }
        using (var r = WithEmptyEntry(dir, all))
        {
            var removed = TestAccess.Remover(r).Remove(r.Root, Identity, [], songs: [new(IpodSyncScenario.Pid(1), "One")]);
            t.True("empty entries: a song can be removed on On This iPod", removed.Done, removed.Message);
            t.True("empty entries: the iPod can be renamed", TestAccess.Renamer(r).Rename(r.Root, Identity, "New").Done);
        }
        // DockHouse's own playlist, which another program left with an entry for nothing.
        using (var r = MakeRig(dir, all, 0, withPlayCounts: false))
        {
            var gym = r.Library.CreatePlaylist("Gym");
            r.Library.AddToPlaylist(gym.Id, [r.Songs[1].Id, r.Songs[2].Id, r.Songs[3].Id]);
            var input = Input(r, noRecord: true);
            r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            var on = r.Records.Load(Identity)!.Playlists.Single(p => p.LibraryPlaylistId == gym.Id).IpodPlaylistId;
            BreakSecondEntry(r, on);
            r.Library.AddToPlaylist(gym.Id, [r.Songs[4].Id]);
            input = Input(r);
            var result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            t.True("empty entries: a synced playlist that has one is put right and gets its new song", result.Synced && Listed(r, on).Length == 4 && !Listed(r, on).Contains(99999u), result.Message);
            t.True("empty entries: nothing is left to do", IpodPreview.IsEmpty(IpodSyncPlanner.Plan(Input(r))));
        }
    }

    /// <summary>Makes the second entry of every copy of a playlist name song 99999.</summary>
    private static void BreakSecondEntry(Rig r, ulong playlist)
    {
        var path = Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB");
        var document = ITunesDbDocument.Load(File.ReadAllBytes(path));
        foreach (var row in document.Root.ChildrenWith("mhsd").Where(d => d.U32(0x0C) is 2 or 3).SelectMany(d => d.Children[0].ChildrenWith("mhyp")).Where(p => p.U64(0x1C) == playlist))
            row.ChildrenWith("mhip").ElementAt(1).SetU32(0x18, 99999);
        File.WriteAllBytes(path, document.Write(Convert.FromHexString(GuidHex)));
    }
}

using DockHouse.Core.Formats;
using DockHouse.Core.Models;
using DockHouse.IPod.Device;
using DockHouse.IPod.Models;
using DockHouse.Presentation.Sync;
using DockHouse.Presentation.ViewModels;
using static DockHouse.SelfTest.IpodSyncRunnerTests;

namespace DockHouse.SelfTest;

/// <summary>"Entire library" on an iPod too small for it (<see cref="IpodAutofill"/>): what is picked, and whole syncs on a fake iPod of every model.</summary>
public static class IpodAutofillTests
{
    /// <summary>With this size the 10% that stays free is exactly what a sync always leaves free, so small songs are enough to fill it.</summary>
    private const long Capacity = IpodSyncPlan.SpaceReserve * 10;
    private static readonly DateTime Now = DateTime.UtcNow.AddHours(1);   // after the test songs were added

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("autofill (a library bigger than the iPod):");
        foreach (var generation in Enum.GetValues<IpodGeneration>().Where(IpodModelCatalog.IsSupported))
        {
            string? problem;
            try { problem = Whole(dir, generation); }
            catch (Exception e) { problem = e.ToString().ReplaceLineEndings(" "); }
            t.True($"{IpodModelCatalog.ShortName(generation)}: three mixes, synced: the most played stay, the others change, it always fits, nothing is left to do", problem is null, problem);
        }
        Picking(t, dir);
        Spoken(t, dir);
        await Page(t, dir);
        await MiddleGround(t, dir);
    }

    /// <summary>The iPod with room for only this many bytes of music (all of it, whoever put it there).</summary>
    private static IpodSnapshot Small(IpodSnapshot s, long room)
    {
        var other = Capacity - IpodSyncPlan.SpaceReserve - room;
        return new IpodSnapshot
        {
            Root = s.Root, Database = s.Database, Fingerprint = s.Fingerprint, NeedsRecovery = s.NeedsRecovery, HasPendingPlayCounts = s.HasPendingPlayCounts,
            HeaderTimeZoneOffset = s.HeaderTimeZoneOffset, FreeBytes = Capacity - other - s.Database.Tracks.Sum(x => (long)x.Size), CapacityBytes = Capacity,
            Blocker = s.Blocker, PlaysProblem = s.PlaysProblem, OnTheGo = s.OnTheGo, DamagedOnTheGo = s.DamagedOnTheGo, Check = s.Check,
        };
    }

    private static void Plays(Rig r, params (long Id, int Plays)[] plays)
    {
        foreach (var (id, n) in plays) r.Library.Update([id], x => x.PlayCount = n);
    }

    private static IpodAutofillResult Fill(IpodSyncInput input, int? done, DateTime? now = null) =>
        IpodAutofill.Plan(input, IpodSyncPlanner.Plan, new IpodFormatRules(IpodFormatChoice.Alac, [], new Dictionary<long, IReadOnlyList<long>>()), done, now ?? Now);

    /// <summary>Real syncs: what the preview says, what is on the iPod, and the next preview must all agree.</summary>
    private static string? Whole(string dir, IpodGeneration generation)
    {
        using var r = MakeRig(dir, [], 40, withPlayCounts: false);
        var model = IpodIdentifier.Identify(new IpodEvidence(IpodModelCatalog.Models.First(m => m.Generation == generation).ModelNumber, null, null));
        var capabilities = model.Capabilities!;
        if (capabilities.UsesCompressedDatabase) IpodModelSyncTests.StartNano(r.Root, capabilities.Checksum == IpodChecksum.Hash72 ? "chain-podcasts-0" : "chain-music-0");
        else File.WriteAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB"), IpodModelSyncTests.StartDatabase(generation));
        File.Delete(Path.Combine(r.Root, "iPod_Control", "Artwork", "ArtworkDB"));
        var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked), _ => model, r.BackupRoot);

        var songs = r.Library.Snapshot();
        var foreign = IpodSnapshot.Read(r.Root).Database.Tracks.Select(x => x.DbTrackId).ToHashSet();
        var room = IpodSnapshot.Read(r.Root).Database.Tracks.Sum(x => (long)x.Size) + songs.Sum(s => s.FileSize) / 2;
        var loved = songs.Take(6).Select(s => s.Id).ToHashSet();
        Plays(r, loved.Select((id, i) => (id, 50 - i)).ToArray());
        var playlist = r.Library.CreatePlaylist("Everything");
        r.Library.AddToPlaylist(playlist.Id, songs.Select(s => s.Id));

        IpodSyncInput Input() => IpodSyncRunnerTests.Input(r) with { Ipod = Small(IpodSnapshot.Read(r.Root), room), FormatSettings = IpodFormatSettings.Default };
        HashSet<long>? before = null;
        for (var round = 1; round <= 3; round++)
        {
            var done = r.Records.Load(Identity)?.Mix is { Finished: true } last ? last.Number : (int?)null;
            var input = Input();
            var made = Fill(input, done);
            if (made.Mix is not { } mix || !made.Plan.Fits) return $"round {round}: no mix, or it doesn't fit ({made.Plan.FreeAfter})";
            if (made.Options.Single(o => o.Choice == IpodFormatChoice.Alac).Songs != mix.Songs || mix.Of != 40) return $"round {round}: the drop-down and the page say different numbers";
            if (!Fill(input, done).Input.Chosen.SetEquals(made.Input.Chosen)) return $"round {round}: planned twice, two different mixes";
            var result = runner.Run(r.Root, made.Plan, made.Input);
            if (!result.Synced || result.Incomplete || result.Problems.Count > 0) return $"round {round}: {result.Message} {string.Join(" ", result.Problems)}";

            var record = r.Records.Load(Identity)!;
            var after = IpodSnapshot.Read(r.Root).Database.Tracks;
            var pids = after.Select(x => x.DbTrackId).ToHashSet();
            var now = record.Songs.Where(l => pids.Contains(l.IpodPersistentId)).Select(l => l.LibraryTrackId).ToHashSet();
            if (record.Mix is not { Finished: true } saved || saved.Number != round || !now.SetEquals(saved.Songs)) return $"round {round}: the notes don't hold the mix that is on the iPod";
            if (now.Count != mix.Songs || after.Count != foreign.Count + now.Count) return $"round {round}: {now.Count} songs on the iPod, the page said {mix.Songs}";
            if (!foreign.IsSubsetOf(pids)) return $"round {round}: songs that aren't in the library went";
            if (!loved.IsSubsetOf(now)) return $"round {round}: a most played song went";
            if (after.Sum(x => (long)x.Size) > room) return $"round {round}: more than the room there is";
            if (before is not null && (before.Except(now).Count() is var swapped && (swapped < before.Count / 4 || swapped > before.Count * 6 / 10))) return $"round {round}: {swapped} of {before.Count} songs changed";
            var list = IpodSnapshot.Read(r.Root).Database.Playlists.First(p => p.Name == "Everything");
            if (list.Items.Count(i => !i.IsGroup) != now.Count) return $"round {round}: the playlist has {list.Items.Count} songs";
            before = now;

            if (result.NewPlan is not { } shown || shown.Add.Count + shown.Remove.Count + shown.Update.Count > 0) return $"round {round}: the plan after the sync isn't empty";
            var next = Fill(Input(), done).Plan;
            if (next.Add.Count + next.Remove.Count + next.Update.Count + next.Playlists.Count > 0) return $"round {round}: the next preview has {next.Add.Count} to add, {next.Remove.Count} to remove, {next.Playlists.Count} playlists to change";
        }
        return null;
    }

    private static void Picking(Check t, string dir)
    {
        using var r = MakeRig(dir, [], 60, withPlayCounts: false);
        var songs = r.Library.Snapshot();
        var ipod = IpodSnapshot.Read(r.Root);
        var staying = ipod.Database.Tracks.Sum(x => (long)x.Size);
        IpodSyncInput Input(long room, IpodDeviceRecord? record = null, IpodSyncMode mode = IpodSyncMode.EntireLibrary, IReadOnlySet<string>? unticked = null) =>
            IpodSyncRunnerTests.Input(r, mode, unticked: unticked) with { Ipod = Small(ipod, staying + room), Record = record, FormatSettings = IpodFormatSettings.Default };
        var whole = songs.Sum(s => s.FileSize);

        var fits = Fill(Input(whole * 2), null);
        var input = Input(whole * 2);
        t.True("mix: a library that fits is synced as before", fits.Mix is null && fits.Input.Autofill is null && fits.Input.Chosen.SetEquals(input.Chosen) && fits.Plan.Add.Count == 60
            && fits.Options.All(o => o.Songs is null));
        t.True("mix: never in Selected mode", Fill(Input(whole / 2, mode: IpodSyncMode.Selected), null) is { Mix: null, Input.Autofill: null });
        t.True("mix: no room at all (the iPod is full of other things): left to the usual \"not enough space\"", Fill(Input(-staying - 1), null) is { Mix: null, Plan.Fits: false });

        // Smallest rooms to nearly everything: it always fits and never leaves much unused.
        var sizes = new List<string>();
        for (var share = 5; share <= 95; share += 10)
        {
            var room = whole * share / 100;
            var made = Fill(Input(room), null);
            var used = made.Input.Chosen.Sum(id => r.Library.Get(id)!.FileSize);
            if (made.Mix is null || !made.Plan.Fits || used > room * 1.02 + 5000 || used < room * 0.8 - 5000) sizes.Add($"{share}%: {used} of {room}, {made.Plan.FreeAfter}");
        }
        t.True("mix: fits and fills up at every size", sizes.Count == 0, string.Join("; ", sizes));

        // On the iPod already but linked by nobody yet: the ones that aren't picked leave, or there would be no room for the others.
        using var known = MakeRig(dir, Enumerable.Range(1, 6).ToList(), 30, withPlayCounts: false);
        var there = IpodSnapshot.Read(known.Root);
        var tight = Fill(IpodSyncRunnerTests.Input(known) with { Ipod = Small(there, there.Database.Tracks.Sum(x => (long)x.Size) * 3 / 4), FormatSettings = IpodFormatSettings.Default }, null);
        var matched = tight.Plan.Remove.Count is > 0 and < 6 ? tight.Plan.OnIpod.Count + tight.Plan.Remove.Count : 0;
        t.True("mix: songs found on the iPod are part of it, those not in the library stay", matched == 6 && tight.Plan.Review.Count == 6 && tight.Plan.Fits, $"{matched}, {tight.Plan.Review.Count}");

        // Unticking a song in the preview leaves it out, and changes nothing else.
        var half = Fill(Input(whole / 2), null);
        var first = half.Plan.Add[0].Item.Key;
        var without = Fill(Input(whole / 2, unticked: new HashSet<string> { first }), null);
        t.True("mix: an untick changes only that song", without.Input.Chosen.SetEquals(half.Input.Chosen) && without.Plan.Add.Single(a => a.Item.Unticked).Item.Key == first);

        // Going on with a mix that isn't on the iPod yet (a stopped sync), and songs added since.
        var started = half.Input.Autofill!;
        var record = new IpodDeviceRecord { Mix = started.Clone(finished: false) };
        t.True("mix: a stopped sync goes on with the same mix, also after unplugging", Fill(Input(whole / 2, record), null).Input.Chosen.SetEquals(half.Input.Chosen));
        var other = Fill(Input(whole / 2, new IpodDeviceRecord { Mix = started.Clone(finished: true) }), started.Number);
        t.True("mix: a finished one is followed by another", other.Input.Autofill!.Number == started.Number + 1 && !other.Input.Chosen.SetEquals(half.Input.Chosen));
        var added = songs.First(s => !half.Input.Chosen.Contains(s.Id));
        r.Library.Update([added.Id], x => x.DateAddedUtc = Now.AddHours(1));
        var with = Fill(Input(whole / 2, new IpodDeviceRecord { Mix = started.Clone(finished: true) }), null, Now.AddHours(2));
        t.True("mix: a song added since comes along at once, in place of a few that change anyway", with.Input.Chosen.Contains(added.Id) && with.Plan.Fits
            && half.Input.Chosen.Except(with.Input.Chosen).Count() is > 0 and <= 3 && half.Input.Autofill!.Songs.Take(5).All(with.Input.Chosen.Contains));
        var again = Fill(Input(whole / 2, new IpodDeviceRecord { Mix = with.Input.Autofill!.Clone(finished: true) }), null, Now.AddHours(3));
        t.True("mix: … and then it stays as it is", again.Input.Chosen.SetEquals(with.Input.Chosen));
        var next = Fill(Input(whole / 2, new IpodDeviceRecord { Mix = started.Clone(finished: true) }), started.Number, Now.AddHours(2));
        t.True("mix: the next one has it too", next.Input.Chosen.Contains(added.Id));

        r.Library.Remove([half.Input.Autofill!.Songs[0]]);
        t.True("mix: a song that left the library doesn't upset it", Fill(Input(whole / 2, record), null) is { Mix: not null, Plan.Fits: true } gone && !gone.Input.Chosen.Contains(started.Songs[0]));
    }

    /// <summary>Audiobooks and podcasts have their own check boxes: they go first, whatever the mix.</summary>
    private static void Spoken(Check t, string dir)
    {
        using var r = MakeRig(dir, [], 30, withPlayCounts: false);
        var songs = r.Library.Snapshot();
        r.Library.Update([songs[0].Id, songs[1].Id], x => x.KindChoice = MediaKind.Audiobook);
        var ipod = IpodSnapshot.Read(r.Root);
        var room = ipod.Database.Tracks.Sum(x => (long)x.Size) + songs.Sum(s => s.FileSize) / 3;
        var made = Fill(Input(r) with { Ipod = Small(ipod, room), FormatSettings = IpodFormatSettings.Default }, null);
        t.True("mix: audiobooks go whatever the mix, and aren't counted as songs", made.Mix is { Of: 28 } mix && made.Input.Chosen.Contains(songs[0].Id) && made.Input.Chosen.Contains(songs[1].Id)
            && made.Input.Chosen.Count == mix.Songs + 2 && made.Plan.Fits && made.Input.Autofill!.Songs.Count == mix.Songs);
    }

    private static async Task Page(Check t, string dir)
    {
        using var r = MakeRig(dir, [], 40, withPlayCounts: true);
        var room = IpodSnapshot.Read(r.Root).Database.Tracks.Sum(x => (long)x.Size) + r.Library.Snapshot().Sum(s => s.FileSize) / 2;
        IpodSyncResult? synced = null;
        var ui = new FakeUi { OnIpodOverview = o => o.SyncNowCommand.Execute(null) };
        WrappedAccess Access() => new(TestAccess.For(r, r.Runner, [])) { ChangeLook = l => l with { Snapshot = Small(l.Snapshot, room) } };
        HashSet<long> first;
        using (var page = TestPage.For(r, Access(), new PlanSpy(), ui: ui))
        {
            await TestPage.LoadAsync(page);
            t.True("page: says how many songs it picks, in place of the won't-fit warning", page.MixText is { } text && text.StartsWith("Your library won't fit, so DockHouse will select about ")
                && text.EndsWith(" of 40 songs.") && page.WontFitText is null && page.CanSync, page.MixText ?? page.WontFitText ?? page.SyncOffReason);
            var said = page.SelectedFormat!.Songs;
            t.True("page: the drop-down says the same number", page.SelectedFormat!.Text == $"ALAC – lossless · about {said} of 40 songs" && page.MixText!.Contains($"about {said} of 40"), page.SelectedFormat!.Text);
            await page.SyncAsync();
            await page.WhenIdleAsync();
            first = r.Records.Load(Identity)!.Songs.Select(l => l.LibraryTrackId).ToHashSet();
            t.True("page: that many songs are on the iPod, and then it is up to date", first.Count == said && page.Plan is { Add.Count: 0, Remove.Count: 0 } && page.MixText is not null, page.PreviewSummary);
            var window = new IpodOverviewViewModel(page);
            t.True("page: the Sync window says how they are picked", window.MixText == "Half are your most played, and half will be randomly selected on every sync.", window.MixText);
            window.Close();
            page.IsSelectedMode = true;
            t.True("page: Selected says nothing about it", page.MixText is null && new IpodOverviewViewModel(page).MixText is null);
            await page.WhenIdleAsync();
            page.IsEntireLibrary = true;
            await page.WhenIdleAsync();
            t.True("page: … and back again it is up to date as before", page.Plan is { Add.Count: 0, Remove.Count: 0 } && page.MixText is not null, page.PreviewSummary);
        }
        using (var page = TestPage.For(r, Access(), new PlanSpy(), ui: ui))
        {
            await TestPage.LoadAsync(page);
            t.True("page: connected again there is a new mix to sync", page.Plan is { Add.Count: > 5, Remove.Count: > 5 } && page.CanSync, page.PreviewSummary);
            var overview = new Presentation.ViewModels.IpodOverviewViewModel(page);
            t.True("page: the overview calls it a swap", overview.Warnings.Any(w => w.StartsWith("Your library doesn't fit on this iPod, so this sync swaps songs: ") && w.EndsWith("The songs that leave stay in your library.")));
            overview.Close();
            await page.SyncAsync();
            await page.WhenIdleAsync();
            var second = r.Records.Load(Identity)!.Songs.Select(l => l.LibraryTrackId).ToHashSet();
            t.True("page: synced, up to date", !second.SetEquals(first) && page.Plan is { Add.Count: 0, Remove.Count: 0 } && !page.LastSyncFailed, page.ResultText);
        }

        // Played on the iPod, then swapped out: the plays still reach the library.
        var onIpod = r.Records.Load(Identity)!;
        var leaves = onIpod.Songs[^1];
        var place = IpodSnapshot.Read(r.Root).Database.Tracks.ToList().FindIndex(x => x.DbTrackId == leaves.IpodPersistentId);
        t.True("plays: this check needs a song on the iPod", place >= 0);
        var input = Input(r) with { Ipod = Small(IpodSnapshot.Read(r.Root), room), FormatSettings = IpodFormatSettings.Default };
        var played = input.Ipod.Database.Tracks[place];
        var mix = new IpodMix { Number = 9, Songs = onIpod.Songs.Where(l => l != leaves).Select(l => l.LibraryTrackId).ToList() };
        // As if it had been played three times less when the notes were written.
        onIpod.Songs.Single(l => l.IpodPersistentId == leaves.IpodPersistentId).PlayCount -= 3;
        var was = r.Library.Get(leaves.LibraryTrackId)!.PlayCount;
        r.Records.Save(Identity, onIpod);
        var leaving = input with { Record = r.Records.Load(Identity), Chosen = mix.Songs.ToHashSet(), Autofill = mix };
        var plan = IpodSyncPlanner.Plan(leaving);
        synced = r.Runner.Run(r.Root, plan, leaving);
        t.True("plays: made on the iPod before a song was swapped out, they are counted", synced is { Synced: true, Removed: 1 } && r.Library.Get(leaves.LibraryTrackId)!.PlayCount == was + 3,
            $"{synced.Message} {was} -> {r.Library.Get(leaves.LibraryTrackId)!.PlayCount}, {played.PlayCount}");
    }

    /// <summary>Less than 10% would stay free, but everything still goes on: nothing is taken off by itself, as before.</summary>
    private static async Task MiddleGround(Check t, string dir)
    {
        using var r = MakeRig(dir, [], 20, withPlayCounts: false);
        var snap = IpodSnapshot.Read(r.Root);
        const long big = 100L << 30;
        var free = big / 20;
        var wrapped = new WrappedAccess(TestAccess.For(r, r.Runner, []))
        {
            ChangeLook = l => l with { Snapshot = new IpodSnapshot
            {
                Root = snap.Root, Database = snap.Database, Fingerprint = snap.Fingerprint, NeedsRecovery = false, HasPendingPlayCounts = false,
                HeaderTimeZoneOffset = snap.HeaderTimeZoneOffset, FreeBytes = free, CapacityBytes = big,
            } },
        };
        using var page = TestPage.For(r, wrapped, new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("page: with under 10% left but room for everything, everything is synced, with the warning as before", page.MixText is null && page.WontFitText is not null && page.Plan!.Add.Count == 20 && page.CanSync);
    }
}

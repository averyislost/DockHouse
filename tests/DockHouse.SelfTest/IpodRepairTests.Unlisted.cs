using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.IPod.Device;
using DockHouse.Presentation.Services;
using DockHouse.Presentation.Sync;
using DockHouse.Presentation.ViewModels;
using static DockHouse.SelfTest.IpodSyncRunnerTests;
using static DockHouse.SelfTest.IpodSyncScenario;

namespace DockHouse.SelfTest;

/// <summary>Music files on the iPod that its song list doesn't name: shown, imported and removed only by hand.</summary>
public static partial class IpodRepairTests
{
    private static string Loose(Rig r, string name) => Path.Combine(r.Root, "iPod_Control", "Music", "F01", name);

    /// <summary>Everything in sync, and three files more: one with tags of its own, one without, one named as library song 2 but of another length.</summary>
    private static Rig WithLooseFiles(string dir)
    {
        var r = Synced(dir, AllSongs);
        WriteMp3(Loose(r, "LOOSE.mp3"), 4);
        TagWriter.FillMissing(Loose(r, "LOOSE.mp3"), ".mp3", new Track { Title = "Loose", Artist = "Someone", Album = "Lost", TrackNumber = 2 }, 0);
        WriteMp3(Loose(r, "NOTAG.mp3"), 5);
        var known = r.Songs[2];
        WriteMp3(Loose(r, "KNOWN.mp3"), 6);
        TagWriter.FillMissing(Loose(r, "KNOWN.mp3"), ".mp3", known, 0);
        return r;
    }

    private static IpodPageViewModel PageOf(Rig r, FakeUi ui) => new(r.Root, r.Library, TestAccess.For(r, r.Runner, []), ui, new IpodPageOptions
    {
        Debounce = TimeSpan.Zero, SaveDelay = TimeSpan.Zero, Settings = new AppSettings { IpodImportFolder = Path.Combine(r.Work, "imported") }, SaveSettings = () => { },
    })
    { IsActive = true };

    private static async Task UnlistedFiles(Check t, string dir)
    {
        using var r = WithLooseFiles(dir);
        var ui = new FakeUi { ConfirmAnswer = true };
        using var page = PageOf(r, ui);
        await TestPage.LoadAsync(page);
        await page.WhenIdleAsync();
        t.True("unlisted: the Sync tab says how many", page.HasNotices && page.UnlistedNotice?.StartsWith("3 music files on this iPod aren't in its song list (") == true, page.UnlistedNotice);
        t.True("unlisted: there is still nothing to sync", IpodPreview.IsEmpty(IpodSyncPlanner.Plan(Input(r))));
        page.ShowUnlistedCommand.Execute(null);
        await page.WhenIdleAsync();
        var c = page.Contents;
        IpodOverviewRowViewModel Row(string title) => c.Rows.Single(x => x.Title.StartsWith(title, StringComparison.Ordinal));
        t.True("unlisted: Show opens the tab with the files unfolded, under their own heading", page.ShowsContents && !c.IsWorking && c.Rows[0] is { Title: IpodPageText.Unlisted, IsExpanded: true, Detail: "3 files" }
            && c.Rows.Skip(1).All(x => x.Depth == 1), string.Join("|", c.Rows.Select(x => x.Title)));
        t.True("unlisted: named by their tags, else by the file; nothing ticked", Row("Loose - Someone").Detail is null && Row("NOTAG").Detail is null && c.Rows.Count == 4 && c.Rows.All(x => x.Detail != "In your library")
            && c.TickedText is null && c.RemoveOffReason is not null, string.Join("|", c.Rows.Select(x => x.Title + x.Detail)));

        // Import.
        var before = TreeHash(r.Root);
        Row("Loose").IsTicked = true;
        await c.ImportAsync();
        await page.WhenIdleAsync();
        var added = r.Library.Snapshot().SingleOrDefault(s => s.Title == "Loose");
        t.True("unlisted import: copied into the library", added is { Artist: "Someone", Album: "Lost", TrackNumber: 2 } && page.ResultText == "Copied 1 song from your iPod.", page.ResultText);
        t.True("unlisted import: the iPod isn't touched, and the song isn't linked with anything on it", TreeHash(r.Root) == before && r.Records.Load(Identity)!.Songs.All(l => l.LibraryTrackId != added!.Id));
        t.True("unlisted import: the file is now marked as in the library", Row("Loose").Detail == "In your library", Row("Loose").Detail);
        var plan = IpodSyncPlanner.Plan(Input(r));
        t.True("unlisted import: the next sync adds the song", plan.Add.Count == 1 && plan.Add[0].Song.Id == added!.Id && r.Runner.Run(r.Root, plan, Input(r)) is { Synced: true, Added: 1 });
        r.Runner.Run(r.Root, IpodSyncPlanner.Plan(Input(r)), Input(r));      // the next sync puts new songs in their place in playlists
        t.True("unlisted import: the old file stays until it is removed", File.Exists(Loose(r, "LOOSE.mp3")) && CheckOf(r).Unlisted.Count == 3);

        // Remove.
        using var again = PageOf(r, ui);
        await TestPage.LoadAsync(again);
        again.ShowUnlistedCommand.Execute(null);
        await again.WhenIdleAsync();
        c = again.Contents;
        var rest = Rest(r);
        Row("Loose").IsTicked = true;
        ui.ConfirmAnswer = false;
        await c.RemoveAsync();
        t.True("unlisted remove: asks first; a copy of a library song isn't gone for good", File.Exists(Loose(r, "LOOSE.mp3")) && ui.ContentsActions[^1].Warnings.Single() == "The file is deleted from the iPod. The song is in your DockHouse library.", ui.ContentsActions[^1].Warnings.FirstOrDefault());
        Row("NOTAG").IsTicked = true;
        ui.ConfirmAnswer = true;
        await c.RemoveAsync();
        await again.WhenIdleAsync();
        t.True("unlisted remove: warns for the one that isn't", ui.ContentsActions[^1].Warnings.Single().Contains("1 of them isn't in your DockHouse library, so it will be gone for good"), ui.ContentsActions[^1].Warnings.Single());
        t.True("unlisted remove: only the ticked files go; songs, playlists and plays are the same", !File.Exists(Loose(r, "LOOSE.mp3")) && !File.Exists(Loose(r, "NOTAG.mp3")) && File.Exists(Loose(r, "KNOWN.mp3"))
            && Rest(r) == rest && again.ResultText == "Removed 2 songs from your iPod." && CheckOf(r).Unlisted.Count == 1, again.ResultText);
        plan = IpodSyncPlanner.Plan(Input(r));
        t.True("unlisted remove: nothing to sync afterwards", IpodPreview.IsEmpty(plan), IpodPreview.Summary(plan) + string.Join("|", IpodPreview.Sections(plan).SelectMany(s => s.Lines).Select(l => l.Label + l.Detail)));

        // Selected music, and an iPod whose ticks follow what it holds.
        foreach (var follows in new[] { false, true })
        {
            using var s = WithLooseFiles(dir);
            var record = s.Records.Load(Identity)!;
            record.Mode = IpodSyncMode.Selected;
            record.Selection = new IpodSelection { ArtistsLinked = true, AlbumsJoined = true, FollowIpod = follows, AlbumKeys = follows ? [] : [s.Songs[5].AlbumKey] };
            if (follows) record.LastSyncedUtc = null;
            s.Records.Save(Identity, record);
            using var selected = PageOf(s, ui);
            await TestPage.LoadAsync(selected);
            selected.ShowUnlistedCommand.Execute(null);
            await selected.WhenIdleAsync();
            c = selected.Contents;
            Row("Loose").IsTicked = true;
            await c.ImportAsync();
            selected.IsEntireLibrary = false;
            selected.ShowsContents = false;
            await selected.WhenIdleAsync();
            t.True($"unlisted import: Selected music {(follows ? "that follows the iPod " : "")}takes the song in", selected.Plan!.Add.Any(a => a.Song.Title == "Loose"), $"{selected.Plan.Add.Count}");
        }
    }

    /// <summary>What may be deleted, whoever asks.</summary>
    private static void DeletingFiles(Check t, string dir)
    {
        using var r = WithLooseFiles(dir);
        var before = TreeHash(r.Root);
        void Refused(string what, params string[] files)
        {
            var threw = false;
            try { IpodLibrarySave.Open(r.Root).Save(new IpodChangeSet { DeleteFiles = files }, Convert.FromHexString(GuidHex)); }
            catch (ArgumentException) { threw = true; }
            t.True($"delete files: {what} is refused, nothing changes", threw && TreeHash(r.Root) == before);
        }
        Refused("a file a song uses", "iPod_Control/Music/F01/T001.mp3");
        Refused("the same in other capitals, with a good one", "iPod_Control/Music/F01/LOOSE.mp3", "ipod_control/music/f01/t001.MP3");
        Refused("a file outside the music folder", "iPod_Control/iTunes/iTunesDB");
        Refused("a way out of it", "iPod_Control/Music/../iTunes/iTunesDB");
        Refused("a full path", "C:/x.mp3");

        var remover = TestAccess.Remover(r);
        IpodSongToRemove Of(string file) => new(1, "x") { File = file };
        var used = remover.Remove(r.Root, Identity, [], songs: [Of(Loose(r, "LOOSE.mp3")), Of(Loose(r, "T001.mp3"))]);
        t.True("delete files: one that a song uses by now stops the removal", !used.Done && TreeHash(r.Root) == before, used.Message);
        using var stopped = new CancellationTokenSource();
        var result = remover.Remove(r.Root, Identity, [], new Inline(p => { if (p.Step.StartsWith("Backing", StringComparison.Ordinal)) stopped.Cancel(); }), stopped.Token, [Of(Loose(r, "LOOSE.mp3"))]);
        t.True("delete files: stopped, all stay", !result.Done && TreeHash(r.Root) == before, result.Message);
        for (var step = 0; step < 3; step++)
        {
            var threw = false;
            try { new Func<IpodLibrarySave>(() => { var s = IpodLibrarySave.Open(r.Root); s.BeforePublishStep = i => { if (i == step) throw new IOException("unplugged"); }; return s; })().Save(new IpodChangeSet { DeleteFiles = ["iPod_Control/Music/F01/LOOSE.mp3"] }, Convert.FromHexString(GuidHex)); }
            catch (IOException) { threw = true; }
            t.True($"delete files: failing at step {step} puts everything back", !threw || TreeHash(r.Root) == before);
        }
    }
}

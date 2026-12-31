using DockHouse.Core.Tags;
using DockHouse.IPod.Device;
using DockHouse.IPod.Models;
using DockHouse.Presentation.Sync;
using static DockHouse.SelfTest.IpodSyncRunnerTests;

namespace DockHouse.SelfTest;

/// <summary>Lyrics DockHouse put into a song's file reach a fake iPod of every model with the next sync; made-up words only.</summary>
public static class IpodLyricsSyncTests
{
    public static void Run(Check t, string dir)
    {
        Console.WriteLine("lyrics on the iPod:");
        foreach (var generation in Enum.GetValues<IpodGeneration>().Where(IpodModelCatalog.IsSupported))
        {
            string? problem;
            try { problem = One(dir, generation); }
            catch (Exception e) { problem = e.ToString().ReplaceLineEndings(" "); }
            t.True($"{IpodModelCatalog.ShortName(generation)}: lyrics come with a sync, change and go with the next ones, other songs aren't sent again", problem is null, problem);
        }
    }

    private static string? One(string dir, IpodGeneration generation)
    {
        using var r = MakeRig(dir, [], 3, withPlayCounts: false);
        var model = IpodIdentifier.Identify(new IpodEvidence(IpodModelCatalog.Models.First(m => m.Generation == generation).ModelNumber, null, null));
        if (model.Capabilities!.UsesCompressedDatabase) IpodModelSyncTests.StartNano(r.Root, model.Capabilities.Checksum == IpodChecksum.Hash72 ? "chain-podcasts-0" : "chain-music-0");
        var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked), _ => model, r.BackupRoot);
        var songs = r.Library.Snapshot();
        void Put(int song, string? words) => r.Tags.ChangeLyricsAsync(songs[song].Id, _ => words, words).Wait();

        string? Sync(string step, int added, int replaced, params string?[] expected)
        {
            var input = Input(r);
            var plan = IpodSyncPlanner.Plan(input);
            var sent = (plan.Add.Count, plan.ReplaceAudio.Count, plan.Remove.Count);
            if (sent != (added, replaced, 0)) return $"{step}: the plan has {sent}";
            var result = runner.Run(r.Root, plan, input);
            if (!result.Synced || result.Problems.Count > 0) return $"{step}: {result.Message} {string.Join(" ", result.Problems)}";
            var links = r.Records.Load(Identity)!.Songs.ToDictionary(l => l.LibraryTrackId);
            var tracks = IpodSnapshot.Read(r.Root).Database.Tracks;
            for (var i = 0; i < songs.Count; i++)
            {
                var onIpod = tracks.Single(x => x.DbTrackId == links[songs[i].Id].IpodPersistentId);
                var words = TagReader.ReadLyrics(IpodDevice.LocationToPath(r.Root, onIpod.Location!));
                if (words != expected[i] || onIpod.HasLyrics != (expected[i] is not null)) return $"{step}: song {i + 1} has \"{words}\", marked {onIpod.HasLyrics}";
            }
            var next = IpodSyncPlanner.Plan(Input(r));
            return next.Add.Count + next.ReplaceAudio.Count + next.Remove.Count + next.Update.Count == 0 ? null : $"{step}: something is left to do";
        }

        Put(0, "made up\nones");
        if (Sync("first", 3, 0, "made up\nones", null, null) is { } first) return first;
        Put(1, "looked up later");
        if (Sync("later", 0, 1, "made up\nones", "looked up later", null) is { } later) return later;
        Put(0, "corrected\nones");
        Put(1, null);
        return Sync("changed", 0, 2, "corrected\nones", null, null);
    }
}

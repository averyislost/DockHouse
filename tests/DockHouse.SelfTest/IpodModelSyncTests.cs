using System.Text.Json.Nodes;
using DockHouse.Core.Tags;
using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;
using DockHouse.IPod.Models;
using DockHouse.IPod.Nano;
using DockHouse.Presentation.Sync;
using static DockHouse.SelfTest.IpodSyncRunnerTests;

namespace DockHouse.SelfTest;

/// <summary>A whole sync (preview, save, notes, next preview) with a fake iPod of every model DockHouse may sync.</summary>
public static class IpodModelSyncTests
{
    public static void Run(Check t, string dir)
    {
        Console.WriteLine("iPod models, whole syncs (fake iPods):");
        ForeignSignature(t, dir);
        foreach (var generation in Enum.GetValues<IpodGeneration>().Where(IpodModelCatalog.IsSupported))
        {
            string? problem = null;
            try { problem = One(dir, generation); }
            catch (Exception e) { problem = e.ToString().ReplaceLineEndings(" "); }
            t.True($"{IpodModelCatalog.ShortName(generation)}: add with covers, rename, edit, remove; nothing is left to do after each sync", problem is null, problem);
        }
    }

    /// <summary>A 4th generation iPod (photo) whose song list carries a signature made for another id: looked at, then synced, unsigned afterwards.</summary>
    private static void ForeignSignature(Check t, string dir)
    {
        using var r = MakeRig(dir, [], 2, withPlayCounts: false);
        var number = IpodModelCatalog.Models.First(m => m.Generation == IpodGeneration.Ipod4Photo).ModelNumber;
        var usb = Enumerable.Range(0x1200, 0x100).First(p => IpodModelCatalog.UsbCandidates(p)?.Contains(IpodGeneration.Ipod4Photo) == true);
        var model = IpodIdentifier.Identify(new IpodEvidence(number, null, usb));
        var itunes = Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB");
        File.WriteAllBytes(itunes, Hash58.Sign(File.ReadAllBytes(itunes), Hash58.ParseGuid("FEDCBA9876543210")));
        IpodGuid? Resolve(string root) => IpodDevice.TryOpen(root)?.ResolveFirewireGuid([GuidHex], () => model);
        var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, Resolve, _ => model, r.BackupRoot);
        var access = new IpodAccess(r.Records, runner, Resolve, _ => model, _ => null);
        var look = access.Look(r.Root);
        t.True("4th generation with another id's signature: the page has nothing against it", look.Identity == Identity && look.IdentityProblem is null, look.IdentityProblem);
        var input = Input(r, noRecord: true);
        var result = access.Sync(r.Root, IpodSyncPlanner.Plan(input), input, null, CancellationToken.None, startFresh: false);
        t.True("4th generation with another id's signature: the sync works and leaves the song list unsigned",
            result is { Synced: true, Added: 2 } && BitConverter.ToUInt16(File.ReadAllBytes(itunes), 0x30) == 0, result.Message);
        t.True("4th generation with another id's signature: it is the same iPod afterwards", access.Look(r.Root).Identity == Identity);
    }

    private static string? One(string dir, IpodGeneration generation)
    {
        using var r = MakeRig(dir, [], 3, withPlayCounts: false);
        var model = IpodIdentifier.Identify(new IpodEvidence(IpodModelCatalog.Models.First(m => m.Generation == generation).ModelNumber, null, null));
        var capabilities = model.Capabilities!;
        var itunes = Path.Combine(r.Root, "iPod_Control", "iTunes", capabilities.UsesCompressedDatabase ? "iTunesCDB" : "iTunesDB");
        var artwork = Path.Combine(r.Root, "iPod_Control", "Artwork");
        if (capabilities.UsesCompressedDatabase) StartNano(r.Root, capabilities.Checksum == IpodChecksum.Hash72 ? "chain-podcasts-0" : "chain-music-0");
        else File.WriteAllBytes(itunes, StartDatabase(generation));
        File.Delete(Path.Combine(artwork, "ArtworkDB"));
        foreach (var song in r.Library.Snapshot())
        {
            var png = Path.Combine(r.Work, song.Id + ".png");
            ArtworkTests.WritePng(png, ArtworkTests.Seeded(64, 64, (int)song.Id));
            TagWriter.ChangePictures(song, old => TagWriter.WithFrontCover(old, File.ReadAllBytes(png)));
            song.FileSize = new FileInfo(song.Path).Length;
        }
        var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked), _ => model, r.BackupRoot);
        var before = IpodSnapshot.Read(r.Root).Database.Tracks.Count;

        var guid = Convert.FromHexString(GuidHex);
        bool Signed(byte[] bytes) => capabilities.Checksum switch
        {
            IpodChecksum.Hash58 => Hash58.Verify(bytes, guid),
            IpodChecksum.Hash72 => Hash58.Verify(bytes, guid) && Hash72.FromDatabase(bytes) is not null,
            IpodChecksum.HashAB => HashAb.Verify(bytes, guid),
            _ => BitConverter.ToUInt16(bytes, 0x30) == 0,
        };

        string? Rename()
        {
            const string name = "Renamed ü iPod";
            var result = TestAccess.Renamer(r, model: model).Rename(r.Root, Identity, name);
            if (!result.Done || result.Problems.Count > 0) return $"rename: {result.Message} {string.Join(" ", result.Problems)}";
            var bytes = File.ReadAllBytes(itunes);
            if (ITunesDbReader.Read(bytes).Playlists.First(p => p.IsMaster).Name != name) return "rename: another name on the iPod";
            if (!Signed(bytes)) return "rename: wrong signature";
            if (!capabilities.UsesCompressedDatabase) return null;
            using var library = SqliteFile.Open(File.ReadAllBytes(Path.Combine(NanoFolder(r.Root), "Library.itdb")));
            return library.Query("SELECT name FROM container").Any(row => row[0] as string == name) ? null : "rename: Library.itdb has another name";
        }

        string? Sync(string what, int added, int updated, int removed, int left)
        {
            var input = Input(r) with { CoverHash = IpodSyncRunner.CoverHashOf };
            var result = runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            if (!result.Synced || (result.Added, result.Updated, result.Removed) != (added, updated, removed))
                return $"{what}: {result.Message} ({result.Added}, {result.Updated}, {result.Removed})";
            var next = IpodSyncPlanner.Plan(Input(r) with { CoverHash = IpodSyncRunner.CoverHashOf });
            if (next.Add.Count + next.Update.Count + next.Remove.Count > 0) return $"{what}: the next preview still has {next.Add.Count} to add, {next.Update.Count} to update, {next.Remove.Count} to remove";
            var bytes = File.ReadAllBytes(itunes);
            var tracks = ITunesDbReader.Read(bytes).Tracks.Count;
            if (tracks != left) return $"{what}: {tracks} songs on the iPod, expected {left}";
            if (!Signed(bytes)) return $"{what}: wrong signature";
            if (capabilities.UsesCompressedDatabase)
            {
                // The nano reads its small databases, not the song list: they must hold the same songs, and the backup must have them too.
                using var library = SqliteFile.Open(File.ReadAllBytes(Path.Combine(NanoFolder(r.Root), "Library.itdb")));
                var titles = library.Query("SELECT title FROM item").Select(row => (string)row[0]!).Order(StringComparer.Ordinal);
                if (!titles.SequenceEqual(ITunesDbReader.Read(bytes).Tracks.Select(x => x.Title ?? "").Order(StringComparer.Ordinal))) return $"{what}: Library.itdb has other songs";
                if (result.BackupFolder is not { } backup || !File.Exists(Path.Combine(NanoFolder(backup), "Library.itdb"))) return $"{what}: the backup lacks the nano's databases";
            }
            return File.Exists(Path.Combine(artwork, "ArtworkDB")) == capabilities.CoverFormats.Count > 0 ? null : $"{what}: covers written for a screen that can't show them, or missing";
        }

        if (Sync("add", 3, 0, 0, before + 3) is { } first) return first;
        var songs = r.Library.Snapshot();
        r.Tags.ApplyAsync([songs[0].Id], new TagEdit { Title = "Renamed on the PC", Album = "Another Album" }).GetAwaiter().GetResult();
        if (Rename() is { } notRenamed) return notRenamed;
        if (Sync("edit", 0, 1, 0, before + 3) is { } second) return second;
        r.Library.Remove([songs[1].Id]);
        return Sync("remove", 0, 0, 1, before + 2);
    }

    private static string NanoFolder(string root) => Path.Combine(root, NanoDatabases.Folder.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>An empty iPod nano (5th generation or later): the start of an IpodNanoTests scenario, signed for <see cref="GuidHex"/>.</summary>
    private static void StartNano(string root, string scenario)
    {
        var start = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "iPodNano", scenario + ".json")))!;
        var itunes = Path.Combine(root, "iPod_Control", "iTunes");
        File.WriteAllBytes(Path.Combine(itunes, "iTunesDB"), []);
        File.WriteAllBytes(Path.Combine(itunes, "iTunesCDB"), Convert.FromBase64String(start["cdb"]!.GetValue<string>()));
        Directory.CreateDirectory(NanoFolder(root));
        foreach (var (name, data) in start["files"]!.AsObject()) File.WriteAllBytes(Path.Combine(NanoFolder(root), name), IpodModelWriteTests.Unpack(data!.GetValue<string>()));
    }

    /// <summary>A small database of the kind this model uses (the start of its IpodModelSaveTests scenario).</summary>
    internal static byte[] StartDatabase(IpodGeneration generation) => IpodModelWriteTests.Unpack(JsonNode.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "iPodModelSaves", generation + ".json")))!["base"]!.GetValue<string>());
}

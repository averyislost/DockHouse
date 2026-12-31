#if DEBUG
using System.IO;
using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.IPod.Device;
using DockHouse.IPod.ITunesDb;
using DockHouse.IPod.Models;
using DockHouse.Presentation.Sync;

namespace DockHouse.App.Practice;

/// <summary>
/// "ipod-repair": the practice iPod with one of everything a sync repairs, and a library of made-up songs (silence, in the run's temp folder).
/// Syncing really happens here, on that iPod. Unused covers show up once the broken cover is repaired, from the first byte instead of 100 MB.
/// </summary>
public static class BrokenIpod
{
    private static readonly (string Artist, string Album, int Songs)[] Albums =
        [("Low Tide", "Night Ferry", 4), ("Anna Quist", "Twelve Rooms", 5), ("Red Kettle", "Steam", 3), ("Mossbank", "Field Notes", 2)];

    public static IReadOnlyList<Track> Songs(string folder)
    {
        var songs = new List<Track>();
        foreach (var (artist, album, count) in Albums)
        {
            var cover = DrawnPhotos.Draw(artist, 400, 400, songs.Count * 7);
            for (var n = 1; n <= count; n++)
            {
                var path = Path.Combine(folder, artist, album, $"{n:00} Song {n}.mp3");
                FakeIpod.WriteSilence(path);
                var song = TagReader.Read(path);
                (song.Title, song.Artist, song.AlbumArtist, song.Album, song.TrackNumber, song.Genre, song.Year) = ($"{album} Song {n}", artist, artist, album, n, "Rock", 2004);
                TagWriter.Write(song);
                TagWriter.ChangePictures(song, old => TagWriter.WithFrontCover(old, cover));
                songs.Add(TagReader.Read(path));
            }
        }
        return songs;
    }

    /// <summary>Syncs the made-up library to the practice iPod, then breaks things.</summary>
    public static void Break(MusicLibrary library, IpodSyncRunner runner, IpodModelResult model)
    {
        var guid = Convert.FromHexString(FakeIpod.Guid);
        var root = FakeIpod.Root;
        Directory.Delete(Path.Combine(root, "iPod_Control", "Artwork"), recursive: true);     // its list names picture files there aren't
        var songs = library.Snapshot();
        var list = library.CreatePlaylist("Evening");
        library.AddToPlaylist(list.Id, songs.Take(4).Select(s => s.Id));

        void Sync()
        {
            var (playlists, members) = IpodSyncPlanner.PlaylistsToSync(library, IpodSyncMode.EntireLibrary, new IpodSelection());
            var input = new IpodSyncInput(library.Snapshot(), playlists, library.Snapshot().Select(t => t.Id).ToHashSet(), IpodSnapshot.Read(root), null,
                new HashSet<string>(), new Dictionary<ulong, ReviewChoice>(), IpodSyncRunner.CoverHashOf) { PlaylistMembers = members };
            var result = runner.Run(root, IpodSyncPlanner.Plan(input), input, startFresh: true);
            if (!result.Synced) throw new InvalidOperationException(result.Message);
        }
        Sync();
        // Another cover for one album: the first is unused from now on.
        foreach (var song in library.Snapshot().Where(s => s.Album == Albums[0].Album))
        {
            TagWriter.ChangePictures(song, old => TagWriter.WithFrontCover(old, DrawnPhotos.Draw("New Cover", 400, 400, 90)));
            library.Update([song.Id], t => (t.FileSize, t.FileModifiedUtc) = (new FileInfo(t.Path).Length, File.GetLastWriteTimeUtc(t.Path)));
        }
        var onIpod = IpodSnapshot.Read(root).Database;
        var covers = library.Snapshot().Where(s => s.Album == Albums[0].Album)
            .Select(s => new IpodCoverChange(onIpod.Tracks.Single(t => t.Title == s.Title).TrackId, DrawnPhotos.Draw("New Cover", 400, 400, 90))).ToList();
        // Two songs that aren't in the library stay; one of them loses its file below.
        var others = onIpod.Tracks.Where(t => songs.All(s => s.Title != t.Title)).ToList();
        IpodLibrarySave.Open(root).Save(new IpodChangeSet { Covers = covers, Remove = others.Skip(2).Select(t => t.TrackId).ToList() }, guid, capabilities: model.Capabilities);

        onIpod = IpodSnapshot.Read(root).Database;
        void DeleteFile(string title) => File.Delete(IpodDevice.LocationToPath(root, onIpod.Tracks.Single(t => t.Title == title).Location!));
        DeleteFile("Twelve Rooms Song 2");
        DeleteFile("Twelve Rooms Song 4");
        DeleteFile(others[0].Title!);
        using (var pictures = File.OpenWrite(Path.Combine(root, "iPod_Control", "Artwork", "F1060_1.ithmb"))) pictures.SetLength(pictures.Length - 10);
        foreach (var name in new[] { "LOST.mp3", "FOUND.mp3" }) FakeIpod.WriteSilence(Path.Combine(root, "iPod_Control", "Music", "F07", name));
        // The second entry of the playlist names a song that doesn't exist.
        var file = IpodSongList.PathOn(root);
        var document = ITunesDbDocument.Load(File.ReadAllBytes(file));
        var evening = onIpod.Playlists.First(p => p.Name == "Evening").PlaylistId;
        foreach (var playlist in document.Root.ChildrenWith("mhsd").Where(d => d.U32(0x0C) is 2 or 3).SelectMany(d => d.Children[0].ChildrenWith("mhyp")).Where(p => p.U64(0x1C) == evening))
            playlist.ChildrenWith("mhip").ElementAt(1).SetU32(0x18, 99999);
        File.WriteAllBytes(file, document.Write(guid));
        // An On-The-Go playlist of the first three songs, and one that can't be read.
        var itunes = Path.GetDirectoryName(file)!;
        File.WriteAllBytes(Path.Combine(itunes, "OTGPlaylistInfo"), [.. "mhpo"u8, 20, 0, 0, 0, 4, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0]);
        File.WriteAllBytes(Path.Combine(itunes, "OTGPlaylistInfo_1"), [1, 2, 3]);
        // Plays that can't be read keep the overview from opening, so only the page has them.
        if (App.PracticeOpen == "ipod-repair") File.WriteAllBytes(Path.Combine(itunes, "Play Counts"), [1, 2, 3]);
    }
}
#endif

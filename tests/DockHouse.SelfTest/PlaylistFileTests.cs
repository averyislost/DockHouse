using System.Text;
using DockHouse.Core.Models;
using DockHouse.Core.Playlists;
using DockHouse.Presentation.ViewModels;

namespace DockHouse.SelfTest;

/// <summary>Playlist files: writing, reading what other players write, and finding the songs without guessing.</summary>
public static class PlaylistFileTests
{
    private static Track Song(long id, string path, string artist, string title, int seconds = 200) =>
        new() { Id = id, Path = path, Artist = artist, Title = title, DurationMs = seconds * 1000L, FileSize = 1 };

    public static async Task RunAsync(Check t)
    {
        Console.WriteLine("playlist files:");
        Writing(t);
        Reading(t);
        Matching(t);
        await InTheApp(t);
    }

    private static void Writing(Check t)
    {
        var text = PlaylistFile.Write([Song(1, @"C:\Music\Björk\Jóga.flac", "Björk", "Jóga", 305), Song(2, @"D:\Other\x.mp3", "", "Just\r\na title", 10),
            Song(3, @"C:\Music\#1.mp3", "A", "One", 1), Song(4, @"C:\Music 2\y.mp3", "B", "Two", 1)], @"C:\Music");
        t.Equal("m3u8: songs under the file's folder get a path from there, others the whole one",
            "#EXTM3U\r\n#EXTINF:305,Björk - Jóga\r\nBjörk\\Jóga.flac\r\n#EXTINF:10,Just a title\r\nD:\\Other\\x.mp3\r\n#EXTINF:1,A - One\r\n.\\#1.mp3\r\n#EXTINF:1,B - Two\r\nC:\\Music 2\\y.mp3\r\n", text);
        t.Equal("m3u8: a name Windows can't have", "AC_DC_ best.m3u8", PlaylistFile.FileName("AC/DC: best"));
        t.Equal("m3u8: a name of dots only", "Playlist.m3u8", PlaylistFile.FileName(" .. "));
    }

    private static void Reading(Check t)
    {
        var read = PlaylistFile.Parse("#EXTM3U\n#PLAYLIST:x\n#EXTINF:12.6 logo=\"a\",A - B, C\na.mp3\n\n  b.mp3  \r\n#EXTINF:-1,Radio\r\nhttp://x/y.mp3\r\n#EXTINF:nonsense\nc.mp3");
        t.Equal("m3u: lengths, names, plain lines and remarks", "a.mp3|13|A - B, C / b.mp3|0| / http://x/y.mp3|0|Radio / c.mp3|0|",
            string.Join(" / ", read.Select(e => $"{e.Location}|{e.Seconds}|{e.Name}")));
        t.Equal("m3u: UTF-8 with a mark", "é", PlaylistFile.Decode([0xEF, 0xBB, 0xBF, 0xC3, 0xA9]));
        t.Equal("m3u: UTF-8 without one", "é", PlaylistFile.Decode([0xC3, 0xA9]));
        t.Equal("m3u: UTF-16", "é", PlaylistFile.Decode([0xFF, 0xFE, 0xE9, 0x00]));
        t.True("m3u: an older character set still gives text", PlaylistFile.Decode([(byte)'a', 0xE9, (byte)'b']) is { Length: 3 } s && s[0] == 'a' && s[2] == 'b');
        var refused = false;
        try { PlaylistFile.Decode([1, 0, 2, 0, 3]); } catch (InvalidDataException) { refused = true; }
        t.True("m3u: a file that isn't text is refused", refused);
    }

    private static void Matching(Check t)
    {
        Track[] library =
        [
            Song(1, @"C:\Music\Ann\Red\01 Intro.mp3", "Ann", "Intro", 60), Song(2, @"C:\Music\Bob\Blue\01 Intro.mp3", "Bob", "Intro", 90),
            Song(3, @"C:\Music\Ann\Red\02 Go.mp3", "Ann", "Go", 200), Song(4, @"C:\Music\Ann\Live\07 Go live.mp3", "Ann", "Go", 260),
            Song(5, @"C:\Music\Cy\Solo\03 Unique.mp3", "Cy", "Unique", 100),
        ];
        string Find(params PlaylistFileEntry[] e)
        {
            var m = PlaylistFile.Match(e, @"C:\Music\Lists", library);
            return string.Join(",", m.Songs) + (m.NotFound.Count > 0 ? $" -{m.NotFound.Count}" : "");
        }
        PlaylistFileEntry At(string path, int seconds = 0, string name = "") => new(path, seconds, name);
        t.Equal("match: whole path, whatever its case, order and repeats kept", "3,1,3", Find(At(@"c:\music\ann\red\02 go.mp3"), At(@"C:\Music\Ann\Red\01 Intro.mp3"), At(@"C:\Music\Ann\Red\02 Go.mp3")));
        t.Equal("match: from the file's folder, with either slash", "3,2", Find(At(@"..\Ann\Red\02 Go.mp3"), At("../Bob/Blue/01 Intro.mp3")));
        t.Equal("match: file:// addresses", "1", Find(At("file:///C:/Music/Ann/Red/01%20Intro.mp3")));
        t.Equal("match: the same folders on another drive or PC", "2", Find(At(@"/home/me/Bob/Blue/01 Intro.mp3")));
        t.Equal("match: a file name alone isn't enough", " -1", Find(At(@"E:\x\03 Unique.mp3")));
        t.Equal("match: a file name with the right length is", "5", Find(At(@"E:\x\03 Unique.mp3", 101)));
        t.Equal("match: two that fit equally well are left alone", " -1", Find(At(@"E:\x\01 Intro.mp3")));
        t.Equal("match: the right folder but another length isn't that song", " -1", Find(At(@"E:\Ann\Red\02 Go.mp3", 500)));
        t.Equal("match: artist, title and length", "4", Find(At("somewhere.ogg", 261, "ann - go")));
        t.Equal("match: artist and title of two songs without a length", " -1", Find(At("somewhere.ogg", 0, "Ann - Go")));
        t.Equal("match: a web address and nonsense are only not found", " -2", Find(At("http://a/01 Intro.mp3"), At("\0|<>")));
    }

    private static async Task InTheApp(Check t)
    {
        var folder = Directory.CreateTempSubdirectory("dockhouse-m3u-").FullName;
        try
        {
            using var rig = new LibraryViewsTests.Rig([LibraryViewsTests.Song(1, "Ann", "Red", 1, "Go"), LibraryViewsTests.Song(2, "Bob", "Blue", 1, "Stay")]);
            var ids = rig.Library.Snapshot().Select(s => s.Id).ToList();
            var made = rig.Library.CreatePlaylist("Road: Trip");
            rig.Library.AddToPlaylist(made.Id, [ids[1], ids[0], ids[1]]);
            var file = rig.Ui.PlaylistFileAnswer = Path.Combine(folder, "Road Trip.m3u8");
            await rig.Vm.ExportPlaylistAsync(rig.Vm.Playlists.First(p => p.PlaylistId == made.Id));
            t.True("export: the file is there, with a name offered and nothing left beside it",
                rig.Ui.PlaylistFileOffered == "Road_ Trip.m3u8" && Directory.GetFiles(folder).SequenceEqual([file]));
            await rig.Vm.ImportPlaylistAsync();
            var got = rig.Library.Playlists.Single(p => p.Name == "Road Trip");
            t.True("import: what was exported comes back the same", got.TrackIds.SequenceEqual([ids[1], ids[0], ids[1]]) && !got.IsSmart);
            t.True("import: the new playlist is shown, without a message", rig.Vm.SelectedSource?.PlaylistId == got.Id && rig.Ui.ListMessages.Count == 0);

            File.AppendAllText(file, "#EXTINF:5,Zed - Gone\nC:\\gone.mp3\n");
            await rig.Vm.ImportPlaylistAsync();
            t.True("import: a second one of the same name gets a number", rig.Library.Playlists.Any(p => p.Name.StartsWith("Road Trip ") && p.TrackIds.Count == 3));
            t.True("import: a song that isn't there is named", rig.Ui.ListMessages is [var m] && m.Message.Contains("3 of its 4") && m.Items.SequenceEqual(["Zed - Gone"]));
            var before = rig.Library.Playlists.Count;
            File.WriteAllText(file, "C:\\gone.mp3\n");
            await rig.Vm.ImportPlaylistAsync();
            File.WriteAllText(file, "");
            await rig.Vm.ImportPlaylistAsync();
            rig.Ui.PlaylistFileAnswer = Path.Combine(folder, "not there.m3u");
            await rig.Vm.ImportPlaylistAsync();
            rig.Ui.PlaylistFileAnswer = null;
            await rig.Vm.ImportPlaylistAsync();
            t.True("import: nothing found, an empty file, no file, cancelled: no playlist, and a reason", rig.Library.Playlists.Count == before && rig.Ui.Errors.Count == 2 && rig.Ui.ListMessages.Count == 2);
            rig.Ui.PlaylistFileAnswer = Path.Combine(folder, "no such folder", "x.m3u8");
            await rig.Vm.ExportPlaylistAsync(rig.Vm.Playlists.First(p => p.PlaylistId == made.Id));
            t.True("export: a file that can't be written gives a message", rig.Ui.Errors.Count == 3);
        }
        finally { Directory.Delete(folder, true); }
    }
}

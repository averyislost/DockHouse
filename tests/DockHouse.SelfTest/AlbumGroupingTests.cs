using System.Text.Json;
using DockHouse.Core.Formats;
using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.IPod.ITunesDb;
using DockHouse.Presentation.Cd;
using DockHouse.Presentation.Sync;

namespace DockHouse.SelfTest;

/// <summary>A soundtrack whose files name no album artist is one album, in the library and on the iPod. The files are never changed.</summary>
public static class AlbumGroupingTests
{
    private const string Movie = "Big Movie";

    public static void Run(Check t, string dir)
    {
        Console.WriteLine("Albums without an album artist:");
        Soundtracks(t);
        MainArtist(t);
        SharedFolders(t);
        Changes(t);
        Renaming(t);
        CustomField(t);
        OnTheIpod(t, dir);
        SavedChoices(t);
        Speed(t);
    }

    private static Track Song(string path, string artist, string album = Movie, int number = 0, int count = 0, string albumArtist = "", bool compilation = false) => new()
    {
        Path = @"C:\fake\" + path, Title = Path.GetFileNameWithoutExtension(path), Artist = artist, Album = album, AlbumArtist = albumArtist,
        Compilation = compilation, TrackNumber = number, TrackCount = count, Genre = "Rock", FileSize = 1000, DurationMs = 200_000, SampleRate = 44100, Format = AudioFormat.Mp3,
    };

    private static List<Track> Soundtrack(int songs = 12, string folder = "Movie") =>
        Enumerable.Range(1, songs).Select(i => Song($@"{folder}\{i:00}.mp3", $"Artist {i}", number: i, count: songs)).ToList();

    private static MusicLibrary Library(params IEnumerable<Track>[] songs)
    {
        var library = new MusicLibrary(null);
        library.AddOrUpdateFromScan(songs.SelectMany(s => s).ToList());
        return library;
    }

    private static string Albums(MusicLibrary library) =>
        string.Join(" | ", LibraryQuery.Albums(library.Snapshot()).Select(a => $"{a.Artist}/{a.Title}/{a.TrackCount}"));

    private static void Soundtracks(Check t)
    {
        using var library = Library(Soundtrack());
        t.Equal("a soundtrack by 12 artists is one album", "Various Artists/Big Movie/12", Albums(library));
        t.True("its songs keep their own tags", library.Snapshot().All(s => s is { AlbumArtist: "", Compilation: false } && s.Artist.StartsWith("Artist ")));
        var browser = LibraryQuery.Browse(library.Snapshot(), null, null, null);
        t.True("the column browser lists it once, under Various Artists", browser is { AlbumCount: 1, ArtistCount: 1 } && browser.Artists.Single() == "Various Artists");
        t.True("its songs are in track order", LibraryQuery.Albums(library.Snapshot())[0].Tracks.Select(s => s.TrackNumber).SequenceEqual(Enumerable.Range(1, 12)));
        t.True("nothing about it is saved", !JsonSerializer.Serialize(library.Snapshot()[0]).Contains("Various Artists"));

        using var named = Library([Song(@"M\1.mp3", "A", albumArtist: "Someone"), Song(@"M\2.mp3", "B", albumArtist: "Someone Else")]);
        t.Equal("an album artist in the file always wins", "Someone/Big Movie/1 | Someone Else/Big Movie/1", Albums(named));
        using var nameless = Library([Song(@"M\1.mp3", "A", album: ""), Song(@"M\2.mp3", "B", album: "")]);
        t.Equal("songs without an album aren't joined", 2, LibraryQuery.Albums(nameless.Snapshot()).Count);
    }

    private static void MainArtist(Check t)
    {
        using var mixtape = Library([Song(@"Tape\1.mp3", "Ann"), Song(@"Tape\2.mp3", "Ann feat. Bob"), Song(@"Tape\3.mp3", "Ann (ft. Cy)"), Song(@"Tape\4.mp3", "Ann")]);
        t.Equal("one artist with guests stays under that artist", "Ann/Big Movie/4", Albums(mixtape));
        using var most = Library([Song(@"Tape\1.mp3", "Ann", number: 1), Song(@"Tape\2.mp3", "Ann", number: 2), Song(@"Tape\3.mp3", "Bob", number: 3)]);
        t.Equal("the artist of most songs is the album's", "Ann/Big Movie/3", Albums(most));
        using var half = Library([Song(@"Tape\1.mp3", "Ann", number: 1), Song(@"Tape\2.mp3", "Bob", number: 2)]);
        t.Equal("half isn't most", "Various Artists/Big Movie/2", Albums(half));
    }

    private static void SharedFolders(Check t)
    {
        IEnumerable<Track> Hits(string artist, int songs) => Enumerable.Range(1, songs).Select(i => Song($"{artist} {i}.mp3", artist, "Greatest Hits", i, songs));
        t.Equal("one folder for everything: two artists' Greatest Hits stay two albums", "Ann/Greatest Hits/3 | Bob/Greatest Hits/4",
            Albums(Library(Hits("Ann", 3), Hits("Bob", 4), [Song("x.mp3", "Cy", "Other")])).Replace(" | Cy/Other/1", ""));
        using var single = Library([Song("a.mp3", "Ann", "Greatest Hits", 3, 17), Song("b.mp3", "Bob", "Greatest Hits", 7, 19), Song("x.mp3", "Cy", "Other")]);
        t.Equal("… also one song of each", 3, LibraryQuery.Albums(single.Snapshot()).Count);
        using var unknown = Library([Song("a.mp3", "Ann", "Greatest Hits"), Song("b.mp3", "Bob", "Greatest Hits"), Song("x.mp3", "Cy", "Other")]);
        t.Equal("… or songs without numbers", 3, LibraryQuery.Albums(unknown.Snapshot()).Count);
        using var mixed = Library(Soundtrack(folder: "Everything"), [Song(@"Everything\x.mp3", "Cy", "Other")]);
        t.Equal("a soundtrack there is still one album: its numbers fit together", "Cy/Other/1 | Various Artists/Big Movie/12", Albums(mixed));
        using var apart = Library([Song(@"Ann\1.mp3", "Ann"), Song(@"Bob\1.mp3", "Bob")]);
        t.Equal("the same name in different folders stays apart", 2, LibraryQuery.Albums(apart.Snapshot()).Count);
    }

    private static void Changes(Check t)
    {
        using var library = Library(Soundtrack(2).Take(1));
        t.Equal("one song so far: under its artist", "Artist 1/Big Movie/1", Albums(library));
        library.AddOrUpdateFromScan(Soundtrack(2).Skip(1));
        t.Equal("another joins it later: one album", "Various Artists/Big Movie/2", Albums(library));
        var ids = library.Snapshot().Select(s => s.Id).ToList();
        library.Update([ids[1]], s => s.Album = "Elsewhere");
        t.Equal("an album renamed in one song: both are on their own", "Artist 1/Big Movie/1 | Artist 2/Elsewhere/1", Albums(library));
        library.Update([ids[1]], s => s.Album = Movie);
        library.Remove([ids[1]]);
        t.Equal("the other song removed: back under its artist", "Artist 1/Big Movie/1", Albums(library));
    }

    private static void Renaming(Check t)
    {
        using var library = Library(Soundtrack(3));
        t.True("renaming its Various Artists gives the songs an album artist and keeps theirs",
            NameChange.Artist(library.Snapshot(), "New") is { Count: 3 } edits && edits.Values.All(e => e is { AlbumArtist: "New", Artist: null }));
        t.True("Look Up All asks about it once, as Various Artists", AlbumMatching.Group(library.Snapshot()).Count == 1 && AlbumMatching.ArtistOf(library.Snapshot()[0]) == "Various Artists");
    }

    /// <summary>A second of silence as an MP3 with an empty ID3 tag.</summary>
    private static string Mp3(string folder, string name, Action<TagLib.File, TagLib.Id3v2.Tag> fill)
    {
        var frame = new byte[417];
        (frame[0], frame[1], frame[2]) = (0xFF, 0xFB, 0x90);
        var path = Path.Combine(Directory.CreateDirectory(folder).FullName, name);
        File.WriteAllBytes(path, Enumerable.Repeat(frame, 40).SelectMany(b => b).ToArray());
        using var file = TagLib.File.Create(path);
        fill(file, (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2, true));
        file.Save();
        return path;
    }

    private static void CustomField(Check t)
    {
        var folder = Directory.CreateTempSubdirectory("dockhouse-grouping-").FullName;
        try
        {
            var path = Mp3(folder, "a.mp3", (_, id3) => TagLib.Id3v2.UserTextInformationFrame.Get(id3, "COMPILATION", true).Text = ["1"]);
            var song = TagReader.Read(path);
            t.True("an MP3's COMPILATION field is read as the compilation mark", song.Compilation);
            using var library = Library([song]);
            new TagEditor(library).Apply([library.Snapshot()[0].Id], new TagEdit { Compilation = false });
            t.True("… and unticking the box takes it out", !TagReader.Read(path).Compilation);
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void OnTheIpod(Check t, string dir)
    {
        var folder = Directory.CreateTempSubdirectory("dockhouse-grouping-").FullName;
        try
        {
            List<Track> Files(string name, Func<int, string> artist, bool marked = false) => Enumerable.Range(1, 4).Select(i => TagReader.Read(Mp3(Path.Combine(folder, name), $"{i}.mp3", (f, id3) =>
            {
                (f.Tag.Title, f.Tag.Performers, f.Tag.Album, f.Tag.Track) = ($"{name} {i}", [artist(i)], name, (uint)i);
                if (marked) TagLib.Id3v2.TextInformationFrame.Get(id3, "TCMP", true).Text = ["1"];
            }))).ToList();
            using var library = Library(Files("Movie", i => $"Artist {i}"), Files("Marked", i => $"Artist {i}", marked: true), Files("Tape", i => i == 1 ? "Ann feat. Bob" : "Ann"), Files("Plain", _ => "Cy"));
            var songs = library.Snapshot().Select((s, i) => IpodTrackMapper.ToIpodSong(s, DateTimeOffset.UnixEpoch.AddYears(50), withCover: false).Track with { Location = $"iPod_Control/Music/F00/T{i:000}.mp3" }).ToList();
            var doc = ITunesDbDocument.Load(Convert.FromBase64String(File.ReadAllText(Path.Combine(dir, "original-empty.b64"))));
            doc.AddTracks(songs);
            foreach (var name in new[] { "Movie", "Marked", "Tape", "Plain" })
            {
                var refs = doc.Tracks.Where(m => m.ChildrenWith("mhod").Any(c => c.MhodType == MhodType.Album && c.StringValue() == name)).Select(m => m.U32(0x120)).ToList();
                t.True($"iPod: {name} is one album", refs.Count == 4 && refs.Distinct().Count() == 1 && refs[0] != 0, string.Join(",", refs));
            }

            Track Of(string album) => library.Snapshot().First(s => s.Album == album);
            t.True("iPod: a soundtrack goes as a compilation by Various Artists", songs.Single(s => s.Title == "Movie 1") is { Compilation: true, AlbumArtist: "Various Artists", Artist: "Artist 1" });
            t.True("iPod: a mixtape goes under its main artist, not as a compilation", songs.Single(s => s.Title == "Tape 1") is { Compilation: false, AlbumArtist: "Ann", Artist: "Ann feat. Bob" });
            t.True("iPod: an ordinary album goes as it did", songs.Single(s => s.Title == "Plain 1") is { Compilation: false, AlbumArtist: "" });
            t.True("iPod: a song already there gets the same", IpodSongFacts.ToUpdate(Of("Movie"), 1) is { Compilation: true, AlbumArtist: "Various Artists" }
                && IpodSongFacts.ToUpdate(Of("Plain"), 1) is { Compilation: false, AlbumArtist: null });

            var alone = Of("Movie").Clone();
            alone.AlbumArtist = "Various Artists";
            alone.Compilation = true;
            t.Equal("iPod: … and counts as changed since the last sync", IpodSongFacts.TagHash(alone), IpodSongFacts.TagHash(Of("Movie")));
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void SavedChoices(Check t)
    {
        using var library = Library(Soundtrack(4), [Song(@"Solo\1.mp3", "Artist 1", "Solo")]);
        var songs = library.Snapshot().Where(s => s.Album == Movie).ToList();
        string Old(Track s) => $"{s.Artist}\u001f{s.Album}".ToLowerInvariant();
        IReadOnlySet<long> Chosen(IpodSelection s) => IpodSyncSelection.Chosen(library, IpodSyncMode.Selected, s);
        IpodSelection Ticked(params string[] keys) => new() { ArtistsLinked = true, AlbumKeys = [.. keys] };

        var all = Ticked([.. songs.Select(Old)]);
        t.True("saved ticks: all the pieces ticked = the whole album", Chosen(all).SetEquals(songs.Select(s => s.Id))
            && IpodSyncSelection.PickerRows(library, all).Selection is { SongIds.Count: 0, AlbumKeys.Count: 1 });
        var one = Ticked(Old(songs[1]));
        t.True("saved ticks: one piece ticked = still that song only", Chosen(one).SetEquals([songs[1].Id]));
        t.True("… and the album shows a dash", IpodSyncSelection.PickerRows(library, one).Albums.Single(a => a.Label.StartsWith(Movie)).Tick.Tick == IpodTick.Some);

        var artist = new IpodSelection { ArtistsLinked = true, Artists = ["Artist 1"] };
        t.Equal("saved ticks: an artist keeps their song of the soundtrack", 2, Chosen(artist).Count);
        var rows = IpodSyncSelection.PickerRows(library, artist);
        var without = rows.Tree.SetAlbums(rows.Selection, [songs[0].AlbumKey], on: false);
        t.Equal("… until the soundtrack is unticked, for good", 1, Chosen(without).Count);
        t.Equal("… also once saved", 1, Chosen(without.Clone()).Count);

        var rules = new IpodFormatRules(IpodFormatChoices.Parse("alac"), [new IpodFormatOverride { AlbumKey = Old(songs[2]), ConvertTo = "mp3128" }], new Dictionary<long, IReadOnlyList<long>>());
        t.True("a piece's own format still counts for its song", rules.ChoiceFor(songs[2]) != rules.Main && rules.ChoiceFor(songs[0]) == rules.Main);
    }

    private static void Speed(Check t)
    {
        var songs = Enumerable.Range(0, 50_000).Select(i => Song($@"{i / 10}\{i % 10}.mp3", $"Artist {i % 7}", $"Album {i / 10}", i % 10 + 1, 10)).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var library = Library(songs);
        t.Timed("50,000 songs in 5,000 such albums: adding them", watch.ElapsedMilliseconds, 1500);
        t.Equal("… 5,000 albums", 5000, LibraryQuery.AlbumCount(library.Snapshot()));
        watch.Restart();
        foreach (var s in library.Snapshot().Take(1000)) library.Update([s.Id], x => x.Year = 2000);
        t.Timed("… 1,000 songs changed one at a time", watch.ElapsedMilliseconds, 500);
    }
}

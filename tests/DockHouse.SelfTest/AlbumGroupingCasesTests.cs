using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.IPod.ITunesDb;
using DockHouse.Presentation.Sync;

namespace DockHouse.SelfTest;

/// <summary>Which songs are one album, situation by situation: each is looked at in the library and in the album list an iPod gets.</summary>
public static class AlbumGroupingCasesTests
{
    private sealed record S(string Path, string Artist, string Album, int No = 0, int Of = 0, string By = "", bool Mark = false, int Disc = 0, MediaKind? Kind = null, string? Title = null);

    private static string _root = "", _dir = "";

    public static void Run(Check t, string dir)
    {
        Console.WriteLine("Which songs are one album, here and on the iPod:");
        _dir = dir;
        _root = Directory.CreateTempSubdirectory("dockhouse-albums-").FullName;
        try
        {
            Joined(t);
            Apart(t);
            AnyOrder(t);
            OneArtistMarked(t);
        SecondSync(t);
            Random(t);
        }
        finally { Directory.Delete(_root, true); }
    }

    /// <summary>n songs by n artists, or by <paramref name="artist"/>.</summary>
    private static IEnumerable<S> Many(int n, Func<int, string> path, Func<int, string>? artist = null, string album = "Movie", bool numbers = true, bool totals = true, int disc = 0, string by = "", int from = 1) =>
        Enumerable.Range(from, n).Select(i => new S(path(i), (artist ?? (k => $"Artist {k}"))(i), album, numbers ? i : 0, totals ? n + from - 1 : 0, by, false, disc));

    private static List<Track> Tracks(IEnumerable<S> songs) => songs.Select(s =>
    {
        var path = Path.Combine(_root, s.Path.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path)) File.WriteAllBytes(path, []);
        return new Track
        {
            Path = path, Title = s.Title ?? s.Path, Artist = s.Artist, Album = s.Album, TrackNumber = s.No, TrackCount = s.Of, AlbumArtist = s.By, Compilation = s.Mark,
            DiscNumber = s.Disc, KindChoice = s.Kind, Genre = "Rock", FileSize = 1000, DurationMs = 200_000, SampleRate = 44100, Bitrate = 192, Format = AudioFormat.Mp3,
        };
    }).ToList();

    private static List<NewIpodTrack> Sent(IEnumerable<Track> songs) => songs.Select((s, i) =>
        IpodTrackMapper.ToIpodSong(s, DateTimeOffset.UnixEpoch.AddYears(50), withCover: false).Track with { Location = $"iPod_Control/Music/F00/T{i:0000}.mp3" }).ToList();

    private static ITunesDbDocument Ipod(IEnumerable<Track> songs)
    {
        var doc = ITunesDbDocument.Load(Convert.FromBase64String(File.ReadAllText(Path.Combine(_dir, "original-empty.b64"))));
        doc.AddTracks(Sent(songs));
        return doc;
    }

    private static string Sizes(IEnumerable<int> sizes) => string.Join("+", sizes.OrderDescending());

    /// <summary>The sizes of the albums, biggest first, in the library and on the iPod.</summary>
    private static (string Library, string Ipod) Look(IEnumerable<Track> songs)
    {
        using var library = new MusicLibrary(null);
        library.AddOrUpdateFromScan(songs);
        return (Sizes(LibraryQuery.Albums(library.Snapshot()).Select(a => a.TrackCount)),
            Sizes(Ipod(library.Snapshot()).Tracks.GroupBy(m => m.U32(0x120)).Select(g => g.Count())));
    }

    private static void Case(Check t, string name, string sizes, params IEnumerable<S>[] songs)
    {
        var (library, ipod) = Look(Tracks(songs.SelectMany(s => s)));
        t.True(name, library == sizes && ipod == sizes, $"expected {sizes}, library {library}, iPod {ipod}");
    }

    private static S[] One(params S[] s) => s;

    private static void Joined(Check t)
    {
        Case(t, "one: a soundtrack in its folder", "12", Many(12, i => $@"Movie\{i}.mp3"));
        Case(t, "one: … without track totals", "12", Many(12, i => $@"Movie\{i}.mp3", totals: false));
        Case(t, "one: … without any numbers", "12", Many(12, i => $@"Movie\{i}.mp3", numbers: false, totals: false));
        Case(t, "one: … with a few songs missing", "6", Many(12, i => $@"Movie\{i}.mp3").Where((_, i) => i % 5 < 2));
        Case(t, "one: … with capitals differing", "2", One(new(@"Movie\1.mp3", "A", "Movie", 1, 2, "Zed"), new(@"Movie\2.mp3", "B", "Movie", 2, 2, "Zed")));
        Case(t, "one: … each song in a folder of its artist", "12", Many(12, i => $@"Artist {i}\Movie\{i}.mp3"));
        Case(t, "one: … also without track totals", "12", Many(12, i => $@"Artist {i}\Movie\{i}.mp3", totals: false));
        Case(t, "one: … also with songs missing", "9", Many(12, i => $@"Artist {i}\Movie\{i}.mp3").Take(9));
        Case(t, "one: … all music in one folder", "12+1", Many(12, i => $"m{i}.mp3"), One(new S("x.mp3", "X", "Other")));
        Case(t, "one: a composer with other artists", "12", Many(12, i => $@"Movie\{i}.mp3", i => i < 9 ? "Composer" : $"Artist {i}"));
        Case(t, "one: … in folders by artist", "12", Many(12, i => $@"{(i < 12 ? "Composer" : "Guest")}\Movie\{i}.mp3", i => i < 12 ? "Composer" : "Guest"));
        Case(t, "one: two artists sharing an album", "10", Many(10, i => $@"Versus\{i}.mp3", i => i % 2 == 0 ? "Ann" : "Bob", "Versus", totals: false));
        Case(t, "one: a mixtape with guests", "10", Many(10, i => $@"Tape\{i}.mp3", i => i % 3 == 0 ? $"Ann feat. G{i}" : "Ann", "Tape", numbers: false));
        Case(t, "one: … in folders by artist", "10", Many(10, i => $@"{(i % 3 == 0 ? $"Ann feat. G{i}" : "Ann")}\Tape\{i}.mp3", i => i % 3 == 0 ? $"Ann feat. G{i}" : "Ann", "Tape", numbers: false));
        Case(t, "one: two discs, numbered in the tags", "20", Many(10, i => $@"Movie\1-{i}.mp3", disc: 1), Many(10, i => $@"Movie\2-{i}.mp3", i => $"Other {i}", disc: 2));
        Case(t, "one: two discs in folders CD1 and CD2", "20", Many(10, i => $@"Movie\CD1\{i}.mp3"), Many(10, i => $@"Movie\CD2\{i}.mp3", i => $"Other {i}"));
        Case(t, "one: … in folders Movie (Disc 1) and Movie (Disc 2), a different main artist each", "20",
            Many(10, i => $@"Movie (Disc 1)\{i}.mp3", i => i < 8 ? "Ann" : $"A{i}"), Many(10, i => $@"Movie (Disc 2)\{i}.mp3", i => i < 8 ? "Bob" : $"B{i}"));
        Case(t, "one: two discs in one folder without disc numbers", "20", Many(10, i => $@"Movie\a{i}.mp3"), Many(10, i => $@"Movie\b{i}.mp3", i => $"Other {i}"));
        Case(t, "one: discs by artist folders, numbered in the tags", "12", Many(6, i => $@"Artist {i}\Movie\1-{i}.mp3", disc: 1), Many(6, i => $@"Other {i}\Movie\2-{i}.mp3", i => $"Other {i}", disc: 2));
        Case(t, "one: every song kept twice", "24", Many(12, i => $@"Movie\{i}.mp3").Select(s => s with { Title = "T" + s.No }), Many(12, i => $@"Movie\{i} copy.mp3").Select(s => s with { Title = "T" + s.No }));
        Case(t, "one: marked in the files", "12", Many(12, i => $@"Movie\{i}.mp3").Select(s => s with { Mark = true }));
        Case(t, "one: marked in some files only", "12", Many(12, i => $@"Movie\{i}.mp3").Select(s => s with { Mark = s.No > 3 }));
        Case(t, "one: … marked in one file only", "12", Many(12, i => $@"Movie\{i}.mp3").Select(s => s with { Mark = s.No == 3 }));
        Case(t, "one: album artist in every file, marked in some", "12", Many(12, i => $@"Movie\{i}.mp3", by: "Various Artists").Select(s => s with { Mark = s.No > 6 }));
        Case(t, "one: album artist missing in one file", "12", Many(12, i => $@"Movie\{i}.mp3").Select(s => s with { By = s.No == 4 ? "" : "Various Artists" }));
        Case(t, "one: … and it is someone's album", "12", Many(12, i => $@"Movie\{i}.mp3").Select(s => s with { By = s.No == 4 ? "" : "Composer" }));
        Case(t, "one: an artist missing in one file", "12", Many(12, i => $@"Movie\{i}.mp3", i => i == 5 ? "" : $"Artist {i}"));
        Case(t, "one: an ordinary album, spread over folders", "4", Many(4, i => $@"f{i % 2}\{i}.mp3", _ => "Ann"));
    }

    private static void Apart(Check t)
    {
        const string hits = "Greatest Hits";
        Case(t, "apart: two artists' Greatest Hits in folders of their own", "10+8", Many(10, i => $@"Ann\{hits}\{i}.mp3", _ => "Ann", hits), Many(8, i => $@"Bob\{hits}\{i}.mp3", _ => "Bob", hits));
        Case(t, "apart: … in one Greatest Hits folder", "10+8", Many(10, i => $@"{hits}\a{i}.mp3", _ => "Ann", hits), Many(8, i => $@"{hits}\b{i}.mp3", _ => "Bob", hits));
        Case(t, "apart: … of the same length", "10+10", Many(10, i => $@"{hits}\a{i}.mp3", _ => "Ann", hits), Many(10, i => $@"{hits}\b{i}.mp3", _ => "Bob", hits));
        Case(t, "apart: … without numbers", "10+8", Many(10, i => $@"{hits}\a{i}.mp3", _ => "Ann", hits, numbers: false, totals: false), Many(8, i => $@"{hits}\b{i}.mp3", _ => "Bob", hits, numbers: false, totals: false));
        Case(t, "apart: … another name everyone uses, five artists", "4+4+4+4+4", Enumerable.Range(1, 5).SelectMany(a => Many(4, i => $@"Demo Tape\{a}{i}.mp3", _ => $"Artist {a}", "Demo Tape")));
        Case(t, "apart: … three artists, no numbers", "4+4+4", Enumerable.Range(1, 3).SelectMany(a => Many(4, i => $@"Sessions\{a}{i}.mp3", _ => $"Artist {a}", "Sessions", numbers: false, totals: false)));
        Case(t, "apart: one song each from four Greatest Hits", "1+1+1+1", Enumerable.Range(1, 4).Select(a => new S($@"{hits}\{a}.mp3", $"Artist {a}", hits, a * 2, 10 + a)));
        Case(t, "apart: … without numbers", "1+1+1+1", Enumerable.Range(1, 4).Select(a => new S($@"{hits}\{a}.mp3", $"Artist {a}", hits)));
        Case(t, "apart: … in one big folder, with the same total by chance", "1+1+1", One(new("a.mp3", "Ann", hits, 3, 12), new("b.mp3", "Bob", hits, 7, 12), new("x.mp3", "X", "Other")));
        Case(t, "apart: … in folders of their own, with the same total by chance", "1+1", One(new(@"Ann\a.mp3", "Ann", hits, 3, 12), new(@"Bob\b.mp3", "Bob", hits, 7, 12)));
        Case(t, "apart: two halves of a short single by chance", "1+1", One(new(@"Ann\a.mp3", "Ann", "Live", 1, 2), new(@"Bob\b.mp3", "Bob", "Live", 2, 2)));
        Case(t, "apart: two artists' albums of one name, one of them short", "12+2", Many(12, i => $@"Ann\Home\{i}.mp3", _ => "Ann", "Home"), Many(2, i => $@"Bob\Home\{i}.mp3", _ => "Bob", "Home"));
        Case(t, "apart: downloads called Unknown Album", "1+1+1+1+1", Many(5, i => $@"Downloads\{i}.mp3", album: "Unknown Album", numbers: false, totals: false));
        Case(t, "apart: … or Single", "1+1+1+1+1", Many(5, i => $@"Downloads\{i}.mp3", album: "Single", numbers: false, totals: false));
        Case(t, "apart: songs without an album", "1+1+1", Many(3, i => $@"Loose\{i}.mp3", album: "", numbers: false, totals: false));
        Case(t, "apart: an album artist of its own in each file", "1+1+1", Many(3, i => $@"M\{i}.mp3").Select(s => s with { By = s.Artist }));
        Case(t, "apart: a soundtrack beside someone's album of that name", "12+10", Many(12, i => $@"Movie\{i}.mp3"), Many(10, i => $@"Zed\Movie\{i}.mp3", _ => "Zed"));
        Case(t, "apart: two different discs named CD1 and CD2", "10+10", Many(10, i => $@"Rips\CD1\{i}.mp3", _ => "Ann", hits), Many(10, i => $@"Rips\CD2\{i}.mp3", _ => "Bob", hits));

        Case(t, "apart: an artist's album in one folder with a compilation of that name", "8" + string.Concat(Enumerable.Repeat("+1", 12)),
            Many(8, i => $@"Home\a{i}.mp3", _ => "Ann", "Home"), Many(12, i => $@"Home\b{i}.mp3", album: "Home"));
        Case(t, "apart: … neither with numbers", "8" + string.Concat(Enumerable.Repeat("+1", 12)),
            Many(8, i => $@"Home\a{i}.mp3", _ => "Ann", "Home", numbers: false), Many(12, i => $@"Home\b{i}.mp3", album: "Home", numbers: false));
        Case(t, "apart: two compilations of one name in one folder, one with numbers", Sizes(Enumerable.Repeat(1, 20)),
            Many(8, i => $@"Home\a{i}.mp3", album: "Home", numbers: false), Many(12, i => $@"Home\b{i}.mp3", i => $"Other {i}", "Home"));
        Case(t, "apart: a stray song beside an album whose files half name the artist", "8+1",
            Many(8, i => $@"Home\a{i}.mp3", _ => "Ann", "Home").Select(s => s with { By = s.No % 2 == 0 ? "Ann" : "" }), One(new S(@"Home\b.mp3", "Bob", "Home", 6, 8)));

        // Two films' albums that are both called Soundtrack would become one if each were joined: neither is.
        var films = new[] { Many(8, i => $@"Film A\{i}.mp3", i => $"A{i}", "Soundtrack"), Many(9, i => $@"Film B\{i}.mp3", i => $"B{i}", "Soundtrack") };
        var (library, ipod) = Look(Tracks(films.SelectMany(f => f)));
        t.True("apart: two films' albums both called Soundtrack never mix", library == ipod && library == Sizes(Enumerable.Repeat(1, 17)), $"library {library}, iPod {ipod}");
        Case(t, "apart: … also when one of them is marked", "9" + string.Concat(Enumerable.Repeat("+1", 8)), films[0], films[1].Select(s => s with { Mark = true }));

        var book = MediaKind.Audiobook;
        using var spoken = new MusicLibrary(null);
        spoken.AddOrUpdateFromScan(Tracks(Many(6, i => $@"Book\{i}.mp3", album: "Book").Select(s => s with { Kind = book })));
        t.True("apart: audiobooks are left alone", spoken.Snapshot().All(s => s.SharedAlbumArtist is null) && Sent(spoken.Snapshot()).All(s => s.AlbumArtist == ""));
    }

    /// <summary>The same albums come out whatever the order songs are found in, and after a restart.</summary>
    private static void AnyOrder(Check t)
    {
        var songs = Many(12, i => $@"Artist {i}\Movie\{i}.mp3").Concat(Many(10, i => $@"Tape\{i}.mp3", i => i % 3 == 0 ? $"Ann feat. G{i}" : "Ann", "Tape"))
            .Concat(Many(10, i => $@"Two\CD1\{i}.mp3", album: "Two")).Concat(Many(10, i => $@"Two\CD2\{i}.mp3", i => $"Other {i}", "Two")).Concat(Many(8, i => $@"Mixed\{i}.mp3", album: "Mixed"))
            .Concat(Many(3, i => $@"Mixed\x{i}.mp3", _ => "X", "More")).ToList();
        var random = new Random(5);
        string Of(MusicLibrary l) => string.Join("|", l.Snapshot().OrderBy(s => s.Path, StringComparer.Ordinal).Select(s => s.AlbumKey + s.IsOnCompilation));
        string? first = null;
        var same = true;
        for (var round = 0; round < 30; round++)
        {
            using var library = new MusicLibrary(null);
            foreach (var batch in Tracks(songs.OrderBy(_ => random.Next())).Chunk(1 + random.Next(9))) library.AddOrUpdateFromScan(batch);
            // Changes and back again: nothing may stick.
            var some = library.Snapshot().OrderBy(_ => random.Next()).Take(8).ToList();
            var names = some.ToDictionary(s => s.Id, s => s.Album);
            foreach (var s in some) library.Update([s.Id], x => x.Album = "Elsewhere");
            foreach (var s in some) library.Update([s.Id], x => x.Album = names[x.Id]);
            var gone = library.Snapshot().OrderBy(_ => random.Next()).Take(5).ToList();
            library.Remove(gone.Select(s => s.Id));
            library.AddOrUpdateFromScan(gone.Select(s => s.Clone()));
            var now = Of(library);
            first ??= now;
            same &= now == first;
        }
        t.True("any order of finding, changing and removing gives the same albums", same);

        var folder = Directory.CreateDirectory(Path.Combine(_root, "saved")).FullName;
        using (var library = new MusicLibrary(new LibraryStore(folder))) library.AddOrUpdateFromScan(Tracks(songs));
        using var again = new MusicLibrary(new LibraryStore(folder));
        t.Equal("the same after a restart", first, Of(again));
        t.True("nothing about it is in the saved library", !File.ReadAllText(Directory.GetFiles(folder, "library.json").Single()).Contains("Various Artists"));
    }

    private static void SecondSync(Check t)
    {
        using var library = new MusicLibrary(null);
        library.AddOrUpdateFromScan(Tracks(Many(12, i => $@"Sync\{i}.mp3").Select(s => s with { Mark = s.No > 9 }).Concat(Many(6, i => $@"Tape\{i}.mp3", i => i == 1 ? "Ann ft. Bob" : "Ann", "Tape"))
            .Concat(Many(3, i => $@"Plain\{i}.mp3", _ => "Cy", "Plain"))));
        var guid = Enumerable.Repeat((byte)0x11, 8).ToArray();
        var onIpod = ITunesDbReader.Read(Ipod(library.Snapshot()).Write(guid)).Tracks;
        var differ = library.Snapshot().Where(s => IpodSyncPlanner.DifferencesOnIpod(s, onIpod.Single(p => p.Title == s.Title)).Any(d => d.Field is "album artist" or "compilation" or "artist" or "album")).ToList();
        t.True("a second sync has nothing to send for them", onIpod.Count == 21 && differ.Count == 0, string.Join(", ", differ.Select(s => s.Title)));

        // An iPod synced by an earlier version: the pieces come together by an update in place.
        var doc = ITunesDbDocument.Load(Convert.FromBase64String(File.ReadAllText(Path.Combine(_dir, "original-empty.b64"))));
        doc.AddTracks(Sent(library.Snapshot()).Zip(library.Snapshot(), (n, s) => n with { AlbumArtist = s.AlbumArtist, Compilation = s.Compilation }).ToList());
        var before = doc.Tracks.Select(m => m.U32(0x120)).Distinct().Count();
        var ids = doc.Tracks.Select(m => m.U32(0x10)).ToList();
        doc.UpdateTracks(library.Snapshot().Select((s, i) => IpodSongFacts.ToUpdate(s, ids[i])).ToList());
        t.True("an iPod synced before: its split albums become one each", before > 10 && doc.Tracks.Select(m => m.U32(0x120)).Distinct().Count() == 3, $"{before} → {doc.Tracks.Select(m => m.U32(0x120)).Distinct().Count()}");
    }

    /// <summary>Albums marked as compilations that are all by one artist (mixtapes): the iPod keeps the album artist it has (averyislost, Dec 30 2026).</summary>
    private static void OneArtistMarked(Check t)
    {
        var guid = Enumerable.Repeat((byte)0x11, 8).ToArray();
        (List<Track> Songs, IReadOnlyList<IpodTrack> OnIpod) After(params IEnumerable<S>[] songs)
        {
            // An iPod where another program put each song's main artist as the album artist.
            using var library = new MusicLibrary(null);
            library.AddOrUpdateFromScan(Tracks(songs.SelectMany(s => s)));
            var all = library.Snapshot().ToList();
            var doc = ITunesDbDocument.Load(Convert.FromBase64String(File.ReadAllText(Path.Combine(_dir, "original-empty.b64"))));
            doc.AddTracks(Sent(all).Zip(all, (n, s) => n with { AlbumArtist = AlbumGrouping.WithoutGuest(s.Artist), Compilation = true }).ToList());
            var ids = doc.Tracks.Select(m => m.U32(0x10)).ToList();
            doc.UpdateTracks(all.Select((s, i) => IpodSongFacts.ToUpdate(s, ids[i])).ToList());
            return (all, ITunesDbReader.Read(doc.Write(guid)).Tracks);
        }
        static string Artists(IEnumerable<IpodTrack> songs) => string.Join(" | ", songs.Select(p => p.AlbumArtist + (p.Compilation ? "*" : "")).Distinct().Order());
        static IEnumerable<S> Tape(string artist, string album = "Tape", string folder = "Tape") => Many(8, i => $@"{folder}\{artist}{i}.mp3", _ => artist, album).Select(s => s with { Mark = true });

        var (songs, onIpod) = After(Tape("Ann"));
        t.Equal("marked, one artist: the iPod's album artist stays", "Ann*", Artists(onIpod));
        t.True("… and nothing counts as changed", songs.All(s => IpodSongFacts.IpodAlbumArtist(s) == "" && s.IsOnCompilation));
        Case(t, "marked, one artist: one album on a new iPod too", "8", Tape("Ann"));

        (_, onIpod) = After(Tape("Ann").Select(s => s.No % 3 == 0 ? s with { Artist = $"Ann feat. Guest {s.No}" } : s));
        t.Equal("marked, one artist with guests: under that artist", "Ann*", Artists(onIpod));
        Case(t, "marked, one artist with guests: one album on a new iPod", "8", Tape("Ann").Select(s => s.No % 3 == 0 ? s with { Artist = $"Ann feat. Guest {s.No}" } : s));

        (_, onIpod) = After(Tape("Ann", "Greatest Hits", "A"), Tape("Bob", "Greatest Hits", "B"));
        t.Equal("marked, two artists' albums of one name: each keeps its artist", "Ann* | Bob*", Artists(onIpod));

        (_, onIpod) = After(Many(8, i => $@"Film\{i}.mp3", album: "Film").Select(s => s with { Mark = true }));
        t.Equal("marked, many artists: Various Artists", "Various Artists*", Artists(onIpod));

        // The marks change in the library: what was worked out before doesn't stay behind.
        using var changing = new MusicLibrary(null);
        changing.AddOrUpdateFromScan(Tracks(Tape("Ann")));
        changing.Update(changing.Snapshot().Where(s => s.TrackNumber > 1).Select(s => s.Id), s => s.Artist = "Artist " + s.TrackNumber);
        t.True("marked, then given many artists: Various Artists", changing.Snapshot().All(s => IpodSongFacts.IpodAlbumArtist(s) == "Various Artists"));
        changing.Update(changing.Snapshot().Select(s => s.Id), s => (s.Artist, s.Compilation) = ("Ann", false));
        t.True("the mark taken off: nothing worked out is left", changing.Snapshot().All(s => IpodSongFacts.IpodAlbumArtist(s) == "" && !s.IsOnCompilation));
    }

    /// <summary>Random libraries whose real albums are known: albums must never mix, and the ordinary shapes must be whole.</summary>
    private static void Random(Check t)
    {
        var random = new Random(int.TryParse(Environment.GetEnvironmentVariable("DOCKHOUSE_TEST_SEED"), out var seed) ? seed : 20261229);
        int rounds = 400, hard = 0, hardSplit = 0;
        int mixed = 0, uneven = 0, split = 0, albums = 0;
        string? example = null;
        string[] common = ["Greatest Hits", "Live", "Soundtrack", "Home", "Best Of", "Sessions"];
        for (var round = 0; round < rounds; round++)
        {
            var songs = new List<S>();
            var real = new Dictionary<string, (int Album, bool Whole)>();
            var layout = random.Next(4);   // Artist\Album, Album, everything in one folder, a folder per album
            var used = new HashSet<string>();
            for (var a = 0; a < 6; a++)
            {
                var (kind, tagged) = (random.Next(3), random.Next(4));   // an artist's album, one with guests, various artists
                var name = random.Next(kind == 2 ? 5 : 2) > 0 ? $"Album {round} {a}" : common[random.Next(common.Length)];
                var n = 6 + random.Next(10);
                var totals = random.Next(3) > 0;
                var missing = random.Next(3) == 0 ? random.Next(3) : 0;
                var numbers = random.Next(4) > 0;
                // The hard ones: no numbers, a name others have, or tags in some files only.
                var easy = numbers && !common.Contains(name) && tagged > 0;
                var artist = $"Main {a}";
                for (var i = 1; i <= n - missing; i++)
                {
                    var by = kind == 2 ? $"V{a} {i}" : kind == 1 && i % 4 == 0 ? $"{artist} feat. G{i}" : artist;
                    var folder = layout switch { 0 => $@"{by}\{name}", 1 => name, 2 => "All", _ => $"{a} {name}" };
                    var path = $@"r{round}\{folder}\{a}-{i}.mp3";
                    var named = tagged == 0 && random.Next(3) > 0;
                    songs.Add(new S(path, by, name, numbers ? i : 0, numbers && totals ? n : 0, named ? kind == 2 ? "Various Artists" : artist : "", named && kind == 2 && random.Next(2) == 0));
                    real[path] = (a, easy);
                }
            }
            using var library = new MusicLibrary(null);
            library.AddOrUpdateFromScan(songs.OrderBy(_ => random.Next()).Select(s => new Track { Path = @"C:\" + s.Path, Title = s.Path, Artist = s.Artist, Album = s.Album, TrackNumber = s.No, TrackCount = s.Of, AlbumArtist = s.By, Compilation = s.Mark, DurationMs = 1, Format = AudioFormat.Mp3 }).ToList());
            var groups = library.Snapshot().GroupBy(s => s.AlbumKey).ToList();
            foreach (var g in groups)
            {
                // Albums whose files already say the same album artist and name are one by their tags; only what was worked out counts here.
                var joined = g.Where(s => s.SharedAlbumArtist is not null).Select(s => real[s.Title].Album).ToHashSet();
                joined.ExceptWith(g.Where(s => s.SharedAlbumArtist is null).Select(s => real[s.Title].Album));
                if (joined.Count == 0 || g.Select(s => real[s.Title].Album).Distinct().Count() < 2) continue;
                mixed++;
                example ??= $"round {round}, layout {layout}: {string.Join(" ; ", g.OrderBy(s => s.Title).Select(s => $"{s.Title.Split('\\')[^1]} {s.Artist} {s.TrackNumber}/{s.TrackCount} [{s.AlbumArtist}{(s.Compilation ? "*" : "")}] {s.SharedAlbumArtist}"))}";
            }
            foreach (var g in groups) if (g.Select(s => s.IsOnCompilation).Distinct().Count() > 1 || g.Select(IpodSongFacts.IpodAlbumArtist).Select((x, i) => x.Length > 0 ? x : g.ElementAt(i).Artist).Distinct().Count() > 1) uneven++;
            foreach (var g in library.Snapshot().GroupBy(s => real[s.Title].Album))
            {
                var pieces = g.Select(s => s.AlbumKey).Distinct().Count() > 1 ? 1 : 0;
                if (real[g.First().Title].Whole) (albums, split) = (albums + 1, split + pieces);
                else (hard, hardSplit) = (hard + 1, hardSplit + pieces);
            }
        }
        t.True($"{albums + hard} random albums: none mixed with another", mixed == 0, $"{mixed} mixed; {example}");
        t.Equal("… the iPod gets one album artist and one mark for each", 0, uneven);
        t.True("… nearly all whole", split * 50 <= albums, $"{split} still in pieces");
        Console.WriteLine($"       (still in pieces: {split} of {albums}, and {hardSplit} of {hard} with poor tags or a name others have)");
    }
}

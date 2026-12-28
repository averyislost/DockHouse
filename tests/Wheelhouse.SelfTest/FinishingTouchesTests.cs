using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;
using Wheelhouse.Presentation.ViewModels.Library;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The last polish before the first release: the song list fits the window, the browser and the pages count alike, an empty list
/// says why, and a missing cover gets its own colour. Made-up songs, a fake player and a temp folder only.
/// </summary>
public static class FinishingTouchesTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("Finishing touches:");
        Fits(t);
        Counts(t);
        EmptyTexts(t);
        Covers(t);
        await InTheWindow(t);
    }

    private static void Fits(Check t)
    {
        var shown = SongColumns.Defaults().Where(c => c.Visible).Select(c => (c.Id, SongColumns.WidthOf(c))).ToList();
        double Of(IReadOnlyList<double> widths, string id) => widths[shown.FindIndex(c => c.Id == id)];
        var usual = shown.Sum(c => c.Item2);

        foreach (var room in new[] { usual, usual + 1, usual + 333.7, usual * 2, usual - 60 })
            t.Equal($"fit: the columns fill {room:0.#} px exactly", Math.Floor(room), SongColumns.Fit(shown, room).Sum());
        var same = SongColumns.Fit(shown, usual);
        t.True("fit: just enough room changes nothing", same.SequenceEqual(shown.Select(c => c.Item2)));
        var wide = SongColumns.Fit(shown, usual + 400);
        t.True("fit: numbers and stars keep their width, text columns grow", Of(wide, SongColumns.Rating) == Of(same, SongColumns.Rating)
            && Of(wide, SongColumns.Time) == Of(same, SongColumns.Time) && Of(wide, SongColumns.Name) > Of(same, SongColumns.Name)
            && Of(wide, SongColumns.Album) > Of(same, SongColumns.Album));
        var tiny = SongColumns.Fit(shown, 200);
        t.True("fit: with too little room the text columns stay readable (the list then scrolls sideways)", tiny.Sum() > 200
            && Of(tiny, SongColumns.Name) == 110 && Of(tiny, SongColumns.Artist) == 64);
        t.True("fit: no room known yet, or only fixed columns: nothing changes", SongColumns.Fit(shown, 0).SequenceEqual(shown.Select(c => c.Item2))
            && SongColumns.Fit([(SongColumns.Time, 60)], 500).Single() == 60);
        t.True("fit: on by default", new AppSettings().SongListFitsWindow);
    }

    private static Track Song(long id, string artist, string album, string genre) => new()
    {
        Id = id, Path = $@"C:\Music\{id}.flac", Title = "Song " + id, Artist = artist, AlbumArtist = artist, Album = album, Genre = genre, DurationMs = 1000,
    };

    /// <summary>Two albums of one name, a mixed album and songs with several genres: where the numbers used to differ.</summary>
    private static List<Track> Mixed() =>
    [
        Song(1, "Ann", "Greatest Hits", "Rock; Blues"), Song(2, "Bob", "Greatest Hits", "rock"),
        Song(3, "Cat", "Mix", "Jazz"), Song(4, "Cat", "Mix", "Jazz"), Song(5, "Cat", "Mix", "Soul"), Song(6, "Dan", "Plain", ""),
    ];

    private static void Counts(Check t)
    {
        var songs = Mixed();
        var all = LibraryQuery.Browse(songs, null, null, null);
        t.Equal("browser: a song is listed under its first genre", "Jazz,Rock,Soul", string.Join(',', all.Genres));
        t.Equal("browser: … and found under it", "1,2", string.Join(',', LibraryQuery.Browse(songs, "Rock", null, null).Tracks.Select(s => s.Id)));
        t.Equal("browser: an artist's or genre's songs are the ones it lists", "1,2",
            string.Join(',', MainViewModel.BrowserSongs(songs, "", "Rock", null, null).Select(s => s.Id).Order()));
        t.True("browser: two albums of one name are one line but two albums", all.Albums.Count == 3 && all.AlbumCount == 4);

        string Status(LibraryPageKind kind) => LibraryPageData.Build(kind, songs, "").Status;
        t.Equal("counts: Albums says what the browser says", $"{all.AlbumCount} albums, 6 songs", Status(LibraryPageKind.Albums));
        t.True("counts: … Artists too", Status(LibraryPageKind.Artists).StartsWith($"{all.ArtistCount} artists,"), Status(LibraryPageKind.Artists));
        t.True("counts: … and Genres", Status(LibraryPageKind.Genres).StartsWith($"{all.Genres.Count} genres,"), Status(LibraryPageKind.Genres));
    }

    private static void EmptyTexts(Check t)
    {
        var search = EmptyList.For(SourceKind.Playlist, "  xyz ");
        t.True("empty: a search names what was searched, and can be cleared", search is { Title: "No songs match \u201cxyz\u201d", Action: EmptyListAction.ClearSearch, Button: "Clear Search" });
        t.True("empty: a very long search is shortened", EmptyList.For(SourceKind.Music, new string('x', 300)).Title.Length < 70);
        t.True("empty: a tile page speaks of matches, not songs", EmptyList.For(SourceKind.Albums, "xyz").Title.StartsWith("Nothing matches"));
        t.True("empty: a playlist says how to fill it, without a button", EmptyList.For(SourceKind.Playlist, "") is { Button: null, Action: EmptyListAction.None } p && p.Text.Contains("drag"));
        t.True("empty: a smart playlist offers its rules", EmptyList.For(SourceKind.SmartPlaylist, "").Action == EmptyListAction.EditRules);
        t.True("empty: no music offers a folder", EmptyList.For(SourceKind.Music, "").Action == EmptyListAction.AddFolder);
    }

    private static void Covers(Check t)
    {
        t.Equal("covers: the same name always gets the same colour", CoverPlaceholder.ColorFor("Kid A"), CoverPlaceholder.ColorFor(" Kid A "));
        var used = Enumerable.Range(0, 400).Select(i => CoverPlaceholder.ColorFor("Album " + i)).Distinct().Count();
        t.Equal("covers: every colour is used", CoverPlaceholder.Colors.Count, used);
        t.True("covers: no name is fine", CoverPlaceholder.Colors.Contains(CoverPlaceholder.ColorFor(null)));
        t.True("covers: white letters read on every colour", CoverPlaceholder.Colors.All(c => AccentPalette.Contrast("#FFFFFF", c) >= 4.5));
    }

    private static async Task InTheWindow(Check t)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-touches-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var library = new MusicLibrary(null);
            var store = new SettingsStore(folder);
            using var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), new FakePlayer(), new FakeUi(), store.Load(), store);
            async Task Until(string name, Func<bool> done)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!done() && sw.ElapsedMilliseconds < 5000) await Task.Delay(20);
                t.True(name, done());
            }

            vm.Refresh();
            await vm.WhenRefreshed;
            t.True("window: an empty library has its welcome, not a second message", vm.EmptyList is null && vm.ShowWelcome);

            library.AddOrUpdateFromScan(Mixed());
            vm.Refresh();
            await Until("window: songs, so no message", () => vm.Tracks.Count > 0 && vm.EmptyList is null);
            vm.SearchText = "xyz";
            await Until("window: a search without results says so", () => vm.EmptyList?.Action == EmptyListAction.ClearSearch);
            vm.EmptyListCommand.Execute(null);
            await Until("window: Clear Search brings the songs back", () => vm.SearchText == "" && vm.Tracks.Count > 0 && vm.EmptyList is null);

            library.CreatePlaylist("Mine", null);
            await Until("window: the playlist is in the sidebar", () => vm.Playlists.Any(p => p.Name == "Mine"));
            vm.SelectedSource = vm.Playlists.First(p => p.Name == "Mine");
            await Until("window: an empty playlist says how to fill it", () => vm.EmptyList?.Title == "This playlist is empty");
            vm.SelectedSource = vm.MusicSource;
            t.True("window: the message goes at once with the page", vm.EmptyList is null);
            vm.SelectedSource = vm.LibrarySources.First(s => s.Kind == SourceKind.Albums);
            vm.SearchText = "xyz";
            await Until("window: the Albums page says it too", () => vm.EmptyList?.Title.StartsWith("Nothing matches") == true);
            vm.SearchText = "";
            vm.SelectedSource = vm.LibrarySources.First(s => s.Kind == SourceKind.Audiobooks);
            await Until("window: Audiobooks explains itself instead", () => vm.AudiobooksPage.ShowsEmptyText && vm.EmptyList is null);

            vm.SelectedSource = vm.MusicSource;
            await Until("window: back on Music", () => vm.Tracks.Count > 0);
            t.True("bars: still with nothing playing", !vm.SongBarsMove);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
        }
    }
}

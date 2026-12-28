using System.Text.Json;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Podcasts;
using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.ArtistPhotos;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Files saved by earlier versions still open with everything in them. Fixtures/Saved/first is from the first build, 0.7.0 from the first
/// release, words from the first build with playlists from a description; all are made up, with every field filled in. Never change them to make a check pass: people have files like these. Add a folder when a
/// later version saves something new.
/// </summary>
public static class SavedFilesTests
{
    private const string Ipod = "made-up-ipod";

    public static void Run(Check t)
    {
        var saved = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Saved");
        var temp = Directory.CreateTempSubdirectory("wheelhouse-saved-").FullName;
        try
        {
            foreach (var version in new[] { "first", "0.7.0", "words" })
            {
                var from = Path.Combine(temp, version);
                var to = Path.Combine(temp, version + " again");
                Copy(Path.Combine(saved, version), from);
                Directory.CreateDirectory(to);

                var store = new LibraryStore(from);
                new LibraryStore(to).Save(store.Load());
                t.True($"saved by {version}: the library's own file is the one read", store.RecoveredFrom is null);
                Kept(t, version, from, to, "library.json");
                var settings = new SettingsStore(from).Load();
                new SettingsStore(to).Save(settings);
                Kept(t, version, from, to, "settings.json", "SongListColumns");

                using var library = new MusicLibrary(new LibraryStore(from));
                t.True($"saved by {version}: songs and playlists are in the library, and an older one is reread once",
                    library.Snapshot() is [{ Rating: 80, PlayCount: > 0 }, _] && library.Playlists.Count >= 2 && library.NeedsFullReread == (version == "first"));
                if (version == "first") continue;
                if (version == "words")
                    t.True("saved by words: the description, its songs and its limit", library.Playlists.Last() is { StaysPut: true, Mix: 3, TrackIds.Count: 2, Words: "90 minutes of rock, no 80s", Rules: { LimitMinutes: 90, Limit: null } r }
                        && r.Rules.Select(x => x.Operator).SequenceEqual([SmartOperator.IsAnyOf, SmartOperator.IsNoneOf]));

                t.True($"saved by {version}: the columns", settings.SongListColumns is { } columns && columns.Any(c => c is { Id: "genre", Visible: true, Width: 150 })
                    && columns.Any(c => c is { Id: "composer", Visible: true, Width: 120 }));
                new PlaybackStateStore(to).Save(new PlaybackStateStore(from).Load());
                Kept(t, version, from, to, "playback-state.json");
                new PodcastStore(to).Save(new PodcastStore(from).Load());
                Kept(t, version, from, to, "podcasts.json");

                var record = new IpodDeviceRecordStore(Path.Combine(from, "Devices")).Load(Ipod);
                t.True($"saved by {version}: the iPod's record is found", record is { LoadedFromBackup: false });
                new IpodDeviceRecordStore(Path.Combine(to, "Devices")).Save(Ipod, record!);
                Kept(t, version, from, to, Path.Combine("Devices", Path.GetFileName(Directory.GetFiles(Path.Combine(from, "Devices")).Single())));

                var ignored = new CheckupIgnored(from);
                t.True($"saved by {version}: what the Library Checkup ignores", ignored.Has(new CheckupFinding(CheckupKind.MissingCovers, ["artist\u001falbum"], "", "", "", []))
                    && ignored.Has(new CheckupFinding(CheckupKind.LowQuality, [@"D:\Music\Song 1.mp3"], "", "", "", []))
                    && !ignored.Has(new CheckupFinding(CheckupKind.Duplicates, ["other"], "", "", "", [])));
                var photos = new ArtistPhotoStore(Path.Combine(from, "ArtistPhotos"));
                t.True($"saved by {version}: a chosen artist photo and its credit", photos.PathOf("some artist") is not null
                    && photos.CreditOf("some artist") == new PhotoCredit("A Photographer", "CC0", "https://example.org/photo"));

                var backups = Path.Combine(temp, "backups");
                var backup = Path.Combine(backups, "2026-12-22 130312");
                Directory.CreateDirectory(Path.Combine(backup, "iPod_Control", "iTunes"));
                File.WriteAllText(Path.Combine(backup, IpodBackupStore.LabelFile),
                    """{"Version":1,"Owner":"abc","Model":"iPod classic","Reason":"Manual","Songs":3,"PodcastEpisodes":2,"AudiobookFiles":1,"Playlists":4,"Kept":true}""");
                t.True($"saved by {version}: an iPod backup's label, with Keep", new IpodBackupStore(backups).List() is
                    [{ Label: { Owner: "abc", Reason: IpodBackupReason.Manual, Songs: 3, PodcastEpisodes: 2, AudiobookFiles: 1, Playlists: 4, Kept: true } }]);
            }
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
        }
    }

    /// <summary>Everything in the old file is in the one saved again. New fields are fine; so is a default that is no longer written.</summary>
    private static void Kept(Check t, string version, string from, string to, string file, params string[] apart)
    {
        using var old = JsonDocument.Parse(File.ReadAllText(Path.Combine(from, file)));
        using var again = JsonDocument.Parse(File.ReadAllText(Path.Combine(to, file)));
        var lost = new List<string>();
        Compare(old.RootElement, again.RootElement, "", lost, apart);
        t.True($"saved by {version}: nothing in {Path.GetFileName(Path.GetDirectoryName(Path.Combine(from, file)))}/{file[..Math.Min(file.Length, 28)]} is lost", lost.Count == 0, string.Join("; ", lost.Take(5)));
    }

    private static void Compare(JsonElement old, JsonElement now, string at, List<string> lost, string[] apart)
    {
        if (old.ValueKind == JsonValueKind.Object && now.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in old.EnumerateObject())
                if (apart.Contains(p.Name)) continue;
                else if (now.TryGetProperty(p.Name, out var value)) Compare(p.Value, value, $"{at}.{p.Name}", lost, apart);
                else if (p.Value.GetRawText() is not ("0" or "false" or "null" or "\"\"" or "[]")) lost.Add($"{at}.{p.Name}");
        }
        else if (old.ValueKind == JsonValueKind.Array && now.ValueKind == JsonValueKind.Array && old.GetArrayLength() == now.GetArrayLength())
        {
            for (var i = 0; i < old.GetArrayLength(); i++) Compare(old[i], now[i], $"{at}[{i}]", lost, apart);
        }
        else if (!JsonElement.DeepEquals(old, now)) lost.Add($"{at}: {old.GetRawText()} → {now.GetRawText()}");
    }

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}

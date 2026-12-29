using System.Collections.ObjectModel;
using DockHouse.Core.Library;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.Core.Util;
using DockHouse.Presentation.Cd;
using DockHouse.Presentation.Mvvm;
using DockHouse.Presentation.Services;

namespace DockHouse.Presentation.ViewModels;

/// <summary>The groups of the list, in their order.</summary>
public enum LookUpGroup { Good, Check, NothingToAdd, NotFound, NotEnough }

/// <summary>A line of the list: a heading, an album or a song under an opened album.</summary>
public abstract class LookUpRow : ObservableObject;

public sealed class LookUpHeading(string name) : LookUpRow
{
    private string _text = "";
    public string Text { get => _text; private set => Set(ref _text, value); }
    internal void Count(int albums) => Text = $"{name} ({albums:N0})";
}

/// <param name="Changes">"Year: none → 1999".</param>
public sealed class LookUpSong(string name, string changes) : LookUpRow
{
    public string Name { get; } = name;
    public string Changes { get; } = changes;
    public string Spoken => $"{Name}, {Changes}";
}

/// <summary>One album: what was found for it and whether it is to be saved.</summary>
public sealed class LookUpAlbum : LookUpRow
{
    private readonly Action<LookUpAlbum> _ticked;
    private bool? _choice;   // the person's own tick; null = as suggested

    internal LookUpAlbum(AlbumAsk ask, AlbumAnswer? answer, Action<LookUpAlbum> ticked, Action<LookUpAlbum> open, Action<LookUpAlbum> otherCover)
    {
        (Ask, Match, _ticked) = (ask, answer?.Match, ticked);
        (_newCover, _coverFailed) = (answer?.Cover, answer?.CoverFailed == true);
        OpenCommand = new RelayCommand(() => open(this));
        OtherCoverCommand = new RelayCommand(() => otherCover(this));
    }

    internal AlbumAsk Ask { get; }
    internal AlbumMatch? Match { get; }
    internal Dictionary<long, TagEdit> Edits { get; private set; } = [];
    internal IReadOnlyList<LookUpSong> Songs { get; private set; } = [];

    public string Title => string.IsNullOrWhiteSpace(Ask.Album) ? "No album" : Ask.Album.Trim();
    public string Artist => string.IsNullOrWhiteSpace(Ask.Artist) ? "No artist" : Ask.Artist.Trim();
    public string CoverPath => Ask.Songs[0].Path;
    public bool WantsCover => Ask.WantsCover;
    public LookUpGroup Group { get; private set; }

    private byte[]? _newCover;
    private bool _coverFailed;
    public byte[]? NewCover => _newCover;
    public bool HasNewCover => _newCover is { Length: > 0 };

    /// <summary>"3 songs: year, genre. New cover."</summary>
    public string Summary { get; private set; } = "";
    /// <summary>Why it isn't ticked.</summary>
    public string Note { get; private set; } = "";

    public bool CanTick => Edits.Count > 0 || HasNewCover;
    public bool IsTicked
    {
        get => CanTick && (_choice ?? Group == LookUpGroup.Good);
        set
        {
            if (value == IsTicked) return;
            _choice = value;
            OnPropertyChanged();
            _ticked(this);
        }
    }

    private bool _isOpen;
    public bool IsOpen { get => _isOpen; internal set { if (Set(ref _isOpen, value)) OnPropertyChanged(nameof(OpenText)); } }
    public bool CanOpen => Songs.Count > 0;
    public string OpenText => _isOpen ? "Hide Songs" : "Show Songs";
    public RelayCommand OpenCommand { get; }
    public RelayCommand OtherCoverCommand { get; }
    /// <summary>For screen readers.</summary>
    public string Spoken => string.Join(", ", new[] { Title, Artist, Summary, Note }.Where(s => s.Length > 0));

    /// <summary>The person chose a cover: that is reason enough to save it.</summary>
    internal void UseCover(byte[] picture)
    {
        (_newCover, _coverFailed, _choice) = (picture, false, true);
        OnPropertyChanged(nameof(NewCover));
        OnPropertyChanged(nameof(HasNewCover));
    }

    /// <summary>Works out what changes. May run off the UI thread before the line is shown.</summary>
    internal void Suggest(bool replace, Func<Track, bool> skip)
    {
        Edits = Match is null ? [] : AlbumSuggestions.For(Ask.Songs, Match, replace, skip);
        Songs = Ask.Songs.Where(s => Edits.ContainsKey(s.Id)).Select(s => new LookUpSong(s.DisplayTitle,
            string.Join("  ·  ", AlbumSuggestions.Changes(s, Edits[s.Id]).Select(c => $"{c.Field}: {(string.IsNullOrWhiteSpace(c.Now) ? "none" : c.Now)} → {c.Then}")))).ToList();
        var reasons = Match?.Reasons.ToList() ?? [];
        if (replace && Match is { IsGood: true, OtherEditions: true } && Edits.Any(e => ByEdition(Ask.Songs.First(s => s.Id == e.Key), e.Value)))
            reasons.Add("Other editions number or name the songs differently.");
        if (Edits.Count == 0 && reasons.Count > 0 && !HasNewCover && Match is not null) reasons.Clear();

        Group = !Ask.IsEnough ? LookUpGroup.NotEnough : Match is null ? LookUpGroup.NotFound : !CanTick ? LookUpGroup.NothingToAdd
            : reasons.Count > 0 ? LookUpGroup.Check : LookUpGroup.Good;
        var fields = Ask.Songs.Where(s => Edits.ContainsKey(s.Id)).SelectMany(s => AlbumSuggestions.Changes(s, Edits[s.Id])).Select(c => c.Field.ToLowerInvariant()).Distinct().ToList();
        Summary = string.Join(" ", new[]
        {
            fields.Count > 0 ? $"{TimeFormat.Count(Edits.Count, "song", "songs")}: {string.Join(", ", fields)}." : "",
            HasNewCover ? "New cover." : _coverFailed ? "Its cover couldn't be loaded." : WantsCover && Match is not null ? "No cover found." : "",
        }.Where(s => s.Length > 0));
        Note = Group switch
        {
            LookUpGroup.Check => string.Join(" ", reasons),
            LookUpGroup.NotEnough => "Give its songs an artist and an album name first.",
            LookUpGroup.NotFound => "MusicBrainz has no album like this one.",
            _ => "",
        };
        foreach (var name in new[] { nameof(Summary), nameof(Note), nameof(CanTick), nameof(IsTicked), nameof(CanOpen), nameof(Spoken) }) OnPropertyChanged(name);
    }

    /// <summary>It changes something a song already has and that differs from edition to edition.</summary>
    private static bool ByEdition(Track t, TagEdit e) => (e.TrackNumber is not null && t.TrackNumber > 0) || (e.DiscNumber is not null && t.DiscNumber > 0)
        || (e.Title is not null && t.Title.Length > 0) || (e.Artist is not null && t.Artist.Length > 0);
}

/// <summary>What Look Up All needs. Songs in <paramref name="IgnoredSongs"/> keep their details: they were ignored in the checkup.</summary>
/// <param name="LookUpCover">Opens the usual cover window; null = none chosen.</param>
/// <param name="Save">Edits, covers and a call after each file; null = it couldn't save.</param>
public sealed record LookUpAllTools(IAlbumLookup Lookup, IReadOnlySet<long> IgnoredSongs, Func<CoverQuestion, byte[]?> LookUpCover,
    Func<IReadOnlyDictionary<long, TagEdit>, IReadOnlyDictionary<long, byte[]>, Action, Task<TagEditResult?>> Save, Action<string, Exception>? OnError = null);

/// <summary>
/// Look Up All: goes through the albums one by one, shows what was found, and saves the ticked ones when the person says so.
/// Runs on the UI thread; the look-ups run in the background. Closing the window stops them.
/// </summary>
public sealed class LookUpAllViewModel : ObservableObject, IDisposable
{
    /// <summary>After this many albums in a row without an answer it stops.</summary>
    public const int GiveUpAfter = 3;

    private readonly MusicLibrary _library;
    private readonly IUiServices _ui;
    private readonly LookUpAllTools _tools;
    private List<AlbumAsk> _left;
    private readonly List<LookUpAlbum> _albums = [];
    private readonly LookUpHeading[] _headings = [new("Good match"), new("Please check"), new("Found, nothing to add"), new("Not found"), new("Not enough to go on")];
    private readonly int _total;
    private CancellationTokenSource? _stop;
    private bool _disposed;

    public LookUpAllViewModel(MusicLibrary library, IUiServices ui, IReadOnlyList<AlbumAsk> albums, LookUpAllTools tools)
    {
        (_library, _ui, _tools) = (library, ui, tools);
        _left = [.. albums.Where(a => a.IsEnough)];
        _total = _left.Count;
        foreach (var ask in albums.Where(a => !a.IsEnough)) _albums.Add(Suggested(ask, null));
        StopCommand = new RelayCommand(() => _stop?.Cancel(), () => IsLooking);
        TryAgainCommand = new RelayCommand(() => Work = LookAsync(), () => CanTryAgain);
        ApplyCommand = new RelayCommand(() => Work = ApplyAsync(), () => !IsLooking && !IsSaving && Ticked > 0);
        Show();
    }

    public ObservableCollection<LookUpRow> Rows { get; } = [];
    public RelayCommand StopCommand { get; }
    public RelayCommand TryAgainCommand { get; }
    public RelayCommand ApplyCommand { get; }

    /// <summary>For the tests: what a button started last.</summary>
    internal Task Work { get; private set; } = Task.CompletedTask;

    private bool _isLooking, _isSaving, _replace, _offline;
    public bool IsLooking { get => _isLooking; private set { if (Set(ref _isLooking, value)) StateChanged(); } }
    public bool IsSaving { get => _isSaving; private set { if (Set(ref _isSaving, value)) StateChanged(); } }
    /// <summary>The ticks and the box can be used: not while saving.</summary>
    public bool CanChoose => !IsSaving;
    public bool CanTryAgain => !IsLooking && !IsSaving && _left.Count > 0;

    /// <summary>Also change details that say something else.</summary>
    public bool Replace
    {
        get => _replace;
        set
        {
            if (!Set(ref _replace, value)) return;
            foreach (var album in _albums) album.Suggest(value, Skip);
            Show();
        }
    }

    private string _status = "";
    public string Status { get => _status; private set => Set(ref _status, value); }
    public double Progress { get; private set; }

    private int Ticked => _albums.Count(a => a.IsTicked);
    public string ApplyText => Ticked switch { 0 => "Apply", 1 => "Apply to 1 Album", var n => $"Apply to {n:N0} Albums" };

    private bool Skip(Track t) => _tools.IgnoredSongs.Contains(t.Id);

    private LookUpAlbum Suggested(AlbumAsk ask, AlbumAnswer? answer)
    {
        var album = new LookUpAlbum(ask, answer, _ => StateChanged(), Open, OtherCover);
        album.Suggest(_replace, Skip);
        return album;
    }

    // ---------- Looking ----------

    /// <summary>Starts with the albums that haven't been looked up yet.</summary>
    public Task StartAsync() => Work = LookAsync();

    private async Task LookAsync()
    {
        if (_disposed || IsLooking || _left.Count == 0) return;
        using var stop = _stop = new CancellationTokenSource();
        var ct = stop.Token;
        _offline = false;
        IsLooking = true;
        var again = new List<AlbumAsk>();
        var (at, silent) = (0, 0);
        var todo = _left;
        try
        {
            for (; at < todo.Count && silent < GiveUpAfter; at++)
            {
                var ask = todo[at];
                Say($"Looking up album {_total - todo.Count + at + 1:N0} of {_total:N0}: {ask.Album.Trim()}", (double)(_total - todo.Count + at) / _total);
                AlbumAnswer? answer = null;
                try { answer = await Task.Run(() => _tools.Lookup.LookUpAsync(ask, ct), ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception e) { _tools.OnError?.Invoke("Looking up an album failed", e); }   // like no answer
                if (_disposed) return;
                if (answer is null)
                {
                    again.Add(ask);
                    silent++;
                    continue;
                }
                silent = 0;
                _albums.Add(Suggested(ask, answer));
                Show();
            }
        }
        finally
        {
            _stop = null;
            _left = [.. again, .. todo.Skip(at)];
            _offline = again.Count > 0;
            if (!_disposed) IsLooking = false;
        }
        SayResult();
    }

    private void SayResult()
    {
        var done = _total - _left.Count;
        Say(_left.Count == 0 ? $"Looked up {TimeFormat.Count(done, "album", "albums")}. Nothing is saved until you click Apply."
            : _offline ? $"MusicBrainz didn't answer (it may be busy, or you are offline). {TimeFormat.Count(_left.Count, "album is", "albums are")} left: try again in a moment."
            : $"Stopped. {TimeFormat.Count(_left.Count, "album is", "albums are")} left.", (double)done / Math.Max(1, _total));
    }

    private void Say(string text, double progress)
    {
        (Status, Progress) = (text, progress);
        OnPropertyChanged(nameof(Progress));
    }

    // ---------- The list ----------

    private void Open(LookUpAlbum album)
    {
        album.IsOpen = !album.IsOpen;
        Show();
    }

    private void OtherCover(LookUpAlbum album)
    {
        if (!CanChoose || _tools.LookUpCover(new CoverQuestion(album.Ask.Artist.Trim(), album.Ask.Album.Trim(), album.Match?.Release.GroupId)) is not { Length: > 0 } picture) return;
        album.UseCover(picture);
        album.Suggest(_replace, Skip);
        Show();
    }

    /// <summary>Brings the list up to date, touching only the lines that differ, so that it doesn't jump while albums are being found.</summary>
    private void Show()
    {
        var rows = new List<LookUpRow>();
        foreach (var group in _albums.GroupBy(a => a.Group).OrderBy(g => g.Key))
        {
            var heading = _headings[(int)group.Key];
            heading.Count(group.Count());
            rows.Add(heading);
            foreach (var album in group)
            {
                rows.Add(album);
                if (album.IsOpen) rows.AddRange(album.Songs);
            }
        }
        var start = 0;
        while (start < rows.Count && start < Rows.Count && ReferenceEquals(rows[start], Rows[start])) start++;
        var end = 0;
        while (end < rows.Count - start && end < Rows.Count - start && ReferenceEquals(rows[^(end + 1)], Rows[^(end + 1)])) end++;
        for (var gone = Rows.Count - start - end; gone > 0; gone--) Rows.RemoveAt(start + gone - 1);
        for (var i = start; i < rows.Count - end; i++) Rows.Insert(i, rows[i]);
        StateChanged();
    }

    private void StateChanged()
    {
        foreach (var name in new[] { nameof(ApplyText), nameof(CanTryAgain), nameof(CanChoose) }) OnPropertyChanged(name);
        foreach (var c in new[] { StopCommand, TryAgainCommand, ApplyCommand }) c.RaiseCanExecuteChanged();
    }

    // ---------- Saving ----------

    private async Task ApplyAsync()
    {
        var albums = _albums.Where(a => a.IsTicked).ToList();
        IsSaving = true;
        try
        {
            Say("Saving…", 0);
            var replace = _replace;
            var (edits, covers) = await Task.Run(() => Collect(albums, replace));
            var (files, done) = (edits.Count + covers.Count, 0);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = files == 0 ? new TagEditResult() : await _tools.Save(edits, covers, () =>
            {
                done++;
                if (watch.ElapsedMilliseconds < 150) return;
                watch.Restart();
                var now = done;
                _ui.Post(() => { if (IsSaving) Say($"Saving… {(double)now / files:P0}", (double)now / files); });
            });
            if (result is null)
            {
                SayResult();
                return;
            }
            foreach (var album in albums) _albums.Remove(album);
            Show();
            Say($"Saved {TimeFormat.Count(edits.Keys.Union(covers.Keys).Count() - result.Failures.Count, "song", "songs")} in {TimeFormat.Count(albums.Count, "album", "albums")}. "
                + (_left.Count > 0 ? $"{TimeFormat.Count(_left.Count, "album is", "albums are")} left to look up." : "Undo is in the Edit menu."), 1);
        }
        finally { IsSaving = false; }
    }

    /// <summary>What to save, from what the songs say now: they may have changed, moved to another album or left since they were looked up.</summary>
    private (Dictionary<long, TagEdit>, Dictionary<long, byte[]>) Collect(IReadOnlyList<LookUpAlbum> albums, bool replace)
    {
        var (edits, covers) = (new Dictionary<long, TagEdit>(), new Dictionary<long, byte[]>());
        foreach (var album in albums)
        {
            var songs = album.Ask.Songs.Select(s => _library.Get(s.Id)).OfType<Track>().Select(t => t.Clone()).Where(t =>
                AlbumMatching.ArtistOf(t).Equals(AlbumMatching.ArtistOf(album.Ask.Songs.First(s => s.Id == t.Id)), StringComparison.OrdinalIgnoreCase)
                && t.Album.Trim().Equals(album.Ask.Album.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (songs.Count == 0) continue;
            if (album.Edits.Count > 0 && album.Match is { } match && AlbumMatching.Fit(album.Ask with { Songs = songs }, match.Release) is { } fit)
                foreach (var (id, edit) in AlbumSuggestions.For(songs, fit, replace, Skip)) edits[id] = edit;
            if (album.NewCover is { Length: > 0 } cover && album.WantsCover && !songs.Any(s => s.HasEmbeddedArtwork))
                foreach (var song in songs) covers[song.Id] = cover;
        }
        return (edits, covers);
    }

    /// <summary>The window wants to close: asks when something ticked isn't saved. Never while saving.</summary>
    public bool CanClose() => !IsSaving && (Ticked == 0
        || _ui.Confirm("Close without saving?", $"The suggestions for {TimeFormat.Count(Ticked, "album", "albums")} aren't saved yet. They will be gone when you close this window."));

    public void Dispose()
    {
        _disposed = true;
        _stop?.Cancel();
    }
}

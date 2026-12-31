using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.Presentation.Lyrics;
using DockHouse.Presentation.Mvvm;
using DockHouse.Presentation.Services;

namespace DockHouse.Presentation.ViewModels;

public sealed class LyricLineViewModel(LyricLine line) : ObservableObject
{
    private bool _isCurrent;
    public string Text => line.Text;
    public long? StartMs => line.StartMs;
    /// <summary>A click goes there.</summary>
    public bool IsTimed => line.StartMs is not null;
    /// <summary>Being sung now.</summary>
    public bool IsCurrent { get => _isCurrent; internal set => Set(ref _isCurrent, value); }
}

/// <summary>A line while its words are being corrected; its time stays.</summary>
public sealed class LyricEditLine(LyricLine line) : ObservableObject
{
    private string _text = line.Text;
    public long? StartMs => line.StartMs;
    public string Text { get => _text; set => Set(ref _text, value); }
}

/// <summary>
/// The Lyrics tab beside Up Next: the playing song's lyrics from its own file, a .lrc file beside it, or an earlier look-up, with the line being sung
/// marked when they have times. Works only while it can be seen. Nothing is sent before the person clicks, or ticks the automatic look-up.
/// What a look-up finds, and every correction, goes into the song's own file (words only, so that an iPod shows them well); the times stay in DockHouse.
/// </summary>
public sealed class LyricsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Action<Action> _post;
    private readonly Action<double> _seek;
    private ILyricsLookup? _lookup;
    private LyricsStore? _store;
    private readonly TagEditor? _files;
    private Action<string, Exception>? _onError;

    private Track? _song;
    private (long Id, string? Hash, DateTime Changed) _shown;
    private LyricsText? _lyrics;
    private bool _isActive, _isStored, _isEdited, _isBeside, _isLooking, _isLoading, _isSaving;
    private string? _note;
    private long _positionMs;
    private int _current = -1, _version;
    private CancellationTokenSource? _cancel;
    /// <summary>Songs that had an answer in this run, so that the automatic look-up doesn't ask twice.</summary>
    private readonly HashSet<long> _asked = [];
    /// <summary>Songs whose looked-up lyrics were sent to their file in this run: a file that can't be changed isn't tried on every play.</summary>
    private readonly HashSet<long> _written = [];

    /// <param name="seek">Moves the playing song to this second.</param>
    /// <param name="files">Writes lyrics into music files; null = never.</param>
    public LyricsViewModel(AppSettings settings, Action save, Action<Action> post, Action<double> seek, TagEditor? files = null)
    {
        (_settings, _save, _post, _seek, _files) = (settings, save, post, seek, files);
        LookUpCommand = new RelayCommand(() => _ = LookUpAsync(), () => CanLookUp);
        EditLookUpCommand = new RelayCommand(() => Pending = EditLookUpAsync(), () => CanEditLookUp);
        EditRemoveCommand = new RelayCommand(EditRemove, () => CanEditRemove);
        EditCommand = new RelayCommand(Edit, () => CanEdit);
        SaveEditCommand = new RelayCommand(() => Pending = SaveEditAsync(), () => IsEditing && !_isSaving && !_isFinding);
        CancelEditCommand = new RelayCommand(() => EndEdit(), () => IsEditing && !_isSaving);
        GoToCommand = new RelayCommand(p =>
        {
            if (p is LyricLineViewModel { StartMs: { } ms }) _seek(ms / 1000.0);
        });
    }

    public void Attach(ILyricsLookup lookup, LyricsStore store, Action<string, Exception> onError)
    {
        (_lookup, _store, _onError) = (lookup, store, onError);
        Reload();
    }

    public RelayCommand LookUpCommand { get; }
    public RelayCommand GoToCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand EditLookUpCommand { get; }
    public RelayCommand EditRemoveCommand { get; }
    public RelayCommand SaveEditCommand { get; }
    public RelayCommand CancelEditCommand { get; }

    public IReadOnlyList<LyricLineViewModel> Lines { get; private set; } = [];
    public bool HasLines => Lines.Count > 0;
    public bool IsTimed => _lyrics?.IsTimed == true;
    /// <summary>The line being sung (the view keeps it in the middle); -1 = none.</summary>
    public int CurrentIndex { get => _current; private set => Set(ref _current, value); }
    public bool IsLooking => _isLooking;

    private bool CanAsk(Track? song) => _lookup is not null && song is { IsMusic: true } s && !CdTracks.IsCd(s.Id) && s.Artist.Trim().Length > 0 && s.Title.Trim().Length > 0;
    /// <summary>A song without lyrics. One that has some is looked up in the editor, where nothing is replaced before Save.</summary>
    public bool CanLookUp => CanAsk(_song) && !HasLines && !IsEditing && !_isLooking && !_isLoading;
    public string Source => !HasLines ? "" : _isBeside ? "From the .lrc file" : !_isStored ? "From the song's file" : _isEdited ? "Edited by you" : "From LRCLIB";

    /// <summary>The first line of looked-up lyrics the person corrected.</summary>
    private const string EditedMark = "[re:Edited in DockHouse]";
    private Track? _editSong;
    public bool CanEdit => HasLines && !IsEditing && !_isLooking && !_isLoading;
    /// <summary>The lines are being corrected. It stays so when the next song starts, for the song it was begun with.</summary>
    public bool IsEditing => _editSong is not null;
    public bool IsNotEditing => !IsEditing;
    public IReadOnlyList<LyricEditLine> EditLines { get; private set; } = [];
    /// <summary>What Save does: keep the shown lyrics with their corrections, or what the editor's Look Up, Restore or Remove put there instead.</summary>
    private enum Draft { Shown, Found, Original, Removed }
    private Draft _draft;
    private bool _editStored, _editBeside, _isFinding;
    /// <summary>The boxes as they were filled.</summary>
    private string _editStart = "";
    private string? _editOriginal;
    private CancellationTokenSource? _editCancel;
    public bool CanEditLookUp => IsEditing && CanAsk(_editSong) && !_isFinding && !_isSaving;
    /// <summary>Not for a .lrc file: that is the person's own, and DockHouse doesn't touch it.</summary>
    public bool CanEditRemove => IsEditing && !(_editBeside && _draft == Draft.Shown) && _draft != Draft.Removed && !_isFinding && !_isSaving;
    /// <summary>The song's file had lyrics of its own before a look-up: they come back.</summary>
    public string RemoveLabel => _editOriginal is not null && _draft != Draft.Original ? "Restore" : "Remove";
    public string EditTitle => _editSong is { } s ? $"Editing “{s.Title}”" : "";
    /// <summary>"Couldn't save…"; null = nothing to say.</summary>
    public string? EditNote { get; private set; }
    /// <summary>The new lines are the same ones corrected: the view stays where it is.</summary>
    public bool KeepsPlace { get; private set; }

    private void Edit()
    {
        if (!CanEdit || _lyrics is not { } lyrics || _song is not { } song) return;
        (_editSong, _editStored, _editBeside) = (song, _isStored, _isBeside);
        _editOriginal = _isStored && LyricsText.Parse(_store?.LoadOriginal(song)) is not null ? _store!.LoadOriginal(song) : null;
        Fill(Draft.Shown, lyrics, null);
    }

    private void Fill(Draft draft, LyricsText? lyrics, string? note)
    {
        (_draft, EditNote) = (draft, note);
        EditLines = lyrics?.Lines.Select(l => new LyricEditLine(l)).ToList() ?? [];
        _editStart = Written();
        RaiseEdit();
    }

    private string Written() => LyricsText.Write(EditLines.Select(l => new LyricLine(l.StartMs, l.Text)));

    /// <summary>Puts LRCLIB's lyrics into the boxes, to be read and corrected; only Save keeps them.</summary>
    private async Task EditLookUpAsync()
    {
        if (!CanEditLookUp || _lookup is not { } lookup || _editSong is not { } song) return;
        var cancel = _editCancel = new CancellationTokenSource();
        (_isFinding, EditNote) = (true, "Looking up lyrics…");
        RaiseEdit();
        LyricsAnswer answer;
        try { answer = await Task.Run(() => lookup.FindAsync(song, cancel.Token)); }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _onError?.Invoke("Looking up lyrics", e);
            answer = new LyricsAnswer(LyricsOutcome.Unavailable);
        }
        _post(() =>
        {
            if (cancel.IsCancellationRequested) return;
            _isFinding = false;
            if (LyricsText.Parse(answer.Text) is { } lyrics)
            {
                Fill(Draft.Found, lyrics, "These are from LRCLIB. Press Save to keep them, or Cancel to go back to the ones you had.");
                return;
            }
            EditNote = NothingFound(answer.Outcome);
            RaiseEdit();
        });
    }

    private void EditRemove()
    {
        if (!CanEditRemove) return;
        if (_editOriginal is { } original && _draft != Draft.Original)
            Fill(Draft.Original, LyricsText.Parse(original), "These are the lyrics the song had before. Press Save to put them back.");
        else Fill(Draft.Removed, null, "Press Save to take the lyrics out of the song's file, or Cancel to keep them.");
    }

    private static string NothingFound(LyricsOutcome outcome) => outcome switch
    {
        LyricsOutcome.Unavailable => "The lyrics service can't be reached right now. Try again later.",
        LyricsOutcome.Instrumental => "LRCLIB lists this song as an instrumental.",
        _ => "LRCLIB has no lyrics for this song.",
    };

    private async Task SaveEditAsync()
    {
        if (_editSong is not { } song || _isSaving || _isFinding) return;
        var text = Written();
        var changed = text != _editStart;
        if (_draft == Draft.Shown && !changed)
        {
            EndEdit();
            return;
        }
        var lyrics = LyricsText.Parse(text);
        if (lyrics is null && _draft != Draft.Removed)
        {
            // Not saved as "no lyrics": that is what Remove is for.
            EditNote = "There are no words left. Press Cancel to keep the lyrics as they were.";
            RaiseEdit();
            return;
        }
        (_isSaving, EditNote) = (true, null);
        RaiseEdit();
        // Looked-up ones keep their times here, beside the words in the file. A .lrc file's do too: the file itself is left alone.
        var stored = _draft == Draft.Found || _draft == Draft.Shown && (_editStored || _editBeside);
        var edited = stored && (changed || _draft == Draft.Shown);
        var kept = edited ? EditedMark + "\n" + text : text;
        bool ok;
        if (_draft == Draft.Shown && _editStored)
        {
            var old = _store?.Load(song);
            ok = _store?.Save(song, kept) == true && await WriteAsync(song, lyrics!.Words);
            if (!ok && old is not null) _store?.Save(song, old);
        }
        else if (stored) ok = await KeepAsync(_files, _store, song, lyrics!, kept, replace: true);
        else
        {
            ok = await WriteAsync(song, _draft == Draft.Original && !changed ? _editOriginal : lyrics is null ? null : text);
            if (ok && _draft != Draft.Shown) _store?.Remove(song);
        }
        _isSaving = false;
        if (!ok)
        {
            EditNote = "Your changes couldn't be saved: the song's file may be read-only or open in another program.";
            RaiseEdit();
            return;
        }
        _written.Add(song.Id);
        if (_draft == Draft.Removed) _asked.Add(song.Id);   // or the automatic look-up would bring them straight back
        var (removed, keepsPlace) = (_draft == Draft.Removed, _draft == Draft.Shown);
        EndEdit();
        if (_song?.Id != song.Id) return;
        if (removed)
        {
            Reload();   // a .lrc file beside the song shows again
            await Pending;
            return;
        }
        ++_version;
        _cancel?.Cancel();
        (_isLooking, _isLoading) = (false, false);
        KeepsPlace = keepsPlace;
        Apply(lyrics, stored, null, edited);
        KeepsPlace = false;
    }

    private async Task<bool> WriteAsync(Track song, string? words) =>
        _files is null || (await _files.ChangeLyricsAsync(song.Id, _ => words, words)).Failures.Count == 0;

    private void EndEdit()
    {
        _editCancel?.Cancel();
        (_editSong, EditLines, EditNote, _isFinding) = (null, [], null, false);
        RaiseEdit();
    }

    private void RaiseEdit()
    {
        foreach (var name in new[] { nameof(EditLines), nameof(EditTitle), nameof(EditNote), nameof(CanEdit), nameof(CanLookUp), nameof(CanEditLookUp), nameof(CanEditRemove), nameof(RemoveLabel), nameof(IsNotEditing), nameof(IsEditing) }) OnPropertyChanged(name);
        LookUpCommand.RaiseCanExecuteChanged();
        EditLookUpCommand.RaiseCanExecuteChanged();
        EditRemoveCommand.RaiseCanExecuteChanged();
        EditCommand.RaiseCanExecuteChanged();
        SaveEditCommand.RaiseCanExecuteChanged();
        CancelEditCommand.RaiseCanExecuteChanged();
    }

    /// <summary>What stands there instead of lyrics, or under them after a look-up; null = nothing to say.</summary>
    public string? Message => _isLooking ? "Looking up lyrics…"
        : _note ?? (_isLoading || HasLines ? null
        : _song is null ? "Play a song to see its lyrics."
        : _song.IsMusic ? "This song's file has no lyrics." : "Lyrics are shown for songs only.");

    /// <summary>Asks for each song by itself while this tab can be seen (Edit ▸ Look Up Lyrics Automatically).</summary>
    public bool LooksUpAutomatically
    {
        get => _settings.LookUpLyrics;
        set
        {
            if (_settings.LookUpLyrics == value) return;
            _settings.LookUpLyrics = value;
            _save();
            OnPropertyChanged();
            if (value) AskByItself();
        }
    }
    public bool OffersLookUp => _lookup is not null;

    /// <summary>For the tests: done when what was started has been applied.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>The tab can be seen. While it can't, nothing is read or asked.</summary>
    public void SetActive(bool active)
    {
        if (_isActive == active) return;
        _isActive = active;
        if (active) ShowSong(_song);
    }

    /// <summary>The playing song, also when its details changed.</summary>
    public void ShowSong(Track? song)
    {
        _song = song;
        if (!_isActive) return;
        var now = song is null ? default : (song.Id, song.LyricsHash, song.FileModifiedUtc);
        if (now == _shown && (song is null || HasLines || _note is not null || _isLooking)) return;
        var sameSong = song is not null && song.Id == _shown.Id;
        _shown = now;
        if (!sameSong) Apply(null, false, null);
        Reload();
    }

    /// <summary>Playing moves on by a quarter of a second at a time: this much at once was a click in the timeline, a key or a new song.</summary>
    private const long JumpMs = 1000;
    /// <summary>The song went to another place, and the line there is marked: the view goes there, even just after a scroll by hand.</summary>
    public event Action? Jumped;

    public void SetPosition(double seconds)
    {
        // The app looks at the position four times a second; half of that sooner is right on average.
        var before = _positionMs;
        _positionMs = (long)(seconds * 1000) + 125;
        if (!_isActive) return;
        MarkLine();
        if (Math.Abs(_positionMs - before) >= JumpMs) Jumped?.Invoke();
    }

    private void Reload()
    {
        if (!_isActive) return;
        var version = ++_version;
        _cancel?.Cancel();
        _isLooking = false;
        if (_song is not { IsMusic: true } song)
        {
            _isLoading = false;
            Apply(null, false, null);
            return;
        }
        _isLoading = true;
        Raise();
        var store = _store;
        Pending = Task.Run(() =>
        {
            var (lyrics, stored, beside, inFile) = Read(song, store, _files);
            var edited = stored && store?.Load(song)?.StartsWith(EditedMark, StringComparison.Ordinal) == true;
            _post(() =>
            {
                if (version != _version) return;
                _isLoading = false;
                Apply(lyrics, stored, null, edited, beside);
                // Looked up before DockHouse wrote lyrics into files, or the file was replaced since.
                if (stored && !inFile && _written.Add(song.Id)) _ = Pending = PutInFileAsync(song, lyrics!);
                AskByItself();
            });
        });
    }

    /// <summary>
    /// The song's own lyrics come first. Looked-up ones that say the same (DockHouse put them there) are shown with their times; else a .lrc
    /// with times, whose words are taken to be the same. Without any in the file: a .lrc beside it, and what was looked up; ones with times win.
    /// </summary>
    internal static (LyricsText? Lyrics, bool Stored, bool Beside, bool InFile) Read(Track song, LyricsStore? store, TagEditor? files = null)
    {
        if (CdTracks.IsCd(song.Id)) return default;
        var own = LyricsText.Parse(InFile(song, files));
        if (own is { IsTimed: true }) return (own, false, false, true);
        var stored = LyricsText.Parse(store?.Load(song));
        if (own is not null && own.SameWords(stored)) return (stored, true, false, true);
        var beside = LyricsText.Parse(ReadBeside(song.Path));
        if (beside is { IsTimed: true }) return (beside, false, true, own is not null);
        if (own is not null) return (own, false, false, true);
        return beside is not null && stored is not { IsTimed: true } ? (beside, false, true, false) : (stored, stored is not null, false, false);
    }

    /// <summary>The lyrics in the file, or those it will have once it is free.</summary>
    internal static string? InFile(Track song, TagEditor? files) =>
        files is not null && files.WaitingLyrics(song.Path, out var waiting) ? waiting : TagReader.ReadLyrics(song.Path);

    /// <summary>Puts looked-up words into the song's file, unless it has lyrics by now.</summary>
    private Task<TagEditResult> PutInFileAsync(Track song, LyricsText lyrics)
    {
        var words = lyrics.Words;
        return _files is null ? Task.FromResult(new TagEditResult()) : _files.ChangeLyricsAsync(song.Id, now => now ?? words, words);
    }

    private static string? ReadBeside(string path)
    {
        try
        {
            var lrc = new FileInfo(Path.ChangeExtension(path, ".lrc"));
            return lrc.Exists && lrc.Length < 1 << 20 ? DockHouse.Core.Playlists.PlaylistFile.Decode(File.ReadAllBytes(lrc.FullName)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException) { return null; }
    }

    private void AskByItself()
    {
        if (_isActive && LooksUpAutomatically && CanLookUp && _song is { } s && !_asked.Contains(s.Id)) _ = LookUpAsync();
    }

    /// <summary>For a song without lyrics, by a click or by itself.</summary>
    private Task LookUpAsync()
    {
        if (!CanLookUp || _lookup is not { } lookup || _song is not { } song) return Task.CompletedTask;
        var version = ++_version;
        var cancel = _cancel = new CancellationTokenSource();
        var store = _store;
        _isLooking = true;
        _note = null;
        Raise();
        return Pending = Task.Run(async () =>
        {
            LyricsAnswer answer;
            try { answer = await lookup.FindAsync(song, cancel.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _onError?.Invoke("Looking up lyrics", e);
                answer = new LyricsAnswer(LyricsOutcome.Unavailable);
            }
            var lyrics = LyricsText.Parse(answer.Text);
            var saved = lyrics is null || cancel.IsCancellationRequested || await KeepAsync(_files, store, song, lyrics, answer.Text!, replace: false).ConfigureAwait(false);
            _post(() =>
            {
                if (answer.Outcome != LyricsOutcome.Unavailable) _asked.Add(song.Id);
                if (lyrics is not null) _written.Add(song.Id);
                if (version != _version) return;
                _isLooking = false;
                // Shown also when the file can't be changed: DockHouse has them.
                if (lyrics is not null) Apply(lyrics, true, saved ? null : NotInFile);
                else Apply(null, false, NothingFound(answer.Outcome));
            });
        });
    }

    /// <summary>Keeps found lyrics: with their times in DockHouse, the words in the song's file. False = the file couldn't be changed.</summary>
    /// <param name="replace">Also when the file has lyrics (the person saw both); those are kept for Restore.</param>
    internal static async Task<bool> KeepAsync(TagEditor? files, LyricsStore? store, Track song, LyricsText lyrics, string text, bool replace)
    {
        var inFile = InFile(song, files);
        var before = store?.Load(song);
        // The first ones that weren't DockHouse's are the original, however often it is looked up again.
        var own = LyricsText.Parse(inFile);
        if (own is null) store?.SaveOriginal(song, null);
        else if (!own.SameWords(LyricsText.Parse(before)) && store?.SaveOriginal(song, inFile) == false) return false;
        store?.Save(song, text);
        if (files is null) return true;
        var words = lyrics.Words;
        var result = await files.ChangeLyricsAsync(song.Id, now => LyricsText.Parse(now) is { } n && (!replace || n.SameWords(lyrics)) ? now : words, words).ConfigureAwait(false);
        if (result.Failures.Count == 0) return true;
        if (replace)
        {
            if (before is null) store?.Remove(song);
            else store?.Save(song, before);
        }
        return false;
    }

    private const string NotInFile = "These couldn't be saved into the song's file, so an iPod won't get them. The file may be read-only or open in another program.";

    private void Apply(LyricsText? lyrics, bool stored, string? note, bool edited = false, bool beside = false)
    {
        (_isStored, _note, _isEdited, _isBeside) = (stored, note, edited, beside);
        // Read again after the file was written, and the same: nothing moves on screen.
        if (lyrics is not null && _lyrics is { } shown && lyrics.IsTimed == shown.IsTimed && lyrics.Lines.SequenceEqual(shown.Lines)) lyrics = shown;
        if (!ReferenceEquals(lyrics, _lyrics) || lyrics is null && HasLines)
        {
            _lyrics = lyrics;
            Lines = lyrics?.Lines.Select(l => new LyricLineViewModel(l)).ToList() ?? [];
            CurrentIndex = -1;
            OnPropertyChanged(nameof(Lines));
        }
        MarkLine();
        Raise();
    }

    private void MarkLine()
    {
        var line = _lyrics?.LineAt(_positionMs) ?? -1;
        if (line == _current) return;
        if (_current >= 0 && _current < Lines.Count) Lines[_current].IsCurrent = false;
        if (line >= 0) Lines[line].IsCurrent = true;
        CurrentIndex = line;
    }

    private void Raise()
    {
        foreach (var name in new[] { nameof(HasLines), nameof(IsTimed), nameof(IsLooking), nameof(CanLookUp), nameof(CanEdit), nameof(Source), nameof(Message), nameof(OffersLookUp) })
            OnPropertyChanged(name);
        LookUpCommand.RaiseCanExecuteChanged();
        EditCommand.RaiseCanExecuteChanged();
    }
}

using System.Globalization;
using DockHouse.Core.Formats;
using DockHouse.Core.Models;
using DockHouse.Core.Tags;
using DockHouse.Core.Util;
using DockHouse.Presentation.Cd;
using DockHouse.Presentation.Mvvm;
using DockHouse.Presentation.Services;

namespace DockHouse.Presentation.ViewModels;

/// <summary>
/// One editable field. When the selected songs disagree, the box starts empty and shows "Mixed";
/// the field is only applied if the person changes it.
/// </summary>
public sealed class TagFieldViewModel : ObservableObject
{
    private readonly string _original;
    private string _value;

    public TagFieldViewModel(string label, string value, bool mixed, bool enabled = true, bool numeric = false, string? hint = null)
    {
        Label = label;
        _original = value;
        _value = value;
        IsMixed = mixed;
        IsEnabled = enabled;
        IsNumeric = numeric;
        Hint = hint;
    }

    public string Label { get; }
    public bool IsMixed { get; }
    public bool IsEnabled { get; }
    public bool IsNumeric { get; }
    public string? Hint { get; }
    public string Placeholder => IsMixed ? "Mixed" : "";

    public string Value
    {
        get => _value;
        set
        {
            if (Set(ref _value, value ?? "")) OnPropertyChanged(nameof(IsEdited));
        }
    }

    public bool IsEdited => !string.Equals(_value, _original, StringComparison.Ordinal);

    /// <summary>Text to apply, or null to leave each song alone.</summary>
    public string? TextEdit => IsEdited ? _value : null;

    /// <summary>Number to apply, or null to leave each song alone. Empty means 0 (clear).</summary>
    public int? NumberEdit
    {
        get
        {
            if (!IsEdited) return null;
            var digits = new string(_value.Trim().TakeWhile(char.IsDigit).ToArray());
            return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
        }
    }
}

/// <summary>How Get Info finds a new cover. Both give null when nothing was chosen. LookUp null = there is no online look-up.</summary>
public sealed record GetInfoCovers(Func<CoverQuestion, byte[]?>? LookUp, Func<Task<byte[]?>> Choose);

public sealed class GetInfoViewModel : ObservableObject
{
    private readonly int? _originalStars;
    private int? _stars;
    private readonly bool? _originalCompilation;
    private bool? _compilation;
    private readonly string? _originalEqPreset;
    private string? _eqPreset;
    private readonly string? _originalKind;
    private string? _kind;
    private int _selectedTab;

    /// <param name="tracks">The songs to edit.</param>
    /// <param name="eqPresets">The names of the equalizer presets a song can be given.</param>
    /// <param name="covers">Null = the cover can't be changed here.</param>
    public GetInfoViewModel(IReadOnlyList<Track> tracks, IReadOnlyList<string>? eqPresets = null, GetInfoCovers? covers = null)
    {
        if (tracks.Count == 0) throw new ArgumentException("Select at least one song.", nameof(tracks));
        Tracks = tracks;
        var single = tracks.Count == 1;
        var first = tracks[0];

        TagFieldViewModel Text(string label, Func<Track, string> get, bool enabled = true, string? hint = null)
        {
            var values = tracks.Select(get).Distinct(StringComparer.Ordinal).Take(2).ToList();
            return new TagFieldViewModel(label, values.Count == 1 ? values[0] : "", values.Count > 1, enabled, false, hint);
        }

        TagFieldViewModel Number(string label, Func<Track, int> get, bool enabled = true)
        {
            var values = tracks.Select(get).Distinct().Take(2).ToList();
            var text = values.Count == 1 && values[0] > 0 ? values[0].ToString(CultureInfo.InvariantCulture) : "";
            return new TagFieldViewModel(label, text, values.Count > 1, enabled, true);
        }

        Title = Text("Title", t => t.Title, enabled: single);
        Artist = Text("Artist", t => t.Artist);
        AlbumArtist = Text("Album Artist", t => t.AlbumArtist, hint: "Keeps an album together under one artist, here and on the iPod.");
        Album = Text("Album", t => t.Album);
        Genre = Text("Genre", t => t.Genre);
        Composer = Text("Composer", t => t.Composer);
        Year = Number("Year", t => t.Year);
        TrackNumber = Number("Track", t => t.TrackNumber, enabled: single);
        TrackCount = Number("of", t => t.TrackCount);
        DiscNumber = Number("Disc", t => t.DiscNumber);
        DiscCount = Number("of", t => t.DiscCount);

        SortTitle = Text("Sort Title", t => t.SortTitle, enabled: single);
        SortArtist = Text("Sort Artist", t => t.SortArtist);
        SortAlbumArtist = Text("Sort Album Artist", t => t.SortAlbumArtist);
        SortAlbum = Text("Sort Album", t => t.SortAlbum, hint: "For example, “Dark Side of the Moon” files the album under D.");

        var stars = tracks.Select(t => t.Stars).Distinct().Take(2).ToList();
        _originalStars = stars.Count == 1 ? stars[0] : null;
        _stars = _originalStars;

        var comp = tracks.Select(t => t.Compilation).Distinct().Take(2).ToList();
        _originalCompilation = comp.Count == 1 ? comp[0] : null;
        _compilation = _originalCompilation;

        // In the list's spelling; a preset that no longer exists does nothing, so it shows as None.
        var names = eqPresets ?? [];
        EqPresetChoices = [EqualizerChooser.NoneName, .. names];
        var presets = tracks.Select(t => names.FirstOrDefault(n => n.Equals(t.EqPreset, StringComparison.OrdinalIgnoreCase)) ?? EqualizerChooser.NoneName)
            .Distinct().Take(2).ToList();
        _originalEqPreset = presets.Count == 1 ? presets[0] : null;
        _eqPreset = _originalEqPreset;

        var kinds = tracks.Select(t => KindChoices[(int)t.Kind]).Distinct().Take(2).ToList();
        _originalKind = kinds.Count == 1 ? kinds[0] : null;
        _kind = _originalKind;

        Header = single ? first.DisplayTitle : $"{tracks.Count:N0} songs selected";
        var artists = tracks.Select(t => t.EffectiveAlbumArtist).Distinct().Take(2).ToList();
        var albums = tracks.Select(t => t.Album).Distinct().Take(2).ToList();
        SubHeader = single
            ? string.Join(" · ", new[] { first.Artist, first.Album }.Where(s => !string.IsNullOrWhiteSpace(s)))
            : string.Join(" · ", new[] { artists.Count == 1 ? artists[0] : "Various artists", albums.Count == 1 ? albums[0] : "Various albums" }.Where(s => !string.IsNullOrWhiteSpace(s)))
              + " · Fields marked “Mixed” keep each song’s own value";

        FileDetails = single
            ? $"{FormatInfo.Describe(first)} · {TimeFormat.Clock(first.Duration)} · {TimeFormat.Size(first.FileSize)} · On iPod as {FormatInfo.PlanForIpod(first).Label}"
            : $"{TimeFormat.Total(TimeSpan.FromMilliseconds(tracks.Sum(t => t.DurationMs)))} · {TimeFormat.Size(tracks.Sum(t => t.FileSize))}";
        FilePath = single ? first.Path : "";
        ArtworkPath = first.Path;
        CoverTitle = string.IsNullOrWhiteSpace(first.AlbumOrBook) ? first.DisplayTitle : first.AlbumOrBook;

        ShowsCoverButtons = covers is not null;
        ShowsLookUpCover = covers?.LookUp is not null;
        CoverOffReason = ShowsCoverButtons && !AreOneAlbum(tracks) ? "To change the cover, open Get Info on one album." : "";
        LookUpCoverCommand = new RelayCommand(() => { if (covers!.LookUp!(CoverQuestion) is { Length: > 0 } picture) Cover = picture; }, () => ShowsLookUpCover && CanChangeCover);
        ChooseCoverCommand = new RelayCommand(() => CoverWork = ChooseCoverAsync(covers!.Choose), () => CanChangeCover);

        SetStarsCommand = new RelayCommand(p =>
        {
            if (p is null) return;
            var n = Convert.ToInt32(p, CultureInfo.InvariantCulture);
            Stars = Stars == n ? 0 : n; // clicking the current rating again clears it
        });
    }

    public IReadOnlyList<Track> Tracks { get; }
    public bool IsMultiple => Tracks.Count > 1;
    public string Header { get; }
    public string SubHeader { get; }
    public string FileDetails { get; }
    public string FilePath { get; }
    public string ArtworkPath { get; }
    /// <summary>Whose initials stand in for a missing cover.</summary>
    public string CoverTitle { get; }

    // ---------- Cover ----------

    public bool ShowsCoverButtons { get; }
    public bool ShowsLookUpCover { get; }
    public RelayCommand LookUpCoverCommand { get; }
    public RelayCommand ChooseCoverCommand { get; }

    /// <summary>Why the cover buttons are off: the songs are from several albums, which would all get the same cover. "" = they aren't.</summary>
    public string CoverOffReason { get; }

    private byte[]? _cover;
    /// <summary>The new cover, shown at once but saved only with the rest; null = it stays as it is.</summary>
    public byte[]? Cover
    {
        get => _cover;
        private set { if (Set(ref _cover, value)) OnPropertyChanged(nameof(CoverIsEdited)); }
    }

    public bool CoverIsEdited => _cover is not null;

    private bool _isReadingCover;
    /// <summary>Off while a chosen picture is being read, so that Save never leaves it out.</summary>
    public bool CanSave => !_isReadingCover;

    private bool CanChangeCover => ShowsCoverButtons && CoverOffReason.Length == 0 && !_isReadingCover;

    /// <summary>For the tests: the last picture being read.</summary>
    internal Task CoverWork { get; private set; } = Task.CompletedTask;

    private async Task ChooseCoverAsync(Func<Task<byte[]?>> choose)
    {
        SetReading(true);
        try { if (await choose() is { Length: > 0 } picture) Cover = picture; }
        finally { SetReading(false); }
    }

    private void SetReading(bool reading)
    {
        _isReadingCover = reading;
        OnPropertyChanged(nameof(CanSave));
        LookUpCoverCommand.RaiseCanExecuteChanged();
        ChooseCoverCommand.RaiseCanExecuteChanged();
    }

    /// <summary>What to look for: the names in the boxes, as they may just have been put right.</summary>
    private CoverQuestion CoverQuestion
    {
        get
        {
            var artist = AlbumArtist.IsEdited && !string.IsNullOrWhiteSpace(AlbumArtist.Value) ? AlbumArtist.Value
                : Artist.IsEdited && Tracks.All(t => string.IsNullOrWhiteSpace(t.AlbumArtist)) ? Artist.Value
                : Tracks[0].EffectiveAlbumArtist;
            return new CoverQuestion(artist.Trim(), (Album.IsEdited ? Album.Value : Tracks[0].AlbumOrBook).Trim());
        }
    }

    /// <summary>One song, one album, or songs of one folder with the same album name (guests can make those several albums).</summary>
    private static bool AreOneAlbum(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 1) return true;
        var first = tracks[0];
        if (string.IsNullOrWhiteSpace(first.Album)) return false;
        return tracks.All(t => t.AlbumKey == first.AlbumKey)
            || tracks.All(t => t.Album.Trim().Equals(first.Album.Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetDirectoryName(t.Path), Path.GetDirectoryName(first.Path), StringComparison.OrdinalIgnoreCase));
    }

    public TagFieldViewModel Title { get; }
    public TagFieldViewModel Artist { get; }
    public TagFieldViewModel AlbumArtist { get; }
    public TagFieldViewModel Album { get; }
    public TagFieldViewModel Genre { get; }
    public TagFieldViewModel Composer { get; }
    public TagFieldViewModel Year { get; }
    public TagFieldViewModel TrackNumber { get; }
    public TagFieldViewModel TrackCount { get; }
    public TagFieldViewModel DiscNumber { get; }
    public TagFieldViewModel DiscCount { get; }
    public TagFieldViewModel SortTitle { get; }
    public TagFieldViewModel SortArtist { get; }
    public TagFieldViewModel SortAlbumArtist { get; }
    public TagFieldViewModel SortAlbum { get; }

    public int SelectedTab
    {
        get => _selectedTab;
        set => Set(ref _selectedTab, value);
    }

    /// <summary>0-5, or null when the songs have different ratings and the person hasn't chosen one.</summary>
    public int? Stars
    {
        get => _stars;
        set
        {
            if (Set(ref _stars, value))
            {
                OnPropertyChanged(nameof(RatingIsMixed));
                OnPropertyChanged(nameof(RatingIsEdited));
            }
        }
    }

    public bool RatingIsMixed => _stars is null;
    public bool RatingIsEdited => _stars != _originalStars;

    public RelayCommand SetStarsCommand { get; }

    /// <summary>Tri-state: null when the songs disagree.</summary>
    public bool? Compilation
    {
        get => _compilation;
        set => Set(ref _compilation, value);
    }

    /// <summary>None, then every preset name.</summary>
    public IReadOnlyList<string> EqPresetChoices { get; }

    /// <summary>One of <see cref="EqPresetChoices"/>, or null when the songs differ and the person hasn't chosen one.</summary>
    public string? EqPreset
    {
        get => _eqPreset;
        set
        {
            if (!Set(ref _eqPreset, value)) return;
            OnPropertyChanged(nameof(EqPresetIsMixed));
            OnPropertyChanged(nameof(EqPresetIsEdited));
        }
    }

    public bool EqPresetIsMixed => _eqPreset is null;
    public bool EqPresetIsEdited => _eqPreset is not null && _eqPreset != _originalEqPreset;

    /// <summary>In the order of <see cref="MediaKind"/>.</summary>
    public IReadOnlyList<string> KindChoices { get; } = ["Music", "Audiobook", "Podcast"];

    /// <summary>One of <see cref="KindChoices"/>, or null when the songs differ and the person hasn't chosen one.</summary>
    public string? Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(KindIsMixed));
            OnPropertyChanged(nameof(KindIsEdited));
        }
    }

    public bool KindIsMixed => _kind is null;
    public bool KindIsEdited => _kind is not null && _kind != _originalKind;

    public string SaveLabel => IsMultiple ? $"Save Changes to {Tracks.Count:N0} Songs" : "Save";

    public TagEdit BuildEdit() => new()
    {
        Title = Title.TextEdit,
        Artist = Artist.TextEdit,
        AlbumArtist = AlbumArtist.TextEdit,
        Album = Album.TextEdit,
        Genre = Genre.TextEdit,
        Composer = Composer.TextEdit,
        Year = Year.NumberEdit,
        TrackNumber = TrackNumber.NumberEdit,
        TrackCount = TrackCount.NumberEdit,
        DiscNumber = DiscNumber.NumberEdit,
        DiscCount = DiscCount.NumberEdit,
        SortTitle = SortTitle.TextEdit,
        SortArtist = SortArtist.TextEdit,
        SortAlbumArtist = SortAlbumArtist.TextEdit,
        SortAlbum = SortAlbum.TextEdit,
        Compilation = _compilation != _originalCompilation ? _compilation : null,
        Stars = RatingIsEdited ? _stars : null,
        EqPreset = !EqPresetIsEdited ? null : _eqPreset == EqualizerChooser.NoneName ? "" : _eqPreset,
        Kind = KindIsEdited ? (MediaKind)KindChoices.ToList().IndexOf(_kind!) : null,
    };
}

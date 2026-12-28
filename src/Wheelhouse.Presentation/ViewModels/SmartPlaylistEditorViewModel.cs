using System.Collections.ObjectModel;
using System.Globalization;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playlists;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>A value with the text shown for it in a dropdown.</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>What kind of value box a rule needs.</summary>
public enum RuleValueKind
{
    Text,
    Number,
    Stars,
    Days,
    Minutes,
    YesNo,
}

/// <summary>One "field / condition / value" row in the smart playlist editor.</summary>
public sealed class SmartRuleRowViewModel : ObservableObject
{
    public static IReadOnlyList<Choice<SmartField>> FieldChoices { get; } = new Choice<SmartField>[]
    {
        new(SmartField.Title, "Name"),
        new(SmartField.Artist, "Artist"),
        new(SmartField.AlbumArtist, "Album Artist"),
        new(SmartField.Album, "Album"),
        new(SmartField.Genre, "Genre"),
        new(SmartField.Composer, "Composer"),
        new(SmartField.Year, "Year"),
        new(SmartField.Rating, "Rating"),
        new(SmartField.PlayCount, "Plays"),
        new(SmartField.SkipCount, "Skips"),
        new(SmartField.LastPlayed, "Last Played"),
        new(SmartField.DateAdded, "Date Added"),
        new(SmartField.Duration, "Time"),
        new(SmartField.Format, "Format"),
        new(SmartField.Compilation, "Compilation"),
    };

    public static IReadOnlyList<Choice<int>> StarChoices { get; } = Enumerable.Range(0, 6)
        .Select(n => new Choice<int>(n, n == 0 ? "No stars" : new string('★', n) + new string('☆', 5 - n)))
        .ToList();

    public static IReadOnlyList<Choice<bool>> YesNoChoices { get; } = new Choice<bool>[] { new(true, "Yes"), new(false, "No") };

    private static readonly Choice<SmartOperator>[] TextOps =
    {
        new(SmartOperator.Contains, "contains"),
        new(SmartOperator.DoesNotContain, "does not contain"),
        new(SmartOperator.Is, "is"),
        new(SmartOperator.IsNot, "is not"),
        new(SmartOperator.StartsWith, "starts with"),
    };

    private static readonly Choice<SmartOperator>[] NumberOps =
    {
        new(SmartOperator.Is, "is"),
        new(SmartOperator.IsNot, "is not"),
        new(SmartOperator.AtLeast, "is at least"),
        new(SmartOperator.AtMost, "is at most"),
    };

    private static readonly Choice<SmartOperator>[] DateOps =
    {
        new(SmartOperator.InTheLastDays, "is in the last"),
        new(SmartOperator.NotInTheLastDays, "is not in the last"),
    };

    private static readonly Choice<SmartOperator>[] ListOps = { new(SmartOperator.IsAnyOf, "is any of"), new(SmartOperator.IsNoneOf, "is none of") };
    private static readonly Choice<SmartOperator>[] NameListOps = [.. TextOps, .. ListOps];
    private static readonly Choice<SmartOperator>[] YearOps = [.. NumberOps, .. ListOps];

    private static readonly Choice<SmartOperator>[] YesNoOps = { new(SmartOperator.Is, "is") };

    private Choice<SmartField> _field;
    private Choice<SmartOperator> _operator;
    private string _text = "";
    private Choice<int> _stars;
    private Choice<bool> _yesNo;
    private readonly Func<SmartField, IReadOnlyList<string>>? _values;
    private IReadOnlyList<string> _suggestions = Array.Empty<string>();
    private string? _selectedSuggestion;
    private bool _showSuggestions;

    /// <param name="values">Known values per field (from the library), for autocomplete.</param>
    public SmartRuleRowViewModel(SmartRule? rule = null, Func<SmartField, IReadOnlyList<string>>? values = null)
    {
        _values = values;
        rule ??= new SmartRule(SmartField.Artist, SmartOperator.Contains, "");
        _field = FieldChoices.FirstOrDefault(f => f.Value == rule.Field) ?? FieldChoices[1];
        Operators = OperatorsFor(_field.Value);
        _operator = Operators.FirstOrDefault(o => o.Value == rule.Operator) ?? Operators[0];
        _stars = StarChoices[4];
        _yesNo = YesNoChoices[0];
        LoadValue(rule.Value);
    }

    /// <summary>Raised whenever the rule changes, so the editor can recount matches.</summary>
    public event EventHandler? Changed;

    public Choice<SmartField> Field
    {
        get => _field;
        set
        {
            if (value is null || value == _field) return;
            var oldKind = Kind;
            _field = value;
            if (Kind != oldKind)
            {
                // Different kind of value: offer the matching conditions and a sensible starting value.
                Operators = OperatorsFor(value.Value);
                _operator = Kind switch
                {
                    RuleValueKind.Number or RuleValueKind.Stars or RuleValueKind.Minutes => Operators.First(o => o.Value == SmartOperator.AtLeast),
                    _ => Operators[0],
                };
                _text = Kind switch
                {
                    RuleValueKind.Days => "30",
                    RuleValueKind.Number => _field.Value == SmartField.Year ? DateTime.Now.Year.ToString(CultureInfo.InvariantCulture) : "1",
                    RuleValueKind.Minutes => "5",
                    _ => "",
                };
                OnPropertyChanged(nameof(Operators));
            }
            else if (!ReferenceEquals(Operators, OperatorsFor(value.Value)))
            {
                // The same kind of value, but only Genre, Artist and Year have "is any of".
                Operators = OperatorsFor(value.Value);
                if (!Operators.Contains(_operator))
                {
                    _operator = Operators[0];
                    if (Kind == RuleValueKind.Number && !IsValid) _text = "1";
                }
                OnPropertyChanged(nameof(Operators));
            }
            Suggestions = Array.Empty<string>();
            ShowSuggestions = false;
            Notify();
        }
    }

    public IReadOnlyList<Choice<SmartOperator>> Operators { get; private set; }

    public Choice<SmartOperator> Operator
    {
        get => _operator;
        set
        {
            if (value is null || value == _operator) return;
            _operator = value;
            Notify();
        }
    }

    /// <summary>Typed value for text, number, days and minutes rules.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value ?? "";
            Notify();
            UpdateSuggestions();
        }
    }

    // ---------- Autocomplete ----------

    /// <summary>Library values that fit what has been typed so far (best first).</summary>
    public IReadOnlyList<string> Suggestions
    {
        get => _suggestions;
        private set => Set(ref _suggestions, value);
    }

    public string? SelectedSuggestion
    {
        get => _selectedSuggestion;
        set => Set(ref _selectedSuggestion, value);
    }

    public bool ShowSuggestions
    {
        get => _showSuggestions;
        set => Set(ref _showSuggestions, value && _suggestions.Count > 0);
    }

    /// <summary>Puts the chosen value in the box and closes the list.</summary>
    public void AcceptSuggestion(string? value = null)
    {
        value ??= _selectedSuggestion ?? (_suggestions.Count > 0 ? _suggestions[0] : null);
        if (value is null) return;
        _text = IsList && _text.LastIndexOf(';') is >= 0 and var end ? _text[..(end + 1)] + " " + value : value;
        OnPropertyChanged(nameof(Text)); Notify();
        Suggestions = Array.Empty<string>();
        ShowSuggestions = false;
    }

    /// <summary>Arrow keys: moves the highlight through the list (wrapping).</summary>
    public void MoveSuggestion(int delta)
    {
        if (_suggestions.Count == 0) return;
        if (!_showSuggestions) ShowSuggestions = true;
        var i = _selectedSuggestion is null ? (delta > 0 ? -1 : 0) : IndexOf(_suggestions, _selectedSuggestion);
        i = ((i + delta) % _suggestions.Count + _suggestions.Count) % _suggestions.Count;
        SelectedSuggestion = _suggestions[i];
    }

    private static int IndexOf(IReadOnlyList<string> list, string item)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == item) return i;
        return -1;
    }

    private void UpdateSuggestions()
    {
        IReadOnlyList<string> list = Kind != RuleValueKind.Text || _values is null ? []
            : IsList ? Suggest(_values(_field.Value).SelectMany(SmartPlaylistEvaluator.Names).Distinct(StringComparer.OrdinalIgnoreCase), _text[(_text.LastIndexOf(';') + 1)..])
            : Suggest(_values(_field.Value), _text);
        Suggestions = list;
        SelectedSuggestion = list.Count > 0 ? list[0] : null;
        ShowSuggestions = list.Count > 0;
    }

    /// <summary>
    /// Case-insensitive matches for <paramref name="typed"/>: values that start with it first, then values with a
    /// word starting with it, then values containing it. Nothing is offered once the value is already complete.
    /// </summary>
    public static IReadOnlyList<string> Suggest(IEnumerable<string> values, string typed, int max = 8)
    {
        var q = typed.Trim();
        if (q.Length == 0) return Array.Empty<string>();
        var ranked = new List<(int rank, string value)>();
        foreach (var v in values)
        {
            int rank;
            if (v.StartsWith(q, StringComparison.OrdinalIgnoreCase)) rank = 0;
            else
            {
                var at = v.IndexOf(q, StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                rank = char.IsLetterOrDigit(v[at - 1]) ? 2 : 1;
            }
            ranked.Add((rank, v));
        }
        var result = ranked.OrderBy(r => r.rank).ThenBy(r => r.value, StringComparer.CurrentCultureIgnoreCase)
            .Take(max).Select(r => r.value).ToList();
        if (result.Count == 1 && string.Equals(result[0], q, StringComparison.OrdinalIgnoreCase)) return Array.Empty<string>();
        return result;
    }

    public Choice<int> Stars
    {
        get => _stars;
        set
        {
            if (value is null || value == _stars) return;
            _stars = value;
            Notify();
        }
    }

    public Choice<bool> YesNo
    {
        get => _yesNo;
        set
        {
            if (value is null || value == _yesNo) return;
            _yesNo = value;
            Notify();
        }
    }

    public RuleValueKind Kind => KindOf(_field.Value);

    /// <summary>"is any of" and "is none of": several names or years, with semicolons between them.</summary>
    public bool IsList => _operator.Value is SmartOperator.IsAnyOf or SmartOperator.IsNoneOf;

    public string? ValueHint => !IsList ? null : _field.Value == SmartField.Year ? "Years or ranges, for example 1970-1979; 1994" : "Several, with semicolons between them: Rock; Metal";

    public bool ShowsTextBox => Kind is RuleValueKind.Text or RuleValueKind.Number or RuleValueKind.Days or RuleValueKind.Minutes;
    public bool ShowsStars => Kind == RuleValueKind.Stars;
    public bool ShowsYesNo => Kind == RuleValueKind.YesNo;

    /// <summary>Word after the value box ("days", "minutes"), or empty.</summary>
    public string Suffix => Kind switch
    {
        RuleValueKind.Days => "days",
        RuleValueKind.Minutes => "minutes",
        _ => "",
    };

    public bool IsValid => Kind switch
    {
        RuleValueKind.Number when IsList => SmartPlaylistEvaluator.YearRanges(_text) is not null,
        RuleValueKind.Number => int.TryParse(_text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n >= 0,
        RuleValueKind.Days => int.TryParse(_text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var d) && d > 0,
        RuleValueKind.Minutes => double.TryParse(_text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var m) && m >= 0,
        _ => true,
    };

    public SmartRule ToRule()
    {
        var value = Kind switch
        {
            _ when IsList => _text,
            RuleValueKind.Stars => _stars.Value.ToString(CultureInfo.InvariantCulture),
            RuleValueKind.YesNo => _yesNo.Value ? "true" : "false",
            RuleValueKind.Minutes => double.TryParse(_text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var m)
                ? Math.Round(m * 60).ToString(CultureInfo.InvariantCulture) : "0",
            RuleValueKind.Number or RuleValueKind.Days => int.TryParse(_text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n)
                ? n.ToString(CultureInfo.InvariantCulture) : "0",
            _ => _text,
        };
        return new SmartRule(_field.Value, _operator.Value, value);
    }

    public static RuleValueKind KindOf(SmartField field) => field switch
    {
        SmartField.Year or SmartField.PlayCount or SmartField.SkipCount => RuleValueKind.Number,
        SmartField.Rating => RuleValueKind.Stars,
        SmartField.LastPlayed or SmartField.DateAdded => RuleValueKind.Days,
        SmartField.Duration => RuleValueKind.Minutes,
        SmartField.Compilation => RuleValueKind.YesNo,
        _ => RuleValueKind.Text,
    };

    private static IReadOnlyList<Choice<SmartOperator>> OperatorsFor(SmartField field) => KindOf(field) switch
    {
        _ when field == SmartField.Year => YearOps,
        _ when field is SmartField.Genre or SmartField.Artist => NameListOps,
        RuleValueKind.Number or RuleValueKind.Stars or RuleValueKind.Minutes => NumberOps,
        RuleValueKind.Days => DateOps,
        RuleValueKind.YesNo => YesNoOps,
        _ => TextOps,
    };

    private void LoadValue(string stored)
    {
        var inv = CultureInfo.InvariantCulture;
        switch (Kind)
        {
            case RuleValueKind.Stars:
                if (int.TryParse(stored, NumberStyles.Integer, inv, out var s)) _stars = StarChoices[Math.Clamp(s, 0, 5)];
                break;
            case RuleValueKind.YesNo:
                _yesNo = YesNoChoices[stored.Trim().Equals("false", StringComparison.OrdinalIgnoreCase) || stored.Trim() == "0" ? 1 : 0];
                break;
            case RuleValueKind.Minutes:
                _text = double.TryParse(stored, NumberStyles.Float, inv, out var secs)
                    ? (secs / 60).ToString("0.##", CultureInfo.CurrentCulture) : "5";
                break;
            default:
                _text = stored;
                break;
        }
    }

    private void Notify()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// The smart playlist editor: name, match all/any, rule rows, an optional limit, and a live count of
/// matching songs (worked out in the background, newest result wins).
/// </summary>
public sealed partial class SmartPlaylistEditorViewModel : ObservableObject
{
    public static IReadOnlyList<Choice<bool>> MatchChoices { get; } = new Choice<bool>[] { new(true, "all"), new(false, "any") };

    public static IReadOnlyList<Choice<SmartLimitOrder>> LimitOrderChoices { get; } = new Choice<SmartLimitOrder>[]
    {
        new(SmartLimitOrder.Random, "random"),
        new(SmartLimitOrder.MostPlayed, "most played"),
        new(SmartLimitOrder.LeastPlayed, "least played"),
        new(SmartLimitOrder.HighestRated, "highest rated"),
        new(SmartLimitOrder.MostRecentlyAdded, "most recently added"),
        new(SmartLimitOrder.MostRecentlyPlayed, "most recently played"),
        new(SmartLimitOrder.LeastRecentlyPlayed, "least recently played"),
    };

    private readonly MusicLibrary _library;
    private readonly IUiServices _ui;
    private string _name;
    private Choice<bool> _match;
    private bool _limitEnabled;
    private string _limitText;
    private Choice<SmartLimitOrder> _limitOrder;
    private string _matchText = "Counting…";
    private int _countVersion;
    private volatile Dictionary<SmartField, string[]>? _knownValues;

    public SmartPlaylistEditorViewModel(MusicLibrary library, IUiServices ui, string name, SmartRules? rules, bool isNew, string? words = null)
    {
        _library = library;
        _ui = ui;
        _name = _firstName = name;
        _words = words ?? "";
        IsNew = isNew;
        rules ??= new SmartRules { Rules = { new SmartRule(SmartField.Artist, SmartOperator.Contains, "") } };
        _match = MatchChoices[rules.MatchAll ? 0 : 1];
        _limitEnabled = rules.Limit is > 0 || rules.LimitMinutes is > 0;
        _limitText = "25";
        _limitOrder = LimitOrderChoices.FirstOrDefault(c => c.Value == rules.LimitOrder) ?? LimitOrderChoices[0];
        Rules = new ObservableCollection<SmartRuleRowViewModel>();
        foreach (var r in rules.Rules) AddRow(new SmartRuleRowViewModel(r, KnownValues));
        if (Rules.Count == 0) AddRow(new SmartRuleRowViewModel(null, KnownValues));
        // Collect each text field's distinct values in the background, for autocomplete.
        Task.Run(() => _knownValues = CollectValues(_library.Snapshot()));
        _names = Task.Run(() => new PlaylistNames(LibraryQuery.OfKind(_library.Snapshot(), MediaKind.Music)));

        AddRuleCommand = new RelayCommand(p =>
        {
            // New rows copy the field of the row they're added after, which is usually what's wanted next.
            var after = p as SmartRuleRowViewModel;
            var row = new SmartRuleRowViewModel(after is null ? null : new SmartRule(after.Field.Value, after.Operator.Value, ""), KnownValues);
            var index = after is null ? Rules.Count : Rules.IndexOf(after) + 1;
            AddRow(row, index);
            Recount();
        });
        RemoveRuleCommand = new RelayCommand(p =>
        {
            if (p is not SmartRuleRowViewModel row || !CanRemoveRules) return;
            RemoveByHand(row);
            Recount();
        });
        if (_limitEnabled)
        {
            _applying = true;
            ShowLimit(rules.Limit, rules.LimitMinutes);
            _applying = false;
        }
        Recount();
        if (HasWords) _ = RecogniseAsync();
    }

    public bool IsNew { get; }
    public string WindowTitle => IsNew ? "New Smart Playlist" : "Edit Smart Playlist";
    public string SaveLabel => IsNew ? "Create" : "Save";

    public string Name
    {
        get => _name;
        set
        {
            if (!Set(ref _name, value)) return;
            _nameByHand |= !_applying;
            OnPropertyChanged(nameof(CanSave));
        }
    }

    public Choice<bool> Match
    {
        get => _match;
        set
        {
            if (value is null || !Set(ref _match, value)) return;
            Recount();
        }
    }

    public ObservableCollection<SmartRuleRowViewModel> Rules { get; }

    /// <summary>One row always stays. With words the last one can go too: an empty one takes its place.</summary>
    public bool CanRemoveRules => Rules.Count > 1 || HasWords;

    public bool LimitEnabled
    {
        get => _limitEnabled;
        set
        {
            if (!Set(ref _limitEnabled, value)) return;
            _limitByHand |= !_applying;
            OnPropertyChanged(nameof(LimitValid));
            OnPropertyChanged(nameof(CanSave));
            Recount();
        }
    }

    public string LimitText
    {
        get => _limitText;
        set
        {
            if (!Set(ref _limitText, value)) return;
            _limitByHand |= !_applying;
            OnPropertyChanged(nameof(LimitValid));
            OnPropertyChanged(nameof(CanSave));
            Recount();
        }
    }

    public bool LimitValid => !_limitEnabled || ParseLimit() is > 0;

    public Choice<SmartLimitOrder> LimitOrder
    {
        get => _limitOrder;
        set
        {
            if (value is null || !Set(ref _limitOrder, value)) return;
            _orderByHand |= !_applying;
            Recount();
        }
    }

    /// <summary>"Currently matches 1,234 songs", or with words what the playlist takes of them (<see cref="CountText"/>).</summary>
    public string MatchText
    {
        get => _matchText;
        private set => Set(ref _matchText, value);
    }

    /// <summary>A playlist from words is picked when it is saved: not before the words are read and some song fits them.</summary>
    public bool CanSave => _name.Trim().Length > 0 && Rules.All(r => r.IsValid) && LimitValid
        && (!HasWords || !_reading && _taken > 0 && ChoosesSongs);

    public RelayCommand AddRuleCommand { get; }
    public RelayCommand RemoveRuleCommand { get; }

    public SmartRules ToRules() => new()
    {
        MatchAll = _match.Value,
        Rules = Rules.Where(r => !HasWords || !IsBlank(r)).Select(r => r.ToRule()).ToList(),
        Limit = _limitEnabled && _limitUnit.Value == ViewModels.LimitUnit.Songs ? ParseLimit() : null,
        LimitMinutes = _limitEnabled && _limitUnit.Value != ViewModels.LimitUnit.Songs ? ParseLimit() : null,
        LimitOrder = _limitOrder.Value,
    };

    private IReadOnlyList<string> KnownValues(SmartField field) =>
        _knownValues is { } known && known.TryGetValue(field, out var list) ? list : Array.Empty<string>();

    /// <summary>Distinct non-empty values per text field (first spelling wins, case ignored), sorted.</summary>
    public static Dictionary<SmartField, string[]> CollectValues(IReadOnlyList<Track> tracks)
    {
        var fields = new (SmartField field, Func<Track, string> get)[]
        {
            (SmartField.Title, t => t.DisplayTitle),
            (SmartField.Artist, t => t.Artist),
            (SmartField.AlbumArtist, t => t.EffectiveAlbumArtist),
            (SmartField.Album, t => t.Album),
            (SmartField.Genre, t => t.Genre),
            (SmartField.Composer, t => t.Composer),
            (SmartField.Format, t => Core.Formats.FormatInfo.ShortName(t.Format)),
        };
        var result = new Dictionary<SmartField, string[]>();
        foreach (var (field, get) in fields)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in tracks)
            {
                var v = get(t)?.Trim();
                if (!string.IsNullOrEmpty(v)) set.Add(v);
            }
            result[field] = set.OrderBy(v => v, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        return result;
    }

    /// <summary>For tests: waits until autocomplete values have been collected.</summary>
    public async Task WaitForValuesAsync()
    {
        for (var i = 0; i < 200 && _knownValues is null; i++) await Task.Delay(10);
    }

    private void AddRow(SmartRuleRowViewModel row, int? index = null)
    {
        row.Changed += OnRowChanged;
        if (index is int i && i >= 0 && i <= Rules.Count) Rules.Insert(i, row);
        else Rules.Add(row);
        OnPropertyChanged(nameof(CanRemoveRules));
    }

    private void OnRowChanged(object? sender, EventArgs e)
    {
        if (sender is SmartRuleRowViewModel row) TakeOver(row);
        OnPropertyChanged(nameof(CanSave));
        Recount();
    }

    /// <summary>Counts matching songs off the UI thread, a moment after the last change.</summary>
    private void Recount()
    {
        if (_applying) return;   // once, at the end
        _taken = null;
        OnPropertyChanged(nameof(CanRemoveRules));
        OnPropertyChanged(nameof(CanSave));
        if (!Rules.All(r => r.IsValid) || !LimitValid)
        {
            _countVersion++;
            MatchText = "Fix the highlighted value to see matches";
            return;
        }
        if (HasWords && !ChoosesSongs)
        {
            _countVersion++;
            MatchText = "Nothing to choose songs by yet";   // not "3,839 songs match": Create is off
            return;
        }
        var version = ++_countVersion;
        var rules = ToRules();
        var words = HasWords;
        Task.Run(async () =>
        {
            await Task.Delay(150).ConfigureAwait(false);
            if (version != Volatile.Read(ref _countVersion)) return;
            var tracks = Core.Library.LibraryQuery.OfKind(_library.Snapshot(), MediaKind.Music);   // as the playlist itself
            var now = DateTime.UtcNow;
            var taken = SmartPlaylistEvaluator.Evaluate(tracks, rules, now);
            var matches = words || rules.LimitMinutes is not null ? SmartPlaylistEvaluator.Evaluate(tracks, new SmartRules { MatchAll = rules.MatchAll, Rules = rules.Rules }, now) : taken;
            var text = CountText(matches, taken, rules, words);
            _ui.Post(() =>
            {
                if (version != _countVersion) return;
                _taken = taken.Count;
                MatchText = text;
                OnPropertyChanged(nameof(CanSave));
            });
        });
    }

    /// <summary>For tests: waits until the background count has finished.</summary>
    public async Task WaitForCountAsync()
    {
        for (var i = 0; i < 200 && _reading; i++) await Task.Delay(20);
        for (var i = 0; i < 100 && (_matchText == "Counting…" || _matchText.Length == 0); i++) await Task.Delay(20);
        await Task.Delay(250);
    }
}

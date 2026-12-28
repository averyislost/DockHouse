using System.Globalization;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playlists;
using Wheelhouse.Core.Util;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>What the limit counts.</summary>
public enum LimitUnit { Songs, Minutes, Hours }

/// <summary>
/// "Describe your playlist": the words fill in the rules, the limit and the name. What the person changed by hand is theirs from then on:
/// more typing never touches it.
/// </summary>
public sealed partial class SmartPlaylistEditorViewModel
{
    /// <summary>How long the typing has to rest before the words are read.</summary>
    internal static readonly TimeSpan TypingRest = TimeSpan.FromMilliseconds(300);

    private readonly Task<PlaylistNames> _names;
    /// <summary>The rows the words made, with the rule each had then.</summary>
    private readonly Dictionary<SmartRuleRowViewModel, SmartRule> _fromWords = [];
    /// <summary>Rows that came from the words and were then changed by hand: the words leave that kind of rule alone.</summary>
    private readonly Dictionary<SmartRuleRowViewModel, (SmartField, bool)> _takenOver = [];
    /// <summary>Rules from the words that were removed by hand: the same one isn't added again.</summary>
    private readonly HashSet<(SmartField, SmartOperator, string)> _removed = [];
    private string _words;
    private string _wordsNote = "";
    private int _wordsVersion;
    private bool _reading, _applying, _nameByHand, _limitByHand, _orderByHand;
    private readonly string _firstName;
    private int? _taken;

    /// <summary>What the person typed in "Describe your playlist".</summary>
    public string Words
    {
        get => _words;
        set
        {
            if (!Set(ref _words, value ?? "")) return;
            OnPropertyChanged(nameof(FooterText));
            _ = ReadWordsAsync(TypingRest);
        }
    }

    public bool HasWords => _words.Trim().Length > 0;

    /// <summary>Whether there is a rule, a length or an order: words of which none was understood choose nothing.</summary>
    private bool ChoosesSongs => Rules.Any(r => !IsBlank(r)) || _limitEnabled || _limitOrder.Value != SmartLimitOrder.Random;

    /// <summary>To save with the playlist; null = an ordinary smart playlist, which updates by itself.</summary>
    public string? WordsToSave => HasWords ? _words.Trim() : null;

    /// <summary>What couldn't be used, and why. Empty when everything was.</summary>
    public string WordsNote
    {
        get => _wordsNote;
        private set { if (Set(ref _wordsNote, value)) OnPropertyChanged(nameof(HasWordsNote)); }
    }

    public bool HasWordsNote => _wordsNote.Length > 0;

    public string FooterText => HasWords ? "These songs stay until you press New Mix." : "Updates automatically as your library changes.";

    /// <summary>Reads the words off the UI thread; only the latest typing counts.</summary>
    private async Task ReadWordsAsync(TimeSpan wait)
    {
        var version = ++_wordsVersion;
        _reading = true;
        OnPropertyChanged(nameof(CanSave));
        var words = _words;
        var result = await Task.Run(async () =>
        {
            await Task.Delay(wait).ConfigureAwait(false);
            return version == Volatile.Read(ref _wordsVersion) ? PlaylistWords.Parse(words, await _names.ConfigureAwait(false)) : null;
        }).ConfigureAwait(false);
        if (result is null) return;
        _ui.Post(() => { if (version == _wordsVersion) Apply(result); });
    }

    private static (SmartField, bool) KindOf(SmartRule r) => (r.Field, r.Operator is SmartOperator.IsNoneOf);
    private static (SmartField, SmartOperator, string) Same(SmartRule r) => (r.Field, r.Operator, r.Value);
    private static bool IsBlank(SmartRuleRowViewModel row) => row.Kind == RuleValueKind.Text && row.Text.Trim().Length == 0;

    private void Apply(PlaylistWordsResult result)
    {
        _applying = true;
        var keptByHand = new List<string>();
        try
        {
            var wanted = new List<SmartRule>();
            foreach (var rule in result.Rules)
            {
                if (_takenOver.ContainsValue(KindOf(rule))) keptByHand.Add(SmartRuleRowViewModel.FieldChoices.First(f => f.Value == rule.Field).Label);
                else if (!_removed.Contains(Same(rule))) wanted.Add(rule);
            }
            foreach (var (row, was) in _fromWords.ToList())
            {
                if (wanted.FirstOrDefault(r => Same(r) == Same(was)) is { } again) { wanted.Remove(again); continue; }
                var at = Rules.IndexOf(row);
                DropRow(row);
                if (wanted.FirstOrDefault(r => KindOf(r) == KindOf(was)) is not { } changed) continue;
                wanted.Remove(changed);
                AddFromWords(changed, at);   // where the old one was, so nothing jumps while typing
            }
            foreach (var rule in wanted) AddFromWords(rule, null);
            if (_fromWords.Count > 0) foreach (var blank in Rules.Where(IsBlank).ToList()) DropRow(blank);
            if (Rules.Count == 0) AddRow(new SmartRuleRowViewModel(null, KnownValues));

            if (!_limitByHand)
            {
                LimitEnabled = result.Limit is not null || result.LimitMinutes is not null;
                if (LimitEnabled) ShowLimit(result.Limit, result.LimitMinutes);
            }
            if (!_orderByHand) LimitOrder = LimitOrderChoices.First(c => c.Value == (result.Order ?? SmartLimitOrder.Random));
            if (IsNew && !_nameByHand) Name = HasWords ? result.Name : _firstName;
        }
        finally { _applying = false; }

        var notes = new List<string>();
        if (result.NotUsed.Count > 0)
            notes.Add($"Not used: {string.Join(", ", result.NotUsed.Select(w => $"\u201c{w}\u201d"))}. Wheelhouse doesn\u2019t know {(result.NotUsed.Count == 1 ? "it, or it isn\u2019t" : "them, or they aren\u2019t")} in your library.");
        notes.AddRange(result.Notes);
        if (keptByHand.Count > 0) notes.Add($"You changed {string.Join(" and ", keptByHand.Distinct())} by hand, so the words leave {(keptByHand.Distinct().Count() == 1 ? "it" : "them")} alone.");
        WordsNote = string.Join("\n", notes);
        _reading = false;
        Recount();
    }

    private void AddFromWords(SmartRule rule, int? at)
    {
        var row = new SmartRuleRowViewModel(rule, KnownValues);
        AddRow(row, at);
        _fromWords[row] = rule;
    }

    private void DropRow(SmartRuleRowViewModel row)
    {
        row.Changed -= OnRowChanged;
        _fromWords.Remove(row);
        _takenOver.Remove(row);
        Rules.Remove(row);
    }

    /// <summary>The person changed a row: if the words made it, it is the person's now.</summary>
    private void TakeOver(SmartRuleRowViewModel row)
    {
        if (!_applying && _fromWords.Remove(row, out var rule)) _takenOver[row] = KindOf(rule);
    }

    /// <summary>The person removed a row.</summary>
    private void RemoveByHand(SmartRuleRowViewModel row)
    {
        if (_fromWords.TryGetValue(row, out var rule)) _removed.Add(Same(rule));
        DropRow(row);
        if (Rules.Count == 0) AddRow(new SmartRuleRowViewModel(null, KnownValues));
    }

    /// <summary>A saved playlist is opened: finds out which of its rules are as the words made them. Changes no rule.</summary>
    private async Task RecogniseAsync()
    {
        var version = ++_wordsVersion;
        _reading = true;
        var words = _words;
        var result = await Task.Run(async () => PlaylistWords.Parse(words, await _names.ConfigureAwait(false))).ConfigureAwait(false);
        _ui.Post(() =>
        {
            foreach (var rule in result.Rules)
            {
                if (Rules.FirstOrDefault(r => !_fromWords.ContainsKey(r) && Same(r.ToRule()) == Same(rule)) is { } same) _fromWords[same] = rule;
                else if (Rules.FirstOrDefault(r => KindOf(r.ToRule()) == KindOf(rule)) is { } changed) _takenOver[changed] = KindOf(rule);
                else _removed.Add(Same(rule));
            }
            var now = ToRules();
            _limitByHand |= now.Limit != result.Limit || now.LimitMinutes != result.LimitMinutes;
            _orderByHand |= now.LimitOrder != (result.Order ?? SmartLimitOrder.Random);
            if (version != _wordsVersion) return;   // typed meanwhile: that reading goes on
            _reading = false;
            OnPropertyChanged(nameof(CanSave));
        });
    }

    // ---------- The limit's unit ----------

    public static IReadOnlyList<Choice<LimitUnit>> LimitUnitChoices { get; } =
        [new(ViewModels.LimitUnit.Songs, "songs"), new(ViewModels.LimitUnit.Minutes, "minutes"), new(ViewModels.LimitUnit.Hours, "hours")];

    private Choice<LimitUnit> _limitUnit = LimitUnitChoices[0];

    public Choice<LimitUnit> LimitUnit
    {
        get => _limitUnit;
        set
        {
            if (value is null || !Set(ref _limitUnit, value)) return;
            _limitByHand |= !_applying;
            OnPropertyChanged(nameof(LimitValid));
            Recount();
        }
    }

    private void ShowLimit(int? songs, int? minutes)
    {
        var hours = minutes is >= 60 && minutes % 30 == 0 && minutes != 90;
        LimitUnit = LimitUnitChoices[minutes is null ? 0 : hours ? 2 : 1];
        LimitText = minutes is { } m ? (hours ? m / 60.0 : m).ToString("0.##", CultureInfo.CurrentCulture) : (songs ?? 25).ToString(CultureInfo.CurrentCulture);
    }

    /// <summary>Songs or minutes, as the unit says; null if the box holds no usable number.</summary>
    private int? ParseLimit()
    {
        if (_limitUnit.Value == ViewModels.LimitUnit.Hours)
            return double.TryParse(_limitText.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var h) && h is > 0 and < 10_000 && Math.Round(h * 60) >= 1 ? (int)Math.Round(h * 60) : null;
        return int.TryParse(_limitText.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n > 0 ? n : null;
    }

    // ---------- The count ----------

    /// <summary>What the rules find and what the playlist takes of it. A playlist without words or a time limit says it as it always did.</summary>
    internal static string CountText(IReadOnlyList<Track> matches, IReadOnlyList<Track> taken, SmartRules rules, bool words)
    {
        if (!words && rules.LimitMinutes is null) return $"Currently matches {TimeFormat.Count(taken.Count, "song", "songs")}";
        if (matches.Count == 0) return "No songs match";
        if (taken.Count == 0) return "No song that matches is short enough";
        var minutes = TimeFormat.Count((int)Math.Min(int.MaxValue, taken.Sum(t => t.DurationMs) / 60_000), "minute", "minutes");
        var found = TimeFormat.Count(matches.Count, "song", "songs");
        if (taken.Count < matches.Count) return $"{found} {(matches.Count == 1 ? "matches" : "match")}. The playlist takes {taken.Count:N0} of them, {minutes}.";
        if (rules.LimitMinutes is { } most && taken.Sum(t => t.DurationMs) < (most - 5) * 60_000L) return $"Only {minutes} match, {found}";
        if (rules.LimitMinutes is null && rules.Limit is { } n && taken.Count < n) return $"Only {found} match, {minutes}";
        return $"{found} {(matches.Count == 1 ? "matches" : "match")}, {minutes}";
    }
}

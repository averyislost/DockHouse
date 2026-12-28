namespace Wheelhouse.Core.Models;

public sealed class Playlist
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsSmart { get; set; }

    /// <summary>Ordered track ids: a regular playlist's songs, or the mix of a smart one made from words.</summary>
    public List<long> TrackIds { get; set; } = new();

    /// <summary>Rules for smart playlists.</summary>
    public SmartRules? Rules { get; set; }

    /// <summary>The description a smart playlist was made from; its songs then stay put until New Mix. Null: it updates by itself.</summary>
    public string? Words { get; set; }

    /// <summary>Goes up with every New Mix, and shuffles the songs differently.</summary>
    public int Mix { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool StaysPut => IsSmart && Words is not null;

    /// <summary>Whether New Mix can give other songs: it stays put, or its limit picks at random.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasMixes => StaysPut || IsSmart && Rules is { LimitOrder: SmartLimitOrder.Random } r && (r.Limit is > 0 || r.LimitMinutes is > 0);
}

public enum SmartField
{
    Title,
    Artist,
    AlbumArtist,
    Album,
    Genre,
    Composer,
    Year,
    Rating,      // stars, 0-5
    PlayCount,
    SkipCount,
    LastPlayed,  // date
    DateAdded,   // date
    Format,      // e.g. "FLAC"
    Duration,    // seconds
    Compilation, // "true"/"false"
}

public enum SmartOperator
{
    Contains,
    DoesNotContain,
    Is,
    IsNot,
    StartsWith,
    AtLeast,
    AtMost,
    InTheLastDays,
    NotInTheLastDays,
    // Never saved under these names: see SmartRule.Operator. A new one here needs the same.
    IsAnyOf,     // "Rock; Metal", years also "1970-1979; 1994"
    IsNoneOf,
}

public enum SmartLimitOrder
{
    Random,
    MostPlayed,
    LeastPlayed,
    HighestRated,
    MostRecentlyAdded,
    MostRecentlyPlayed,
    LeastRecentlyPlayed,
}

public sealed class SmartRule
{
    public SmartField Field { get; set; }
    /// <summary>In the file, "is any of" is <see cref="SavedOperator"/> Is with <see cref="List"/>: an earlier Wheelhouse can't open a library with an
    /// operator it doesn't know (it would go back to a backup), but skips an unknown "List".</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public SmartOperator Operator
    {
        get => !List ? SavedOperator : SavedOperator == SmartOperator.IsNot ? SmartOperator.IsNoneOf : SmartOperator.IsAnyOf;
        set => (SavedOperator, List) = value switch
        {
            SmartOperator.IsAnyOf => (SmartOperator.Is, true),
            SmartOperator.IsNoneOf => (SmartOperator.IsNot, true),
            _ => (value, false),
        };
    }

    [System.Text.Json.Serialization.JsonPropertyName("Operator")]
    public SmartOperator SavedOperator { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool List { get; set; }
    public string Value { get; set; } = "";

    public SmartRule() { }

    public SmartRule(SmartField field, SmartOperator op, string value)
    {
        Field = field;
        Operator = op;
        Value = value;
    }
}

public sealed class SmartRules
{
    /// <summary>False: a song must match every rule. True: any one rule is enough.</summary>
    public bool MatchAny { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool MatchAll
    {
        get => !MatchAny;
        set => MatchAny = !value;
    }
    public List<SmartRule> Rules { get; set; } = new();
    public int? Limit { get; set; }
    /// <summary>A limit by time, never over it. Used instead of <see cref="Limit"/>.</summary>
    public int? LimitMinutes { get; set; }
    public SmartLimitOrder LimitOrder { get; set; } = SmartLimitOrder.Random;

    public bool SameAs(SmartRules? other) => other is not null && MatchAny == other.MatchAny && Limit == other.Limit && LimitMinutes == other.LimitMinutes && LimitOrder == other.LimitOrder
        && Rules.Select(r => (r.Field, r.Operator, r.Value)).SequenceEqual(other.Rules.Select(r => (r.Field, r.Operator, r.Value)));
}

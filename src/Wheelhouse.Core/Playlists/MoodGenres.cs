namespace Wheelhouse.Core.Playlists;

/// <summary>What a mood means: a fixed list of genres (averyislost, Dec 28 2026). Wheelhouse knows nothing about how a song sounds.</summary>
public static class MoodGenres
{
    /// <summary>The mood's name, the words for it, and its genres.</summary>
    public static readonly IReadOnlyList<(string Name, string[] Words, string[] Genres)> All =
    [
        ("Chill", ["chill", "chilled", "relaxing", "relaxed", "calm", "mellow", "laid back"], ["Ambient", "Downtempo", "Chillout", "Lo-Fi", "Trip Hop", "Soul", "Bossa Nova"]),
        ("Upbeat", ["upbeat", "happy", "feel good", "cheerful"], ["Pop", "Funk", "Disco", "Dance", "Ska", "Motown"]),
        ("Party", ["party", "dancing"], ["Dance", "House", "Disco", "Hip Hop", "Electronic", "Reggaeton"]),
        ("Workout", ["workout", "gym", "running", "energetic"], ["Hip Hop", "Electronic", "Drum and Bass", "Metal", "Hard Rock", "Punk"]),
        ("Focus", ["focus", "study", "studying", "work", "working"], ["Ambient", "Classical", "Instrumental", "Lo-Fi", "Post-Rock"]),
        ("Romantic", ["romantic", "love songs"], ["R&B", "Soul", "Jazz", "Ballad"]),
        ("Sad", ["sad", "melancholy", "melancholic"], ["Blues", "Singer-Songwriter", "Slowcore", "Folk"]),
        ("Dark", ["dark", "moody"], ["Industrial", "Darkwave", "Gothic", "Trip Hop", "Black Metal"]),
    ];
}

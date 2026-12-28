namespace Wheelhouse.Presentation.Services;

/// <summary>What stands in for a missing cover: the album's initials (TileText) on a calm colour that is always the same for the same name.</summary>
public static class CoverPlaceholder
{
    /// <summary>All dark enough for white letters.</summary>
    public static IReadOnlyList<string> Colors { get; } =
        ["#3C3A33", "#2F5D73", "#8A5A2B", "#4B3F6B", "#2E5E4E", "#6B2F34", "#444F5E", "#7A622E"];

    public static string ColorFor(string? name)
    {
        var hash = 0;
        foreach (var ch in (name ?? "").Trim()) hash = unchecked(hash * 31 + ch);
        return Colors[Math.Abs(hash % Colors.Count)];
    }
}

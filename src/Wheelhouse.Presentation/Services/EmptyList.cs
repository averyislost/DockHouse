using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.Presentation.Services;

public enum EmptyListAction { None, ClearSearch, EditRules, AddFolder, NewMix }

/// <summary>What a song list with nothing in it says, and the one button that helps (null = none).</summary>
public sealed record EmptyList(string Title, string Text, string? Button = null, EmptyListAction Action = EmptyListAction.None)
{
    public static EmptyList For(SourceKind source, string search, bool staysPut = false)
    {
        search = search.Trim();
        if (search.Length > 0)
            return new($"{(source is SourceKind.Artists or SourceKind.Albums or SourceKind.Genres or SourceKind.Audiobooks ? "Nothing matches" : "No songs match")} \u201c{(search.Length > 40 ? search[..40].TrimEnd() + "\u2026" : search)}\u201d", "Check the spelling, or try fewer words.",
                "Clear Search", EmptyListAction.ClearSearch);
        return source switch
        {
            SourceKind.Playlist => new("This playlist is empty",
                "In Music, drag songs onto its name in the sidebar, or right-click songs and choose Add to Playlist."),
            SourceKind.SmartPlaylist when staysPut => new("This mix is empty", "Its songs are no longer in your library.", "New Mix", EmptyListAction.NewMix),
            SourceKind.SmartPlaylist => new("No songs match these rules", "Songs appear here by themselves as soon as they match.",
                "Edit Rules\u2026", EmptyListAction.EditRules),
            _ => new("No music yet", "Add a folder with music, and its songs appear here.", "Add Music Folder\u2026", EmptyListAction.AddFolder),
        };
    }
}

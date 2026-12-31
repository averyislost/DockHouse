namespace DockHouse.IPod.ITunesDb;

public sealed partial class ITunesDbDocument
{
    /// <summary>
    /// Takes entries that name no song out of every playlist the person can see: they show nothing on the iPod, and the checks
    /// before an edit would refuse the whole save because of them. (iOpenPod keeps them; this step is DockHouse's own.)
    /// Songs, headings in podcast lists and the main library list stay as they are. Returns how many went, by playlist.
    /// </summary>
    public IReadOnlyDictionary<ulong, int> RemoveEmptyEntries()
    {
        var known = Tracks.Select(t => t.U32(OffTrackId)).ToHashSet();
        var gone = new Dictionary<ulong, int>();
        foreach (var (kind, row) in PlaylistRows(2, 3))
        {
            if (!IsVisible(kind, row)) continue;
            var empty = row.ChildrenWith("mhip").Where(ip => !IsGroup(ip) && !known.Contains(TrackIdOf(ip))).ToHashSet();
            if (empty.Count == 0) continue;
            row.Children.RemoveAll(empty.Contains);
            // In a list with headings an episode's place says which show it belongs to: those stay as they are.
            if (!row.ChildrenWith("mhip").Any(IsGroup))
            {
                uint position = 0;
                foreach (var ip in row.ChildrenWith("mhip")) SetItemPosition(ip, position++);
            }
            // Both copies of the playlist list hold it: counted once.
            var id = PlaylistIdOf(row);
            gone[id] = Math.Max(gone.GetValueOrDefault(id), empty.Count);
        }
        return gone;
    }
}

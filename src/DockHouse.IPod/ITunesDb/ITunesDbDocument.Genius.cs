// Ported from iOpenPod (src/iPodDB/library/_genius_reconciliation.py, _playlist_writing.py edit_playlist), Copyright (C) 2025-2026 John Gibbons,
// GPL-3.0-or-later.

using System.Buffers.Binary;

namespace DockHouse.IPod.ITunesDb;

public sealed partial class ITunesDbDocument
{
    private static bool IsGenius(Chunk row) => !IsFolder(row) && row.ChildrenWith("mhod").Any(m => m.MhodType == MhodType.GeniusSeed);

    /// <summary>
    /// What removing songs means for the Genius playlists in the list, worked out before they go: one that loses all its songs goes too (null), and
    /// one whose starting song goes gets its first remaining song instead. Persistent ids; playlists that need neither aren't listed.
    /// </summary>
    private Dictionary<ulong, ulong?> PlanGenius(HashSet<uint> removing)
    {
        var plan = new Dictionary<ulong, ulong?>();
        if (removing.Count == 0) return plan;
        var ids = new Dictionary<uint, ulong>();
        foreach (var t in Tracks) ids.TryAdd(t.U32(OffTrackId), t.U64(OffPersistentId));
        var staying = ids.Where(p => !removing.Contains(p.Key)).Select(p => p.Value).ToHashSet();
        foreach (var (kind, row) in PlaylistRows(MainPlaylists))
        {
            if (!IsVisible(kind, row) || !IsGenius(row)) continue;
            var songs = row.ChildrenWith("mhip").Where(ip => !IsGroup(ip)).Select(TrackIdOf).Where(ids.ContainsKey).ToList();
            var seeds = row.ChildrenWith("mhod").Where(m => m is { MhodType: MhodType.GeniusSeed, Body.Length: 8 })
                .Select(m => BinaryPrimitives.ReadUInt64LittleEndian(m.Body)).Distinct().ToList();
            var lostSeed = seeds is [not 0 and var seed] && !staying.Contains(seed) && ids.ContainsValue(seed);
            if (!lostSeed && !songs.Any(removing.Contains)) continue;
            var left = songs.Where(s => !removing.Contains(s)).ToList();
            if (left.Count > 0)
            {
                if (lostSeed) plan[PlaylistIdOf(row)] = ids[left[0]];
                continue;
            }
            // A smart playlist that uses it needs it to be there, if only empty.
            try { CheckNotInSmartRules(PlaylistIdOf(row)); }
            catch (NotSupportedException) { continue; }
            plan[PlaylistIdOf(row)] = null;
        }
        return plan;
    }

    private void ApplyGenius(Dictionary<ulong, ulong?> plan)
    {
        if (plan.Count == 0) return;
        foreach (var (kind, rows) in PlaylistLists())
        {
            rows.RemoveAll(r => r.Marker == "mhyp" && IsVisible(kind, r) && plan.TryGetValue(PlaylistIdOf(r), out var seed) && seed is null);
            foreach (var row in rows.Where(r => r.Marker == "mhyp" && IsVisible(kind, r)))
                if (plan.TryGetValue(PlaylistIdOf(row), out var seed) && seed is { } id)
                    foreach (var m in row.ChildrenWith("mhod").Where(m => m is { MhodType: MhodType.GeniusSeed, Body.Length: 8 }))
                        BinaryPrimitives.WriteUInt64LittleEndian(m.Body, id);
        }
    }

    /// <summary>The songs in order: their ids in this list, and their persistent ids.</summary>
    internal (List<ulong> TrackIds, List<ulong> PersistentIds) SongOrder() =>
        (Tracks.Select(t => (ulong)t.U32(OffTrackId)).ToList(), Tracks.Select(t => t.U64(OffPersistentId)).ToList());

    /// <summary>The names of the iPod's playlists.</summary>
    internal IEnumerable<string> PlaylistNames() => PlaylistRows(2, 3).Where(p => IsVisible(p.Kind, p.Row)).Select(p => PlaylistName(p.Row));

    /// <summary>Whether a playlist can be added at all; in a few unusual lists it can't.</summary>
    internal bool TakesPlaylists()
    {
        try { RequirePlaylistLayout(); return true; }
        catch (NotSupportedException) { return false; }
    }
}

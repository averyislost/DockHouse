// Ported from iOpenPod (src/iPodDB/sidecars/genius.py), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Globalization;
using System.Text;
using DockHouse.IPod.Nano;

namespace DockHouse.IPod.Device;

/// <summary>
/// A Genius playlist saved on the iPod (GeniusPlaylist_N.plist). It names its songs by id and by their place in the song list, so it has to be
/// changed along with the list. Only those places and ids are changed; everything else in the file stays.
/// </summary>
internal static class GeniusPlaylistFile
{
    private const string Places = "trackMasterIndexes", Ids = "trackPersistentIDs", Seed = "seedTrackPersistentID";

    /// <summary>
    /// The file after the song list changed (the songs' persistent ids in order). Null = none of its songs are left. An id counts for more than a
    /// place: a file whose places were wrong already comes out right.
    /// </summary>
    /// <exception cref="InvalidDataException">It is damaged, or of a kind DockHouse doesn't know.</exception>
    public static byte[]? Follow(byte[] data, IReadOnlyList<ulong> before, IReadOnlyList<ulong> after)
    {
        // Nothing moved: no need to understand it.
        if (before.Count <= after.Count && before.Select((id, i) => after[i] == id).All(same => same)) return data;
        if (data.Length > MaxBytes) throw Unknown();
        var binary = data.AsSpan().StartsWith("bplist00"u8);
        var dict = binary ? BinaryPlist.Read(data) : null;
        var known = dict?.ToDictionary(p => p.Key, p => p.Value) ?? ReadXml(data);

        if (Number("version", uint.MaxValue) != 0) throw Unknown();
        if (known.GetValueOrDefault("name") is not string) throw Unknown();
        Number("savedIndex", uint.MaxValue);
        Number("DBTimestampMacOSDate", ulong.MaxValue);
        var seed = Id(known.GetValueOrDefault(Seed));
        var songs = known.GetValueOrDefault(Ids) is List<object> ids ? ids.Select(Id).ToList() : throw Unknown();
        var hasPlaces = known.TryGetValue(Places, out var places);
        if (hasPlaces && (places is not List<object> list || list.Count != songs.Count || list.Any(p => p is not Int128 n || n < 0 || n > uint.MaxValue))) throw Unknown();

        var now = new Dictionary<ulong, int>();
        for (var i = 0; i < after.Count; i++) now.TryAdd(after[i], i);
        var stay = songs.Where(now.ContainsKey).ToList();
        var lostSeed = !now.ContainsKey(seed);
        if (stay.Count == 0 && (songs.Count > 0 || lostSeed)) return null;

        var changes = new Dictionary<string, object>();
        if (lostSeed) changes[Seed] = (Int128)stay[0];
        if (!stay.SequenceEqual(songs)) changes[Ids] = stay.Select(id => (object)(Int128)id).ToList();
        if (hasPlaces && stay.Select(id => (object)(Int128)now[id]).ToList() is var moved && !moved.SequenceEqual((List<object>)places!)) changes[Places] = moved;
        if (changes.Count == 0) return data;
        if (dict is null) return ChangeXml(data, changes);
        for (var i = 0; i < dict.Count; i++)
            if (changes.TryGetValue(dict[i].Key, out var value)) dict[i] = new(dict[i].Key, value);
        return BinaryPlist.Write(dict);

        Int128 Number(string key, Int128 most) => known.GetValueOrDefault(key) is Int128 n && n >= 0 && n <= most ? n : throw Unknown();
        static ulong Id(object? value) => value is Int128 n && n != 0 && n >= long.MinValue && n <= ulong.MaxValue ? unchecked((ulong)n) : throw Unknown();
    }

    private const int MaxBytes = 16 * 1024 * 1024;

    private static InvalidDataException Unknown() => new("a Genius playlist DockHouse can't read");

    private static Dictionary<string, object> ReadXml(byte[] data)
    {
        var root = Plist.TryRead(data) as Dictionary<string, object> ?? throw Unknown();
        return Values(data).Count == root.Count ? root : throw Unknown();      // a name that is there twice
    }

    private static byte[] ChangeXml(byte[] data, Dictionary<string, object> changes)
    {
        var values = Values(data);
        var result = data.ToList();
        foreach (var (key, (start, end)) in values.Where(v => changes.ContainsKey(v.Key)).OrderByDescending(v => v.Value.Start))
        {
            result.RemoveRange(start, end - start);
            result.InsertRange(start, Encoding.ASCII.GetBytes(Text(changes[key])));
        }
        return result.ToArray();

        static string Text(object value) => value is Int128 n ? $"<integer>{n.ToString(CultureInfo.InvariantCulture)}</integer>"
            : value is List<object> { Count: 0 } ? "<array/>" : $"<array>\n\t\t{string.Join("\n\t\t", ((List<object>)value).Select(Text))}\n\t</array>";
    }

    /// <summary>Where each value of the dictionary at the top starts and ends, in bytes. Only for UTF-8 that is known to be well-formed.</summary>
    private static Dictionary<string, (int Start, int End)> Values(byte[] data)
    {
        if (data.Contains((byte)0)) throw Unknown();
        var found = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        int at = 0, depth = 0, valueStart = 0, keyStart = -1;
        string? key = null;
        int After(string text) => data.AsSpan(at).IndexOf(Encoding.ASCII.GetBytes(text)) is >= 0 and var n ? at + n + text.Length : throw Unknown();
        bool Is(string text) => data.AsSpan(at).StartsWith(Encoding.ASCII.GetBytes(text));
        while (data.AsSpan(at).IndexOf((byte)'<') is >= 0 and var skip)
        {
            at += skip;
            if (Is("<!--")) { at = After("-->"); continue; }
            if (Is("<![CDATA[")) { at = After("]]>"); continue; }
            if (Is("<?"))
            {
                var end = After("?>");
                var line = Encoding.ASCII.GetString(data, at, end - at);
                if (line.StartsWith("<?xml", StringComparison.Ordinal) && line.Contains("encoding", StringComparison.Ordinal)
                    && !line.Contains("utf-8", StringComparison.OrdinalIgnoreCase) && !line.Contains("utf8", StringComparison.OrdinalIgnoreCase)) throw Unknown();
                at = end;
                continue;
            }
            // Names of their own in the DOCTYPE could stand for anything.
            var (start, close) = (at, TagEnd());
            if (Is("<!")) { if (data.AsSpan(start, close - start).Contains((byte)'[')) throw Unknown(); at = close; continue; }
            var (ending, single) = (data[at + 1] == '/', data[close - 2] == '/');
            at = close;
            if (!ending)
            {
                if (++depth == 3) { valueStart = start; keyStart = Encoding.ASCII.GetString(data, start + 1, 4) is "key>" or "key " ? close : -1; }
                if (!single) continue;
            }
            if (depth-- != 3) continue;
            if (keyStart >= 0) key = Encoding.UTF8.GetString(data, keyStart, start - keyStart);
            else if (key is null || !found.TryAdd(key, (valueStart, close))) throw Unknown();
            else key = null;
        }
        return found;

        int TagEnd()
        {
            byte quote = 0;
            for (var i = at; i < data.Length; i++)
                if (quote != 0) { if (data[i] == quote) quote = 0; }
                else if (data[i] is (byte)'"' or (byte)'\'') quote = data[i];
                else if (data[i] == '>') return i + 1;
            throw Unknown();
        }
    }
}

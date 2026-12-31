// Ported from iOpenPod (src/iPodDB/sidecars/codec.py parse_positional_sidecar/parse_otg_playlist, remapping.py, src/iPodDB/library/_sidecar_projection.py
// project_sidecars, src/iOpenPod/app/services/library_resources.py _capture_sidecars), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DockHouse.IPod.Device;

/// <summary>An On-The-Go playlist waiting on the iPod: its songs as places in the song list as it is now.</summary>
internal sealed record IpodOnTheGoFile(string File, int Number, IReadOnlyList<int> Songs);

/// <summary>
/// The playlists the iPod keeps in files of its own in the iTunes folder: On-The-Go ones (OTGPlaylistInfo, OTGPlaylistInfo_1…) and saved Genius ones
/// (GeniusPlaylist_1.plist…). Both name songs by their place in the song list, so any change to the list has to go through here.
/// </summary>
internal sealed partial class IpodPlaylistFiles
{
    /// <summary>Files to write and take away, by name. <see cref="SetAside"/> ones couldn't be followed: they stay only as a .bak copy.</summary>
    public sealed record Changes(IReadOnlyList<(string Name, byte[] Data)> Writes, IReadOnlyList<string> Removals, IReadOnlyList<string> SetAside);

    private const string BaseName = "OTGPlaylistInfo";
    private const int MaxBytes = 16 * 1024 * 1024;

    public required IReadOnlyList<(string Name, byte[] Data)> Files { get; init; }
    public static IpodPlaylistFiles None { get; } = new() { Files = [] };

    [GeneratedRegex(@"^otgplaylistinfo(?:_([1-9][0-9]{0,8}))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnTheGoName();
    [GeneratedRegex(@"^geniusplaylist_[1-9][0-9]*\.plist$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GeniusName();

    public static bool IsGenius(string name) => GeniusName().IsMatch(name);

    public static IpodPlaylistFiles Read(string itunesFolder)
    {
        static bool Ours(string name) => !name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".backup", StringComparison.OrdinalIgnoreCase)
            && (name.StartsWith("otgplaylist", StringComparison.OrdinalIgnoreCase) || name.StartsWith("on-the-go", StringComparison.OrdinalIgnoreCase) || IsGenius(name));
        return new IpodPlaylistFiles
        {
            Files = Directory.EnumerateFiles(itunesFolder).Where(f => Ours(Path.GetFileName(f))).Order(StringComparer.OrdinalIgnoreCase)
                .Select(f => (Path.GetFileName(f), File.ReadAllBytes(f))).ToList(),
        };
    }

    /// <summary>
    /// The On-The-Go playlists to turn into ordinary ones, in order. The iPod's sign that there are any is the file without a number; numbered
    /// files alone are left over from before, and stay. <paramref name="taken"/>: every file this uses up; <paramref name="damaged"/>: those of
    /// them that can't be read.
    /// </summary>
    public IReadOnlyList<IpodOnTheGoFile> OnTheGo(int songCount, out IReadOnlyList<string> taken, out IReadOnlyList<string> damaged)
    {
        var (lists, used, bad) = (new List<IpodOnTheGoFile>(), new List<string>(), new List<string>());
        (taken, damaged) = (used, bad);
        if (!Files.Any(f => f.Name.Equals(BaseName, StringComparison.OrdinalIgnoreCase))) return lists;
        var numbered = Files.Select(f => (f.Name, f.Data, Match: OnTheGoName().Match(f.Name))).Where(f => f.Match.Success)
            .Select(f => (f.Name, f.Data, Number: f.Match.Groups[1].Success ? int.Parse(f.Match.Groups[1].Value, CultureInfo.InvariantCulture) : 0));
        foreach (var (name, data, number) in numbered.OrderBy(f => f.Number))
        {
            used.Add(name);
            if (number == 0 && data.Length == 0) continue;      // only the sign
            if (Places(data) is not { } places || places.Any(p => p >= songCount)) bad.Add(name);
            else if (places.Count > 0) lists.Add(new IpodOnTheGoFile(name, number, places.Select(p => (int)p).ToList()));
        }
        return lists;
    }

    /// <summary>
    /// What to do with every file but those in <paramref name="taken"/> when the song list changes: songs by a key that stays theirs, in order, and by
    /// persistent id for Genius. A file that can't be followed would show the wrong songs, so it is set aside. Nothing moved = no file changes.
    /// </summary>
    public Changes Follow(IReadOnlyList<ulong> before, IReadOnlyList<ulong> after, IReadOnlyList<ulong> idsBefore, IReadOnlyList<ulong> idsAfter, IReadOnlyCollection<string>? taken = null)
    {
        var (writes, removals, aside) = (new List<(string, byte[])>(), new List<string>(), new List<string>());
        var nothingMoved = before.Count <= after.Count && before.Select((id, i) => after[i] == id).All(same => same);
        foreach (var (name, data) in Files.Where(f => taken?.Contains(f.Name) != true && !nothingMoved))
        {
            byte[]? now;
            try { now = IsGenius(name) ? GeniusPlaylistFile.Follow(data, idsBefore, idsAfter) : OnTheGoName().IsMatch(name) ? FollowPlaces(data, before, after) : throw new InvalidDataException(); }
            catch (InvalidDataException)
            {
                aside.Add(name);
                continue;
            }
            if (now is null) removals.Add(name);
            else if (!now.AsSpan().SequenceEqual(data)) writes.Add((name, now));
        }
        return new Changes(writes, removals, aside);
    }

    private static (int Header, int Width, int Count, bool Big)? Layout(byte[] data)
    {
        if (data.Length is < 16 or > MaxBytes) return null;
        var big = data.AsSpan().StartsWith("ophm"u8);
        if (!big && !data.AsSpan().StartsWith("mhpo"u8)) return null;
        var (header, width, count) = (U32(data, 4, big), U32(data, 8, big), U32(data, 12, big));
        return header < 20 || width < 4 || header + (UInt128)width * count > (UInt128)data.Length ? null : ((int)header, (int)width, (int)count, big);
    }

    private static uint U32(byte[] data, int at, bool big) => big ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

    private static List<uint>? Places(byte[] data) =>
        Layout(data) is { } l ? Enumerable.Range(0, l.Count).Select(i => U32(data, l.Header + i * l.Width, l.Big)).ToList() : null;

    /// <summary>remap_playback_sidecar: rows of songs that are gone go, the rest get their new place; everything else in the file stays.</summary>
    internal static byte[] FollowPlaces(byte[] data, IReadOnlyList<ulong> before, IReadOnlyList<ulong> after)
    {
        if (data.Length == 0) return data;
        if (Layout(data) is not var (header, width, count, big)) throw new InvalidDataException();
        var now = new Dictionary<ulong, uint>();
        for (var i = 0; i < after.Count; i++) now.TryAdd(after[i], (uint)i);
        var result = new List<byte>(data.AsSpan(0, header).ToArray());
        var kept = 0u;
        for (var i = 0; i < count; i++)
        {
            var row = data.AsSpan(header + i * width, width).ToArray();
            var place = U32(row, 0, big);
            if (place >= before.Count) throw new InvalidDataException();
            if (!now.TryGetValue(before[(int)place], out var moved)) continue;
            Set(row, 0, moved);
            result.AddRange(row);
            kept++;
        }
        result.AddRange(data[(header + count * width)..]);
        var made = result.ToArray();
        Set(made, 12, kept);
        return made;

        void Set(byte[] into, int at, uint value)
        {
            if (big) BinaryPrimitives.WriteUInt32BigEndian(into.AsSpan(at), value);
            else BinaryPrimitives.WriteUInt32LittleEndian(into.AsSpan(at), value);
        }
    }
}

// Ported from iOpenPod (src/iPodDB/library/creation.py create_empty_library), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DockHouse.IPod.ITunesDb;

public sealed partial class ITunesDbDocument
{
    /// <summary>
    /// A song list with no songs, for an iPod that has none or is being erased. The same bytes as iOpenPod's, except for the time zone,
    /// which iOpenPod leaves at 0: DockHouse fills it in as iTunes does, because the iPod keeps its dates in local time.
    /// </summary>
    /// <param name="version">The database version of this model.</param>
    /// <param name="randomId">Tests only: the three ids, in order.</param>
    public static ITunesDbDocument Empty(string name, int version, bool podcasts, TimeSpan timeZone, Func<ulong>? randomId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        ulong Id() => (randomId ?? (() => BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8))))() is var id and not 0 ? id : 1;
        var (database, second, master) = (Id(), Id(), Id());

        var root = Chunk.Create("mhbd", 0xF4);
        root.SetU32(0x0C, 1);
        root.SetU32(0x10, (uint)version);
        root.SetU64(0x18, database);
        root.SetU16(0x20, 2);                   // made on Windows
        root.SetU64(0x24, second);
        root.SetU16(0x46, 0x6E65);              // language "en"
        root.SetU64(0x48, database);
        root.SetU32(0x50, 1);
        root.SetU32(0x54, 15);
        root.SetU32(0x6C, unchecked((uint)(int)timeZone.TotalSeconds));

        Chunk Playlists()
        {
            var row = Chunk.Create("mhyp", NewMhypHeaderSize);
            row.SetU8(0x14, 1);                 // the iPod's own list of everything
            row.SetU64(0x1C, master);
            row.SetU16(0x28, 1);
            row.SetU32(0x2C, 5);                // sort order
            row.SetU64(0x3C, second);
            row.SetU64(0x44, master);
            row.Children.Add(Chunk.NewStringMhod(MhodType.Title, name));
            row.Children.Add(PlaylistPreferences());
            var list = Chunk.Create("mhlp", 92);
            list.Children.Add(row);
            return list;
        }
        void Add(uint type, Chunk list)
        {
            var dataset = Chunk.Create("mhsd", 96);
            dataset.SetU32(0x0C, type);
            dataset.Children.Add(list);
            root.Children.Add(dataset);
        }

        Add(1, Chunk.Create("mhlt", 92));
        if (podcasts) Add(3, Playlists());
        Add(2, Playlists());
        Add(4, Chunk.Create("mhla", 92));
        if (version > 0x19)                     // older iPods don't know these
        {
            Add(8, Chunk.Create("mhli", 92));
            Add(6, Chunk.Create("mhlt", 92));
            Add(10, Chunk.Create("mhlt", 92));
        }
        Add(5, Chunk.Create("mhlp", 92));
        return Load(root.Serialize());
    }
}
